using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using LumaBeauty.Infrastructure.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace LumaBeauty.IntegrationTests;

/// <summary>
/// A-40: POST /admin/images. The "URL survives a restart" half needs a host restart and is covered by the
/// e2e/--attach run, not by xUnit.
/// </summary>
public sealed class UploadImageTests : AdminTestBase, IDisposable
{
    private const int FiveMegabytes = 5 * 1024 * 1024;

    // A real 1x1 PNG.
    private static readonly byte[] TinyPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==");

    private static readonly byte[] TinyJpeg =
        { 0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46, 0x00, 0x01, 0x01, 0x00, 0x00, 0x01, 0x00, 0x01, 0x00, 0x00, 0xFF, 0xD9 };

    private static readonly byte[] TinyWebp =
        Encoding.ASCII.GetBytes("RIFF").Concat(new byte[] { 0x1A, 0x00, 0x00, 0x00 })
            .Concat(Encoding.ASCII.GetBytes("WEBPVP8 ")).Concat(new byte[18]).ToArray();

    private readonly List<string> _storedPaths = new();

    public UploadImageTests(LumaBeautyApiFixture fixture) : base(fixture)
    {
    }

    /// <summary>Uploaded files live in the (shared) upload root; remove what each test stored.</summary>
    public void Dispose()
    {
        foreach (var path in _storedPaths)
        {
            File.Delete(path);
        }
    }

    private string UploadRoot => Fixture.Services.GetRequiredService<ImageStorageOptions>().RootPath;

    private int StoredFileCount() =>
        Directory.Exists(UploadRoot) ? Directory.GetFiles(UploadRoot).Length : 0;

    private static byte[] PngOfLength(int length)
    {
        var bytes = new byte[length];
        TinyPng.CopyTo(bytes, 0);
        return bytes;
    }

    private async Task<HttpResponseMessage> UploadAsync(
        ApiSession session, byte[] bytes, string fileName, string contentType)
    {
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
        form.Add(file, "file", fileName);

        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/admin/images") { Content = form };
        request.Headers.TryAddWithoutValidation("X-XSRF-TOKEN", session.Csrf);
        var response = await session.Client.SendAsync(request);

        if (response.StatusCode == HttpStatusCode.Created)
        {
            var url = (await ApiSession.ReadJsonAsync(response))["url"]!.GetValue<string>();
            _storedPaths.Add(Path.Combine(UploadRoot, Path.GetFileName(url)));
        }

        return response;
    }

    [Fact]
    public async Task Upload_is_stored_under_a_generated_safe_name_and_served_byte_for_byte()
    {
        var admin = await NewAdminAsync();

        var response = await UploadAsync(admin, TinyPng, @"..\..\..\evil name.PNG", "image/png");

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var url = (await ApiSession.ReadJsonAsync(response))["url"]!.GetValue<string>();
        Assert.Matches(new Regex(@"^/media/[0-9a-f]{32}\.png$"), url);

        var served = await NewSession().Client.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, served.StatusCode);
        Assert.Equal("image/png", served.Content.Headers.ContentType!.MediaType);
        Assert.Equal(TinyPng, await served.Content.ReadAsByteArrayAsync());

        // The file lives directly under the upload root with exactly that generated name.
        Assert.True(File.Exists(Path.Combine(UploadRoot, url["/media/".Length..])));

        // The same bytes uploaded again get a different name (no overwrite/collision).
        var again = await UploadAsync(admin, TinyPng, "evil name.PNG", "image/png");
        Assert.NotEqual(url, (await ApiSession.ReadJsonAsync(again))["url"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("jpeg", "photo.png", "image/png", ".jpg")]
    [InlineData("webp", "banner.jpg", "image/jpeg", ".webp")]
    [InlineData("png", "script.exe", "image/webp", ".png")]
    public async Task Stored_extension_follows_the_content_not_the_client_name_or_declared_type(
        string kind, string clientName, string declaredType, string expectedExtension)
    {
        var admin = await NewAdminAsync();
        var bytes = kind switch { "jpeg" => TinyJpeg, "webp" => TinyWebp, _ => TinyPng };

        var response = await UploadAsync(admin, bytes, clientName, declaredType);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var url = (await ApiSession.ReadJsonAsync(response))["url"]!.GetValue<string>();
        Assert.EndsWith(expectedExtension, url);
        Assert.Matches(new Regex(@"^/media/[0-9a-f]{32}\.[a-z]+$"), url);
        Assert.Equal(bytes, await (await NewSession().Client.GetAsync(url)).Content.ReadAsByteArrayAsync());
    }

    [Theory]
    [InlineData("php-as-png", "shell.png", "image/png")]
    [InlineData("html-as-jpeg", "page.jpg", "image/jpeg")]
    [InlineData("gif-as-png", "anim.png", "image/png")]
    [InlineData("svg", "logo.svg", "image/svg+xml")]
    [InlineData("png-declared-html", "photo.png", "text/html")]
    [InlineData("empty", "empty.png", "image/png")]
    public async Task Non_image_or_unsupported_content_is_rejected_with_400_and_nothing_is_stored(
        string kind, string clientName, string declaredType)
    {
        var admin = await NewAdminAsync();
        var bytes = kind switch
        {
            "php-as-png" => Encoding.ASCII.GetBytes("<?php system($_GET['c']); ?>"),
            "html-as-jpeg" => Encoding.ASCII.GetBytes("<html><script>alert(1)</script></html>"),
            "gif-as-png" => Encoding.ASCII.GetBytes("GIF89a\x01\x00\x01\x00\x80\x00\x00"),
            "svg" => Encoding.ASCII.GetBytes("<svg xmlns=\"http://www.w3.org/2000/svg\"><script>alert(1)</script></svg>"),
            "png-declared-html" => TinyPng,
            _ => Array.Empty<byte>()
        };
        var filesBefore = StoredFileCount();

        var response = await UploadAsync(admin, bytes, clientName, declaredType);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await ApiSession.ReadJsonAsync(response);
        Assert.Equal("ValidationFailed", ErrorCodeOf(body));
        Assert.NotNull(body["errors"]!["file"]);
        Assert.Equal(filesBefore, StoredFileCount());
    }

    [Fact]
    public async Task Request_without_a_file_part_or_without_multipart_is_a_400_on_file()
    {
        var admin = await NewAdminAsync();

        var notMultipart = await admin.SendAsync(HttpMethod.Post, "/api/v1/admin/images", new { file = "x" });
        Assert.Equal(HttpStatusCode.BadRequest, notMultipart.StatusCode);
        Assert.NotNull((await ApiSession.ReadJsonAsync(notMultipart))["errors"]!["file"]);

        var form = new MultipartFormDataContent { { new StringContent("hello"), "caption" } };
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/admin/images") { Content = form };
        request.Headers.TryAddWithoutValidation("X-XSRF-TOKEN", admin.Csrf);
        var noFile = await admin.Client.SendAsync(request);
        Assert.Equal(HttpStatusCode.BadRequest, noFile.StatusCode);
        Assert.NotNull((await ApiSession.ReadJsonAsync(noFile))["errors"]!["file"]);
    }

    [Fact]
    public async Task Size_cap_is_five_megabytes_inclusive()
    {
        var admin = await NewAdminAsync();

        var atCap = PngOfLength(FiveMegabytes);
        var accepted = await UploadAsync(admin, atCap, "big.png", "image/png");
        Assert.Equal(HttpStatusCode.Created, accepted.StatusCode);
        var url = (await ApiSession.ReadJsonAsync(accepted))["url"]!.GetValue<string>();
        var served = await NewSession().Client.GetAsync(url);
        Assert.Equal(FiveMegabytes, (await served.Content.ReadAsByteArrayAsync()).Length);

        var filesBefore = StoredFileCount();
        var rejected = await UploadAsync(admin, PngOfLength(FiveMegabytes + 1), "toobig.png", "image/png");

        // One byte over the cap is a validation problem on the file field (Kestrel's own 10 MB limit is far above).
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        var body = await ApiSession.ReadJsonAsync(rejected);
        Assert.Equal("ValidationFailed", ErrorCodeOf(body));
        Assert.Contains("5 MB", body["errors"]!["file"]![0]!.GetValue<string>());

        Assert.Equal(filesBefore, StoredFileCount());
    }

    [Fact]
    public async Task Only_administrators_can_upload()
    {
        var (customer, _) = await NewLoggedInSessionAsync();
        await customer.RefreshCsrfAsync();
        var visitor = NewSession();
        await visitor.RefreshCsrfAsync();
        var filesBefore = StoredFileCount();

        var asCustomer = await UploadAsync(customer, TinyPng, "a.png", "image/png");
        var asVisitor = await UploadAsync(visitor, TinyPng, "a.png", "image/png");

        Assert.Equal(HttpStatusCode.Forbidden, asCustomer.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, asVisitor.StatusCode);
        Assert.Equal(filesBefore, StoredFileCount());
    }

    [Theory]
    [InlineData("/media/..%2Fsentinel.txt")]
    [InlineData("/media/%2e%2e/sentinel.txt")]
    [InlineData("/media/..%5Csentinel.txt")]
    [InlineData("/media/%2e%2e%2f%2e%2e%2fsentinel.txt")]
    public async Task Media_path_cannot_escape_the_upload_root(string path)
    {
        // A file next to (not inside) the upload root: reachable only through traversal.
        var sentinel = Path.Combine(Path.GetDirectoryName(UploadRoot)!, "sentinel.txt");
        Directory.CreateDirectory(UploadRoot);
        await File.WriteAllTextAsync(sentinel, "TOP-SECRET-SENTINEL");

        try
        {
            var response = await NewSession().Client.GetAsync(path);

            Assert.NotEqual(HttpStatusCode.OK, response.StatusCode);
            Assert.DoesNotContain("TOP-SECRET-SENTINEL", await response.Content.ReadAsStringAsync());
        }
        finally
        {
            File.Delete(sentinel);
        }
    }

    [Fact]
    public async Task Unknown_media_file_is_404()
    {
        var response = await NewSession().Client.GetAsync("/media/" + new string('0', 32) + ".png");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
