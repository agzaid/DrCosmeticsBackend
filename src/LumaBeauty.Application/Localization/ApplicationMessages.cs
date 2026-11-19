using LumaBeauty.Domain.Files;

namespace LumaBeauty.Application.Localization;

/// <summary>
/// The catalog of messages the Application layer shows people. The type itself only names the resource files beside it:
/// <c>ApplicationMessages.resx</c> holds the English text and <c>ApplicationMessages.ar.resx</c> the Arabic. A use case
/// asks for a message through <c>IStringLocalizer&lt;ApplicationMessages&gt;</c>, which answers in the language of the
/// request being served (the host sets it from <c>Accept-Language</c>); nothing here knows about HTTP.
/// <para>
/// A message is added in three places: a key in <see cref="FileMessages"/> or <see cref="ValidationMessages"/> (or a new
/// sibling class), and its text in both resource files. <c>MessageCatalogTests</c> fails the build when a key has no
/// English or no Arabic text, or when the two disagree about their <c>{0}</c> placeholders.
/// </para>
/// </summary>
public sealed class ApplicationMessages;

/// <summary>Keys for the messages of the file upload and download use cases.</summary>
public static class FileMessages
{
    public const string ChooseImage = "Files.ChooseImage";
    public const string ChooseDocument = "Files.ChooseDocument";
    public const string UnsupportedImage = "Files.UnsupportedImage";
    public const string UnsupportedDocument = "Files.UnsupportedDocument";

    /// <summary>Takes the size limit in megabytes as <c>{0}</c>.</summary>
    public const string ImageTooLarge = "Files.ImageTooLarge";

    /// <summary>Takes the size limit in megabytes as <c>{0}</c>.</summary>
    public const string DocumentTooLarge = "Files.DocumentTooLarge";

    public const string NotFound = "Files.NotFound";

    public static string Choose(FileKind kind) => kind == FileKind.Image ? ChooseImage : ChooseDocument;

    public static string Unsupported(FileKind kind) => kind == FileKind.Image ? UnsupportedImage : UnsupportedDocument;

    public static string TooLarge(FileKind kind) => kind == FileKind.Image ? ImageTooLarge : DocumentTooLarge;
}

/// <summary>Keys for messages the validation pipeline itself produces.</summary>
public static class ValidationMessages
{
    /// <summary>The summary of a refusal with more than one problem; a refusal with one problem says that problem.</summary>
    public const string CorrectTheFields = "Validation.CorrectTheFields";
}
