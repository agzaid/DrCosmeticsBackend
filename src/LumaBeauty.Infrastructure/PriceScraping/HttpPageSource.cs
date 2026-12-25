using System.Buffers;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Logging;

namespace LumaBeauty.Infrastructure.PriceScraping;

/// <summary>
/// Gets a page with one plain HTTP request. The address was typed by an administrator and the answer comes from a
/// stranger's server, so every step is held to limits:
/// <list type="bullet">
/// <item>The connection itself is made here (see <see cref="ConnectAsync"/>): the name is resolved, every address it
/// resolves to must pass the <see cref="IAddressPolicy"/>, and the socket is opened only to those exact addresses, all
/// tried at once with the first to connect winning. A name cannot be resolved once for checking and again for
/// connecting, which is how DNS rebinding gets past a check.</item>
/// <item>Redirects are followed by hand, at most five, and every hop is checked the same way (the check runs on each
/// new connection). No proxy is used: a proxy resolves the name itself and would skip the check.</item>
/// <item>One time budget for everything, a ceiling on the size of the page after decompression, and only supported page content is read.</item>
/// <item>No cookies, no credentials, an honest user agent; the answer is never executed, only handed to the parser.</item>
/// </list>
/// </summary>
public sealed class HttpPageSource : IPageSource, IDisposable
{
    private const int MaxRedirects = 5;
    private const int MaxConcurrent = 4;

    private readonly ScraperOptions _options;
    private readonly IAddressPolicy _policy;
    private readonly ILogger<HttpPageSource> _logger;
    private readonly HttpClient _client;
    private readonly SemaphoreSlim _gate = new(MaxConcurrent, MaxConcurrent);

    static HttpPageSource()
    {
        // Older Arabic shops still send windows-1256; without the code pages the charset name would not resolve.
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public HttpPageSource(ScraperOptions options, IAddressPolicy policy, ILogger<HttpPageSource> logger)
    {
        _options = options;
        _policy = policy;
        _logger = logger;

        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseProxy = false,
            UseCookies = false,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            PooledConnectionIdleTimeout = TimeSpan.FromSeconds(30),
            MaxConnectionsPerServer = MaxConcurrent,
            ConnectCallback = ConnectAsync
        };

        // The request's own budget (CancelAfter) is the only timeout; HttpClient's default would cut in at 100 s.
        _client = new HttpClient(handler, disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan };
    }

    public string Engine => "http";

    public bool IsAvailable => true;

    public async Task<PageResult> GetAsync(Uri url, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            budget.CancelAfter(_options.Timeout);

            try
            {
                return await FetchAsync(url, budget.Token);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                return PageResult.Failure(PageStatus.TimedOut);
            }
            catch (HttpRequestException exception)
            {
                return PageResult.Failure(IsBlocked(exception) ? PageStatus.Blocked : PageStatus.Unreachable);
            }
            catch (IOException)
            {
                return PageResult.Failure(PageStatus.Unreachable);
            }
            catch (Exception exception)
            {
                _logger.LogWarning(exception, "A page request for host {Host} failed unexpectedly.", url.Host);
                return PageResult.Failure(PageStatus.Failed);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<PageResult> FetchAsync(Uri url, CancellationToken cancellationToken)
    {
        var current = url;

        for (var hop = 0; hop <= MaxRedirects; hop++)
        {
            if (!HasFetchableShape(current))
            {
                return PageResult.Failure(PageStatus.Failed);
            }

            using var request = new HttpRequestMessage(HttpMethod.Get, current) { Version = HttpVersion.Version11 };
            request.Headers.TryAddWithoutValidation("User-Agent", _options.EffectiveUserAgent);
            request.Headers.TryAddWithoutValidation("Accept", "text/html,application/xhtml+xml,application/json,text/javascript");
            request.Headers.TryAddWithoutValidation("Accept-Language", "en,ar;q=0.8");

            using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);

            if (response.StatusCode is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther
                or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)
            {
                var location = response.Headers.Location;
                if (location is null)
                {
                    return PageResult.Failure(PageStatus.Failed);
                }

                current = location.IsAbsoluteUri ? location : new Uri(current, location);
                continue;
            }

            return await ReadAsync(response, cancellationToken);
        }

        // More redirects than any real shop sends.
        return PageResult.Failure(PageStatus.Failed);
    }

    private async Task<PageResult> ReadAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var status = (int)response.StatusCode;

        if (status is 404 or 410)
        {
            return PageResult.Failure(PageStatus.NotFound);
        }

        // Bot protection answers with these (Cloudflare's challenge is a 403 or 503).
        if (status is 401 or 403 or 429 or 451 or 503)
        {
            return PageResult.Failure(PageStatus.Refused);
        }

        if (!response.IsSuccessStatusCode)
        {
            return PageResult.Failure(PageStatus.Failed);
        }

        var contentType = response.Content.Headers.ContentType;
        if (contentType?.MediaType is { } mediaType
            && !mediaType.Equals("text/html", StringComparison.OrdinalIgnoreCase)
            && !mediaType.Equals("application/xhtml+xml", StringComparison.OrdinalIgnoreCase)
            && !mediaType.Equals("application/json", StringComparison.OrdinalIgnoreCase)
            && !mediaType.Equals("text/javascript", StringComparison.OrdinalIgnoreCase))
        {
            return PageResult.Failure(PageStatus.NotAPage);
        }

        var limit = _options.MaxPageBytes;
        if (response.Content.Headers.ContentLength is { } declared && declared > limit)
        {
            return PageResult.Failure(PageStatus.TooLarge);
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var buffer = new MemoryStream();
        var chunk = ArrayPool<byte>.Shared.Rent(16 * 1024);

        try
        {
            int read;
            while ((read = await stream.ReadAsync(chunk.AsMemory(), cancellationToken)) > 0)
            {
                // The ceiling counts the page after decompression, so a small download that unpacks to gigabytes stops here.
                if (buffer.Length + read > limit)
                {
                    return PageResult.Failure(PageStatus.TooLarge);
                }

                buffer.Write(chunk, 0, read);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(chunk);
        }

        return PageResult.Ok(Decode(buffer.GetBuffer().AsSpan(0, (int)buffer.Length), contentType?.CharSet));
    }

    private static string Decode(ReadOnlySpan<byte> bytes, string? charset)
    {
        var encoding = Encoding.UTF8;
        if (!string.IsNullOrWhiteSpace(charset))
        {
            try
            {
                encoding = Encoding.GetEncoding(charset.Trim('"', '\'', ' '));
            }
            catch (ArgumentException)
            {
                // An unknown charset name: read it as UTF-8, which is what nearly every page is.
            }
        }

        return encoding.GetString(bytes);
    }

    /// <summary>Scheme, credentials and port: the part of the address check that needs no network.</summary>
    private bool HasFetchableShape(Uri uri) =>
        uri.IsAbsoluteUri
        && uri.Scheme is "http" or "https"
        && string.IsNullOrEmpty(uri.UserInfo)
        && !string.IsNullOrEmpty(uri.Host)
        && _policy.IsAllowedPort(uri.Port);

    private static bool IsBlocked(Exception exception)
    {
        for (var inner = exception; inner is not null; inner = inner.InnerException)
        {
            if (inner is BlockedAddressException)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Opens the connection. Resolving and connecting happen here together so what was checked is what is connected to:
    /// every address of the name must pass the policy (a name with one public and one private address is refused, not
    /// "connected to the public one") and the socket goes to one of exactly those addresses. Every address is tried at
    /// once, as a browser does: one unreachable address (a broken IPv6 route, say) must not spend the whole budget while
    /// the others sit idle.
    /// </summary>
    private async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken cancellationToken)
    {
        var endpoint = context.DnsEndPoint;

        // An IPv6 literal may arrive in its URL form, with brackets; a name never has any.
        var host = endpoint.Host.Trim('[', ']');
        var addresses = IPAddress.TryParse(host, out var literal)
            ? new[] { literal }
            : await Dns.GetHostAddressesAsync(host, cancellationToken);

        if (addresses.Length == 0 || addresses.Any(address => !_policy.IsAllowed(address)))
        {
            throw new BlockedAddressException();
        }

        using var race = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var attempts = new List<Task<Socket>>(addresses.Length);
        foreach (var address in addresses)
        {
            attempts.Add(ConnectSocketAsync(address, endpoint.Port, race.Token));
        }

        Exception? failure = null;
        try
        {
            while (attempts.Count > 0)
            {
                var finished = await Task.WhenAny(attempts);
                attempts.Remove(finished);

                try
                {
                    return new NetworkStream(await finished, ownsSocket: true);
                }
                catch (Exception exception)
                {
                    if (exception is OperationCanceledException && cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }

                    failure = exception;
                }
            }

            throw failure ?? new SocketException((int)SocketError.HostNotFound);
        }
        finally
        {
            // The first connection wins; every other attempt is cancelled, and any socket that still arrives is closed.
            race.Cancel();
            foreach (var attempt in attempts)
            {
                _ = attempt.ContinueWith(
                    static completed =>
                    {
                        if (completed.IsCompletedSuccessfully)
                        {
                            completed.Result.Dispose();
                        }
                        else
                        {
                            _ = completed.Exception;
                        }
                    },
                    CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
            }
        }
    }

    private static async Task<Socket> ConnectSocketAsync(IPAddress address, int port, CancellationToken cancellationToken)
    {
        var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(new IPEndPoint(address, port), cancellationToken);
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        _client.Dispose();
        _gate.Dispose();
    }

    /// <summary>The name resolved to an address the policy does not allow.</summary>
    private sealed class BlockedAddressException : Exception
    {
    }
}
