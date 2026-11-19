using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;

namespace LumaBeauty.IntegrationTests.Infrastructure;

/// <summary>A file sent with a request: what the browser's file picker hands over.</summary>
public sealed record FormFilePart(string FileName, string ContentType, byte[] Content);

/// <summary>
/// One person using the server-rendered administration pages: its own cookie jar, no automatic redirects (a test sees
/// every 302), and form posts that carry the antiforgery token exactly as the page's own form would.
/// </summary>
public sealed class AdminBrowser
{
    private static readonly Regex TokenField = new(
        "<input[^>]*name=\"__RequestVerificationToken\"[^>]*>", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex ValueAttribute = new(
        "value=\"([^\"]*)\"", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public AdminBrowser(HttpClient client) => Client = client;

    public HttpClient Client { get; }

    /// <summary>Every Set-Cookie header received through this browser's own helpers, newest last.</summary>
    public List<string> SetCookies { get; } = new();

    public static AdminBrowser For(WebApplicationFactory<Program> factory, Uri? baseAddress = null) =>
        new(factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = baseAddress ?? new Uri("http://localhost"),
            HandleCookies = true,
            AllowAutoRedirect = false
        }));

    public async Task<HttpResponseMessage> GetAsync(string path) => Capture(await Client.GetAsync(path));

    /// <summary>The path and query a redirect points at, whether the server sent an absolute or a relative URL.</summary>
    public static string RedirectTarget(HttpResponseMessage response)
    {
        Assert.NotNull(response.Headers.Location);
        return new Uri(new Uri("http://localhost"), response.Headers.Location).PathAndQuery;
    }

    /// <summary>The value of the cookie called <paramref name="name"/> in the most recent Set-Cookie that set it.</summary>
    public string? CookieValue(string name) =>
        SetCookies
            .Where(cookie => cookie.StartsWith(name + "=", StringComparison.Ordinal))
            .Select(cookie => cookie[(name.Length + 1)..].Split(';')[0])
            .LastOrDefault();

    /// <summary>Fetches a page that must succeed and returns its HTML.</summary>
    public async Task<string> GetHtmlAsync(string path)
    {
        var response = await GetAsync(path);
        var html = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"GET {path} answered {(int)response.StatusCode}:\n{html}");
        return html;
    }

    /// <summary>The antiforgery token the forms of <paramref name="pagePath"/> carry for this browser's current session.</summary>
    public async Task<string> TokenAsync(string pagePath)
    {
        var html = await GetHtmlAsync(pagePath);
        var field = TokenField.Match(html);
        Assert.True(field.Success, $"{pagePath} has no antiforgery field. Does it contain a POST form?");
        return WebUtility.HtmlDecode(ValueAttribute.Match(field.Value).Groups[1].Value);
    }

    /// <summary>
    /// Posts a form the way a browser would. The token is read from <paramref name="tokenPage"/> (default: the page
    /// being posted to, which suits forms that post back to the address that rendered them). No administration form
    /// carries a file: a page uploads first (<see cref="UploadFileAsync"/>) and posts the address it was given.
    /// </summary>
    public async Task<HttpResponseMessage> PostFormAsync(
        string path,
        IEnumerable<KeyValuePair<string, string>> fields,
        string? tokenPage = null)
    {
        var token = await TokenAsync(tokenPage ?? path);
        var all = fields.Append(new KeyValuePair<string, string>("__RequestVerificationToken", token));
        return Capture(await Client.PostAsync(path, new FormUrlEncodedContent(all)));
    }

    /// <summary>Same, with the fields given as the properties of an anonymous object.</summary>
    public Task<HttpResponseMessage> PostFormAsync(string path, object fields, string? tokenPage = null) =>
        PostFormAsync(path, ToPairs(fields), tokenPage);

    /// <summary>
    /// Uploads a file exactly as the pages' uploader does: a multipart POST to the files API, carrying the
    /// antiforgery token the page at <paramref name="tokenPage"/> holds. The whole answer comes back, so a test can
    /// read the stored address or assert the refusal.
    /// </summary>
    /// <param name="kind"><c>images</c> or <c>documents</c>.</param>
    public async Task<HttpResponseMessage> UploadFileAsync(string kind, FormFilePart file, string tokenPage)
    {
        var content = new MultipartFormDataContent();
        var part = new ByteArrayContent(file.Content);
        part.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(file.ContentType);
        content.Add(part, "file", file.FileName);

        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/files/{kind}") { Content = content };
        request.Headers.Add("X-XSRF-TOKEN", await TokenAsync(tokenPage));

        // What admin.js sends: the pages are English, so their refusals are asked for in English too.
        request.Headers.Add("Accept-Language", "en");
        return Capture(await Client.SendAsync(request));
    }

    /// <summary>Uploads a picture and returns the address it was stored at; fails the test when it was refused.</summary>
    public async Task<string> UploadImageAsync(FormFilePart file, string tokenPage)
    {
        var response = await UploadFileAsync("images", file, tokenPage);
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(
            response.StatusCode == HttpStatusCode.Created,
            $"Uploading {file.FileName} answered {(int)response.StatusCode}:\n{body}");
        return System.Text.Json.JsonDocument.Parse(body).RootElement.GetProperty("url").GetString()!;
    }

    /// <summary>
    /// Posts JSON the way the page scripts do: as an XHR, with the antiforgery token (read from
    /// <paramref name="tokenPage"/>) in the X-XSRF-TOKEN header. <paramref name="withToken"/> false leaves the header off.
    /// </summary>
    public async Task<HttpResponseMessage> PostJsonAsync(string path, object body, string tokenPage, bool withToken = true)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        request.Headers.Add("X-Requested-With", "XMLHttpRequest");
        if (withToken)
        {
            request.Headers.Add("X-XSRF-TOKEN", await TokenAsync(tokenPage));
        }

        return Capture(await Client.SendAsync(request));
    }

    /// <summary>Signs in through the real sign-in form and returns where it sent the browser next.</summary>
    public async Task<string> SignInAsync(string email, string password, string? returnUrl = null)
    {
        var response = await PostFormAsync(
            "/admin/account/login",
            new { Email = email, Password = password, ReturnUrl = returnUrl ?? string.Empty });

        Assert.True(
            response.StatusCode == HttpStatusCode.Redirect,
            $"Signing in as {email} answered {(int)response.StatusCode}:\n{await response.Content.ReadAsStringAsync()}");
        return RedirectTarget(response);
    }

    /// <summary>The value of the first input (or textarea) named <paramref name="name"/> in the HTML, or null.</summary>
    public static string? FieldValue(string html, string name)
    {
        var input = Regex.Match(
            html, $"<input[^>]*name=\"{Regex.Escape(name)}\"[^>]*>", RegexOptions.IgnoreCase);
        if (input.Success)
        {
            var value = ValueAttribute.Match(input.Value);
            return value.Success ? WebUtility.HtmlDecode(value.Groups[1].Value) : string.Empty;
        }

        var area = Regex.Match(
            html,
            $"<textarea[^>]*name=\"{Regex.Escape(name)}\"[^>]*>(.*?)</textarea>",
            RegexOptions.IgnoreCase | RegexOptions.Singleline);
        return area.Success ? WebUtility.HtmlDecode(area.Groups[1].Value.TrimStart('\r', '\n')) : null;
    }

    private HttpResponseMessage Capture(HttpResponseMessage response)
    {
        if (response.Headers.TryGetValues("Set-Cookie", out var cookies))
        {
            SetCookies.AddRange(cookies);
        }

        return response;
    }

    private static IEnumerable<KeyValuePair<string, string>> ToPairs(object fields) =>
        fields.GetType().GetProperties()
            .Select(property => new KeyValuePair<string, string>(
                property.Name, Convert.ToString(property.GetValue(fields)) ?? string.Empty));
}
