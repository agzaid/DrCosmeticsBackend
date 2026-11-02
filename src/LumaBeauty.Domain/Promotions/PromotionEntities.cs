using LumaBeauty.Domain.Common;

namespace LumaBeauty.Domain.Promotions;

public enum DiscountType
{
    Percentage,
    Fixed
}

public sealed class DiscountCode
{
    public string Code { get; set; } = string.Empty;
    public DiscountType Type { get; set; }
    public decimal Value { get; set; }
    public decimal MinOrderAmount { get; set; }
    public decimal? MaxDiscount { get; set; }
    public DateTime ExpiryDateUtc { get; set; }
    public int UsageLimit { get; set; }
    public int CurrentUsage { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAtUtc { get; set; }
    public byte[] RowVersion { get; set; } = Array.Empty<byte>();

    public List<DiscountRedemption> Redemptions { get; set; } = new();

    public static string NormalizeCode(string? code) => (code ?? string.Empty).Trim().ToUpperInvariant();

    public bool IsLive(DateTime nowUtc) =>
        IsActive && nowUtc < ExpiryDateUtc && (UsageLimit == 0 || CurrentUsage < UsageLimit);
}

public sealed class DiscountRedemption
{
    public long Id { get; set; }
    public string Code { get; set; } = string.Empty;
    public string OrderId { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public DateTime RedeemedAtUtc { get; set; }

    public DiscountCode? Discount { get; set; }
}

public sealed class PromotionalBanner
{
    public string Id { get; set; } = string.Empty;
    public LocalizedText Title { get; set; } = LocalizedText.Empty;
    public LocalizedText Subtitle { get; set; } = LocalizedText.Empty;
    public LocalizedText Badge { get; set; } = LocalizedText.Empty;
    public LocalizedText CtaText { get; set; } = LocalizedText.Empty;
    public string? CtaCategory { get; set; }
    public string ImageUrl { get; set; } = string.Empty;
    public string? DiscountCode { get; set; }
    public bool Active { get; set; } = true;
    public int SortOrder { get; set; }
}
