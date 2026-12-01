using LumaBeauty.Application.Common;
using LumaBeauty.Domain.Common;
using LumaBeauty.Domain.Promotions;

namespace LumaBeauty.Application.Administration;

/// <summary>
/// What a homepage banner is and must satisfy, shared by the handler that saves the whole list (API) and the handlers
/// that work on one banner at a time (administration pages).
/// </summary>
internal static class BannerRules
{
    public const string UnknownDiscountCodeMessage = "Discount code does not exist";

    public const int MaxTitle = 200;
    public const int MaxSubtitle = 500;
    public const int MaxBadge = 120;
    public const int MaxCtaText = 120;
    public const int MaxImageUrl = 500;
    public const int MaxCode = 64;

    /// <summary>A new banner id, in the style of the existing ones; a GUID cannot collide.</summary>
    public static string NewId() => $"banner-{Guid.NewGuid():N}";

    /// <summary>True when a code was supplied that no coupon has.</summary>
    public static async Task<bool> IsUnknownDiscountCodeAsync(
        IDiscountRepository discounts, string? code, CancellationToken cancellationToken) =>
        !string.IsNullOrWhiteSpace(code)
        && !await discounts.ExistsAsync(DiscountCode.NormalizeCode(code), cancellationToken);

    /// <summary>Copies the editable content onto the banner (not its id, order or active flag).</summary>
    public static void ApplyContent(
        PromotionalBanner entity,
        LocalizedDto title,
        LocalizedDto subtitle,
        LocalizedDto badge,
        LocalizedDto ctaText,
        string? ctaCategory,
        string? imageUrl,
        string? discountCode)
    {
        // Each banner needs its own LocalizedText instances before EF starts tracking it: the shared
        // LocalizedText.Empty default cannot be used as the owned value of several properties at once.
        entity.Title = LocalizedText.Create(title.En, title.Ar);
        entity.Subtitle = LocalizedText.Create(subtitle.En, subtitle.Ar);
        entity.Badge = LocalizedText.Create(badge.En, badge.Ar);
        entity.CtaText = LocalizedText.Create(ctaText.En, ctaText.Ar);
        entity.CtaCategory = string.IsNullOrWhiteSpace(ctaCategory) ? null : ctaCategory.Trim();
        entity.ImageUrl = imageUrl ?? string.Empty;
        entity.DiscountCode = string.IsNullOrWhiteSpace(discountCode)
            ? null
            : DiscountCode.NormalizeCode(discountCode);
    }

    public static BannerDto ToDto(PromotionalBanner banner) => new(
        banner.Id,
        banner.Title.ToDto(),
        banner.Subtitle.ToDto(),
        banner.Badge.ToDto(),
        banner.CtaText.ToDto(),
        banner.CtaCategory,
        banner.ImageUrl,
        banner.DiscountCode,
        banner.Active,
        banner.SortOrder);

    /// <summary>
    /// The banners in display order (ties broken by id so the order is deterministic), renumbered 1..N. Gaps left by
    /// deletions, or by a whole-list save that used other numbers, are closed.
    /// </summary>
    public static List<PromotionalBanner> Renumber(IEnumerable<PromotionalBanner> banners)
    {
        var ordered = banners
            .OrderBy(banner => banner.SortOrder)
            .ThenBy(banner => banner.Id, StringComparer.Ordinal)
            .ToList();

        for (var index = 0; index < ordered.Count; index++)
        {
            ordered[index].SortOrder = index + 1;
        }

        return ordered;
    }

    /// <summary>
    /// The rules for the content of one banner as an administrator enters it. Returns the field errors (empty when
    /// valid); keys are the dotted field names the pages show messages beside.
    /// </summary>
    public static async Task<Dictionary<string, string[]>> ValidateContentAsync(
        BannerWriteDto input,
        IDiscountRepository discounts,
        IProductReadQueries reads,
        CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);

        Required(errors, "title.en", input.Title.En, MaxTitle, "title in English");
        Required(errors, "title.ar", input.Title.Ar, MaxTitle, "title in Arabic");
        AtMost(errors, "subtitle.en", input.Subtitle.En, MaxSubtitle, "subtitle in English");
        AtMost(errors, "subtitle.ar", input.Subtitle.Ar, MaxSubtitle, "subtitle in Arabic");
        AtMost(errors, "badge.en", input.Badge.En, MaxBadge, "badge in English");
        AtMost(errors, "badge.ar", input.Badge.Ar, MaxBadge, "badge in Arabic");
        AtMost(errors, "ctaText.en", input.CtaText.En, MaxCtaText, "button text in English");
        AtMost(errors, "ctaText.ar", input.CtaText.Ar, MaxCtaText, "button text in Arabic");

        if (!string.IsNullOrWhiteSpace(input.CtaCategory))
        {
            var wanted = input.CtaCategory.Trim();
            var categories = await reads.GetCategoriesAsync(activeOnly: false, cancellationToken);
            // The banner links to the storefront, so it carries the category's slug, not its key.
            if (!categories.Any(category => string.Equals(category.Slug, wanted, StringComparison.Ordinal)))
            {
                errors["ctaCategory"] = new[] { "Choose one of the existing categories" };
            }
        }

        var image = (input.ImageUrl ?? string.Empty).Trim();
        if (image.Length == 0)
        {
            errors["imageUrl"] = new[] { "Add an image: upload a file or enter its address" };
        }
        else if (image.Length > MaxImageUrl)
        {
            errors["imageUrl"] = new[] { $"The image address is at most {MaxImageUrl} characters" };
        }
        else if (!IsImageAddress(image))
        {
            errors["imageUrl"] = new[] { "The image address must start with /media/ or https://" };
        }

        if (!string.IsNullOrWhiteSpace(input.DiscountCode))
        {
            if (input.DiscountCode.Trim().Length > MaxCode)
            {
                errors["discountCode"] = new[] { $"A discount code is at most {MaxCode} characters" };
            }
            else if (await IsUnknownDiscountCodeAsync(discounts, input.DiscountCode, cancellationToken))
            {
                errors["discountCode"] = new[] { UnknownDiscountCodeMessage };
            }
        }

        return errors;
    }

    /// <summary>An image this store serves (<c>/media/...</c>) or one on the web (<c>https://</c>).</summary>
    private static bool IsImageAddress(string value)
    {
        if (value.Any(char.IsWhiteSpace) || value.Any(char.IsControl))
        {
            return false;
        }

        if (value.StartsWith("/media/", StringComparison.Ordinal))
        {
            return value.Length > "/media/".Length && !value.Contains("..", StringComparison.Ordinal);
        }

        return Uri.TryCreate(value, UriKind.Absolute, out var uri)
               && uri.Scheme == Uri.UriSchemeHttps
               && !string.IsNullOrEmpty(uri.Host);
    }

    private static void Required(
        Dictionary<string, string[]> errors, string field, string? value, int max, string label)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            errors[field] = new[] { $"Enter the {label}" };
            return;
        }

        AtMost(errors, field, value, max, label);
    }

    private static void AtMost(
        Dictionary<string, string[]> errors, string field, string? value, int max, string label)
    {
        if (value is not null && value.Trim().Length > max)
        {
            errors[field] = new[] { $"The {label} is at most {max} characters" };
        }
    }
}
