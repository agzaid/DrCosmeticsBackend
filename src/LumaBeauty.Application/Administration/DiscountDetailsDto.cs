using LumaBeauty.Application.Common;

namespace LumaBeauty.Application.Administration;

/// <summary>A coupon with its most recent uses, for the page that edits it.</summary>
public sealed record DiscountDetailsDto(DiscountDto Discount, IReadOnlyList<DiscountRedemptionDto> Redemptions);
