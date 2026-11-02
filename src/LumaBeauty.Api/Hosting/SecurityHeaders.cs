namespace LumaBeauty.Api.Hosting;

/// <summary>
/// Baseline response hardening. The Content-Security-Policy is applied outside Development only, because the
/// development tools (Swagger UI, Vite) legitimately use inline script and eval.
/// </summary>
public static class SecurityHeaders
{
    /// <summary>
    /// Fits the storefront as built: its own scripts, Google Fonts, inline style attributes written by the
    /// animation library, and product/banner images from any HTTPS host (administrators paste image URLs).
    /// </summary>
    public const string DefaultContentSecurityPolicy =
        "default-src 'self'; "
        + "script-src 'self'; "
        + "style-src 'self' 'unsafe-inline' https://fonts.googleapis.com; "
        + "font-src 'self' https://fonts.gstatic.com data:; "
        + "img-src 'self' data: blob: https:; "
        + "connect-src 'self'; "
        + "frame-ancestors 'none'; "
        + "base-uri 'self'; "
        + "form-action 'self'; "
        + "object-src 'none'";

    public static IApplicationBuilder UseLumaSecurityHeaders(
        this IApplicationBuilder app, string? contentSecurityPolicy)
    {
        return app.Use(async (context, next) =>
        {
            context.Response.OnStarting(() =>
            {
                var headers = context.Response.Headers;
                headers["X-Content-Type-Options"] = "nosniff";
                headers["X-Frame-Options"] = "DENY";
                headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
                headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=(), payment=()";

                if (!string.IsNullOrWhiteSpace(contentSecurityPolicy))
                {
                    headers["Content-Security-Policy"] = contentSecurityPolicy;
                }

                return Task.CompletedTask;
            });

            await next();
        });
    }
}
