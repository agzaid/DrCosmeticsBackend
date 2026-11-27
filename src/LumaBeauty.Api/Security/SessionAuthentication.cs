using System.Security.Claims;
using LumaBeauty.Api.Hosting;
using LumaBeauty.Infrastructure.Identity;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Identity;

namespace LumaBeauty.Api.Security;

/// <summary>
/// JWT bearer authentication for the whole host. A browser carries the token in the <c>luma_auth</c> cookie (an
/// ordinary <c>HttpOnly</c> cookie holding a signed token, so no key ring protects it); a script may send the same
/// token in an <c>Authorization: Bearer</c> header and the header wins. Nothing but the configured secret is needed to
/// validate it.
/// </summary>
public static class SessionAuthentication
{
    public static IServiceCollection AddLumaSessionAuthentication(this IServiceCollection services)
    {
        services.AddSingleton<SessionTokens>();

        services
            .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer();

        // The validation parameters come from SessionTokens, which needs the configured secret from the container.
        services
            .AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
            .Configure<SessionTokens>((options, tokens) =>
            {
                options.TokenValidationParameters = tokens.Validation;
                options.MapInboundClaims = false;
                options.SaveToken = false;
                options.RequireHttpsMetadata = false;
                options.Events = new JwtBearerEvents
                {
                    OnMessageReceived = context =>
                    {
                        if (string.IsNullOrEmpty(context.Request.Headers.Authorization)
                            && context.Request.Cookies.TryGetValue(SessionTokens.CookieName, out var token)
                            && !string.IsNullOrEmpty(token))
                        {
                            context.Token = token;
                        }

                        return Task.CompletedTask;
                    },
                    OnTokenValidated = ValidateStampAsync,
                    // The API answers an unauthenticated or unauthorised call with the bare status. A browser
                    // opening an administration page is sent to the sign-in or access-denied page instead.
                    OnChallenge = context =>
                    {
                        context.HandleResponse();
                        return AdminArea.ChallengeAsync(
                            context.HttpContext, StatusCodes.Status401Unauthorized, AdminArea.LoginPath);
                    },
                    OnForbidden = context => AdminArea.ChallengeAsync(
                        context.HttpContext, StatusCodes.Status403Forbidden, AdminArea.AccessDeniedPath)
                };
            });

        return services;
    }

    /// <summary>
    /// A token is only as good as the account's security stamp at the moment it is used. Checking it on every request
    /// (not every few minutes) means a sign-out, a block, a changed password or a removed role takes effect at once
    /// and a copied token dies at logout.
    /// </summary>
    private static async Task ValidateStampAsync(TokenValidatedContext context)
    {
        var principal = context.Principal;
        var id = principal?.FindFirstValue(ClaimTypes.NameIdentifier);
        var stamp = principal?.FindFirstValue(SessionTokens.StampClaim);
        if (id is null || stamp is null)
        {
            context.Fail("The token has no account.");
            return;
        }

        var users = context.HttpContext.RequestServices.GetRequiredService<UserManager<ApplicationUser>>();
        var user = await users.FindByIdAsync(id);
        if (user is null || !string.Equals(user.SecurityStamp, stamp, StringComparison.Ordinal))
        {
            context.Fail("The account's security stamp has changed.");
        }
    }
}
