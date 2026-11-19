using System.Security.Claims;
using LumaBeauty.Api.Areas.Admin.Infrastructure;
using LumaBeauty.Api.Areas.Admin.Models.Account;
using LumaBeauty.Api.Common;
using LumaBeauty.Api.Hosting;
using LumaBeauty.Application.Auth;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;
using LumaBeauty.Application.UseCases.Auth.Commands.AdminLogin;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace LumaBeauty.Api.Areas.Admin.Controllers;

/// <summary>
/// Sign-in, sign-out and the access-denied page. The cookie is the one the storefront uses, so a session started here
/// is also valid for the JSON API and the other way round; what differs is only who may start one here: an account
/// without the admin role is told the credentials are wrong and is not signed in at all.
/// </summary>
public sealed class AccountController : AdminControllerBase
{
    private readonly IMediator _mediator;
    private readonly BrowserSession _session;

    public AccountController(IMediator mediator, BrowserSession session)
    {
        _mediator = mediator;
        _session = session;
    }

    [HttpGet, AllowAnonymous]
    public IActionResult Login(string? returnUrl = null) =>
        User.IsInRole(AccountRoles.Admin)
            ? RedirectToLocal(returnUrl)
            : View(new LoginViewModel { ReturnUrl = returnUrl });

    [HttpPost, AllowAnonymous, EnableRateLimiting("auth")]
    public async Task<IActionResult> Login(LoginViewModel model, CancellationToken cancellationToken)
    {
        if (ModelState.IsValid)
        {
            var result = await _mediator.Send(new AdminLoginCommand(model.Email, model.Password), cancellationToken);
            if (result.IsSuccess)
            {
                await _session.SignInAsync(result.Value!, model.RememberMe);
                return RedirectToLocal(model.ReturnUrl);
            }

            ModelState.AddAppError(result.Error!);
        }

        model.Password = null;
        return View(model);
    }

    /// <summary>
    /// Open to anyone, signed in or not: a customer who landed on the access-denied page must be able to leave too,
    /// and signing out when nobody is signed in is harmless.
    /// </summary>
    [HttpPost, AllowAnonymous]
    public async Task<IActionResult> Logout()
    {
        await _session.SignOutAsync(User.FindFirstValue(ClaimTypes.NameIdentifier));
        Flash(FlashLevel.Info, "You have been signed out.");
        return RedirectToAction(nameof(Login));
    }

    [HttpGet, AllowAnonymous]
    public IActionResult Denied(string? returnUrl = null)
    {
        if (User.Identity?.IsAuthenticated != true)
        {
            return RedirectToAction(nameof(Login), new { returnUrl });
        }

        Response.StatusCode = StatusCodes.Status403Forbidden;
        return View();
    }

    /// <summary>Only ever back into the area: the return address arrives from the query string.</summary>
    private IActionResult RedirectToLocal(string? returnUrl) =>
        returnUrl is not null && Url.IsLocalUrl(returnUrl) && AdminArea.IsAdminUrl(returnUrl)
            ? LocalRedirect(returnUrl)
            : RedirectToAction(nameof(DashboardController.Index), "Dashboard");
}
