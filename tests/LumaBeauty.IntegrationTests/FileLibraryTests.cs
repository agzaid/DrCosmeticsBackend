using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using LumaBeauty.Infrastructure.Storage;
using LumaBeauty.IntegrationTests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace LumaBeauty.IntegrationTests;

/// <summary>
/// GET /api/v1/files and the administration page it feeds: what has been uploaded, newest first. It is how a stored
/// picture is found again, and the only way to reach a document, which has no public address.
/// </summary>
public sealed class FileLibraryTests : AdminAreaTestBase, IDisposable
{
    private readonly List<string> _storedPaths = new();

    public FileLibraryTests(LumaBeautyApiFixture fixture) : base(fixture)
    {
    }

    public void Dispose()
    {
        foreach (var path in _storedPaths)
        {
            File.Delete(path);
        }
    }

    private FileStorageOptions Storage => Fixture.Services.GetRequiredService<FileStorageOptions>();

    /// <summary>Uploads one file and remembers where it landed, so the shared folders are left as they were found.</summary>
    private async Task<JsonNode> StoreAsync(ApiSession session, string kind, byte[] bytes, string fileName, string contentType)
    {
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
        form.Add(file, "file", fileName);

        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/files/{kind}") { Content = form };
        request.Headers.TryAddWithoutValidation("X-XSRF-TOKEN", session.Csrf);
        var response = await session.Client.SendAsync(request);
        var body = await ApiSession.ReadJsonAsync(response);
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"Uploading {fileName} answered {(int)response.StatusCode}: {body}");

        var id = Guid.Parse(body["id"]!.GetValue<string>());
        var stored = await ScalarAsync<string>("SELECT StoredName FROM document.Files WHERE Id = @id", ("@id", id));
        _storedPaths.Add(Path.Combine(kind == "documents" ? Storage.DocumentsPath : Storage.ImagesPath, stored));
        return body;
    }

    private static async Task<JsonArray> ItemsAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await ApiSession.ReadJsonAsync(response))["items"]!.AsArray();
    }

    [Fact]
    public async Task The_library_lists_what_was_uploaded_newest_first_with_the_address_each_kind_is_reached_at()
    {
        var admin = await NewAdminAsync();
        var token = Guid.NewGuid().ToString("N")[..8];

        var image = await StoreAsync(admin, "images", FileSamples.Png, $"picture-{token}.png", "image/png");
        var document = await StoreAsync(admin, "documents", FileSamples.Pdf, $"price list {token}.pdf", "application/pdf");

        var listed = await ItemsAsync(await admin.Client.GetAsync($"/api/v1/files?search={token}"));

        Assert.Equal(2, listed.Count);
        Assert.Equal(document["id"]!.GetValue<string>(), listed[0]!["id"]!.GetValue<string>());
        Assert.Equal(image["id"]!.GetValue<string>(), listed[1]!["id"]!.GetValue<string>());

        // A picture is public; a document is only reachable through the API's own download.
        Assert.Equal(image["url"]!.GetValue<string>(), listed[1]!["url"]!.GetValue<string>());
        Assert.StartsWith("/media/", listed[1]!["url"]!.GetValue<string>());
        Assert.Equal($"/api/v1/files/{document["id"]!.GetValue<string>()}", listed[0]!["url"]!.GetValue<string>());

        // The row says what the file is, under the name it was uploaded with.
        Assert.Equal($"price list {token}.pdf", listed[0]!["fileName"]!.GetValue<string>());
        Assert.Equal("application/pdf", listed[0]!["contentType"]!.GetValue<string>());
        Assert.Equal(FileSamples.Pdf.Length, listed[0]!["sizeBytes"]!.GetValue<int>());
        Assert.True(listed[0]!["uploadedAtUtc"]!.GetValue<DateTime>() > DateTime.UtcNow.AddMinutes(-5));
    }

    [Fact]
    public async Task The_library_narrows_to_one_kind_and_pages()
    {
        var admin = await NewAdminAsync();
        var token = Guid.NewGuid().ToString("N")[..8];

        await StoreAsync(admin, "images", FileSamples.Png, $"first-{token}.png", "image/png");
        await StoreAsync(admin, "images", FileSamples.Jpeg, $"second-{token}.jpg", "image/jpeg");
        await StoreAsync(admin, "documents", FileSamples.Csv, $"rows-{token}.csv", "text/csv");

        var images = await ItemsAsync(await admin.Client.GetAsync($"/api/v1/files?kind=image&search={token}"));
        var documents = await ItemsAsync(await admin.Client.GetAsync($"/api/v1/files?kind=document&search={token}"));

        Assert.Equal(2, images.Count);
        Assert.All(images, item => Assert.Equal("image", item!["kind"]!.GetValue<string>()));
        Assert.Equal($"rows-{token}.csv", Assert.Single(documents)!["fileName"]!.GetValue<string>());

        // Paging keeps the order and says how many there are altogether.
        var firstPage = await ApiSession.ReadJsonAsync(
            await admin.Client.GetAsync($"/api/v1/files?kind=image&search={token}&page=1&pageSize=1"));
        var secondPage = await ApiSession.ReadJsonAsync(
            await admin.Client.GetAsync($"/api/v1/files?kind=image&search={token}&page=2&pageSize=1"));

        Assert.Equal(2, firstPage["total"]!.GetValue<int>());
        Assert.Equal(1, firstPage["pageSize"]!.GetValue<int>());
        Assert.Equal($"second-{token}.jpg", firstPage["items"]![0]!["fileName"]!.GetValue<string>());
        Assert.Equal($"first-{token}.png", secondPage["items"]![0]!["fileName"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_search_matches_the_name_as_typed_not_as_a_wildcard_pattern()
    {
        var admin = await NewAdminAsync();
        var token = Guid.NewGuid().ToString("N")[..8];

        await StoreAsync(admin, "images", FileSamples.Png, $"price_list-{token}.png", "image/png");
        await StoreAsync(admin, "images", FileSamples.Png, $"priceXlist-{token}.png", "image/png");

        // "_" is a one-character wildcard in LIKE: unescaped, this search would find both.
        var found = await ItemsAsync(await admin.Client.GetAsync($"/api/v1/files?search=price_list-{token}"));

        Assert.Equal($"price_list-{token}.png", Assert.Single(found)!["fileName"]!.GetValue<string>());
    }

    [Fact]
    public async Task Only_an_administrator_can_see_the_library()
    {
        var visitor = NewSession();
        var (customer, _) = await NewLoggedInSessionAsync();

        Assert.Equal(HttpStatusCode.Unauthorized, (await visitor.Client.GetAsync("/api/v1/files")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await customer.Client.GetAsync("/api/v1/files")).StatusCode);
    }

    [Fact]
    public async Task The_library_page_shows_both_kinds_uploads_them_and_links_a_document_to_its_download()
    {
        var admin = await NewAdminBrowserAsync();
        var token = Guid.NewGuid().ToString("N")[..8];

        var picture = await admin.UploadImageAsync(
            new FormFilePart($"picture-{token}.png", "image/png", FileSamples.Png), "/admin/files");
        _storedPaths.Add(Path.Combine(Storage.ImagesPath, Path.GetFileName(picture)));

        var uploaded = await admin.UploadFileAsync(
            "documents", new FormFilePart($"terms-{token}.pdf", "application/pdf", FileSamples.Pdf), "/admin/files");
        Assert.Equal(HttpStatusCode.Created, uploaded.StatusCode);
        var document = await ApiSession.ReadJsonAsync(uploaded);
        var documentId = document["id"]!.GetValue<string>();
        _storedPaths.Add(Path.Combine(
            Storage.DocumentsPath,
            await ScalarAsync<string>("SELECT StoredName FROM document.Files WHERE Id = @id", ("@id", Guid.Parse(documentId)))));

        var page = await admin.GetHtmlAsync($"/admin/files?search={token}");

        Assert.Contains($"picture-{token}.png", page);
        Assert.Contains($"terms-{token}.pdf", page);
        Assert.Contains($"src=\"{picture}\"", page);
        Assert.Contains($"/api/v1/files/{documentId}", page);

        // Both uploaders are on the page, and the document one points at the documents route.
        Assert.Contains("data-uploader-kind=\"images\"", page);
        Assert.Contains("data-uploader-kind=\"documents\"", page);

        // Filtering by kind is the page's own query string, and it reaches the same listing.
        var onlyDocuments = await admin.GetHtmlAsync($"/admin/files?kind=document&search={token}");
        Assert.DoesNotContain($"picture-{token}.png", onlyDocuments);
        Assert.Contains($"terms-{token}.pdf", onlyDocuments);
    }

    [Fact]
    public async Task The_library_is_in_the_sidebar_and_closed_to_anyone_who_is_not_an_administrator()
    {
        var admin = await NewAdminBrowserAsync();
        Assert.Contains("/admin/files", await admin.GetHtmlAsync("/admin"));

        var visitor = NewBrowser();
        var response = await visitor.GetAsync("/admin/files");
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith("/admin/account/login", AdminBrowser.RedirectTarget(response));
    }
}
