using System.ComponentModel.DataAnnotations;
using LumaBeauty.Api.Areas.Admin.Infrastructure;
using LumaBeauty.Application.Administration;
using LumaBeauty.Application.UseCases.Stock.Queries.GetStockLedger;
using LumaBeauty.Application.UseCases.Stock.Queries.GetStockList;

namespace LumaBeauty.Api.Areas.Admin.Models.Stock;

/// <summary>
/// The stock list's filter, as it arrives in the query string. It travels through the adjust form (hidden fields) so a
/// successful adjustment returns to the same filtered, sorted, paged list.
/// </summary>
public sealed class StockListQuery
{
    public const string DefaultSort = "stock";

    public string? Search { get; set; }

    /// <summary><c>all</c> (default), <c>low</c>, <c>out</c> or <c>in</c>.</summary>
    public string? State { get; set; }

    public bool ActiveOnly { get; set; }

    public string? Sort { get; set; }

    public int Page { get; set; } = 1;

    public string StateOrDefault => State is "low" or "out" or "in" ? State : "all";

    public string SortOrDefault => Sort is "stock-desc" or "sku" or "product" ? Sort : DefaultSort;

    /// <summary>The query string that reproduces this list; values that are the default are left out.</summary>
    public RouteValueDictionary ToRouteValues(string? id = null)
    {
        var values = new RouteValueDictionary();
        if (id is not null)
        {
            values["id"] = id;
        }

        if (!string.IsNullOrWhiteSpace(Search))
        {
            values["search"] = Search.Trim();
        }

        if (StateOrDefault != "all")
        {
            values["state"] = StateOrDefault;
        }

        if (ActiveOnly)
        {
            values["activeOnly"] = "true";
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

    public GetStockListQuery ToQuery(int pageSize) =>
        new(Search, StateOrDefault, ActiveOnly, SortOrDefault, Page, pageSize);
}

public sealed record StockIndexModel(PagedStockDto Page, StockListQuery Query);

/// <summary>The preset reasons of the adjust form and how they combine with a free-text note.</summary>
public static class StockReasons
{
    public const string Other = "Other";

    public static readonly IReadOnlyList<string> Presets = new[]
    {
        "Stock received",
        "Customer return",
        "Stock-take correction",
        "Damaged or expired",
        "Lost or missing",
        Other
    };

    /// <summary>The reason recorded in the ledger: the preset, followed by the note when there is one.</summary>
    public static string Compose(string preset, string? note)
    {
        var text = note?.Trim();
        return string.IsNullOrEmpty(text) ? preset : preset == Other ? text : $"{preset}: {text}";
    }
}

public sealed class StockAdjustForm : IValidatableObject
{
    public const string ChangeBy = "delta";
    public const string SetExact = "set";

    /// <summary><c>delta</c>: add or remove units. <c>set</c>: the counted stock (a stock-take correction).</summary>
    public string Mode { get; set; } = ChangeBy;

    [Range(-1_000_000, 1_000_000, ErrorMessage = "Enter a whole number between -1,000,000 and 1,000,000.")]
    public int? Delta { get; set; }

    [Range(0, 1_000_000, ErrorMessage = "Enter a whole number between 0 and 1,000,000.")]
    public int? NewStock { get; set; }

    /// <summary>The variant's row version when the form was drawn; an exact count is refused if the stock moved since.</summary>
    public string? ExpectedVersion { get; set; }

    public string? ReasonPreset { get; set; }

    [StringLength(200, ErrorMessage = "The note is at most 200 characters.")]
    public string? ReasonNote { get; set; }

    /// <summary>The list the administrator came from.</summary>
    public StockListQuery List { get; set; } = new();

    public bool IsExact => Mode == SetExact;

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (Mode is not (ChangeBy or SetExact))
        {
            yield return new ValidationResult("Choose how to change the stock.", new[] { nameof(Mode) });
        }

        if (IsExact)
        {
            if (NewStock is null)
            {
                yield return new ValidationResult("Enter the counted stock.", new[] { nameof(NewStock) });
            }
        }
        else if (Delta is null)
        {
            yield return new ValidationResult("Enter how many units to add (+) or remove (-).", new[] { nameof(Delta) });
        }
        else if (Delta == 0)
        {
            yield return new ValidationResult("A change of 0 does nothing. Enter a number other than 0.", new[] { nameof(Delta) });
        }

        if (string.IsNullOrWhiteSpace(ReasonPreset) || !StockReasons.Presets.Contains(ReasonPreset))
        {
            yield return new ValidationResult("Choose a reason.", new[] { nameof(ReasonPreset) });
        }
        else if (ReasonPreset == StockReasons.Other && string.IsNullOrWhiteSpace(ReasonNote))
        {
            yield return new ValidationResult("Describe the reason.", new[] { nameof(ReasonNote) });
        }
    }
}

public sealed record StockAdjustModel(StockVariantDto Variant, StockAdjustForm Form);

/// <summary>The ledger's filter. Dates are calendar days in the store's time zone.</summary>
public sealed class StockLedgerQuery
{
    public string? Search { get; set; }

    public DateOnly? From { get; set; }

    public DateOnly? To { get; set; }

    public string? Reason { get; set; }

    public int Page { get; set; } = 1;

    public bool IsFiltered =>
        !string.IsNullOrWhiteSpace(Search) || From is not null || To is not null || !string.IsNullOrWhiteSpace(Reason);

    public GetStockLedgerQuery ToQuery(string? variantId, int pageSize) => new(
        variantId,
        Search,
        From is { } from ? AdminFormat.StartOfStoreDayUtc(from) : null,
        To is { } to ? AdminFormat.EndOfStoreDayUtc(to) : null,
        Reason,
        Page,
        pageSize);
}

/// <param name="Variant">Set on one variant's history, null on the whole ledger.</param>
public sealed record StockLedgerModel(PagedStockLedgerDto Page, StockLedgerQuery Query, StockVariantDto? Variant)
{
    /// <summary>
    /// A variant's unfiltered history adds up when where it stood before the oldest entry plus everything recorded
    /// since equals its stock now. False means stock was changed somewhere the ledger does not see.
    /// </summary>
    public bool? Reconciles =>
        Variant is not null && !Query.IsFiltered && Page.FirstPreviousStock is { } first
            ? first + Page.NetChange == Variant.Stock
            : null;
}

/// <summary>How the pages colour a stock figure.</summary>
public static class StockPill
{
    public static string Class(int stock) =>
        stock <= 0 ? "badge-soft-danger" : stock <= StockLevels.LowMax ? "badge-soft-warning" : "badge-soft-success";

    public static string Label(int stock) =>
        stock <= 0 ? "Out of stock" : stock <= StockLevels.LowMax ? "Low" : "In stock";
}
