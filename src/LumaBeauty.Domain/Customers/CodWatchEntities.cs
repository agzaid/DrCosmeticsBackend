using System.Text;

namespace LumaBeauty.Domain.Customers;

/// <summary>Why an account or phone number was put on the COD watchlist.</summary>
public enum CodWatchReason
{
    FakeOrder,
    RefusedDelivery,
    NotReceived,
    Other
}

/// <summary>
/// An account or phone number flagged because of fake, refused or undelivered cash-on-delivery orders. A row may
/// carry both identifiers: an order links the account that placed it and the phone it was shipped to. Either one is
/// enough to match a new order.
/// </summary>
public sealed class CodWatchEntry
{
    public string Id { get; set; } = string.Empty;
    public string? CustomerId { get; set; }
    public string? CustomerEmail { get; set; }
    public string? CustomerName { get; set; }

    /// <summary>The number as it was typed or stored, for display.</summary>
    public string? Phone { get; set; }

    /// <summary>The number reduced to 01xxxxxxxxx, for exact matching regardless of spaces, dashes or +20.</summary>
    public string? NormalizedPhone { get; set; }

    public CodWatchReason Reason { get; set; } = CodWatchReason.Other;
    public string? Note { get; set; }

    /// <summary>The order that caused the flag, when an administrator flagged one.</summary>
    public string? SourceOrderId { get; set; }
    public string? SourceOrderNumber { get; set; }

    public DateTime CreatedAtUtc { get; set; }
    public string? CreatedBy { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
    public string? UpdatedBy { get; set; }
}

/// <summary>
/// An in-panel alert raised when a new order comes from a watchlisted account or phone number. It is a snapshot: the
/// alert stays after the watch entry is removed, so the administrator keeps the record of what came in.
/// </summary>
public sealed class CodWatchAlert
{
    public long Id { get; set; }
    public string OrderId { get; set; } = string.Empty;
    public string OrderNumber { get; set; } = string.Empty;
    public string WatchEntryId { get; set; } = string.Empty;
    public string? CustomerId { get; set; }
    public string? CustomerEmail { get; set; }
    public string? CustomerName { get; set; }
    public string Phone { get; set; } = string.Empty;

    /// <summary>Which identifier matched: <c>account</c>, <c>phone</c> or <c>both</c>.</summary>
    public string MatchedBy { get; set; } = "phone";

    public CodWatchReason Reason { get; set; } = CodWatchReason.Other;
    public decimal Total { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public DateTime? ReadAtUtc { get; set; }
    public string? ReadBy { get; set; }
}

/// <summary>
/// Normalises an Egyptian mobile number to the 11-digit form the checkout uses. Accepts the ways people write the
/// same number: spaces, dashes, parentheses, <c>+20</c>, <c>0020</c> or the bare 10-digit form after the country code.
/// </summary>
public static class CodWatchPhone
{
    public static bool TryNormalize(string? raw, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var digits = new StringBuilder(raw.Length);
        foreach (var c in raw)
        {
            if (char.IsAsciiDigit(c))
            {
                digits.Append(c);
            }
        }

        var value = digits.ToString();

        if (value.StartsWith("0020", StringComparison.Ordinal))
        {
            value = value[4..];
        }
        else if (value.StartsWith("20", StringComparison.Ordinal) && value.Length is 12 or 13)
        {
            value = value[2..];
        }

        if (value.Length == 10 && value[0] == '1')
        {
            value = "0" + value;
        }

        if (value.Length != 11
            || value[0] != '0'
            || value[1] != '1'
            || value[2] is not ('0' or '1' or '2' or '5'))
        {
            return false;
        }

        normalized = value;
        return true;
    }
}
