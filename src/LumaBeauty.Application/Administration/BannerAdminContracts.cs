using LumaBeauty.Application.Common;

namespace LumaBeauty.Application.Administration;

/// <summary>What an administrator enters for one homepage banner. The order and the id are the server's business.</summary>
public sealed record BannerWriteDto(
    LocalizedDto Title,
    LocalizedDto Subtitle,
    LocalizedDto Badge,
    LocalizedDto CtaText,
    string? CtaCategory,
    string ImageUrl,
    string? DiscountCode,
    bool Active)
{
    /// <summary>The same content with surrounding blanks removed and a blank optional value turned into none.</summary>
    internal BannerWriteDto Cleaned() => this with
    {
        Title = Clean(Title),
        Subtitle = Clean(Subtitle),
        Badge = Clean(Badge),
        CtaText = Clean(CtaText),
        CtaCategory = string.IsNullOrWhiteSpace(CtaCategory) ? null : CtaCategory.Trim(),
        ImageUrl = (ImageUrl ?? string.Empty).Trim(),
        DiscountCode = string.IsNullOrWhiteSpace(DiscountCode) ? null : DiscountCode.Trim()
    };

    private static LocalizedDto Clean(LocalizedDto? text) =>
        new((text?.En ?? string.Empty).Trim(), (text?.Ar ?? string.Empty).Trim());
}

public enum BannerMoveDirection
{
    Up,
    Down
}

/// <param name="Moved">False when the banner already was first (moving up) or last (moving down) and nothing changed.</param>
public sealed record BannerMoveResult(BannerDto Banner, bool Moved);
