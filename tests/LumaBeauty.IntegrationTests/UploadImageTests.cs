using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using LumaBeauty.Infrastructure.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace LumaBeauty.IntegrationTests;

/// <summary>
/// POST /api/v1/files/images: what the front end calls when an administrator picks a picture. The "URL survives a
/// restart" half needs a host restart and is covered by the e2e/--attach run, not by xUnit.
/// </summary>
public sealed class UploadImageTests : AdminTestBase, IDisposable
{
    private const int FiveMegabytes = 5 * 1024 * 1024;

    private static readonly byte[] TinyPng = FileSamples.Png;
    private static readonly byte[] TinyJpeg = FileSamples.Jpeg;
    private static readonly byte[] TinyWebp = FileSamples.Webp;

    private readonly List<string> _storedPaths = new();

    public UploadImageTests(LumaBeautyApiFixture fixture) : base(fixture)
    {
    }

    /// <summary>Uploaded files live in the (shared) images folder; remove what each test stored.</summary>
    public void Dispose()
    {
        foreach (var path in _storedPaths)
        {
            File.Delete(path);
        }
    }

    private string ImagesPath => Fixture.Services.GetRequiredService<FileStorageOptions>().ImagesPath;

    private int StoredFileCount() =>
        Directory.Exists(ImagesPath) ? Directory.GetFiles(ImagesPath).Length : 0;

    private Task<int> RecordCountAsync() => ScalarAsync<int>("SELECT COUNT(*) FROM document.Files");

    private static byte[] PngOfLength(int length) => FileSamples.PaddedTo(TinyPng, length);

    private async Task<HttpResponseMessage> UploadAsync(
        ApiSession session, byte[] bytes, string fileName, string contentType)
    {
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
        form.Add(file, "file", fileName);

        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/files/images") { Content = form };
        request.Headers.TryAddWithoutValidation("X-XSRF-TOKEN", session.Csrf);
        var response = await session.Client.SendAsync(request);

        if (response.StatusCode == HttpStatusCode.Created)
        {
            var url = (await ApiSession.ReadJsonAsync(response))["url"]!.GetValue<string>();
            _storedPaths.Add(Path.Combine(ImagesPath, Path.GetFileName(url)));
        }

        return response;
    }

    [Fact]
    public async Task Upload_is_stored_under_a_generated_safe_name_and_served_byte_for_byte()
    {
        var admin = await NewAdminAsync();

        var response = await UploadAsync(admin, TinyPng, @"..\..\..\evil name.PNG", "image/png");

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await ApiSession.ReadJsonAsync(response);
        var url = body["url"]!.GetValue<string>();
        Assert.Matches(new Regex(@"^/media/[0-9a-f]{32}\.png$"), url);

        var served = await NewSession().Client.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, served.StatusCode);
        Assert.Equal("image/png", served.Content.Headers.ContentType!.MediaType);
        Assert.Equal(TinyPng, await served.Content.ReadAsByteArrayAsync());

        // The file lives directly in the images folder with exactly that generated name.
        Assert.True(File.Exists(Path.Combine(ImagesPath, url["/media/".Length..])));

        // The same bytes uploaded again get a different name (no overwrite/collision).
        var again = await UploadAsync(admin, TinyPng, "evil name.PNG", "image/png");
        Assert.NotEqual(url, (await ApiSession.ReadJsonAsync(again))["url"]!.GetValue<string>());
    }

    [Fact]
    public async Task The_answer_describes_the_stored_file_without_revealing_where_it_is_kept()
    {
        var admin = await NewAdminAsync();

        var response = await UploadAsync(admin, TinyPng, @"C:\Users\someone\Pictures\Summer Look.PNG", "image/png");

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await ApiSession.ReadJsonAsync(response);
        Assert.Equal("image", body["kind"]!.GetValue<string>());
        Assert.Equal("Summer Look.PNG", body["fileName"]!.GetValue<string>());
        Assert.Equal("image/png", body["contentType"]!.GetValue<string>());
        Assert.Equal(TinyPng.Length, body["sizeBytes"]!.GetValue<long>());
        Assert.True(Guid.TryParse(body["id"]!.GetValue<string>(), out _));

        var text = body.ToJsonString();
        Assert.DoesNotContain(Fixture.StorageRoot.Replace("\\", "\\\\"), text);
        Assert.DoesNotContain("Pictures", text);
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
    [InlineData("pdf-on-the-images-endpoint", "doc.pdf", "application/pdf")]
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
            "pdf-on-the-images-endpoint" => FileSamples.Pdf,
            _ => Array.Empty<byte>()
        };
        var filesBefore = StoredFileCount();
        var recordsBefore = await RecordCountAsync();

        var response = await UploadAsync(admin, bytes, clientName, declaredType);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await ApiSession.ReadJsonAsync(response);
        Assert.Equal("ValidationFailed", ErrorCodeOf(body));
        Assert.NotNull(body["errors"]!["file"]);
        Assert.Equal(filesBefore, StoredFileCount());
        Assert.Equal(recordsBefore, await RecordCountAsync());
    }

    [Fact]
    public async Task Request_without_a_file_part_or_without_multipart_is_a_400_on_file()
    {
        var admin = await NewAdminAsync();

        var notMultipart = await admin.SendAsync(HttpMethod.Post, "/api/v1/files/images", new { file = "x" });
        Assert.Equal(HttpStatusCode.BadRequest, notMultipart.StatusCode);
        Assert.NotNull((await ApiSession.ReadJsonAsync(notMultipart))["errors"]!["file"]);

        var form = new MultipartFormDataContent { { new StringContent("hello"), "caption" } };
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/files/images") { Content = form };
        request.Headers.TryAddWithoutValidation("X-XSRF-TOKEN", admin.Csrf);
        var noFile = await admin.Client.SendAsync(request);
        Assert.Equal(HttpStatusCode.BadRequest, noFile.StatusCode);
        Assert.NotNull((await ApiSession.ReadJsonAsync(noFile))["errors"]!["file"]);
    }

    [Fact]
    public async Task A_malformed_multipart_body_is_the_senders_mistake_and_nothing_is_stored()
    {
        var admin = await NewAdminAsync();
        var filesBefore = StoredFileCount();
        var recordsBefore = await RecordCountAsync();
        var body = new ByteArrayContent(Encoding.ASCII.GetBytes("--xyz\r\nContent-Disposition: form-data; name=\"file\"; filename=\"a.png\"\r\n\r\n"));
        body.Headers.ContentType = MediaTypeHeaderValue.Parse("multipart/form-data; boundary=xyz");
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/files/images") { Content = body };
        request.Headers.TryAddWithoutValidation("X-XSRF-TOKEN", admin.Csrf);

        var response = await admin.Client.SendAsync(request);

        // MVC reads the form before the action runs and refuses an unreadable one itself: a 400, never a 500.
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("ValidationFailed", ErrorCodeOf(await ApiSession.ReadJsonAsync(response)));
        Assert.Equal(filesBefore, StoredFileCount());
        Assert.Equal(recordsBefore, await RecordCountAsync());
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
        var recordsBefore = await RecordCountAsync();

        var asCustomer = await UploadAsync(customer, TinyPng, "a.png", "image/png");
        var asVisitor = await UploadAsync(visitor, TinyPng, "a.png", "image/png");

        Assert.Equal(HttpStatusCode.Forbidden, asCustomer.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, asVisitor.StatusCode);
        Assert.Equal(filesBefore, StoredFileCount());
        Assert.Equal(recordsBefore, await RecordCountAsync());
    }

    [Fact]
    public async Task The_old_admin_images_route_no_longer_exists()
    {
        var admin = await NewAdminAsync();

        var response = await admin.SendAsync(HttpMethod.Post, "/api/v1/admin/images");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [InlineData("/media/..%2Fsentinel.txt")]
    [InlineData("/media/%2e%2e/sentinel.txt")]
    [InlineData("/media/..%5Csentinel.txt")]
    [InlineData("/media/%2e%2e%2f%2e%2e%2fsentinel.txt")]
    public async Task Media_path_cannot_escape_the_images_folder(string path)
    {
        // A file next to (not inside) the images folder: reachable only through traversal.
        var sentinel = Path.Combine(Path.GetDirectoryName(ImagesPath)!, "sentinel.txt");
        Directory.CreateDirectory(ImagesPath);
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

    [Fact]
    public async Task An_upload_is_recorded_in_the_document_schema_with_who_stored_what()
    {
        var (admin, userId) = await NewLoggedInSessionAsync(admin: true);
        await admin.RefreshCsrfAsync();

        var response = await UploadAsync(admin, TinyPng, "Brand Logo.png", "image/png");

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await ApiSession.ReadJsonAsync(response);
        var id = Guid.Parse(body["id"]!.GetValue<string>());
        var storedName = Path.GetFileName(body["url"]!.GetValue<string>());

        Assert.Equal("Image", await ScalarAsync<string>("SELECT Kind FROM document.Files WHERE Id = @id", ("@id", id)));
        Assert.Equal("Brand Logo.png", await ScalarAsync<string>("SELECT OriginalName FROM document.Files WHERE Id = @id", ("@id", id)));
        Assert.Equal(storedName, await ScalarAsync<string>("SELECT StoredName FROM document.Files WHERE Id = @id", ("@id", id)));
        Assert.Equal("image/png", await ScalarAsync<string>("SELECT ContentType FROM document.Files WHERE Id = @id", ("@id", id)));
        Assert.Equal(TinyPng.Length, await ScalarAsync<long>("SELECT SizeBytes FROM document.Files WHERE Id = @id", ("@id", id)));
        Assert.Equal(userId, await ScalarAsync<string>("SELECT UploadedBy FROM document.Files WHERE Id = @id", ("@id", id)));

        // The record holds a name, never a folder: the folder is a setting.
        Assert.DoesNotContain(
            Path.DirectorySeparatorChar,
            await ScalarAsync<string>("SELECT StoredName FROM document.Files WHERE Id = @id", ("@id", id)));
    }

    [Fact]
    public async Task File_records_live_in_the_document_schema_and_nowhere_else()
    {
        Assert.Equal(1, await ScalarAsync<int>(
            "SELECT COUNT(*) FROM INFORMATION_SCHEMA.TABLES WHERE TABLE_SCHEMA = 'document' AND TABLE_NAME = 'Files'"));
        Assert.Equal(0, await ScalarAsync<int>(
            "SELECT COUNT(*) FROM INFORMATION_SCHEMA.TABLES WHERE TABLE_SCHEMA = 'dbo' AND TABLE_NAME = 'Files'"));
    }

    [Fact]
    public async Task An_image_is_kept_in_the_images_folder_and_not_beside_it()
    {
        var admin = await NewAdminAsync();
        var rootFilesBefore = Directory.Exists(Fixture.StorageRoot) ? Directory.GetFiles(Fixture.StorageRoot).Length : 0;

        var response = await UploadAsync(admin, TinyPng, "x.png", "image/png");

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var name = Path.GetFileName((await ApiSession.ReadJsonAsync(response))["url"]!.GetValue<string>());
        Assert.True(File.Exists(Path.Combine(Fixture.StorageRoot, "images", name)));
        Assert.False(File.Exists(Path.Combine(Fixture.StorageRoot, "documents", name)));
        Assert.Equal(rootFilesBefore, Directory.GetFiles(Fixture.StorageRoot).Length);
    }
}
