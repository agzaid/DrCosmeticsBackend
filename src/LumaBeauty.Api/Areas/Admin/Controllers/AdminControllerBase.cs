using System.Security.Claims;
using LumaBeauty.Api.Areas.Admin.Infrastructure;
using LumaBeauty.Api.Hosting;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace LumaBeauty.Api.Areas.Admin.Controllers;

/// <summary>
/// The base of every administration controller. It puts the controller in the Admin area (so the <c>/admin</c> route
/// finds it) and behind the <c>admin</c> role: an anonymous visitor is sent to the sign-in page, a customer to the
/// access-denied page. Anything that must be reachable without the role (sign-in, errors) opts out explicitly.
/// <para>
/// Forgery protection is global (see Program): every POST, PUT, PATCH and DELETE needs the antiforgery token. Forms
/// get it from the form tag helper, scripts from the <c>csrf-token</c> meta tag the layout renders.
/// </para>
/// </summary>
[Area(AdminArea.Name)]
[Authorize(Policy = AdminArea.Policy)]
[ApiExplorerSettings(IgnoreApi = true)]
public abstract class AdminControllerBase : Controller
{
    /// <summary>The signed-in administrator's id, passed to handlers as the actor so changes are attributable.</summary>
    protected string ActorId => User.FindFirstValue(ClaimTypes.NameIdentifier)
        ?? throw new InvalidOperationException("An administration action ran without a signed-in user.");

    /// <summary>Queues a notice for the next page (typically the redirect target of a successful post).</summary>
    protected void Flash(FlashLevel level, string text) => FlashMessages.Add(TempData, level, text);
}
