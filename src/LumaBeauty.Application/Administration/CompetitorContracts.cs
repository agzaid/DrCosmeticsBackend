using System.Net;
using LumaBeauty.Application.Common;
using LumaBeauty.Domain.Catalog;
using LumaBeauty.Domain.Competitors;

namespace LumaBeauty.Application.Administration;

// ---------------------------------------------------------------------------------------------------------------------
// Reading a competitor's page (the port the scraping engine implements)
// ---------------------------------------------------------------------------------------------------------------------

public enum PriceFetchStatus
{
    Found,

    /// <summary>The page loaded but shows no price (or a price this scraper does not trust).</summary>
    NoPrice,

    /// <summary>The address points into a private or internal network.</summary>
    Blocked,

    /// <summary>The shop turned the request away (bot protection, rate limit, 403).</summary>
    Refused,

    NotFound,
    Unreachable,
    TimedOut,
    TooLarge,
    NotAPage,
    Failed
}

/// <param name="Currency">ISO code the page states for the price; null when it does not say.</param>
/// <param name="Strategy">Where on the page the price was found: json-ld, meta, microdata or markup.</param>
/// <param name="Engine">How the page was got: http, or browser (a real browser that runs the page's scripts).</param>
/// <param name="Title">The product name the page gives, so a link to the wrong product is easy to spot.</param>
public sealed record PriceFetchedReading(decimal Price, string? Currency, string Strategy, string Engine, string? Title);

public sealed record PriceFetchResult(PriceFetchStatus Status, PriceFetchedReading? Reading = null)
{
    public static PriceFetchResult Found(PriceFetchedReading reading) => new(PriceFetchStatus.Found, reading);

    public static PriceFetchResult Failed(PriceFetchStatus status) => new(status);
}

/// <summary>Reads the price a product page of another shop shows.</summary>
public interface IPriceFetcher
{
    /// <summary>
    /// Never throws for a page that cannot be read (the status says why); only a cancellation requested by the caller
    /// surfaces as <see cref="OperationCanceledException"/>. The address has already passed <see cref="CompetitorUrl"/>.
    /// </summary>
    Task<PriceFetchResult> FetchAsync(Uri url, CancellationToken cancellationToken = default);
}

// ---------------------------------------------------------------------------------------------------------------------
// Rules
// ---------------------------------------------------------------------------------------------------------------------

public static class CompetitorPriceRules
{
    public const string StoreCurrency = "EGP";
    public const int MaxUrlLength = 2000;
    public const int MaxTitleLength = 200;

    /// <summary>The ceiling the product forms put on a price.</summary>
    public const decimal MaxPrice = 1_000_000m;

    /// <summary>
    /// "Apply all" leaves a price alone when applying would move it by more than this share of what it is now: a
    /// reading that far off is more likely a wrong page than a real price war, and is applied one by one or not at all.
    /// </summary>
    public const decimal MaxBulkChange = 0.5m;

    public const int MaxTargets = 2000;
    public const int HistorySize = 30;

    /// <summary>A reading older than this is not applied: the other shop's price may have moved since.</summary>
    public static readonly TimeSpan MaxReadingAge = TimeSpan.FromDays(7);

    /// <summary>The price the shop would charge after a reading is applied with a reduction.</summary>
    public static decimal Target(decimal reading, decimal decrease) => PricingService.Round2(reading - decrease);

    /// <summary>Why a reading cannot be applied; null when it can.</summary>
    public static string? WhyNotApplicable(string? currency, DateTime readAtUtc, DateTime nowUtc)
    {
        if (string.IsNullOrEmpty(currency))
        {
            return "The page does not say which currency its price is in, so it cannot be applied.";
        }

        if (!string.Equals(currency, StoreCurrency, StringComparison.OrdinalIgnoreCase))
        {
            return $"The other shop's price is in {currency}, not {StoreCurrency}.";
        }

        var age = nowUtc - readAtUtc;
        return age > MaxReadingAge
            ? $"That price was read {Math.Floor(age.TotalDays):0} days ago. Check the page again first."
            : null;
    }

    public static string? WhyNotApplicable(CompetitorPriceDto? latest, DateTime nowUtc) =>
        latest is null
            ? "There is no price from the other shop yet. Check the page first."
            : WhyNotApplicable(latest.Currency, latest.ReadAtUtc, nowUtc);

    /// <summary>
    /// How much dearer (positive) or cheaper (negative) the other shop is than ours, as a fraction of our price. Null
    /// when the two cannot be compared: no reading, another currency, or a free item.
    /// </summary>
    public static decimal? Gap(decimal ourPrice, CompetitorPriceDto? latest) =>
        latest is not null
        && string.Equals(latest.Currency, StoreCurrency, StringComparison.OrdinalIgnoreCase)
        && ourPrice > 0
            ? (latest.Price - ourPrice) / ourPrice
            : null;
}

/// <summary>What the pages say about each way a check can end.</summary>
public static class CompetitorMessages
{
    public static string For(PriceFetchStatus status) => status switch
    {
        PriceFetchStatus.NoPrice =>
            "No price was found on that page. Check that the link opens one product's page; some shops hide their prices from automated checks.",
        PriceFetchStatus.Blocked =>
            "That address cannot be checked: it points to a private or internal network.",
        PriceFetchStatus.Refused =>
            "The shop refused the check (it turns automated visits away). Try again later, or open the page yourself.",
        PriceFetchStatus.NotFound =>
            "That page does not exist any more (the shop answered \"not found\"). Check the link.",
        PriceFetchStatus.Unreachable => "The shop could not be reached. Check the link and try again.",
        PriceFetchStatus.TimedOut => "The shop took too long to answer.",
        PriceFetchStatus.TooLarge => "That page is too large to read.",
        PriceFetchStatus.NotAPage => "That link does not lead to a web page.",
        _ => "The check failed. Try again later."
    };
}

/// <summary>
/// The address of a competitor's product page. Only a plain public web address is kept: whatever is typed is later
/// fetched by this server, so anything that could aim it at its own network is refused here and again, address by
/// address, when the connection is made.
/// </summary>
public static class CompetitorUrl
{
    private static readonly string[] InternalSuffixes =
    {
        ".localhost", ".local", ".internal", ".lan", ".home", ".corp", ".intranet", ".private"
    };

    /// <param name="uri">The address without a fragment or credentials, when it is acceptable.</param>
    /// <param name="problem">What is wrong with it, in words for the person who typed it.</param>
    public static bool TryParse(string? text, out Uri? uri, out string problem)
    {
        uri = null;
        var value = text?.Trim();

        if (string.IsNullOrEmpty(value))
        {
            problem = "Enter the address of the product page.";
            return false;
        }

        if (value.Length > CompetitorPriceRules.MaxUrlLength)
        {
            problem = $"The address is longer than {CompetitorPriceRules.MaxUrlLength} characters.";
            return false;
        }

        if (!Uri.TryCreate(value, UriKind.Absolute, out var parsed))
        {
            problem = "Enter the full web address, starting with https://";
            return false;
        }

        if (parsed.Scheme is not ("http" or "https"))
        {
            problem = "Only http and https addresses can be checked.";
            return false;
        }

        if (!string.IsNullOrEmpty(parsed.UserInfo))
        {
            problem = "The address must not contain a user name or password.";
            return false;
        }

        var host = parsed.IdnHost.ToLowerInvariant();
        if (IPAddress.TryParse(host, out var literal))
        {
            if (!PublicAddress.IsPublic(literal))
            {
                problem = "That address points to a private or internal network.";
                return false;
            }
        }
        else if (!host.Contains('.') || InternalSuffixes.Any(suffix => host.EndsWith(suffix, StringComparison.Ordinal)))
        {
            problem = "Use the shop's public web address, not a local or internal name.";
            return false;
        }

        if (!parsed.IsDefaultPort && parsed.Port is not (80 or 443))
        {
            problem = "Only the standard web ports (80 and 443) can be checked.";
            return false;
        }

        var normalized = parsed.GetComponents(UriComponents.HttpRequestUrl, UriFormat.UriEscaped);
        if (normalized.Length > CompetitorPriceRules.MaxUrlLength)
        {
            problem = $"The address is longer than {CompetitorPriceRules.MaxUrlLength} characters.";
            return false;
        }

        uri = new Uri(normalized, UriKind.Absolute);
        problem = string.Empty;
        return true;
    }
}

// ---------------------------------------------------------------------------------------------------------------------
// What the pages show
// ---------------------------------------------------------------------------------------------------------------------

public sealed record CompetitorPriceDto(
    long Id,
    decimal Price,
    string? Currency,
    string Strategy,
    string Engine,
    string? Title,
    DateTime ReadAtUtc,
    decimal? AppliedPrice,
    DateTime? AppliedAtUtc);

/// <summary>One variant of the list: what we charge, the link to the other shop and the newest reading of it.</summary>
/// <param name="Price">What the shop charges for the variant now.</param>
/// <param name="Latest">The newest reading of the link's current address; null before the first successful check.</param>
public sealed record CompetitorRowDto(
    string VariantId,
    string ProductId,
    string ProductNameEn,
    string ProductNameAr,
    string? ImageUrl,
    string Sku,
    string? ShadeEn,
    string? ShadeAr,
    string? Size,
    bool VariantActive,
    decimal Price,
    string? Url,
    DateTime? LastCheckedAtUtc,
    string? LastError,
    CompetitorPriceDto? Latest);

/// <param name="State">One of <c>all</c>, <c>linked</c>, <c>unlinked</c>, <c>cheaper</c> (the other shop is cheaper), <c>dearer</c>, <c>failed</c> (the last check found nothing).</param>
/// <param name="Sort">One of <c>product</c> (default), <c>gap</c> (where we are dearest first), <c>checked</c> (longest unchecked first).</param>
public sealed record CompetitorListRequest(string? Search, string? State, string? Sort, int Page, int PageSize);

public sealed record PagedCompetitorsDto(IReadOnlyList<CompetitorRowDto> Items, int Page, int PageSize, int Total);

/// <summary>A linked variant, for the page's "check all" loop.</summary>
public sealed record CompetitorTargetDto(string VariantId, string Label);

public sealed record CompetitorHistoryDto(CompetitorRowDto Row, IReadOnlyList<CompetitorPriceDto> Readings);

public sealed record CompetitorLinkSavedDto(string VariantId, string? Url, bool Removed);

/// <param name="Found">Whether the check found a price. A check that finds none is still a result: it is recorded.</param>
/// <param name="YourPrice">What the shop charges for the variant, to compare the reading with.</param>
public sealed record CompetitorScrapeDto(
    string VariantId,
    bool Found,
    string Message,
    decimal YourPrice,
    CompetitorPriceDto? Reading,
    DateTime CheckedAtUtc);

public sealed record CompetitorAppliedDto(string VariantId, string Sku, decimal PreviousPrice, decimal NewPrice);

public sealed record CompetitorSkippedDto(string VariantId, string Sku, string Reason);

/// <param name="Unchanged">Readings whose price was already what the variant costs.</param>
public sealed record CompetitorBulkApplyDto(int Applied, int Unchanged, IReadOnlyList<CompetitorSkippedDto> Skipped);

// ---------------------------------------------------------------------------------------------------------------------
// Ports
// ---------------------------------------------------------------------------------------------------------------------

/// <summary>Reads for the price scraper pages.</summary>
public interface ICompetitorReadQueries
{
    Task<PagedCompetitorsDto> SearchAsync(CompetitorListRequest request, CancellationToken cancellationToken = default);

    /// <summary>Every linked variant, the least recently checked first.</summary>
    Task<IReadOnlyList<CompetitorTargetDto>> GetTargetsAsync(int max, CancellationToken cancellationToken = default);

    Task<CompetitorHistoryDto?> GetHistoryAsync(string variantId, int take, CancellationToken cancellationToken = default);

    /// <summary>
    /// Variants whose newest reading is in the store's currency, no older than <paramref name="freshSinceUtc"/> and not
    /// applied yet: the candidates of "apply all".
    /// </summary>
    Task<IReadOnlyList<CompetitorTargetDto>> GetBulkApplyCandidatesAsync(
        DateTime freshSinceUtc, CancellationToken cancellationToken = default);
}

public interface ICompetitorRepository
{
    Task<bool> VariantExistsAsync(string variantId, CancellationToken cancellationToken = default);

    Task<decimal?> GetVariantPriceAsync(string variantId, CancellationToken cancellationToken = default);

    /// <summary>The variant's link with its newest reading, tracked for changes; null when there is no link.</summary>
    Task<CompetitorLink?> GetLinkForUpdateAsync(string variantId, CancellationToken cancellationToken = default);

    /// <summary>The address the variant is linked to right now (not tracked); null when there is no link.</summary>
    Task<string?> GetLinkUrlAsync(string variantId, CancellationToken cancellationToken = default);

    Task AddLinkAsync(CompetitorLink link, CancellationToken cancellationToken = default);

    void RemoveLink(CompetitorLink link);

    Task AddPriceAsync(CompetitorPrice price, CancellationToken cancellationToken = default);

    /// <summary>The variant with its product and the product's other variants, tracked, for a price change.</summary>
    Task<ProductVariant?> GetVariantForPriceChangeAsync(string variantId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Drops everything loaded so far, so the next item of a batch starts clean and a refused save leaves no
    /// half-changed entity behind to be saved again.
    /// </summary>
    void ForgetLoaded();
}
