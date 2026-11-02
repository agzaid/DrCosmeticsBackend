using Microsoft.AspNetCore.Diagnostics;
using LumaBeauty.Application.Common;
using Microsoft.AspNetCore.Antiforgery;

namespace LumaBeauty.Api.Common;

/// <summary>
/// Centralized handling for unexpected exceptions. Internal details never reach the response.
/// </summary>
public sealed class GlobalExceptionHandler : IExceptionHandler
{
    private readonly ILogger<GlobalExceptionHandler> _logger;

    public GlobalExceptionHandler(ILogger<GlobalExceptionHandler> logger) => _logger = logger;

    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        if (exception is AntiforgeryValidationException)
        {
            await ApiResults.WriteProblemAsync(
                httpContext,
                AppError.Of(ErrorCodes.CsrfVerificationFailed, "Refresh the page and try again."),
                StatusCodes.Status400BadRequest,
                cancellationToken);
            return true;
        }

        if (exception is CommitOutcomeUnknownException)
        {
            _logger.LogError(
                exception,
                "Commit outcome unknown for {Method} {Path} (trace {TraceId})",
                httpContext.Request.Method,
                httpContext.Request.Path,
                httpContext.TraceIdentifier);

            await ApiResults.WriteProblemAsync(
                httpContext,
                AppError.Of(
                    ErrorCodes.OutcomeUnknown,
                    "We could not confirm whether this change was saved. Reload to see its current state before trying again."),
                StatusCodes.Status503ServiceUnavailable,
                cancellationToken);
            return true;
        }

        if (exception is BadHttpRequestException badRequest)
        {
            // Malformed JSON, a value of the wrong type, or a body over the size limit: the client's mistake,
            // reported in the same problem format whatever the environment.
            var tooLarge = badRequest.StatusCode == StatusCodes.Status413PayloadTooLarge;
            await ApiResults.WriteProblemAsync(
                httpContext,
                tooLarge
                    ? AppError.Of(ErrorCodes.PayloadTooLarge, "The request is too large.")
                    : AppError.Of(ErrorCodes.ValidationFailed, "The request could not be read. Check the values and try again."),
                badRequest.StatusCode,
                cancellationToken);
            return true;
        }

        if (exception is OperationCanceledException)
        {
            _logger.LogInformation("Request {Path} was cancelled by the client.", httpContext.Request.Path);
            return true;
        }

        _logger.LogError(
            exception,
            "Unhandled exception for {Method} {Path} (trace {TraceId})",
            httpContext.Request.Method,
            httpContext.Request.Path,
            httpContext.TraceIdentifier);

        await ApiResults.WriteProblemAsync(
            httpContext,
            AppError.Of(
                ErrorCodes.InternalError,
                "The request could not be completed. Quote the trace identifier when contacting support."),
            StatusCodes.Status500InternalServerError,
            cancellationToken);

        return true;
    }
}

/// <summary>Validates the antiforgery token on every unsafe API request (R06).</summary>
public sealed class AntiforgeryValidationMiddleware
{
    private static readonly HashSet<string> SafeMethods = new(StringComparer.OrdinalIgnoreCase)
    {
        "GET", "HEAD", "OPTIONS", "TRACE"
    };

    private readonly RequestDelegate _next;

    public AntiforgeryValidationMiddleware(RequestDelegate next) => _next = next;

    public async Task InvokeAsync(HttpContext context, IAntiforgery antiforgery)
    {
        if (context.Request.Path.StartsWithSegments("/api") && !SafeMethods.Contains(context.Request.Method))
        {
            try
            {
                await antiforgery.ValidateRequestAsync(context);
            }
            catch (AntiforgeryValidationException)
            {
                await ApiResults.WriteProblemAsync(
                    context,
                    AppError.Of(ErrorCodes.CsrfVerificationFailed, "Refresh the page and try again."),
                    StatusCodes.Status400BadRequest,
                    context.RequestAborted);
                return;
            }
        }

        await _next(context);
    }
}
