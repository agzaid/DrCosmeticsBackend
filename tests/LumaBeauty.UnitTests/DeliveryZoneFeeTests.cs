using LumaBeauty.Application.Settings;
using LumaBeauty.Application.UseCases.Settings.Commands.UpdateDeliverySettings;
using LumaBeauty.Application.UseCases.Settings.Validators;

namespace LumaBeauty.UnitTests;

/// <summary>One governorate can pay its own delivery fee; every other governorate pays the general one.</summary>
public sealed class DeliveryZoneFeeTests
{
    private static DeliverySettingsDto Settings(params DeliveryZoneFeeDto[] zones) =>
        new(50m, 600m, zones, DateTime.UtcNow, null);

    [Theory]
    [InlineData("Cairo", 30)]
    [InlineData("  cairo ", 30)]
    [InlineData("CAIRO", 30)]
    [InlineData("Giza", 50)]
    [InlineData("", 50)]
    [InlineData(null, 50)]
    public void A_governorate_with_its_own_fee_pays_it_and_every_other_pays_the_general_fee(string? governorate, int expected)
    {
        var settings = Settings(new DeliveryZoneFeeDto("Cairo", 30m));

        Assert.Equal((decimal)expected, settings.FeeFor(governorate));
    }

    [Fact]
    public void A_governorate_fee_of_zero_is_free_delivery_there_not_the_general_fee()
    {
        var settings = Settings(new DeliveryZoneFeeDto("Cairo", 0m));

        Assert.Equal(0m, settings.FeeFor("Cairo"));
    }

    private static IEnumerable<string> Failures(params DeliveryZoneFeeInput[] zones) =>
        new UpdateDeliverySettingsCommandValidator()
            .Validate(new UpdateDeliverySettingsCommand(50m, 600m, zones, "admin"))
            .Errors.Select(error => error.PropertyName);

    [Fact]
    public void Valid_governorate_fees_pass()
    {
        Assert.Empty(Failures(new DeliveryZoneFeeInput("Cairo", 30m), new DeliveryZoneFeeInput("Giza", 0m)));
    }

    [Fact]
    public void A_governorate_listed_twice_is_refused_whatever_its_case()
    {
        Assert.Contains(
            "zoneFees[1].governorate",
            Failures(new DeliveryZoneFeeInput("Cairo", 30m), new DeliveryZoneFeeInput(" cairo", 40m)));
    }

    [Theory]
    [InlineData(null, 10)]
    [InlineData("   ", 10)]
    public void A_fee_without_a_governorate_is_refused(string? governorate, int fee)
    {
        Assert.Contains("zoneFees[0].governorate", Failures(new DeliveryZoneFeeInput(governorate, fee)));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(10.555)]
    [InlineData(1_000_001)]
    public void A_governorate_fee_must_be_a_price(double fee)
    {
        Assert.Contains("zoneFees[0].fee", Failures(new DeliveryZoneFeeInput("Cairo", (decimal)fee)));
    }

    [Fact]
    public void A_governorate_without_a_fee_is_refused()
    {
        Assert.Contains("zoneFees[0].fee", Failures(new DeliveryZoneFeeInput("Cairo", null)));
    }
}
