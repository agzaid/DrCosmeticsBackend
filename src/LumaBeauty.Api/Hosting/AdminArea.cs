using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.FileProviders;

namespace LumaBeauty.Api.Hosting;

/// <summary>
/// The server-rendered administration area. It is one more consumer of the Application handlers, next to the JSON
/// API: it lives under <c>/admin</c>, answers in HTML, and serves its own scripts and styles from
/// <c>/admin-assets</c>. Everything that makes the host treat an administration request differently from an API
/// request is named here.
/// </summary>
public static class AdminArea
{
    public const string Name = "Admin";

    /// <summary>The authorization policy (the <c>admin</c> role) that guards every page except sign-in and errors.</summary>
    public const string Policy = "Admin";

    public const string PathBase = "/admin";
    public const string LoginPath = "/admin/account/login";
    public const string AccessDeniedPath = "/admin/account/denied";

    /// <summary>Where the exception handler re-executes a failed request (the area's error page).</summary>
    public const string ErrorPath = "/admin/error/failure";

    /// <summary>Where the status-code middleware re-executes a bare 4xx/5xx ({0} is the status).</summary>
    public const string StatusPagePattern = "/admin/error/status/{0}";

    public const string AssetsRequestPath = "/admin-assets";
    public const string AssetsFolder = "AdminAssets";

    /// <summary>True for <c>/admin</c> and everything below it (but not <c>/admin-assets</c> or <c>/administrator</c>).</summary>
    public static bool Owns(PathString path) => path.StartsWithSegments(PathBase);

    /// <summary>True when <paramref name="url"/> (a local URL, possibly with a query string) points into the area.</summary>
    public static bool IsAdminUrl(string url)
    {
        var end = url.IndexOfAny(['?', '#']);
        return Owns(new PathString(end < 0 ? url : url[..end]));
    }

    /// <summary>
    /// The authentication scheme's answer to an unauthenticated (401) or unauthorised (403) request. The JSON API
    /// answers with the bare status, which the pipeline then turns into a problem document. A person opening an
    /// administration page in a browser is sent to the sign-in or access-denied page (<paramref name="redirectPath"/>)
    /// instead; a script on that page (marked with <c>X-Requested-With</c>) still gets the status, because following
    /// the redirect would hand it a page of HTML where it expects an answer.
    /// </summary>
    public static Task ChallengeAsync(HttpContext context, int status, string redirectPath)
    {
        var scripted = context.Request.Headers["X-Requested-With"] == "XMLHttpRequest";
        if (Owns(context.Request.Path) && !scripted)
        {
            var returnUrl = context.Request.PathBase + context.Request.Path + context.Request.QueryString;
            context.Response.Redirect(
                QueryHelpers.AddQueryString(context.Request.PathBase + redirectPath, "ReturnUrl", returnUrl));
        }
        else
        {
            context.Response.StatusCode = status;
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// Pins the area's culture. Pages parse what a browser posts (decimals with a dot, ISO dates) and print amounts and
    /// dates; neither may depend on the server's regional settings or on the browser's language list.
    /// </summary>
    public static IApplicationBuilder UseAdminCulture(this IApplicationBuilder app) =>
        app.UseWhen(
            context => Owns(context.Request.Path),
            admin => admin.UseRequestLocalization(options =>
            {
                options.SetDefaultCulture("en-US");
                options.AddSupportedCultures("en-US");
                options.AddSupportedUICultures("en-US");
                options.RequestCultureProviders.Clear();
            }));

    /// <summary>
    /// Serves the area's scripts and styles. They live in their own folder rather than in the web root because the
    /// release replaces the web root with the storefront build; a missing folder is a broken deployment, so it stops
    /// the host instead of leaving every page unstyled. Put this before authentication: an asset must never cost a
    /// security-stamp lookup.
    /// </summary>
    public static IApplicationBuilder UseAdminAssets(this IApplicationBuilder app, string contentRoot)
    {
        var folder = Path.Combine(contentRoot, AssetsFolder);
        if (!Directory.Exists(folder))
        {
            throw new DirectoryNotFoundException(
                $"The administration assets folder '{folder}' is missing. It is part of the application and must be deployed with it.");
        }

        return app.UseStaticFiles(new StaticFileOptions
        {
            FileProvider = new PhysicalFileProvider(folder),
            RequestPath = AssetsRequestPath,
            OnPrepareResponse = context =>
            {
                // vendor/<library>-<version>/ never changes under the same URL. Our own files change with a release
                // under a fixed name, so they are revalidated (cheaply, by ETag) on every use.
                var vendored = context.Context.Request.Path.StartsWithSegments($"{AssetsRequestPath}/vendor");
                context.Context.Response.Headers.CacheControl =
                    vendored ? "public,max-age=31536000,immutable" : "no-cache";
            }
        });
    }
}
