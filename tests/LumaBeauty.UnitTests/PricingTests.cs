using LumaBeauty.Application.Common;
using LumaBeauty.Domain.Promotions;

namespace LumaBeauty.UnitTests;

public sealed class PricingTests
{
    private static readonly DateTime Now = new(2026, 10, 31, 12, 0, 0, DateTimeKind.Utc);

    private static PricingDiscount Coupon(
        DiscountType type,
        decimal value,
        decimal minimum = 0,
        decimal? cap = null,
        string code = "TEST",
        DateTime? expiry = null,
        int usageLimit = 0,
        int currentUsage = 0,
        bool active = true) =>
        new(code, type, value, minimum, cap, expiry ?? Now.AddYears(1), usageLimit, currentUsage, active);

    private static PricingResult Calculate(decimal unitPrice, int quantity, PricingDiscount? coupon = null) =>
        PricingService.Calculate(new[] { new PricingLineInput("var-1", unitPrice, quantity) }, coupon, Now);

    [Fact]
    public void Under_threshold_charges_standard_delivery()
    {
        var totals = Calculate(250m, 1);

        Assert.Equal(250m, totals.Subtotal);
        Assert.Equal(50m, totals.DeliveryFee);
        Assert.Equal(0m, totals.DiscountAmount);
        Assert.Equal(300m, totals.Total);
        Assert.Equal(350m, totals.AmountNeededForFreeDelivery);
    }

    [Fact]
    public void At_or_above_threshold_is_free_delivery()
    {
        var totals = Calculate(350m, 2);

        Assert.Equal(700m, totals.Subtotal);
        Assert.Equal(0m, totals.DeliveryFee);
        Assert.Equal(0m, totals.AmountNeededForFreeDelivery);
        Assert.Equal(700m, totals.Total);
    }

    [Fact]
    public void Percentage_discount_is_capped()
    {
        var totals = Calculate(800m, 1, Coupon(DiscountType.Percentage, 20m, 300m, 100m, "BEAUTY20"));

        Assert.Equal(800m, totals.Subtotal);
        Assert.Equal(100m, totals.DiscountAmount);
        Assert.Equal("BEAUTY20", totals.AppliedDiscountCode);
        Assert.Equal(0m, totals.DeliveryFee);
        Assert.Equal(700m, totals.Total);
    }

    [Fact]
    public void Coupon_below_minimum_is_ignored()
    {
        var totals = Calculate(200m, 1, Coupon(DiscountType.Fixed, 50m, 500m, code: "BIGSPENDER"));

        Assert.Equal(0m, totals.DiscountAmount);
        Assert.Null(totals.AppliedDiscountCode);
        Assert.Equal(250m, totals.Total);
    }

    [Theory]
    [InlineData(599, 50)]
    [InlineData(600, 0)]
    public void Threshold_boundary_uses_pre_discount_subtotal(decimal unitPrice, decimal expectedFee)
    {
        var totals = Calculate(unitPrice, 1);

        Assert.Equal(expectedFee, totals.DeliveryFee);
    }

    [Fact]
    public void Discount_does_not_move_the_free_shipping_threshold()
    {
        var totals = Calculate(600m, 1, Coupon(DiscountType.Percentage, 15m, 300m, 150m, "WELCOME15"));

        Assert.Equal(600m, totals.Subtotal);
        Assert.Equal(90m, totals.DiscountAmount);
        Assert.Equal(0m, totals.DeliveryFee);
        Assert.Equal(510m, totals.Total);
    }

    [Theory]
    [InlineData("4.505", "4.51")]
    [InlineData("4.500", "4.50")]
    [InlineData("4.004", "4.00")]
    public void Rounding_is_half_away_from_zero_at_two_places(string raw, string expected)
    {
        Assert.Equal(decimal.Parse(expected), PricingService.Round2(decimal.Parse(raw)));
    }

    // P12 through the whole calculation: 10% of 45.05 is exactly 4.505 and must round away from zero.
    [Fact]
    public void Discount_midpoint_rounds_away_from_zero_inside_Calculate()
    {
        var totals = Calculate(45.05m, 1, Coupon(DiscountType.Percentage, 10m));

        Assert.Equal(4.51m, totals.DiscountAmount);
        Assert.Equal(45.05m, totals.Subtotal);
        Assert.Equal(50m, totals.DeliveryFee);
        Assert.Equal(90.54m, totals.Total);
    }

    [Fact]
    public void Fixed_discount_never_exceeds_subtotal_and_fee_still_applies()
    {
        var totals = Calculate(380m, 1, Coupon(DiscountType.Fixed, 500m));

        Assert.Equal(380m, totals.DiscountAmount);
        Assert.Equal(50m, totals.DeliveryFee);
        Assert.Equal(50m, totals.Total);
    }

    [Fact]
    public void Coupon_expiry_is_strictly_before_now()
    {
        var expired = Calculate(800m, 1, Coupon(DiscountType.Percentage, 10m, expiry: Now));
        Assert.Equal(0m, expired.DiscountAmount);
        Assert.Null(expired.AppliedDiscountCode);

        var live = Calculate(800m, 1, Coupon(DiscountType.Percentage, 10m, expiry: Now.AddSeconds(1)));
        Assert.Equal(80m, live.DiscountAmount);
    }

    [Fact]
    public void Usage_limit_zero_means_unlimited()
    {
        var totals = Calculate(800m, 1, Coupon(DiscountType.Percentage, 10m, usageLimit: 0, currentUsage: 9999));
        Assert.Equal(80m, totals.DiscountAmount);
    }

    [Fact]
    public void Exhausted_coupon_is_ignored()
    {
        var totals = Calculate(800m, 1, Coupon(DiscountType.Percentage, 10m, usageLimit: 10, currentUsage: 10));
        Assert.Equal(0m, totals.DiscountAmount);
        Assert.Null(totals.AppliedDiscountCode);
    }

    [Fact]
    public void Last_remaining_use_still_applies()
    {
        var totals = Calculate(800m, 1, Coupon(DiscountType.Percentage, 10m, usageLimit: 10, currentUsage: 9));

        Assert.Equal(80m, totals.DiscountAmount);
        Assert.Equal("TEST", totals.AppliedDiscountCode);
    }

    [Fact]
    public void Subtotal_is_sum_of_unit_price_times_quantity()
    {
        var totals = PricingService.Calculate(
            new[]
            {
                new PricingLineInput("var-1", 380m, 2),
                new PricingLineInput("var-2", 125.5m, 3)
            },
            null,
            Now);

        Assert.Equal(1136.5m, totals.Subtotal);
        Assert.Equal(0m, totals.DeliveryFee);
        Assert.Equal(1136.5m, totals.Total);
    }
}
