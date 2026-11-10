using System.Diagnostics;
using LumaBeauty.Api.Areas.Admin.Models.Error;
using LumaBeauty.Application.Common;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;

namespace LumaBeauty.Api.Areas.Admin.Controllers;

/// <summary>
/// The area's error pages. The host re-executes these when a request below <c>/admin</c> ends in a bare status
/// (<see cref="Status"/>: 400 from a failed forgery check, 404 for an unknown page, 429) or in an unhandled
/// exception (<see cref="Failure"/>). They must work for anyone, signed in or not, on any HTTP method, so they opt out
/// of authorization and of the forgery check that the original request already failed or passed.
/// </summary>
[AllowAnonymous]
[IgnoreAntiforgeryToken]
public sealed class ErrorController : AdminControllerBase
{
    /// <summary>Re-executed by the status-code middleware: <c>/admin/error/status/404</c>.</summary>
    public IActionResult Status(int id) =>
        ErrorPage(id is >= 400 and <= 599 ? id : StatusCodes.Status500InternalServerError);

    /// <summary>Re-executed by the exception handler: <c>/admin/error/failure</c>.</summary>
    public IActionResult Failure()
    {
        var error = HttpContext.Features.Get<IExceptionHandlerFeature>()?.Error;
        return error switch
        {
            // A body over the size limit, or a form the server could not read: the client's mistake.
            BadHttpRequestException bad => ErrorPage(bad.StatusCode),
            // Someone else saved the same record first; the page shows the cause and nothing was written.
            ConcurrencyConflictException => ErrorPage(StatusCodes.Status409Conflict),
            CommitOutcomeUnknownException => ErrorPage(
                StatusCodes.Status503ServiceUnavailable,
                "We could not confirm whether this change was saved. Reload the page to see its current state before trying again."),
            _ => ErrorPage(StatusCodes.Status500InternalServerError)
        };
    }

    private IActionResult ErrorPage(int status, string? message = null)
    {
        Response.StatusCode = status;
        var traceId = Activity.Current?.Id ?? HttpContext.TraceIdentifier;
        return View("Status", new ErrorViewModel(status, TitleFor(status), message ?? MessageFor(status), traceId));
    }

    private static string TitleFor(int status) => status switch
    {
        StatusCodes.Status400BadRequest => "The request could not be verified",
        StatusCodes.Status401Unauthorized => "Sign in to continue",
        StatusCodes.Status403Forbidden => "Not allowed",
        StatusCodes.Status404NotFound => "Page not found",
        StatusCodes.Status413PayloadTooLarge => "The upload is too large",
        StatusCodes.Status429TooManyRequests => "Too many attempts",
        StatusCodes.Status409Conflict => "Changed by someone else",
        StatusCodes.Status503ServiceUnavailable => "Temporarily unavailable",
        _ => "Something went wrong"
    };

    private static string MessageFor(int status) => status switch
    {
        StatusCodes.Status400BadRequest =>
            "The page you were using is out of date, or the form was incomplete. Go back, reload the page and try again.",
        StatusCodes.Status401Unauthorized => "Your session has ended. Sign in again.",
        StatusCodes.Status403Forbidden => "Your account does not have access to this page.",
        StatusCodes.Status404NotFound => "The page does not exist or has moved.",
        StatusCodes.Status413PayloadTooLarge => "The file or form you sent is larger than the server accepts.",
        StatusCodes.Status409Conflict =>
            "This record was changed by someone else while you were editing it, so nothing was saved. Go back, reload it and apply your change again.",
        StatusCodes.Status429TooManyRequests => "Wait a minute and try again.",
        StatusCodes.Status503ServiceUnavailable => "The service could not take the request just now. Try again shortly.",
        _ => "The request could not be completed. Quote the trace identifier below if you contact support."
    };
}
