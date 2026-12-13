using LumaBeauty.Application.Chatbot;
using LumaBeauty.Application.Common;
using LumaBeauty.Infrastructure.Maintenance;
using LumaBeauty.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace LumaBeauty.Infrastructure.Chatbot;

/// <summary>
/// What is in force: the administrator's saved switch and choice, read from the database and remembered for a few seconds,
/// judged against the deployment's configuration. It is the single place that decides whether a provider and model are
/// usable (a key is set, the address is sound, a model is named, a price is known when a spending limit needs one), so the
/// storefront, the settings page and the message handler can never disagree about it.
/// </summary>
public sealed class ChatbotRuntime : IChatbotRuntime
{
    private readonly IServiceScopeFactory _scopes;
    private readonly IOptionsMonitor<ChatbotOptions> _options;
    private readonly RetentionOptions _retention;
    private readonly IClock _clock;

    private volatile Saved? _saved;

    public ChatbotRuntime(
        IServiceScopeFactory scopes,
        IOptionsMonitor<ChatbotOptions> options,
        RetentionOptions retention,
        IClock clock)
    {
        _scopes = scopes;
        _options = options;
        _retention = retention;
        _clock = clock;
    }

    public ChatLimits Limits
    {
        get
        {
            var options = _options.CurrentValue;
            var limits = options.Limits;

            // Each value is held to a range in which it still means something, so a typo in a file cannot turn a ceiling
            // into a negative number or a message limit into zero.
            return new ChatLimits
            {
                MaxMessageLength = Math.Clamp(limits.MaxMessageLength, 20, 4000),
                MaxHistoryMessages = Math.Clamp(limits.MaxHistoryMessages, 0, 40),
                MaxHistoryMessageLength = Math.Clamp(limits.MaxHistoryMessageLength, 100, 4000),
                MaxConversationMessages = Math.Clamp(limits.MaxConversationMessages, 1, 500),
                MaxMessagesPerDay = Math.Clamp(limits.MaxMessagesPerDay, 1, 5000),
                MinSecondsBetweenMessages = Math.Clamp(limits.MinSecondsBetweenMessages, 0, 120),
                MaxTokensPerSessionPerDay = Math.Max(0, limits.MaxTokensPerSessionPerDay),
                DailyTokenLimit = Math.Max(0, limits.DailyTokenLimit),
                DailySpendLimitUsd = Math.Max(0m, limits.DailySpendLimitUsd),
                MaxOutputTokens = Math.Clamp(limits.MaxOutputTokens, 64, 4000),
                MaxToolRounds = Math.Clamp(limits.MaxToolRounds, 0, 8),
                MaxToolCallsPerRound = Math.Clamp(limits.MaxToolCallsPerRound, 1, 8),
                TurnTimeoutSeconds = Math.Clamp(limits.TurnTimeoutSeconds, 5, 180),
                SessionDays = Math.Clamp(options.SessionDays, 1, 365),
                RetentionDays = Math.Clamp(_retention.ChatSessionDays, 1, 3650)
            };
        }
    }

    public async Task<ChatbotRuntimeState> GetStateAsync(CancellationToken cancellationToken = default)
    {
        var saved = await ReadSavedAsync(cancellationToken);
        var selection = Evaluate(saved.Provider, saved.Model);
        return new ChatbotRuntimeState(saved.Enabled, saved.Enabled && selection.Ready, selection);
    }

    public IReadOnlyList<ChatbotProviderDto> DescribeProviders() =>
        _options.CurrentValue.Providers
            .OrderBy(entry => entry.Key, StringComparer.OrdinalIgnoreCase)
            .Select(entry => new ChatbotProviderDto(
                entry.Key.ToLowerInvariant(),
                string.IsNullOrWhiteSpace(entry.Value.DisplayName) ? entry.Key : entry.Value.DisplayName!,
                entry.Value.Kind,
                TryHost(entry.Value.BaseUrl) ?? "(no valid address)",
                !string.IsNullOrWhiteSpace(entry.Value.ApiKey),
                HasValidAddress(entry.Value),
                entry.Value.DefaultModel,
                entry.Value.Models.Keys.OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToList()))
            .ToList();

    public ChatbotSelection Evaluate(string? providerKey, string? model)
    {
        var options = _options.CurrentValue;
        var key = (string.IsNullOrWhiteSpace(providerKey) ? options.Provider : providerKey).Trim().ToLowerInvariant();
        var requestedModel = model?.Trim() ?? string.Empty;

        if (!TryFind(options, key, out var provider))
        {
            return new ChatbotSelection(key, requestedModel, ChatbotProblem.UnknownProvider, null);
        }

        var effectiveModel = requestedModel.Length > 0 ? requestedModel : provider.DefaultModel.Trim();
        var pricing = PricingFor(provider, effectiveModel);

        var problem =
            string.IsNullOrWhiteSpace(provider.ApiKey) ? ChatbotProblem.ApiKeyMissing
            : !HasValidAddress(provider) ? ChatbotProblem.AddressInvalid
            : effectiveModel.Length == 0 ? ChatbotProblem.ModelMissing
            : Limits.DailySpendLimitUsd > 0 && pricing is null ? ChatbotProblem.PricesMissing
            : ChatbotProblem.None;

        return new ChatbotSelection(key, effectiveModel, problem, pricing);
    }

    public void Invalidate() => _saved = null;

    // ---- The administrator's saved choice ----------------------------------------------------------------------------

    private async Task<Saved> ReadSavedAsync(CancellationToken cancellationToken)
    {
        var now = _clock.UtcNow;
        var cached = _saved;
        var ttl = TimeSpan.FromSeconds(Math.Clamp(_options.CurrentValue.SettingsCacheSeconds, 0, 300));
        if (cached is not null && now - cached.LoadedAtUtc < ttl)
        {
            return cached;
        }

        await using var scope = _scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var row = await db.ChatbotSettings
            .AsNoTracking()
            .FirstOrDefaultAsync(settings => settings.Id == Domain.Chat.ChatbotSettings.SingletonId, cancellationToken);

        var loaded = row is null
            ? new Saved(now, false, string.Empty, string.Empty)
            : new Saved(now, row.Enabled, row.Provider, row.Model);
        _saved = loaded;
        return loaded;
    }

    private sealed record Saved(DateTime LoadedAtUtc, bool Enabled, string Provider, string Model);

    // ---- Judging the configuration --------------------------------------------------------------------------------------

    private static bool TryFind(ChatbotOptions options, string key, out ChatProviderOptions provider)
    {
        foreach (var entry in options.Providers)
        {
            if (string.Equals(entry.Key, key, StringComparison.OrdinalIgnoreCase))
            {
                provider = entry.Value;
                return true;
            }
        }

        provider = null!;
        return false;
    }

    /// <summary>An absolute http(s) address. Whether plain http is acceptable is the host's startup check to make, per environment.</summary>
    private static bool HasValidAddress(ChatProviderOptions provider) =>
        Uri.TryCreate(provider.BaseUrl?.Trim(), UriKind.Absolute, out var uri)
        && uri.Scheme is "https" or "http"
        && string.IsNullOrEmpty(uri.UserInfo);

    private static string? TryHost(string? baseUrl) =>
        Uri.TryCreate(baseUrl?.Trim(), UriKind.Absolute, out var uri) ? uri.Authority : null;

    /// <summary>The model's own price if configured, else the provider's; both numbers or no price at all.</summary>
    private static ChatPricing? PricingFor(ChatProviderOptions provider, string model)
    {
        if (model.Length > 0
            && provider.Models.TryGetValue(model, out var own)
            && own.InputUsdPerMillionTokens is { } ownInput
            && own.OutputUsdPerMillionTokens is { } ownOutput)
        {
            return new ChatPricing(ownInput, ownOutput);
        }

        return provider.InputUsdPerMillionTokens is { } input && provider.OutputUsdPerMillionTokens is { } output
            ? new ChatPricing(input, output)
            : null;
    }
}
