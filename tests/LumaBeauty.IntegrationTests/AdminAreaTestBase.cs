using LumaBeauty.Api.Areas.Admin.Controllers;
using LumaBeauty.Application.Common;
using LumaBeauty.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace LumaBeauty.IntegrationTests;

/// <summary>
/// Shared setup for tests of the server-rendered administration pages. It builds on the API's admin helpers, so a page
/// test can arrange its data (products, orders, coupons) through the API and then look at it through the pages.
/// </summary>
public abstract class AdminAreaTestBase : AdminTestBase
{
    protected AdminAreaTestBase(LumaBeautyApiFixture fixture) : base(fixture)
    {
    }

    protected AdminBrowser NewBrowser() => AdminBrowser.For(Fixture);

    /// <summary>A browser signed in through the real sign-in form as a new administrator.</summary>
    protected async Task<AdminBrowser> NewAdminBrowserAsync()
    {
        var (_, email, password) = await CreateUserAsync($"admin-{Guid.NewGuid():N}@example.com", admin: true);
        var browser = NewBrowser();
        await browser.SignInAsync(email, password);
        return browser;
    }
}

/// <summary>
/// An administration controller that fails on purpose. Only a test that adds this assembly as an application part
/// can reach it (it is not part of the application).
/// </summary>
public sealed class FaultingAdminController : AdminControllerBase
{
    [HttpGet]
    public IActionResult Unhandled() =>
        throw new InvalidOperationException("internal detail that must never be shown");

    [HttpGet]
    public IActionResult TooLarge() =>
        throw new BadHttpRequestException("body too large", StatusCodes.Status413PayloadTooLarge);

    [HttpGet]
    public IActionResult CommitUnknown() =>
        throw new CommitOutcomeUnknownException(new InvalidOperationException("commit"));

    [HttpGet]
    public IActionResult Stale() =>
        throw new ConcurrencyConflictException(new InvalidOperationException("row version"));
}
