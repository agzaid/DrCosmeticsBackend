using System.Diagnostics;
using System.Text;
using LumaBeauty.Application.Common;

namespace LumaBeauty.Api.Common;

public static class ApiResults
{
    public static IResult From<T>(Result<T> result, HttpContext context, int successStatus = 200)
    {
        if (!result.IsSuccess)
        {
            return Problem(context, result.Error!);
        }

        return Results.Json(result.Value, statusCode: successStatus);
    }

    public static IResult Problem(HttpContext context, AppError error, int? statusOverride = null)
    {
        var status = statusOverride ?? StatusFor(error.Code);

        if (error.Code == ErrorCodes.CheckoutInProgress)
        {
            context.Response.Headers.RetryAfter = "2";
        }

        return Results.Json(BuildPayload(context, error, status), statusCode: status, contentType: "application/problem+json");
    }

    public static async Task WriteProblemAsync(
        HttpContext context, AppError error, int status, CancellationToken cancellationToken, string? retryAfter = null)
    {
        if (context.Response.HasStarted)
        {
            return;
        }

        context.Response.Clear();
        context.Response.StatusCode = status;

        if (retryAfter is not null)
        {
            // After Clear(), which would otherwise discard it.
            context.Response.Headers.RetryAfter = retryAfter;
        }

        // The content type must be passed here: WriteAsJsonAsync would replace one set beforehand.
        await context.Response.WriteAsJsonAsync(
            BuildPayload(context, error, status),
            options: null,
            contentType: "application/problem+json",
            cancellationToken: cancellationToken);
    }

    public static Dictionary<string, object?> BuildPayload(HttpContext context, AppError error, int status)
    {
        var payload = new Dictionary<string, object?>
        {
            ["type"] = $"https://lumabeauty.local/errors/{Kebab(error.Code)}",
            ["title"] = ApiErrors.TitleFor(context, error.Code),
            ["status"] = status,
            ["detail"] = error.Message,
            ["instance"] = context.Request.Path.Value,
            ["errorCode"] = error.Code,
            ["traceId"] = Activity.Current?.Id ?? context.TraceIdentifier
        };

        if (error.Fields is { Count: > 0 })
        {
            payload["errors"] = error.Fields;
        }

        if (error.Context is { Count: > 0 })
        {
            payload["context"] = error.Context;
        }

        if (error.Body is not null)
        {
            foreach (var property in error.Body.GetType().GetProperties())
            {
                payload[ToCamelCase(property.Name)] = property.GetValue(error.Body);
            }
        }

        return payload;
    }

    public static int StatusFor(string code) => code switch
    {
        ErrorCodes.NotAuthenticated => StatusCodes.Status401Unauthorized,
        "LockedOut" => StatusCodes.Status423Locked,
        ErrorCodes.Forbidden => StatusCodes.Status403Forbidden,
        ErrorCodes.NotFound => StatusCodes.Status404NotFound,
        ErrorCodes.InternalError => StatusCodes.Status500InternalServerError,
        ErrorCodes.OutcomeUnknown => StatusCodes.Status503ServiceUnavailable,
        ErrorCodes.EmailUnavailable => StatusCodes.Status503ServiceUnavailable,
        ErrorCodes.RateLimited => StatusCodes.Status429TooManyRequests,
        ErrorCodes.EmailAlreadyRegistered => StatusCodes.Status409Conflict,
        ErrorCodes.InsufficientStock => StatusCodes.Status409Conflict,
        ErrorCodes.InvalidOrderTransition => StatusCodes.Status409Conflict,
        ErrorCodes.IdempotencyKeyReuse => StatusCodes.Status409Conflict,
        ErrorCodes.CheckoutInProgress => StatusCodes.Status409Conflict,
        ErrorCodes.QuoteChanged => StatusCodes.Status409Conflict,
        ErrorCodes.QuoteExpired => StatusCodes.Status409Conflict,
        ErrorCodes.CouponNotApplicable => StatusCodes.Status409Conflict,
        ErrorCodes.InventoryConflict => StatusCodes.Status409Conflict,
        ErrorCodes.SkuAlreadyExists => StatusCodes.Status409Conflict,
        "DuplicateDiscountCode" => StatusCodes.Status409Conflict,
        "BrandInUse" => StatusCodes.Status409Conflict,
        ErrorCodes.PaymentConflict => StatusCodes.Status409Conflict,
        ErrorCodes.PaymentCollectedCannotCancel => StatusCodes.Status409Conflict,
        ErrorCodes.PaymentNotEligible => StatusCodes.Status409Conflict,
        ErrorCodes.ConcurrencyConflict => StatusCodes.Status409Conflict,
        ErrorCodes.ChatSessionRequired => StatusCodes.Status401Unauthorized,
        ErrorCodes.ChatDisabled => StatusCodes.Status503ServiceUnavailable,
        ErrorCodes.ChatUnavailable => StatusCodes.Status503ServiceUnavailable,
        ErrorCodes.ChatBudgetExhausted => StatusCodes.Status503ServiceUnavailable,
        ErrorCodes.ChatRateLimited => StatusCodes.Status429TooManyRequests,
        ErrorCodes.ChatDailyLimitReached => StatusCodes.Status429TooManyRequests,
        ErrorCodes.ChatConversationLimitReached => StatusCodes.Status409Conflict,
        _ => StatusCodes.Status400BadRequest
    };

    private static string Kebab(string value)
    {
        var builder = new StringBuilder(value.Length + 8);
        for (var i = 0; i < value.Length; i++)
        {
            var character = value[i];
            if (char.IsUpper(character) && i > 0)
            {
                builder.Append('-');
            }

            builder.Append(char.ToLowerInvariant(character));
        }

        return builder.ToString();
    }

    private static string ToCamelCase(string value) =>
        string.IsNullOrEmpty(value) ? value : char.ToLowerInvariant(value[0]) + value[1..];
}
