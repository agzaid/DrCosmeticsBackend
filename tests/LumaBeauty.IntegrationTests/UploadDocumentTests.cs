using System.Net;
using System.Net.Http.Headers;
using LumaBeauty.Infrastructure.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace LumaBeauty.IntegrationTests;

/// <summary>
/// POST /api/v1/files/documents and GET /api/v1/files/{id}: documents are stored in their own folder, recorded in the
/// document schema, and handed out only to an administrator.
/// </summary>
public sealed class UploadDocumentTests : AdminTestBase, IDisposable
{
    private const int EightMegabytes = 8 * 1024 * 1024;

    private readonly List<string> _storedPaths = new();

    public UploadDocumentTests(LumaBeautyApiFixture fixture) : base(fixture)
    {
    }

    public void Dispose()
    {
        foreach (var path in _storedPaths)
        {
            File.Delete(path);
        }
    }

    private string DocumentsPath => Fixture.Services.GetRequiredService<FileStorageOptions>().DocumentsPath;

    private int StoredFileCount() =>
        Directory.Exists(DocumentsPath) ? Directory.GetFiles(DocumentsPath).Length : 0;

    private Task<int> RecordCountAsync() => ScalarAsync<int>("SELECT COUNT(*) FROM document.Files");

    private async Task<HttpResponseMessage> UploadAsync(
        ApiSession session, byte[] bytes, string fileName, string contentType)
    {
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
        form.Add(file, "file", fileName);

        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/files/documents") { Content = form };
        request.Headers.TryAddWithoutValidation("X-XSRF-TOKEN", session.Csrf);
        var response = await session.Client.SendAsync(request);

        if (response.StatusCode == HttpStatusCode.Created)
        {
            var body = await ApiSession.ReadJsonAsync(response);
            var id = body["id"]!.GetValue<string>();
            var stored = await ScalarAsync<string>("SELECT StoredName FROM document.Files WHERE Id = @id", ("@id", Guid.Parse(id)));
            _storedPaths.Add(Path.Combine(DocumentsPath, stored));
        }

        return response;
    }

    public static TheoryData<string, string, string, string> Accepted => new()
    {
        { "pdf", "Price list.pdf", "application/pdf", ".pdf" },
        { "docx", "Contract.docx", FileSamples.DocxType, ".docx" },
        { "xlsx", "Stock.xlsx", FileSamples.XlsxType, ".xlsx" },
        { "csv", "export.csv", "text/csv", ".csv" },
        // Windows tells a browser that a .csv is an Excel file; the bytes are still a CSV.
        { "csv", "export-windows.csv", "application/vnd.ms-excel", ".csv" },
        { "txt", "notes.txt", "text/plain", ".txt" }
    };

    private static byte[] Sample(string kind) => kind switch
    {
        "pdf" => FileSamples.Pdf,
        "docx" => FileSamples.Docx(),
        "xlsx" => FileSamples.Xlsx(),
        "csv" => FileSamples.Csv,
        _ => FileSamples.Text
    };

    [Theory]
    [MemberData(nameof(Accepted))]
    public async Task A_document_is_stored_recorded_and_handed_back_to_an_administrator_byte_for_byte(
        string kind, string clientName, string declaredType, string expectedExtension)
    {
        var admin = await NewAdminAsync();
        var bytes = Sample(kind);

        var response = await UploadAsync(admin, bytes, clientName, declaredType);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await ApiSession.ReadJsonAsync(response);
        var id = body["id"]!.GetValue<string>();
        Assert.Equal("document", body["kind"]!.GetValue<string>());
        Assert.Equal(clientName, body["fileName"]!.GetValue<string>());
        Assert.Equal(bytes.Length, body["sizeBytes"]!.GetValue<long>());
        Assert.Equal($"/api/v1/files/{id}", body["url"]!.GetValue<string>());

        // In the documents folder under a generated name, and in the database under the document schema.
        var storedName = await ScalarAsync<string>("SELECT StoredName FROM document.Files WHERE Id = @id", ("@id", Guid.Parse(id)));
        Assert.Matches(@"^[0-9a-f]{32}\" + expectedExtension + "$", storedName);
        Assert.True(File.Exists(Path.Combine(Fixture.StorageRoot, "documents", storedName)));
        Assert.False(File.Exists(Path.Combine(Fixture.StorageRoot, "images", storedName)));
        Assert.Equal("Document", await ScalarAsync<string>("SELECT Kind FROM document.Files WHERE Id = @id", ("@id", Guid.Parse(id))));

        var download = await admin.Client.GetAsync($"/api/v1/files/{id}");
        Assert.Equal(HttpStatusCode.OK, download.StatusCode);
        Assert.Equal(bytes, await download.Content.ReadAsByteArrayAsync());
        Assert.Equal("attachment", download.Content.Headers.ContentDisposition!.DispositionType);
        Assert.Equal(clientName, download.Content.Headers.ContentDisposition.FileNameStar ?? download.Content.Headers.ContentDisposition.FileName!.Trim('"'));
        Assert.Equal("nosniff", download.Headers.GetValues("X-Content-Type-Options").Single());
    }

    [Fact]
    public async Task A_document_is_never_served_as_a_public_file()
    {
        var admin = await NewAdminAsync();
        var response = await UploadAsync(admin, FileSamples.Pdf, "private.pdf", "application/pdf");
        var id = (await ApiSession.ReadJsonAsync(response))["id"]!.GetValue<string>();
        var storedName = await ScalarAsync<string>("SELECT StoredName FROM document.Files WHERE Id = @id", ("@id", Guid.Parse(id)));

        var visitor = NewSession();
        foreach (var path in new[] { $"/media/{storedName}", $"/media/documents/{storedName}", $"/documents/{storedName}", $"/api/v1/files/{id}" })
        {
            var attempt = await visitor.Client.GetAsync(path);
            Assert.NotEqual(HttpStatusCode.OK, attempt.StatusCode);
        }

        var (customer, _) = await NewLoggedInSessionAsync();
        Assert.Equal(HttpStatusCode.Forbidden, (await customer.Client.GetAsync($"/api/v1/files/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await visitor.Client.GetAsync($"/api/v1/files/{id}")).StatusCode);
    }

    [Theory]
    [InlineData("an image on the documents endpoint", "photo.pdf", "application/pdf")]
    [InlineData("a script named like a document", "report.pdf", "application/pdf")]
    [InlineData("an executable declared as text", "tool.txt", "text/plain")]
    [InlineData("a legacy binary Excel file", "old.xls", "application/vnd.ms-excel")]
    [InlineData("plain text declared as a pdf", "fake.pdf", "application/pdf")]
    [InlineData("a docx that is really a plain zip", "fake.docx", FileSamples.DocxType)]
    [InlineData("a declared type that is not a document", "data.bin", "application/octet-stream")]
    [InlineData("an empty file", "empty.pdf", "application/pdf")]
    public async Task Content_that_is_not_an_accepted_document_is_rejected_and_nothing_is_stored(
        string what, string clientName, string declaredType)
    {
        var admin = await NewAdminAsync();
        var bytes = what switch
        {
            "an image on the documents endpoint" => FileSamples.Png,
            "a script named like a document" => System.Text.Encoding.ASCII.GetBytes("<?php system($_GET['c']); ?>\0"),
            "an executable declared as text" => new byte[] { 0x4D, 0x5A, 0x90, 0x00, 0x03, 0x00, 0x00, 0x00 },
            "a legacy binary Excel file" => new byte[] { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1, 0x00, 0x00 },
            "plain text declared as a pdf" => FileSamples.Text,
            "a docx that is really a plain zip" => PlainZip(),
            "an empty file" => Array.Empty<byte>(),
            _ => FileSamples.Pdf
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
    public async Task Text_that_looks_like_html_is_kept_as_the_plain_text_it_is_and_only_ever_sent_as_an_attachment()
    {
        // Any text is accepted as a text document. What keeps this safe is how it leaves the server: never as a public
        // file, always as text/plain with nosniff and a download disposition, so a browser has nothing to render.
        var admin = await NewAdminAsync();
        var html = System.Text.Encoding.ASCII.GetBytes("<html><script>alert(1)</script></html>");

        var response = await UploadAsync(admin, html, "page.txt", "text/plain");

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var id = (await ApiSession.ReadJsonAsync(response))["id"]!.GetValue<string>();
        var download = await admin.Client.GetAsync($"/api/v1/files/{id}");
        Assert.Equal("text/plain", download.Content.Headers.ContentType!.MediaType);
        Assert.Equal("attachment", download.Content.Headers.ContentDisposition!.DispositionType);
        Assert.Equal("nosniff", download.Headers.GetValues("X-Content-Type-Options").Single());
    }

    [Fact]
    public async Task Size_cap_is_eight_megabytes_inclusive()
    {
        var admin = await NewAdminAsync();

        var atCap = FileSamples.PaddedTo(FileSamples.Pdf, EightMegabytes);
        var accepted = await UploadAsync(admin, atCap, "big.pdf", "application/pdf");
        Assert.Equal(HttpStatusCode.Created, accepted.StatusCode);

        var filesBefore = StoredFileCount();
        var rejected = await UploadAsync(admin, FileSamples.PaddedTo(FileSamples.Pdf, EightMegabytes + 1), "toobig.pdf", "application/pdf");

        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        var body = await ApiSession.ReadJsonAsync(rejected);
        Assert.Contains("8 MB", body["errors"]!["file"]![0]!.GetValue<string>());
        Assert.Equal(filesBefore, StoredFileCount());
    }

    [Fact]
    public async Task Only_administrators_can_upload_documents()
    {
        var (customer, _) = await NewLoggedInSessionAsync();
        await customer.RefreshCsrfAsync();
        var visitor = NewSession();
        await visitor.RefreshCsrfAsync();
        var filesBefore = StoredFileCount();

        var asCustomer = await UploadAsync(customer, FileSamples.Pdf, "a.pdf", "application/pdf");
        var asVisitor = await UploadAsync(visitor, FileSamples.Pdf, "a.pdf", "application/pdf");

        Assert.Equal(HttpStatusCode.Forbidden, asCustomer.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, asVisitor.StatusCode);
        Assert.Equal(filesBefore, StoredFileCount());
    }

    [Fact]
    public async Task An_unknown_file_is_a_404_and_so_is_a_record_whose_file_has_gone()
    {
        var admin = await NewAdminAsync();

        var unknown = await admin.Client.GetAsync($"/api/v1/files/{Guid.NewGuid()}");
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal("NotFound", ErrorCodeOf(await ApiSession.ReadJsonAsync(unknown)));

        var uploaded = await UploadAsync(admin, FileSamples.Pdf, "vanishing.pdf", "application/pdf");
        var id = (await ApiSession.ReadJsonAsync(uploaded))["id"]!.GetValue<string>();
        File.Delete(_storedPaths.Last());

        var gone = await admin.Client.GetAsync($"/api/v1/files/{id}");
        Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);

        var notAnId = await admin.Client.GetAsync("/api/v1/files/not-a-guid");
        Assert.Equal(HttpStatusCode.NotFound, notAnId.StatusCode);
    }

    [Fact]
    public async Task An_image_is_downloadable_by_id_too()
    {
        var admin = await NewAdminAsync();
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(FileSamples.Png);
        file.Headers.ContentType = MediaTypeHeaderValue.Parse("image/png");
        form.Add(file, "file", "logo.png");
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/files/images") { Content = form };
        request.Headers.TryAddWithoutValidation("X-XSRF-TOKEN", admin.Csrf);
        var upload = await admin.Client.SendAsync(request);
        var body = await ApiSession.ReadJsonAsync(upload);
        var stored = Path.GetFileName(body["url"]!.GetValue<string>());
        _storedPaths.Add(Path.Combine(Fixture.ImagesPath, stored));

        var download = await admin.Client.GetAsync($"/api/v1/files/{body["id"]!.GetValue<string>()}");

        Assert.Equal(HttpStatusCode.OK, download.StatusCode);
        Assert.Equal(FileSamples.Png, await download.Content.ReadAsByteArrayAsync());
        Assert.Equal("image/png", download.Content.Headers.ContentType!.MediaType);
    }

    private static byte[] PlainZip()
    {
        using var stream = new MemoryStream();
        using (var archive = new System.IO.Compression.ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
        {
            using var writer = new StreamWriter(archive.CreateEntry("readme.txt").Open());
            writer.Write("not an office document");
        }

        return stream.ToArray();
    }
}
