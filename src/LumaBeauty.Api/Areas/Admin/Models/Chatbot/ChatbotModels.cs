using System.Globalization;
using LumaBeauty.Application.Chatbot;
using LumaBeauty.Application.UseCases.Chatbot.Common;

namespace LumaBeauty.Api.Areas.Admin.Models.Chatbot;

/// <summary>The two things the administrator may change on the assistant's page.</summary>
public sealed class ChatbotSettingsFormModel
{
    public bool Enabled { get; set; }

    /// <summary>The provider's key, chosen among those the deployment configured.</summary>
    public string? Provider { get; set; }

    /// <summary>The model name; empty means the provider's default.</summary>
    public string? Model { get; set; }

    public static ChatbotSettingsFormModel From(ChatbotSettingsDto settings) => new()
    {
        Enabled = settings.Enabled,
        Provider = settings.Provider.Length > 0 ? settings.Provider : settings.EffectiveProvider,
        Model = settings.Model
    };

    public ChatbotSettingsWriteDto ToWrite() => new(Enabled, Provider, Model);
}

/// <summary>
/// The assistant's page: the form, and everything that explains it — whether the saved choice can actually serve customers,
/// which providers the deployment offers (never their keys), the limits in force and what has been used today.
/// </summary>
public sealed record ChatbotSettingsPageModel(
    ChatbotSettingsFormModel Form,
    ChatbotSettingsDto Settings,
    IReadOnlyList<ChatbotProviderDto> Providers,
    ChatbotLimitsDto Limits,
    ChatbotUsageDto Usage)
{
    public bool Usable => Settings.Problem == ChatbotProblem.None;

    public string Status => Settings.Enabled
        ? Usable ? "Live to customers" : "Switched on, but not usable"
        : "Off";

    public string StatusDetail => Settings.Enabled
        ? Usable
            ? $"Customers are talking to \"{Settings.EffectiveProvider}\" using model \"{Settings.EffectiveModel}\"."
            : ChatbotProblems.Describe(Settings.Problem, Settings.Provider)
        : "The launcher is hidden and the chat endpoints answer \"the assistant is switched off\".";

    /// <summary>
    /// How to set a key, in the shape the deployment uses: user secrets in development, an environment variable on a server.
    /// Text only — the page has no field that could send a key anywhere.
    /// </summary>
    public const string SecretsHint =
        "dotnet user-secrets set \"Chatbot:Providers:<provider>:ApiKey\" \"<key>\"  (development), "
        + "or the environment variable Chatbot__Providers__<provider>__ApiKey (server). Then restart or wait for the settings cache.";

    /// <summary>The cost of today's calls against the daily ceiling, as a percentage (0 when there is no ceiling).</summary>
    public string SpendOfLimit => Limits.DailySpendLimitUsd <= 0
        ? "no limit"
        : string.Create(
            CultureInfo.InvariantCulture,
            $"{Usage.EstimatedCostUsd / Limits.DailySpendLimitUsd:P1} of {Limits.DailySpendLimitUsd:#,##0.##} USD");
}

/// <summary>What customers told the assistant about themselves, and what it did with it, in one window.</summary>
public sealed record ChatbotAnalyticsPageModel(ChatbotAnalyticsDto Analytics, int Days)
{
    public static readonly int[] Windows = [7, 30, 90];

    /// <summary>Reads the window from the query string, falling back to 30 days for anything else.</summary>
    public static int WindowOf(int? days) => days is { } value && Windows.Contains(value) ? value : 30;

    public static string Percent(int part, int whole) => whole == 0
        ? "—"
        : ((double)part / whole).ToString("P1", CultureInfo.InvariantCulture);

    public string ClickRate => Percent(Analytics.ProductClicks, Analytics.Recommendations);

    public string AddToCartRate => Percent(Analytics.AddToCartEvents, Analytics.Recommendations);

    public string Cost => Analytics.Usage.EstimatedCostUsd.ToString("N4", CultureInfo.InvariantCulture) + " USD";

    /// <summary>A count for a distribution table, looked up by its canonical code.</summary>
    public static int CountOf(IReadOnlyList<ChatCountDto> counts, string code) =>
        counts.FirstOrDefault(row => string.Equals(row.Code, code, StringComparison.Ordinal))?.Count ?? 0;

    /// <summary>A canonical code as words: <c>dark_spots</c> becomes "Dark spots".</summary>
    public static string Label(string code) =>
        code.Length == 0 ? code : char.ToUpperInvariant(code[0]) + code[1..].Replace('_', ' ');
}
