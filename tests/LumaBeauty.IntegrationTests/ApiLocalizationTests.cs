using System.Globalization;
using LumaBeauty.Api.Hosting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Hosting;

namespace LumaBeauty.IntegrationTests;

/// <summary>
/// How a request's language is decided, without the rest of the application around it: which header counts, which
/// culture follows it, and which requests are left alone. A small host runs only the localization middleware and
/// answers with the cultures it saw.
/// </summary>
public sealed class ApiLocalizationTests
{
    private static async Task<string> CulturesSeenAsync(
        string path, string? acceptLanguage = null, string? cookie = null)
    {
        using var host = await new HostBuilder()
            .ConfigureWebHost(web => web
                .UseTestServer()
                .Configure(app =>
                {
                    app.UseApiLocalization();
                    app.Run(context => context.Response.WriteAsync(
                        $"{CultureInfo.CurrentCulture.Name}|{CultureInfo.CurrentUICulture.Name}"));
                }))
            .StartAsync();

        var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (acceptLanguage is not null)
        {
            request.Headers.TryAddWithoutValidation("Accept-Language", acceptLanguage);
        }

        if (cookie is not null)
        {
            request.Headers.TryAddWithoutValidation("Cookie", cookie);
        }

        var response = await host.GetTestClient().SendAsync(request);
        return await response.Content.ReadAsStringAsync();
    }

    [Theory]
    [InlineData("ar", "ar")]
    [InlineData("ar-EG,ar;q=0.9,en;q=0.8", "ar")]
    [InlineData("en-GB", "en")]
    [InlineData("fr-FR,fr;q=0.9", "en-US")]
    [InlineData(null, "en-US")]
    public async Task Only_the_ui_culture_follows_the_request_and_formatting_stays_the_same_for_everyone(
        string? header, string expectedUi)
    {
        // Numbers and dates must not change because a visitor reads Arabic: the formatting culture is fixed.
        Assert.Equal($"en-US|{expectedUi}", await CulturesSeenAsync("/api/v1/anything", header));
    }

    [Fact]
    public async Task A_query_string_or_a_cookie_cannot_change_the_language_of_an_answer()
    {
        Assert.Equal(
            "en-US|en-US",
            await CulturesSeenAsync(
                "/api/v1/anything?culture=ar&ui-culture=ar", cookie: ".AspNetCore.Culture=c%3Dar%7Cuic%3Dar"));
    }

    [Fact]
    public async Task The_administration_pages_are_left_to_their_own_pinned_culture()
    {
        var seen = await CulturesSeenAsync("/admin/brands", "ar");

        // This middleware did not touch them: whatever the thread had, it is not Arabic.
        Assert.DoesNotContain("ar", seen.Split('|')[1].Split('-')[0]);
    }
}
