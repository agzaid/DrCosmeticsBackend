using LumaBeauty.Application.Common;
using Microsoft.AspNetCore.Mvc;

namespace LumaBeauty.Api.Common;

/// <summary>
/// The base of every JSON API controller. It answers in the one shape the storefront reads: the value itself on
/// success, RFC 7807 problem details on failure, both produced by <see cref="ApiResults"/> so a controller and a
/// minimal endpoint cannot drift apart.
/// <para>
/// Forgery protection for /api is the <see cref="AntiforgeryValidationMiddleware"/>, which runs for every unsafe
/// request whatever endpoint it reaches. The MVC filter is switched off here so a request is never checked twice
/// and a failed check always produces problem details rather than MVC's own 400.
/// </para>
/// </summary>
[ApiController]
[IgnoreAntiforgeryToken]
public abstract class ApiControllerBase : ControllerBase
{
    /// <summary>Unwraps a use-case answer: the value with <paramref name="successStatus"/>, or problem details.</summary>
    protected IActionResult FromResult<T>(Result<T> result, int successStatus = StatusCodes.Status200OK) =>
        result.IsSuccess
            ? StatusCode(successStatus, result.Value)
            : ProblemFrom(result.Error!);

    /// <summary>
    /// Answers an <see cref="AppError"/> as problem details, with the status its code maps to.
    /// </summary>
    /// <remarks>
    /// Named <c>ProblemFrom</c>, not <c>Problem</c>: <see cref="ControllerBase"/> already has four
    /// <c>Problem(...)</c> overloads whose parameters are all optional strings, and a second one taking a single
    /// reference type is the kind of overload set that resolves to the wrong member after an innocent edit.
    /// </remarks>
    protected IActionResult ProblemFrom(AppError error, int? statusOverride = null)
    {
        var status = statusOverride ?? ApiResults.StatusFor(error.Code);

        if (error.Code == ErrorCodes.CheckoutInProgress)
        {
            Response.Headers.RetryAfter = "2";
        }

        // A refusal that says how long to wait (an allowance used up) tells the client in the header as well.
        if (error.Context is not null
            && error.Context.TryGetValue("retryAfterSeconds", out var wait)
            && wait is int seconds
            && seconds > 0)
        {
            Response.Headers.RetryAfter = seconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        return new JsonResult(ApiResults.BuildPayload(HttpContext, error, status))
        {
            StatusCode = status,
            ContentType = "application/problem+json"
        };
    }
}
