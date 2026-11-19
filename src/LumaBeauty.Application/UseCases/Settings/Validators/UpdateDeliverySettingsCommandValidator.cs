using FluentValidation;
using LumaBeauty.Application.UseCases.Settings.Commands.UpdateDeliverySettings;

namespace LumaBeauty.Application.UseCases.Settings.Validators;

public sealed class UpdateDeliverySettingsCommandValidator : AbstractValidator<UpdateDeliverySettingsCommand>
{
    private const decimal Maximum = 1_000_000m;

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
    }

    private static bool HaveAtMostTwoDecimals(decimal? value) =>
        value is null || decimal.Round(value.Value, 2) == value.Value;
}
