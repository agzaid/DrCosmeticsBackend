using LumaBeauty.Api.Areas.Admin.Models.Coupons;
using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Common;
using Microsoft.AspNetCore.Mvc.Rendering;

namespace LumaBeauty.Api.Areas.Admin.Models.Banners;

/// <summary>One text in both languages. The property names (<c>Title.En</c>) are what handler messages are matched to.</summary>
public sealed class LocalizedField
{
    public string? En { get; set; }

    public string? Ar { get; set; }

    public LocalizedDto ToDto() => new(En ?? string.Empty, Ar ?? string.Empty);

    public static LocalizedField From(LocalizedDto text) => new() { En = text.En, Ar = text.Ar };
}

/// <summary>The banner form, for creating and for editing. Rules beyond "something was entered" live in the handler.</summary>
public sealed class BannerFormModel
{
    public LocalizedField Title { get; set; } = new();

    public LocalizedField Subtitle { get; set; } = new();

    public LocalizedField Badge { get; set; } = new();

    public LocalizedField CtaText { get; set; } = new();

    /// <summary>The id of the category the button leads to; empty for none.</summary>
    public string? CtaCategory { get; set; }

    /// <summary>The image address: pasted by the administrator or filled in from an upload.</summary>
    public string? ImageUrl { get; set; }

    /// <summary>A picture to upload; when present it replaces <see cref="ImageUrl"/>.</summary>
    public IFormFile? ImageFile { get; set; }

    /// <summary>The coupon the banner advertises; empty for none.</summary>
    public string? DiscountCode { get; set; }

    public bool Active { get; set; } = true;

    public BannerWriteDto ToWriteDto() => new(
        Title.ToDto(),
        Subtitle.ToDto(),
        Badge.ToDto(),
        CtaText.ToDto(),
        CtaCategory,
        ImageUrl ?? string.Empty,
        DiscountCode,
        Active);

    public static BannerFormModel From(BannerDto banner) => new()
    {
        Title = LocalizedField.From(banner.Title),
        Subtitle = LocalizedField.From(banner.Subtitle),
        Badge = LocalizedField.From(banner.Badge),
        CtaText = LocalizedField.From(banner.CtaText),
        CtaCategory = banner.CtaCategory,
        ImageUrl = banner.ImageUrl,
        DiscountCode = banner.DiscountCode,
        Active = banner.Active
    };
}

/// <summary>A banner in the list, with what it links to already looked up.</summary>
/// <param name="Position">1-based place in the display order.</param>
/// <param name="CategoryName">The target category's English name; its id when the category is gone; null for none.</param>
/// <param name="Coupon">The linked coupon and its state; null when no code is linked or the coupon no longer exists.</param>
public sealed record BannerRow(BannerDto Banner, int Position, string? CategoryName, CouponRow? Coupon)
{
    public bool CouponMissing => Banner.DiscountCode is not null && Coupon is null;
}

public sealed record BannerIndexModel(IReadOnlyList<BannerRow> Rows, int ActiveCount);

/// <summary>The form page: the form (as posted when it is being shown again) and the choices for its selects.</summary>
/// <param name="Id">The banner being edited; null when creating.</param>
public sealed record BannerPageModel(
    BannerFormModel Form,
    string? Id,
    IReadOnlyList<SelectListItem> Categories,
    IReadOnlyList<SelectListItem> Coupons)
{
    public static BannerPageModel Build(
        BannerFormModel form,
        string? id,
        IReadOnlyList<CategoryDto> categories,
        IReadOnlyList<DiscountDto> coupons,
        DateTime nowUtc)
    {
        var categoryItems = categories
            .Select(category => new SelectListItem($"{category.Name.En} ({category.Id})", category.Id))
            .ToList();
        if (!string.IsNullOrWhiteSpace(form.CtaCategory) && categoryItems.All(item => item.Value != form.CtaCategory))
        {
            categoryItems.Add(new SelectListItem($"{form.CtaCategory} (no longer exists)", form.CtaCategory));
        }

        var couponItems = coupons
            .Select(coupon =>
            {
                var state = new CouponRow(coupon, CouponRow.StateOf(coupon, nowUtc)).Label.ToLowerInvariant();
                return new SelectListItem($"{coupon.Code} ({state})", coupon.Code);
            })
            .ToList();
        var code = form.DiscountCode?.Trim().ToUpperInvariant();
        if (!string.IsNullOrEmpty(code) && couponItems.All(item => item.Value != code))
        {
            couponItems.Add(new SelectListItem($"{code} (does not exist)", code));
        }

        return new BannerPageModel(form, id, categoryItems, couponItems);
    }
}
