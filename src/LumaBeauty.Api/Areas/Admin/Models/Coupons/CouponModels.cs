using System.ComponentModel.DataAnnotations;
using LumaBeauty.Api.Areas.Admin.Infrastructure;
using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Common;

namespace LumaBeauty.Api.Areas.Admin.Models.Coupons;

/// <summary>The coupon form, for creating and for editing. Rules beyond "something was entered" live in the handler.</summary>
public sealed class CouponFormModel
{
    [Required(ErrorMessage = "Enter a coupon code.")]
    [StringLength(64, ErrorMessage = "A code is at most 64 characters.")]
    [RegularExpression("^[A-Za-z0-9_-]+$", ErrorMessage = "Use letters, digits, dashes and underscores only.")]
    public string? Code { get; set; }

    [Required(ErrorMessage = "Choose a type.")]
    public string? Type { get; set; } = "percentage";

    [Required(ErrorMessage = "Enter the discount value.")]
    public decimal? Value { get; set; }

    public decimal? MinOrderAmount { get; set; }

    public decimal? MaxDiscount { get; set; }

    [Required(ErrorMessage = "Choose the last day the coupon works.")]
    public DateOnly? ExpiryDate { get; set; }

    /// <summary>How many orders may use the coupon in total; empty or 0 means no limit.</summary>
    public int? UsageLimit { get; set; }

    public bool Active { get; set; } = true;

    /// <summary>The coupon runs through the end of its last day in the store's time zone.</summary>
    public DiscountWriteDto ToWriteDto() => new(
        Code,
        Type,
        Value ?? 0m,
        MinOrderAmount ?? 0m,
        MaxDiscount,
        AdminFormat.EndOfStoreDayUtc(ExpiryDate!.Value),
        UsageLimit ?? 0,
        Active);

    public static CouponFormModel From(DiscountDto coupon) => new()
    {
        Code = coupon.Code,
        Type = coupon.Type,
        Value = coupon.Value,
        MinOrderAmount = coupon.MinOrderAmount,
        MaxDiscount = coupon.MaxDiscount,
        ExpiryDate = AdminFormat.ToStoreDate(coupon.ExpiryDate),
        UsageLimit = coupon.UsageLimit,
        Active = coupon.Active
    };
}

public enum CouponState
{
    Live,
    Inactive,
    Expired,
    UsedUp
}

public sealed record CouponRow(DiscountDto Coupon, CouponState State)
{
    public string Label => State switch
    {
        CouponState.Live => "Live",
        CouponState.Inactive => "Switched off",
        CouponState.Expired => "Expired",
        _ => "Used up"
    };

    public string BadgeClass => State switch
    {
        CouponState.Live => "badge-soft-success",
        CouponState.Inactive => "badge-soft-secondary",
        CouponState.Expired => "badge-soft-danger",
        _ => "badge-soft-warning"
    };

    public static CouponState StateOf(DiscountDto coupon, DateTime nowUtc) =>
        !coupon.Active ? CouponState.Inactive
        : coupon.ExpiryDate <= nowUtc ? CouponState.Expired
        : coupon.UsageLimit > 0 && coupon.CurrentUsage >= coupon.UsageLimit ? CouponState.UsedUp
        : CouponState.Live;
}

/// <param name="Filter">One of <c>all</c>, <c>live</c>, <c>off</c>, <c>ended</c> (expired or used up).</param>
public sealed record CouponIndexModel(
    IReadOnlyList<CouponRow> Rows, string Filter, IReadOnlyDictionary<string, int> Counts);

public sealed record CouponEditModel(
    CouponFormModel Form, DiscountDto Coupon, IReadOnlyList<DiscountRedemptionDto> Redemptions);
