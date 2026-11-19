using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using LumaBeauty.IntegrationTests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using LumaBeauty.Infrastructure.Storage;

namespace LumaBeauty.IntegrationTests;

/// <summary>
/// The language of an error answer. The storefront sends the visitor's chosen language as <c>Accept-Language</c>; a
/// refusal of an upload, and every answer the pipeline words itself, comes back in it, and in English when nothing
/// else was asked for. The administration pages are pinned to English whatever the browser says.
/// </summary>
public sealed class FileLocalizationTests : AdminAreaTestBase, IDisposable
{
    private const string UnsupportedImageEn = "Upload a JPEG, PNG or WebP image";
    private const string UnsupportedImageAr = "يرجى رفع صورة بصيغة JPEG أو PNG أو WebP";

    private readonly List<string> _storedPaths = new();

    public FileLocalizationTests(LumaBeautyApiFixture fixture) : base(fixture)
    {
    }

    public void Dispose()
    {
        foreach (var path in _storedPaths)
        {
            File.Delete(path);
        }
    }

    private static async Task<HttpResponseMessage> PostFileAsync(
        ApiSession session, string endpoint, byte[]? bytes, string contentType, string? language)
    {
        var form = new MultipartFormDataContent();
        if (bytes is not null)
        {
            var file = new ByteArrayContent(bytes);
            file.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
            form.Add(file, "file", "upload.bin");
        }
        else
        {
            form.Add(new StringContent("caption"), "caption");
        }

        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/files/{endpoint}") { Content = form };
        request.Headers.TryAddWithoutValidation("X-XSRF-TOKEN", session.Csrf);
        if (language is not null)
        {
            request.Headers.TryAddWithoutValidation("Accept-Language", language);
        }

        return await session.Client.SendAsync(request);
    }

    private static async Task<(string File, string Detail, string Title)> ReadRefusalAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await ApiSession.ReadJsonAsync(response);
        return (
            body["errors"]!["file"]![0]!.GetValue<string>(),
            body["detail"]!.GetValue<string>(),
            body["title"]!.GetValue<string>());
    }

    [Theory]
    [InlineData(null, UnsupportedImageEn)]
    [InlineData("en", UnsupportedImageEn)]
    [InlineData("en-US,en;q=0.9", UnsupportedImageEn)]
    [InlineData("ar", UnsupportedImageAr)]
    [InlineData("ar-EG,ar;q=0.9,en;q=0.8", UnsupportedImageAr)]
    // Several languages: the first one the API speaks wins, in the caller's order of preference.
    [InlineData("fr-FR,fr;q=0.9,ar;q=0.8", UnsupportedImageAr)]
    [InlineData("en-US,en;q=0.9,ar;q=0.8", UnsupportedImageEn)]
    // A language the API does not speak, or none that matters, is English.
    [InlineData("fr-FR,fr;q=0.9", UnsupportedImageEn)]
    [InlineData("*", UnsupportedImageEn)]
    [InlineData("not a language", UnsupportedImageEn)]
    public async Task A_refused_upload_is_worded_in_the_language_the_request_asked_for(string? language, string expected)
    {
        var admin = await NewAdminAsync();

        var (file, detail, title) = await ReadRefusalAsync(
            await PostFileAsync(admin, "images", FileSamples.Pdf, "application/pdf", language));

        Assert.Equal(expected, file);
        // A refusal with one problem is that problem: the summary says the same thing the field does.
        Assert.Equal(expected, detail);
        Assert.Equal(
            expected == UnsupportedImageAr ? "حقل واحد أو أكثر غير صالح" : "One or more fields are invalid", title);
    }

    [Theory]
    [InlineData("images", "image/png", null, "The image must be 5 MB or smaller.")]
    [InlineData("images", "image/png", "ar", "يجب ألا يزيد حجم الصورة على 5 ميجابايت.")]
    [InlineData("documents", "application/pdf", null, "The document must be 8 MB or smaller.")]
    [InlineData("documents", "application/pdf", "ar", "يجب ألا يزيد حجم المستند على 8 ميجابايت.")]
    public async Task The_size_message_names_the_limit_in_both_languages(
        string endpoint, string contentType, string? language, string expected)
    {
        var admin = await NewAdminAsync();
        var limit = endpoint == "images" ? 5 * 1024 * 1024 : 8 * 1024 * 1024;
        var start = endpoint == "images" ? FileSamples.Png : FileSamples.Pdf;

        var (file, _, _) = await ReadRefusalAsync(
            await PostFileAsync(admin, endpoint, FileSamples.PaddedTo(start, limit + 1), contentType, language));

        Assert.Equal(expected, file);
    }

    [Theory]
    [InlineData("images", null, "Choose an image to upload")]
    [InlineData("images", "ar", "يرجى اختيار صورة لرفعها")]
    [InlineData("documents", null, "Choose a document to upload")]
    [InlineData("documents", "ar", "يرجى اختيار مستند لرفعه")]
    public async Task A_request_with_no_file_asks_for_one_in_the_language_of_the_request(
        string endpoint, string? language, string expected)
    {
        var admin = await NewAdminAsync();

        var (file, _, _) = await ReadRefusalAsync(await PostFileAsync(admin, endpoint, null, "", language));

        Assert.Equal(expected, file);
    }

    [Theory]
    [InlineData("documents", "text/html", "Upload a PDF, Word (.docx), Excel (.xlsx), CSV or text document", null)]
    [InlineData("documents", "text/html", "يرجى رفع مستند بصيغة PDF أو Word (DOCX) أو Excel (XLSX) أو CSV أو ملف نصي", "ar")]
    public async Task A_document_refusal_names_what_a_document_may_be_in_both_languages(
        string endpoint, string contentType, string expected, string? language)
    {
        var admin = await NewAdminAsync();

        var (file, _, _) = await ReadRefusalAsync(
            await PostFileAsync(admin, endpoint, FileSamples.Text, contentType, language));

        Assert.Equal(expected, file);
    }

    [Theory]
    [InlineData(null, "Sign in to continue.", "Not authenticated")]
    [InlineData("ar", "يرجى تسجيل الدخول للمتابعة.", "غير مسجّل الدخول")]
    public async Task A_visitor_who_is_not_signed_in_is_told_so_in_the_language_of_the_request(
        string? language, string message, string title)
    {
        var visitor = NewSession();
        await visitor.RefreshCsrfAsync();

        var response = await PostFileAsync(visitor, "images", FileSamples.Png, "image/png", language);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        var body = await ApiSession.ReadJsonAsync(response);
        Assert.Equal(message, body["detail"]!.GetValue<string>());
        Assert.Equal(title, body["title"]!.GetValue<string>());
        Assert.Equal("NotAuthenticated", ErrorCodeOf(body));
    }

    [Theory]
    [InlineData(null, "You do not have access to this resource.")]
    [InlineData("ar", "ليست لديك صلاحية للوصول إلى هذا المورد.")]
    public async Task A_customer_who_may_not_upload_is_told_so_in_the_language_of_the_request(string? language, string message)
    {
        var (customer, _) = await NewLoggedInSessionAsync();
        await customer.RefreshCsrfAsync();

        var response = await PostFileAsync(customer, "images", FileSamples.Png, "image/png", language);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(message, (await ApiSession.ReadJsonAsync(response))["detail"]!.GetValue<string>());
    }

    [Theory]
    [InlineData(null, "The requested resource was not found.")]
    [InlineData("ar", "لم يتم العثور على المورد المطلوب.")]
    public async Task An_unknown_api_address_is_a_404_in_the_language_of_the_request(string? language, string message)
    {
        var session = NewSession();
        var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/nothing/here");
        if (language is not null)
        {
            request.Headers.TryAddWithoutValidation("Accept-Language", language);
        }

        var response = await session.Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(message, (await ApiSession.ReadJsonAsync(response))["detail"]!.GetValue<string>());
    }

    [Theory]
    [InlineData(null, "The file was not found.")]
    [InlineData("ar", "لم يتم العثور على الملف.")]
    public async Task A_file_that_does_not_exist_is_a_404_in_the_language_of_the_request(string? language, string message)
    {
        var admin = await NewAdminAsync();
        var request = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/files/{Guid.NewGuid()}");
        if (language is not null)
        {
            request.Headers.TryAddWithoutValidation("Accept-Language", language);
        }

        var response = await admin.Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(message, (await ApiSession.ReadJsonAsync(response))["detail"]!.GetValue<string>());
    }

    [Theory]
    [InlineData(null, "Refresh the page and try again.")]
    [InlineData("ar", "يرجى تحديث الصفحة ثم المحاولة مرة أخرى.")]
    public async Task A_request_without_the_forgery_token_is_refused_in_the_language_of_the_request(string? language, string message)
    {
        var admin = await NewAdminAsync();
        var form = new MultipartFormDataContent { { new ByteArrayContent(FileSamples.Png), "file", "a.png" } };
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/files/images") { Content = form };
        if (language is not null)
        {
            request.Headers.TryAddWithoutValidation("Accept-Language", language);
        }

        var response = await admin.Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await ApiSession.ReadJsonAsync(response);
        Assert.Equal("CsrfVerificationFailed", ErrorCodeOf(body));
        Assert.Equal(message, body["detail"]!.GetValue<string>());
    }

    [Theory]
    [InlineData(null, "We could not confirm whether this change was saved. Reload to see its current state before trying again.", "The result could not be confirmed")]
    [InlineData("ar", "تعذّر التأكد من حفظ هذا التغيير. يرجى إعادة التحميل لمعرفة حالته الحالية قبل المحاولة مرة أخرى.", "تعذّر تأكيد النتيجة")]
    public async Task An_answer_written_by_the_exception_handler_uses_the_language_of_the_request_that_failed(
        string? language, string message, string title)
    {
        // The handler runs outside everything that failed. It still words its answer in the failed request's language
        // only because the language was set outside the handler.
        var variant = await NewVariantAsync();
        var (admin, _) = await NewLoggedInSessionAsync(admin: true);
        if (language is not null)
        {
            admin.Client.DefaultRequestHeaders.AcceptLanguage.ParseAdd(language);
        }

        Fixture.Faults.Reset();
        Fixture.Faults.Arm(
            FaultPhase.AfterCommit, () => new TimeoutException("simulated lost COMMIT acknowledgement"), operation: "adjust");

        var response = await AdminAdjustStockAsync(admin, variant, delta: 1, testOperation: "adjust");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        var body = await ApiSession.ReadJsonAsync(response);
        Assert.Equal("OutcomeUnknown", ErrorCodeOf(body));
        Assert.Equal(message, body["detail"]!.GetValue<string>());
        Assert.Equal(title, body["title"]!.GetValue<string>());
    }

    [Theory]
    [InlineData(null, "The request could not be completed. Quote the trace identifier when contacting support.")]
    [InlineData("ar", "تعذّر إكمال الطلب. يرجى ذكر معرّف التتبع عند التواصل مع الدعم.")]
    public async Task An_unexpected_failure_is_worded_in_the_language_of_the_request_and_reveals_nothing_else(
        string? language, string message)
    {
        var variant = await NewVariantAsync();
        var (admin, _) = await NewLoggedInSessionAsync(admin: true);
        if (language is not null)
        {
            admin.Client.DefaultRequestHeaders.AcceptLanguage.ParseAdd(language);
        }

        Fixture.Faults.Reset();
        Fixture.Faults.Arm(
            FaultPhase.CommandExecuting, () => new InvalidOperationException("secret internal detail"), operation: "adjust");

        var response = await AdminAdjustStockAsync(admin, variant, delta: 1, testOperation: "adjust");

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync();
        Assert.Equal(message, JsonNode.Parse(text)!["detail"]!.GetValue<string>());
        Assert.DoesNotContain("secret internal detail", text);
    }

    [Fact]
    public async Task A_successful_upload_answers_the_same_in_every_language()
    {
        var admin = await NewAdminAsync();
        var storage = Fixture.Services.GetRequiredService<FileStorageOptions>();

        JsonNode? english = null;
        JsonNode? arabic = null;
        foreach (var (language, name) in new[] { ("en", "en"), ("ar", "ar") })
        {
            var response = await PostFileAsync(admin, "images", FileSamples.Png, "image/png", language);
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            var body = await ApiSession.ReadJsonAsync(response);
            _storedPaths.Add(Path.Combine(storage.ImagesPath, Path.GetFileName(body["url"]!.GetValue<string>())));
            if (name == "en") english = body; else arabic = body;
        }

        // Same shape, same kind of values: only the generated id and name differ. Nothing about a success is prose.
        Assert.Equal(
            english!.AsObject().Select(property => property.Key).Order(),
            arabic!.AsObject().Select(property => property.Key).Order());
        Assert.Equal(english["kind"]!.GetValue<string>(), arabic["kind"]!.GetValue<string>());
        Assert.Equal(english["contentType"]!.GetValue<string>(), arabic["contentType"]!.GetValue<string>());
    }

    [Fact]
    public async Task The_administration_pages_stay_in_english_whatever_language_the_browser_asks_for()
    {
        var admin = await NewAdminBrowserAsync();
        admin.Client.DefaultRequestHeaders.AcceptLanguage.ParseAdd("ar");

        var page = await admin.GetHtmlAsync("/admin/brands/create");

        // The page itself, and the refusal its uploader shows: the control asks the API for English (admin.js).
        Assert.Contains("Upload a logo", page);
        var refused = await admin.UploadFileAsync(
            "images",
            new FormFilePart("shell.png", "image/png", System.Text.Encoding.UTF8.GetBytes("<?php echo 1; ?>")),
            "/admin/brands/create");

        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        var problem = await ApiSession.ReadJsonAsync(refused);
        Assert.Equal(UnsupportedImageEn, problem["errors"]!["file"]![0]!.GetValue<string>());
    }
}
