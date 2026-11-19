using System.Globalization;
using LumaBeauty.Api.Common;
using LumaBeauty.Application.Localization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;

namespace LumaBeauty.UnitTests;

/// <summary>
/// The real catalogs, read the way the host reads them, and a way to ask in a language. Tests use these rather than
/// fakes so that a missing translation shows up as the wrong text, exactly as it would for a visitor.
/// </summary>
internal static class TestLocalization
{
    private static readonly ServiceProvider Services =
        new ServiceCollection().AddLogging().AddLocalization().BuildServiceProvider();

    public static IStringLocalizer<ApplicationMessages> Application { get; } =
        Services.GetRequiredService<IStringLocalizer<ApplicationMessages>>();

    public static IStringLocalizer<ApiMessages> Api { get; } =
        Services.GetRequiredService<IStringLocalizer<ApiMessages>>();

    /// <summary>The request language for everything on this async flow until the scope is disposed.</summary>
    public static IDisposable In(string language) => new Scope(language);

    private sealed class Scope : IDisposable
    {
        private readonly CultureInfo _previous = CultureInfo.CurrentUICulture;

        public Scope(string language) => CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(language);

        public void Dispose() => CultureInfo.CurrentUICulture = _previous;
    }
}
