namespace LumaBeauty.Domain.Competitors;

/// <summary>
/// The product page of another shop that sells the same item as one of our variants (one link per variant). What the
/// page showed each time it was read is kept as <see cref="CompetitorPrice"/> rows; the link remembers the newest one
/// and how the last check went.
/// </summary>
public sealed class CompetitorLink
{
    /// <summary>The variant the page is compared with; also this row's key.</summary>
    public string VariantId { get; set; } = string.Empty;

    public string Url { get; set; } = string.Empty;

    public DateTime CreatedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }

    /// <summary>When a check of the page last finished, whether it found a price or not.</summary>
    public DateTime? LastCheckedAtUtc { get; set; }

    /// <summary>Why the last check found no price; null when it found one (or none has run).</summary>
    public string? LastError { get; set; }

    /// <summary>The newest reading taken from the current address; cleared when the address changes.</summary>
    public long? LastPriceId { get; set; }

    public CompetitorPrice? LastPrice { get; set; }
}

/// <summary>
/// One price read from a competitor's page. Rows are only ever added; applying a reading to the variant is noted on the
/// row (what was set, when, by whom) so a price change can be traced back to what the other shop showed.
/// </summary>
public sealed class CompetitorPrice
{
    public long Id { get; set; }
    public string VariantId { get; set; } = string.Empty;

    /// <summary>The address the price was read from (the link may point elsewhere by now).</summary>
    public string Url { get; set; } = string.Empty;

    public decimal Price { get; set; }

    /// <summary>ISO code the page states for the price; null when the page does not say.</summary>
    public string? Currency { get; set; }

    /// <summary>Where on the page the price was found: json-ld, meta, microdata or markup.</summary>
    public string Strategy { get; set; } = string.Empty;

    /// <summary>How the page was got: http or browser.</summary>
    public string Engine { get; set; } = string.Empty;

    /// <summary>The product name the page gave, so a wrong link is easy to spot.</summary>
    public string? PageTitle { get; set; }

    public DateTime ReadAtUtc { get; set; }

    public decimal? AppliedPrice { get; set; }
    public DateTime? AppliedAtUtc { get; set; }

    /// <summary>Id of the administrator who applied it.</summary>
    public string? AppliedBy { get; set; }
}
