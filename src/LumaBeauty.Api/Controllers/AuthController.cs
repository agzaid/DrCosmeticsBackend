using LumaBeauty.Api.Common;
using LumaBeauty.Application.Auth;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;
using LumaBeauty.Application.UseCases.Auth.Commands.Login;
using LumaBeauty.Application.UseCases.Auth.Commands.RegisterCustomer;
using LumaBeauty.Application.UseCases.Auth.Commands.RequestPasswordReset;
using LumaBeauty.Application.UseCases.Auth.Commands.ResetPassword;
using LumaBeauty.Application.UseCases.Auth.Queries.GetCurrentUser;
using LumaBeauty.Infrastructure;
using LumaBeauty.Infrastructure.Checkout;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace LumaBeauty.Api.Controllers;

public sealed record RegisterRequest(string? Email, string? FullName, string? MobileNumber, string? Password);

public sealed record LoginRequest(string? Email, string? Password);

public sealed record ForgotPasswordRequest(string? Email, string? Language);

public sealed record ResetPasswordRequest(string? Email, string? Token, string? NewPassword);

/// <summary>
/// Sign-in for the storefront and the guest session a visitor needs before checking out. The cookie itself is
/// issued through <see cref="BrowserSession"/>, which the administration pages share.
/// </summary>
[Route("api/v1")]
[Tags("Auth")]
public sealed class AuthController : ApiControllerBase
{
    private readonly IMediator _mediator;
    private readonly ICurrentUser _currentUser;
    private readonly BrowserSession _session;
    private readonly IGuestSessionStore _guestSessions;
    private readonly GuestSessionOptions _guestOptions;
    private readonly IWebHostEnvironment _environment;

    public AuthController(
        IMediator mediator,
        ICurrentUser currentUser,
        BrowserSession session,
        IGuestSessionStore guestSessions,
        GuestSessionOptions guestOptions,
        IWebHostEnvironment environment)
    {
        _mediator = mediator;
        _currentUser = currentUser;
        _session = session;
        _guestSessions = guestSessions;
        _guestOptions = guestOptions;
        _environment = environment;
    }

    [HttpGet("auth/csrf", Name = "GetCsrfToken")]
    public IActionResult GetCsrfToken([FromServices] IAntiforgery antiforgery)
    {
        var tokens = antiforgery.GetAndStoreTokens(HttpContext);
        return Ok(new { token = tokens.RequestToken, headerName = "X-XSRF-TOKEN" });
    }

    [HttpPost("auth/register", Name = "RegisterCustomer")]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> Register(
        [FromBody] RegisterRequest request,
        CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(
            new RegisterCustomerCommand(request.Email, request.FullName, request.MobileNumber, request.Password),
            cancellationToken);

        if (!result.IsSuccess)
        {
            return ProblemFrom(result.Error!);
        }

        await _session.SignInAsync(result.Value!, persistent: true);

        var me = await _mediator.Send(new GetCurrentUserQuery(result.Value!), cancellationToken);
        return me.IsSuccess
            ? StatusCode(StatusCodes.Status201Created, new { user = me.Value })
            : ProblemFrom(me.Error!);
    }

    [HttpPost("auth/login", Name = "Login")]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> Login([FromBody] LoginRequest request, CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new LoginCommand(request.Email, request.Password), cancellationToken);
        if (!result.IsSuccess)
        {
            return ProblemFrom(result.Error!);
        }

        await _session.SignInAsync(result.Value!, persistent: true);

        var me = await _mediator.Send(new GetCurrentUserQuery(result.Value!), cancellationToken);
        return me.IsSuccess
            ? Ok(new { user = me.Value })
            : ProblemFrom(me.Error!);
    }

    [HttpPost("auth/logout", Name = "Logout")]
    [Authorize(Policy = "Customer")]
    public async Task<IActionResult> Logout()
    {
        await _session.SignOutAsync(_currentUser.Id);
        return NoContent();
    }

    [HttpGet("auth/me", Name = "GetCurrentUser")]
    [Authorize(Policy = "Customer")]
    public async Task<IActionResult> GetCurrentUser(CancellationToken cancellationToken)
    {
        if (!_currentUser.IsAuthenticated || _currentUser.Id is null)
        {
            return ProblemFrom(ApiErrors.NotAuthenticated(HttpContext));
        }

        var result = await _mediator.Send(new GetCurrentUserQuery(_currentUser.Id), cancellationToken);
        return result.IsSuccess
            ? Ok(new { user = result.Value })
            : ProblemFrom(result.Error!);
    }

    [HttpPost("auth/forgot-password", Name = "ForgotPassword")]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> ForgotPassword(
        [FromBody] ForgotPasswordRequest request,
        CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(
            new RequestPasswordResetCommand(request.Email, request.Language), cancellationToken);

        return result.IsSuccess ? NoContent() : ProblemFrom(result.Error!);
    }

    [HttpPost("auth/reset-password", Name = "ResetPassword")]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> ResetPassword(
        [FromBody] ResetPasswordRequest request,
        CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(
            new ResetPasswordCommand(request.Email, request.Token, request.NewPassword), cancellationToken);

        return result.IsSuccess ? NoContent() : ProblemFrom(result.Error!);
    }

    /// <summary>
    /// The visitor's guest session, created on first use. Calling it again from a browser that already holds one answers
    /// the same session (and extends its cookie), rather than silently replacing it: anything owned by the session —
    /// a guest order, a bag being assembled — must survive the next feature that asks for one.
    /// </summary>
    [HttpPost("guest/session", Name = "CreateGuestSession")]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> CreateGuestSession(CancellationToken cancellationToken)
    {
        if (Request.Cookies.TryGetValue(GuestCookie.Name, out var existingSecret)
            && !string.IsNullOrEmpty(existingSecret)
            && await _guestSessions.ResolveAsync(existingSecret, cancellationToken) is { } existingId)
        {
            Response.Cookies.Append(
                GuestCookie.Name,
                existingSecret,
                GuestCookie.Options(!_environment.IsDevelopment(), DateTimeOffset.UtcNow.Add(_guestOptions.Lifetime)));
            return Ok(new { guestSessionId = existingId });
        }

        var ticket = await _guestSessions.CreateAsync(_guestOptions.Lifetime, cancellationToken);
        Response.Cookies.Append(
            GuestCookie.Name,
            ticket.Secret,
            GuestCookie.Options(
                !_environment.IsDevelopment(),
                DateTimeOffset.UtcNow.Add(_guestOptions.Lifetime)));

        return Ok(new { guestSessionId = ticket.SessionId });
    }

    [HttpDelete("guest/session", Name = "RevokeGuestSession")]
    public async Task<IActionResult> RevokeGuestSession(CancellationToken cancellationToken)
    {
        if (Request.Cookies.TryGetValue(GuestCookie.Name, out var secret))
        {
            await _guestSessions.RevokeAsync(secret, cancellationToken);
        }

        Response.Cookies.Delete(GuestCookie.Name);
        return NoContent();
    }
}
