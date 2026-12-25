using System.Globalization;
using LumaBeauty.Api.Areas.Admin.Infrastructure;
using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.UseCases.Competitors.Queries.GetCompetitorLinks;
using Microsoft.AspNetCore.WebUtilities;

namespace LumaBeauty.Api.Areas.Admin.Models.Scraper;

/// <summary>
/// The list's filter, as it arrives in the query string. Every form on the page carries it back (see
/// <see cref="ToReturn"/>) so an administrator who checks, links or applies a price returns to the same filtered,
/// sorted, paged list.
/// </summary>
public sealed class ScraperListQuery
{
    public const string DefaultSort = "product";

    private const int MaxReturnLength = 400;

    public string? Search { get; set; }

    /// <summary><c>all</c> (default), <c>linked</c>, <c>unlinked</c>, <c>cheaper</c>, <c>dearer</c> or <c>failed</c>.</summary>
    public string? State { get; set; }

    /// <summary><c>product</c> (default), <c>gap</c> or <c>checked</c>.</summary>
    public string? Sort { get; set; }

    public int Page { get; set; } = 1;

    public string StateOrDefault =>
        State is "linked" or "unlinked" or "cheaper" or "dearer" or "failed" ? State : "all";

    public string SortOrDefault => Sort is "gap" or "checked" ? Sort : DefaultSort;

    /// <summary>The query string that reproduces this list; values that are the default are left out.</summary>
    public RouteValueDictionary ToRouteValues()
    {
        var values = new RouteValueDictionary();

        if (!string.IsNullOrWhiteSpace(Search))
        {
            values["search"] = Search.Trim();
        }

        if (StateOrDefault != "all")
        {
            values["state"] = StateOrDefault;
        }

        if (SortOrDefault != DefaultSort)
        {
            values["sort"] = SortOrDefault;
        }

        if (Page > 1)
        {
            values["page"] = Page;
        }

        return values;
    }

    /// <summary>The list as the text of a hidden field: <c>state=cheaper&amp;page=2</c>.</summary>
    public string ToReturn() => string.Join(
        "&",
        ToRouteValues().Select(pair =>
            $"{Uri.EscapeDataString(pair.Key)}={Uri.EscapeDataString(Convert.ToString(pair.Value, CultureInfo.InvariantCulture) ?? string.Empty)}"));

    /// <summary>
    /// The list a form came from. The text is only ever read for the four filter values and never used as an address,
    /// so a forged field can do no more than show another page of this list.
    /// </summary>
    public static ScraperListQuery FromReturn(string? text)
    {
        var query = new ScraperListQuery();
        if (string.IsNullOrWhiteSpace(text) || text.Length > MaxReturnLength)
        {
            return query;
        }

        var values = QueryHelpers.ParseQuery(text.TrimStart('?'));
        query.Search = values.TryGetValue("search", out var search) ? search.ToString() : null;
        query.State = values.TryGetValue("state", out var state) ? state.ToString() : null;
        query.Sort = values.TryGetValue("sort", out var sort) ? sort.ToString() : null;
        query.Page = values.TryGetValue("page", out var page)
            && int.TryParse(page.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out var number)
                ? Paging.ClampPage(number)
                : 1;
        return query;
    }

    public GetCompetitorLinksQuery ToQuery(int pageSize) => new(Search, StateOrDefault, SortOrDefault, Page, pageSize);
}

/// <summary>Every row form posts where it came from.</summary>
public class ReturnForm
{
    public string? Return { get; set; }
}

public sealed class LinkForm : ReturnForm
{
    public string? Url { get; set; }
}

public sealed class ApplyForm : ReturnForm
{
    /// <summary>How much to take off the other shop's price, in EGP; blank means nothing.</summary>
    public decimal? Decrease { get; set; }

    /// <summary>How much to add to the other shop's price, in EGP; blank means nothing.</summary>
    public decimal? Increase { get; set; }
}

/// <summary>
/// One variant as the pages show it: the figures and the words, worked out once so the page the server renders and the
/// answer the page's script receives after a check say the same thing.
/// </summary>
public sealed class RowView
{
    public RowView(CompetitorRowDto row, DateTime nowUtc)
    {
        Row = row;
        Gap = CompetitorPriceRules.Gap(row.Price, row.Latest);
        ApplyHint = row.Url is null
            ? "Link the other shop's page first."
            : CompetitorPriceRules.WhyNotApplicable(row.Latest, nowUtc);
    }

    public CompetitorRowDto Row { get; }

    public CompetitorPriceDto? Latest => Row.Latest;

    public bool HasLink => Row.Url is not null;

    /// <summary>The shop's name in the address, for a short link text.</summary>
    public string? Host => Uri.TryCreate(Row.Url, UriKind.Absolute, out var uri) ? uri.Host : null;

    /// <summary>The address as a link target; only a web address is ever made into a link.</summary>
    public string? LinkHref =>
        Uri.TryCreate(Row.Url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" ? uri.AbsoluteUri : null;

    public string YourPriceText => AdminFormat.Money(Row.Price);

    /// <summary>How much dearer (positive) or cheaper (negative) the other shop is than ours, as a fraction.</summary>
    public decimal? Gap { get; }

    /// <summary>Why the reading cannot be applied; null when it can.</summary>
    public string? ApplyHint { get; }

    public bool CanApply => ApplyHint is null;

    public string? PriceText => Latest is null
        ? null
        : Latest.Currency is null
            ? $"{Latest.Price.ToString("N2", CultureInfo.InvariantCulture)} (currency not stated)"
            : string.Equals(Latest.Currency, CompetitorPriceRules.StoreCurrency, StringComparison.OrdinalIgnoreCase)
                ? AdminFormat.Money(Latest.Price)
                : $"{Latest.Price.ToString("N2", CultureInfo.InvariantCulture)} {Latest.Currency}";

    public string? EngineText => Latest is null
        ? null
        : Latest.Engine == "browser" ? "with a browser" : "with a plain request";

    public string? CheckedText => Latest is null ? null : $"Read {AdminFormat.Time(Latest.ReadAtUtc)}, {EngineText}";

    public string? AppliedText => Latest is { AppliedPrice: { } applied, AppliedAtUtc: { } at }
        ? $"Applied as {AdminFormat.Money(applied)} on {AdminFormat.Date(at)}"
        : null;

    /// <summary>The last check's failure, shown until a later check succeeds.</summary>
    public string? ErrorText => Row.LastError;

    public string? GapText => Gap is { } gap
        ? (gap > 0 ? "+" : gap < 0 ? "-" : string.Empty)
          + Math.Abs(gap * 100).ToString("0.0", CultureInfo.InvariantCulture) + "%"
        : null;

    public string GapTone => Gap switch
    {
        < 0 => "danger",
        > 0 => "success",
        _ => "secondary"
    };

    public string? GapTitle => Gap switch
    {
        < 0 => "The other shop is cheaper than we are",
        > 0 => "The other shop is dearer than we are",
        0 => "The same price",
        _ => null
    };

    public string ConfirmText =>
        $"Set {Row.Sku} to the other shop's price ({PriceText}), less the reduction plus the increase typed beside the button? It costs {YourPriceText} now.";

    /// <summary>What the page's script needs after a check, in the words the page itself uses.</summary>
    public ScrapeResponse ToResponse(CompetitorScrapeDto result) => new(
        result.Found,
        result.Message,
        PriceText,
        CheckedText,
        Latest?.Title,
        EngineText,
        GapText,
        GapTone,
        GapTitle,
        AppliedText,
        CanApply,
        ApplyHint,
        ConfirmText,
        ErrorText);
}

/// <summary>The answer to a check made by the page's script (the page is updated in place from it).</summary>
public sealed record ScrapeResponse(
    bool Found,
    string Message,
    string? PriceText,
    string? CheckedText,
    string? Title,
    string? EngineText,
    string? GapText,
    string GapTone,
    string? GapTitle,
    string? AppliedText,
    bool CanApply,
    string? ApplyHint,
    string ConfirmText,
    string? ErrorText);

public sealed record ScrapeTarget(string VariantId, string Label);

public sealed record ScraperIndexModel(PagedCompetitorsDto Page, ScraperListQuery Query, IReadOnlyList<RowView> Rows);

public sealed record ScraperHistoryModel(RowView Row, IReadOnlyList<CompetitorPriceDto> Readings, ScraperListQuery Query);
