namespace LumaBeauty.Api.Common;

/// <summary>
/// The catalog of messages the API itself words: the answers of the pipeline (not signed in, not allowed, too many
/// requests, a request too large to read, an unexpected failure) and the <c>title</c> of every error code. The type
/// only names the resource files beside it: <c>ApiMessages.resx</c> is English and <c>ApiMessages.ar.resx</c> Arabic.
/// The messages a use case words belong to <c>ApplicationMessages</c> in the Application layer.
/// </summary>
public sealed class ApiMessages;

/// <summary>Keys into <see cref="ApiMessages"/>. <c>ApiMessageCatalogTests</c> checks each has English and Arabic text.</summary>
public static class ErrorMessages
{
    public const string NotAuthenticated = "NotAuthenticated";
    public const string SignInToCancel = "SignInToCancel";
    public const string Forbidden = "Forbidden";
    public const string ResourceNotFound = "ResourceNotFound";
    public const string RateLimited = "RateLimited";
    public const string CsrfVerificationFailed = "CsrfVerificationFailed";
    public const string ConcurrencyConflict = "ConcurrencyConflict";
    public const string OutcomeUnknown = "OutcomeUnknown";
    public const string RequestTooLarge = "RequestTooLarge";
    public const string RequestUnreadable = "RequestUnreadable";
    public const string InternalError = "InternalError";
    public const string IdempotencyKeyRequired = "IdempotencyKeyRequired";

    /// <summary>What a field says when the framework refused its value without saying why.</summary>
    public const string InvalidValue = "InvalidValue";

    /// <summary>The summary of a request the framework refused for more than one field.</summary>
    public const string CorrectTheFields = "CorrectTheFields";

    /// <summary>The title used for an error code that has none of its own.</summary>
    public const string DefaultTitle = "Title.Default";

    /// <summary>The key of the title of an error code: <c>Title.ValidationFailed</c>, <c>Title.NotFound</c>, ...</summary>
    public static string Title(string errorCode) => $"Title.{errorCode}";
}
