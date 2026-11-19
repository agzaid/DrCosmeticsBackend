using LumaBeauty.Application.UseCases.Files.Commands.UploadFile;
using LumaBeauty.Application.UseCases.Files.Validators;
using LumaBeauty.Domain.Files;

namespace LumaBeauty.UnitTests;

/// <summary>
/// What an upload is refused for before its bytes are read, in which words, and on which field. The messages are the
/// ones a person sees, so these tests read them from the real catalogs in both languages.
/// </summary>
public sealed class UploadFileCommandValidatorTests
{
    private const int Megabyte = 1024 * 1024;

    private static readonly UploadFileCommandValidator Validator = new(TestLocalization.Application);

    private static UploadFileCommand Image(string? contentType = "image/png", long length = 100, bool hasContent = true) =>
        new(FileKind.Image, hasContent ? new MemoryStream(new byte[1]) : null, "logo.png", contentType, length);

    private static UploadFileCommand Document(string? contentType = "application/pdf", long length = 100, bool hasContent = true) =>
        new(FileKind.Document, hasContent ? new MemoryStream(new byte[1]) : null, "list.pdf", contentType, length);

    private static async Task<string[]> MessagesAsync(UploadFileCommand command)
    {
        var result = await Validator.ValidateAsync(command);
        Assert.All(result.Errors, error => Assert.Equal("file", error.PropertyName));
        return result.Errors.Select(error => error.ErrorMessage).ToArray();
    }

    [Fact]
    public async Task A_picture_of_an_accepted_type_and_size_is_valid()
    {
        Assert.Empty(await MessagesAsync(Image()));
        Assert.Empty(await MessagesAsync(Image("image/jpeg")));
        Assert.Empty(await MessagesAsync(Document()));
    }

    [Fact]
    public async Task The_size_limit_is_inclusive_for_both_kinds()
    {
        Assert.Empty(await MessagesAsync(Image(length: 5 * Megabyte)));
        Assert.Equal(
            ["The image must be 5 MB or smaller."],
            await MessagesAsync(Image(length: 5 * Megabyte + 1)));

        Assert.Empty(await MessagesAsync(Document(length: 8 * Megabyte)));
        Assert.Equal(
            ["The document must be 8 MB or smaller."],
            await MessagesAsync(Document(length: 8 * Megabyte + 1)));
    }

    [Fact]
    public async Task A_request_with_no_file_is_told_to_choose_one_and_nothing_else()
    {
        Assert.Equal(["Choose an image to upload"], await MessagesAsync(Image(hasContent: false)));
        Assert.Equal(["Choose an image to upload"], await MessagesAsync(Image(contentType: null, length: 0)));
        Assert.Equal(["Choose a document to upload"], await MessagesAsync(Document(hasContent: false, length: 0)));
        Assert.Equal(["Choose an image to upload"], await MessagesAsync(Image(length: 0)));
    }

    [Theory]
    [InlineData("image/svg+xml")]
    [InlineData("text/html")]
    [InlineData("application/pdf")]
    [InlineData("")]
    [InlineData(null)]
    public async Task An_image_declared_as_anything_but_a_picture_format_is_refused(string? declared)
    {
        Assert.Equal(["Upload a JPEG, PNG or WebP image"], await MessagesAsync(Image(declared)));
    }

    [Theory]
    [InlineData("image/png")]
    [InlineData("application/octet-stream")]
    [InlineData("application/msword")]
    public async Task A_document_declared_as_anything_but_a_document_format_is_refused(string declared)
    {
        Assert.Equal(
            ["Upload a PDF, Word (.docx), Excel (.xlsx), CSV or text document"],
            await MessagesAsync(Document(declared)));
    }

    [Fact]
    public async Task One_problem_is_reported_at_a_time_and_the_first_is_the_most_basic()
    {
        // No file, an unacceptable type and a size over the limit: only the missing file is mentioned.
        var messages = await MessagesAsync(new UploadFileCommand(FileKind.Image, null, null, "text/html", 50 * Megabyte));

        Assert.Equal(["Choose an image to upload"], messages);
    }

    [Fact]
    public async Task Every_refusal_is_worded_in_arabic_when_the_request_asked_for_arabic()
    {
        using var _ = TestLocalization.In("ar");

        Assert.Equal(["يرجى اختيار صورة لرفعها"], await MessagesAsync(Image(hasContent: false)));
        Assert.Equal(["يرجى اختيار مستند لرفعه"], await MessagesAsync(Document(hasContent: false)));
        Assert.Equal(["يرجى رفع صورة بصيغة JPEG أو PNG أو WebP"], await MessagesAsync(Image("text/html")));
        Assert.Equal(
            ["يرجى رفع مستند بصيغة PDF أو Word (DOCX) أو Excel (XLSX) أو CSV أو ملف نصي"],
            await MessagesAsync(Document("image/png")));
        Assert.Equal(
            ["يجب ألا يزيد حجم الصورة على 5 ميجابايت."], await MessagesAsync(Image(length: 6 * Megabyte)));
        Assert.Equal(
            ["يجب ألا يزيد حجم المستند على 8 ميجابايت."], await MessagesAsync(Document(length: 9 * Megabyte)));
    }
}
