using LumaBeauty.Infrastructure;
using LumaBeauty.Api.Common;
using LumaBeauty.Application.Auth;
using LumaBeauty.Application.Common;
using LumaBeauty.Infrastructure.Checkout;
using Microsoft.AspNetCore.Antiforgery;

namespace LumaBeauty.Api.Endpoints;

public sealed record RegisterRequest(string? Email, string? FullName, string? MobileNumber, string? Password);

public sealed record LoginRequest(string? Email, string? Password);

public sealed record ForgotPasswordRequest(string? Email, string? Language);

public sealed record ResetPasswordRequest(string? Email, string? Token, string? NewPassword);

public static class AuthEndpoints
{
    public static void MapAuthEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1").WithTags("Auth");

        group.MapGet("/auth/csrf", (HttpContext context, IAntiforgery antiforgery) =>
        {
            var tokens = antiforgery.GetAndStoreTokens(context);
            return Results.Ok(new { token = tokens.RequestToken, headerName = "X-XSRF-TOKEN" });
        }).WithName("GetCsrfToken");

        group.MapPost("/auth/register", async (
            RegisterRequest request,
            HttpContext context,
            RegisterCustomerCommandHandler handler,
            GetCurrentUserQueryHandler getCurrentUser,
            BrowserSession session,
            CancellationToken cancellationToken) =>
        {
            var result = await handler.HandleAsync(
                request.Email, request.FullName, request.MobileNumber, request.Password, cancellationToken);

            if (!result.IsSuccess)
            {
                return ApiResults.Problem(context, result.Error!);
            }

            await session.SignInAsync(result.Value!, persistent: true);

            var me = await getCurrentUser.HandleAsync(result.Value!, cancellationToken);
            return me.IsSuccess
                ? Results.Json(new { user = me.Value }, statusCode: StatusCodes.Status201Created)
                : ApiResults.Problem(context, me.Error!);
        }).RequireRateLimiting("auth").WithName("RegisterCustomer");

        group.MapPost("/auth/login", async (
            LoginRequest request,
            HttpContext context,
            LoginCommandHandler handler,
            GetCurrentUserQueryHandler getCurrentUser,
            BrowserSession session,
            CancellationToken cancellationToken) =>
        {
            var result = await handler.HandleAsync(request.Email, request.Password, cancellationToken);
            if (!result.IsSuccess)
            {
                return ApiResults.Problem(context, result.Error!);
            }

            await session.SignInAsync(result.Value!, persistent: true);

            var me = await getCurrentUser.HandleAsync(result.Value!, cancellationToken);
            return me.IsSuccess
                ? Results.Ok(new { user = me.Value })
                : ApiResults.Problem(context, me.Error!);
        }).RequireRateLimiting("auth").WithName("Login");

        group.MapPost("/auth/logout", async (ICurrentUser currentUser, BrowserSession session) =>
        {
            await session.SignOutAsync(currentUser.Id);
            return Results.NoContent();
        }).RequireAuthorization("Customer").WithName("Logout");

        group.MapGet("/auth/me", async (
            HttpContext context,
            ICurrentUser currentUser,
            GetCurrentUserQueryHandler handler,
            CancellationToken cancellationToken) =>
        {
            if (!currentUser.IsAuthenticated || currentUser.Id is null)
            {
                return ApiResults.Problem(
                    context, AppError.Of(ErrorCodes.NotAuthenticated, "Sign in to continue."));
            }

            var result = await handler.HandleAsync(currentUser.Id, cancellationToken);
            return result.IsSuccess
                ? Results.Ok(new { user = result.Value })
                : ApiResults.Problem(context, result.Error!);
        }).RequireAuthorization("Customer").WithName("GetCurrentUser");

        group.MapPost("/auth/forgot-password", async (
            ForgotPasswordRequest request,
            HttpContext context,
            RequestPasswordResetCommandHandler handler,
            CancellationToken cancellationToken) =>
        {
            var result = await handler.HandleAsync(request.Email, request.Language, cancellationToken);
            return result.IsSuccess ? Results.NoContent() : ApiResults.Problem(context, result.Error!);
        }).RequireRateLimiting("auth").WithName("ForgotPassword");

        group.MapPost("/auth/reset-password", async (
            ResetPasswordRequest request,
            HttpContext context,
            ResetPasswordCommandHandler handler,
            CancellationToken cancellationToken) =>
        {
            var result = await handler.HandleAsync(request.Email, request.Token, request.NewPassword, cancellationToken);
            return result.IsSuccess ? Results.NoContent() : ApiResults.Problem(context, result.Error!);
        }).RequireRateLimiting("auth").WithName("ResetPassword");

        group.MapPost("/guest/session", async (
            HttpContext context,
            IGuestSessionStore store,
            GuestSessionOptions options,
            IWebHostEnvironment environment,
            CancellationToken cancellationToken) =>
        {
            var ticket = await store.CreateAsync(options.Lifetime, cancellationToken);
            context.Response.Cookies.Append(
                GuestCookie.Name,
                ticket.Secret,
                GuestCookie.Options(!environment.IsDevelopment(), DateTimeOffset.UtcNow.Add(options.Lifetime)));

            return Results.Ok(new { guestSessionId = ticket.SessionId });
        }).RequireRateLimiting("auth").WithName("CreateGuestSession");

        group.MapDelete("/guest/session", async (
            HttpContext context,
            IGuestSessionStore store,
            CancellationToken cancellationToken) =>
        {
            if (context.Request.Cookies.TryGetValue(GuestCookie.Name, out var secret))
            {
                await store.RevokeAsync(secret, cancellationToken);
            }

            context.Response.Cookies.Delete(GuestCookie.Name);
            return Results.NoContent();
        }).WithName("RevokeGuestSession");
    }
}
