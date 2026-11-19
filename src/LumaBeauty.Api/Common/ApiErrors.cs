using LumaBeauty.Application.Common;
using Microsoft.Extensions.Localization;

namespace LumaBeauty.Api.Common;

/// <summary>
/// The errors the API words itself, in the language of the request being served. Each takes the request's
/// <see cref="HttpContext"/> because the catalog is a scoped service and the language is the request's; nothing here
/// reads <c>Accept-Language</c> itself, the localization middleware has already decided it (see
/// <c>ApiLocalization</c>), and a message is looked up in whatever language that chose.
/// </summary>
public static class ApiErrors
{
    public static AppError NotAuthenticated(HttpContext context) =>
        AppError.Of(ErrorCodes.NotAuthenticated, Text(context, ErrorMessages.NotAuthenticated));

    public static AppError SignInToCancel(HttpContext context) =>
        AppError.Of(ErrorCodes.NotAuthenticated, Text(context, ErrorMessages.SignInToCancel));

    public static AppError Forbidden(HttpContext context) =>
        AppError.Of(ErrorCodes.Forbidden, Text(context, ErrorMessages.Forbidden));

    public static AppError ResourceNotFound(HttpContext context) =>
        AppError.Of(ErrorCodes.NotFound, Text(context, ErrorMessages.ResourceNotFound));

    public static AppError RateLimited(HttpContext context) =>
        AppError.Of(ErrorCodes.RateLimited, Text(context, ErrorMessages.RateLimited));

    public static AppError CsrfVerificationFailed(HttpContext context) =>
        AppError.Of(ErrorCodes.CsrfVerificationFailed, Text(context, ErrorMessages.CsrfVerificationFailed));

    public static AppError ConcurrencyConflict(HttpContext context) =>
        AppError.Of(ErrorCodes.ConcurrencyConflict, Text(context, ErrorMessages.ConcurrencyConflict));

    public static AppError OutcomeUnknown(HttpContext context) =>
        AppError.Of(ErrorCodes.OutcomeUnknown, Text(context, ErrorMessages.OutcomeUnknown));

    public static AppError RequestTooLarge(HttpContext context) =>
        AppError.Of(ErrorCodes.PayloadTooLarge, Text(context, ErrorMessages.RequestTooLarge));

    public static AppError RequestUnreadable(HttpContext context) =>
        AppError.Of(ErrorCodes.ValidationFailed, Text(context, ErrorMessages.RequestUnreadable));

    public static AppError InternalError(HttpContext context) =>
        AppError.Of(ErrorCodes.InternalError, Text(context, ErrorMessages.InternalError));

    public static AppError IdempotencyKeyRequired(HttpContext context) =>
        AppError.Of(ErrorCodes.IdempotencyKeyRequired, Text(context, ErrorMessages.IdempotencyKeyRequired));

    /// <summary>The short title of an error code, for the <c>title</c> of its problem details.</summary>
    public static string TitleFor(HttpContext context, string errorCode)
    {
        var text = Localizer(context);
        var title = text[ErrorMessages.Title(errorCode)];
        return (title.ResourceNotFound ? text[ErrorMessages.DefaultTitle] : title).Value;
    }

    /// <summary>One message of the API catalog, in the language of the request.</summary>
    public static string Text(HttpContext context, string key) => Localizer(context)[key].Value;

    private static IStringLocalizer<ApiMessages> Localizer(HttpContext context) =>
        context.RequestServices.GetRequiredService<IStringLocalizer<ApiMessages>>();
}
