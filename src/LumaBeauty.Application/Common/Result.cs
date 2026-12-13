namespace LumaBeauty.Application.Common;

public static class ErrorCodes
{
    public const string ValidationFailed = "ValidationFailed";
    public const string InvalidQuantity = "InvalidQuantity";
    public const string InvalidPaging = "InvalidPaging";
    public const string InvalidSort = "InvalidSort";
    public const string EmptyCart = "EmptyCart";
    public const string NotAuthenticated = "NotAuthenticated";
    public const string Forbidden = "Forbidden";
    public const string NotFound = "NotFound";
    public const string EmailAlreadyRegistered = "EmailAlreadyRegistered";
    public const string InsufficientStock = "InsufficientStock";
    public const string InvalidOrderTransition = "InvalidOrderTransition";
    public const string IdempotencyKeyRequired = "IdempotencyKeyRequired";
    public const string InvalidIdempotencyKey = "InvalidIdempotencyKey";
    public const string IdempotencyKeyReuse = "IdempotencyKeyReuse";
    public const string CheckoutInProgress = "CheckoutInProgress";
    public const string QuoteChanged = "QuoteChanged";
    public const string QuoteExpired = "QuoteExpired";
    public const string CouponNotApplicable = "CouponNotApplicable";
    public const string InventoryConflict = "InventoryConflict";
    public const string SkuAlreadyExists = "SkuAlreadyExists";
    public const string PaymentConflict = "PaymentConflict";
    public const string PaymentCollectedCannotCancel = "PaymentCollectedCannotCancel";
    public const string PaymentNotEligible = "PaymentNotEligible";
    public const string CsrfVerificationFailed = "CsrfVerificationFailed";
    public const string InternalError = "InternalError";
    public const string OutcomeUnknown = "OutcomeUnknown";
    public const string PayloadTooLarge = "PayloadTooLarge";
    public const string RateLimited = "RateLimited";
    public const string ConcurrencyConflict = "ConcurrencyConflict";
    public const string PriceNotApplicable = "PriceNotApplicable";
    public const string InvalidResetToken = "InvalidResetToken";
    public const string EmailUnavailable = "EmailUnavailable";

    // The shopping assistant. Each is something the storefront reacts to differently, so each has its own code.
    public const string ChatDisabled = "ChatDisabled";
    public const string ChatSessionRequired = "ChatSessionRequired";
    public const string ChatUnavailable = "ChatUnavailable";
    public const string ChatBudgetExhausted = "ChatBudgetExhausted";
    public const string ChatRateLimited = "ChatRateLimited";
    public const string ChatDailyLimitReached = "ChatDailyLimitReached";
    public const string ChatConversationLimitReached = "ChatConversationLimitReached";
}

public sealed record AppError(
    string Code,
    string Message,
    IReadOnlyDictionary<string, string[]>? Fields = null,
    IReadOnlyDictionary<string, object?>? Context = null,
    object? Body = null)
{
    public static AppError Validation(IReadOnlyDictionary<string, string[]> fields, string message = "Please complete all required information") =>
        new(ErrorCodes.ValidationFailed, message, fields);

    public static AppError Of(string code, string message) => new(code, message);
}

public readonly record struct Unit
{
    public static Unit Value => default;
}

public class Result
{
    protected Result(bool isSuccess, AppError? error)
    {
        IsSuccess = isSuccess;
        Error = error;
    }

    public bool IsSuccess { get; }
    public AppError? Error { get; }

    public static Result Ok() => new(true, null);
    public static Result Fail(AppError error) => new(false, error);
}

public sealed class Result<T> : Result
{
    private Result(bool isSuccess, T? value, AppError? error) : base(isSuccess, error) => Value = value;

    public T? Value { get; }

    public static Result<T> Ok(T value) => new(true, value, null);
    public static new Result<T> Fail(AppError error) => new(false, default, error);

    public static implicit operator Result<T>(T value) => Ok(value);
}
