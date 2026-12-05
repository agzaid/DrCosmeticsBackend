using FluentValidation;
using LumaBeauty.Application.UseCases.Settings.Commands.UpdateDeliverySettings;

namespace LumaBeauty.Application.UseCases.Settings.Validators;

public sealed class UpdateDeliverySettingsCommandValidator : AbstractValidator<UpdateDeliverySettingsCommand>
{
    private const decimal Maximum = 1_000_000m;
    private const int MaxGovernorateLength = 120;
    private const int MaxZoneFees = 100;

    public UpdateDeliverySettingsCommandValidator()
    {
        RuleFor(command => command.DeliveryFee)
            .NotNull()
                .WithMessage("Enter the delivery fee.")
            .GreaterThanOrEqualTo(0)
                .WithMessage("The delivery fee cannot be negative.")
            .LessThanOrEqualTo(Maximum)
                .WithMessage("The delivery fee is at most 1,000,000.")
            .Must(HaveAtMostTwoDecimals)
                .WithMessage("The delivery fee uses at most two decimal places.")
            .OverridePropertyName("deliveryFee");

        RuleFor(command => command.FreeShippingThreshold)
            .NotNull()
                .WithMessage("Enter the free-delivery threshold.")
            .GreaterThanOrEqualTo(0)
                .WithMessage("The free-delivery threshold cannot be negative.")
            .LessThanOrEqualTo(Maximum)
                .WithMessage("The free-delivery threshold is at most 1,000,000.")
            .Must(HaveAtMostTwoDecimals)
                .WithMessage("The free-delivery threshold uses at most two decimal places.")
            .OverridePropertyName("freeShippingThreshold");

        RuleFor(command => command.ZoneFees)
            .Custom((zones, context) =>
            {
                if (zones is null)
                {
                    return;
                }

                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (var index = 0; index < zones.Count; index++)
                {
                    var zone = zones[index];
                    var name = zone.Governorate?.Trim();
                    if (string.IsNullOrEmpty(name))
                    {
                        context.AddFailure($"zoneFees[{index}].governorate", "Choose a governorate.");
                    }
                    else if (name.Length > MaxGovernorateLength)
                    {
                        context.AddFailure($"zoneFees[{index}].governorate", "A governorate name is at most 120 characters.");
                    }
                    else if (!seen.Add(name))
                    {
                        context.AddFailure($"zoneFees[{index}].governorate", $"{name} is listed more than once.");
                    }

                    if (zone.Fee is null)
                    {
                        context.AddFailure($"zoneFees[{index}].fee", "Enter the fee for this governorate.");
                    }
                    else if (zone.Fee < 0 || zone.Fee > Maximum || decimal.Round(zone.Fee.Value, 2) != zone.Fee)
                    {
                        context.AddFailure(
                            $"zoneFees[{index}].fee",
                            "A governorate fee is between 0 and 1,000,000 with at most two decimal places.");
                    }
                }

                if (zones.Count > MaxZoneFees)
                {
                    context.AddFailure("zoneFees", $"At most {MaxZoneFees} governorates can have their own fee.");
                }
            });
    }

    private static bool HaveAtMostTwoDecimals(decimal? value) =>
        value is null || decimal.Round(value.Value, 2) == value.Value;
}
