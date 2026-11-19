using Microsoft.AspNetCore.Localization;

namespace LumaBeauty.Api.Hosting;

/// <summary>
/// The language of an API request. A message the server words — a validation refusal, a "not allowed", a failure — is
/// returned in the language the caller asked for in <c>Accept-Language</c>, which the storefront sets from the language
/// its visitor chose (a browser's own header would be the browser's language, not the page's).
/// <para>
/// Only the <em>UI</em> culture follows the request: it is what picks the resource file a message is read from. The
/// formatting culture stays <c>en-US</c> whatever was asked, so numbers and dates are parsed and printed the same way
/// for everyone, exactly as the administration area pins them.
/// </para>
/// </summary>
public static class ApiLocalization
{
    /// <summary>The languages the catalogs are written in. The first is the default.</summary>
    public static readonly string[] Languages = ["en", "ar"];

    /// <summary>
    /// Sets the request's UI culture from <c>Accept-Language</c>, for everything but the administration pages (they
    /// pin their own, see <see cref="AdminArea.UseAdminCulture"/>). It must come before the exception handler: an
    /// error answered from there is worded in the language of the request that failed only if the culture was set
    /// outside it.
    /// </summary>
    public static IApplicationBuilder UseApiLocalization(this IApplicationBuilder app) =>
        app.UseWhen(
            context => !AdminArea.Owns(context.Request.Path),
            api => api.UseRequestLocalization(options =>
            {
                options.SetDefaultCulture("en-US");
                options.AddSupportedCultures("en-US");
                options.AddSupportedUICultures(Languages);

                // Only the header: a ?culture= query string or a culture cookie would let a link or a stale cookie
                // change the language of an API answer behind the storefront's back.
                options.RequestCultureProviders.Clear();
                options.RequestCultureProviders.Add(new AcceptLanguageHeaderRequestCultureProvider());
            }));
}
