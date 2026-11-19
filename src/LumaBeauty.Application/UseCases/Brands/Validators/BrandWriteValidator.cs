using FluentValidation;
using LumaBeauty.Application.Administration;
using LumaBeauty.Application.UseCases.Brands.Common;

namespace LumaBeauty.Application.UseCases.Brands.Validators;

/// <summary>
/// The shape rules a brand's written fields must satisfy, shared by the create and update use cases, so the two
/// cannot drift apart.
/// <para>
/// Every rule reads the raw value through <see cref="BrandRules.Normalize"/> rather than the property itself, so
/// "   " is judged as the empty name the handler would store. Uniqueness is deliberately absent: the database
/// decides it, and the handler turns a refusal into the "name already exists" answer without a race between a
/// check and the insert.
/// </para>
/// </summary>
public abstract class BrandWriteValidator<TCommand> : AbstractValidator<TCommand>
{
    protected BrandWriteValidator(Func<TCommand, BrandWriteDto> input)
    {
        RuleFor(command => input(command))
            .NotNull()
            .OverridePropertyName("input");

        RuleFor(command => input(command).Name)
            .Must(raw => ReferenceDataRules.Tidy(raw).Length > 0)
                .WithMessage("Enter the brand name.")
            .Must(raw => ReferenceDataRules.Tidy(raw).Length <= BrandRules.NameMaxLength)
                .WithMessage($"A brand name is at most {BrandRules.NameMaxLength} characters.")
            .Must(raw => !string.Equals(
                ReferenceDataRules.Tidy(raw), ReferenceDataRules.ReservedId, StringComparison.OrdinalIgnoreCase))
                .WithMessage($"\"{ReferenceDataRules.ReservedId}\" is reserved by the storefront "
                    + "(it means every brand). Choose another name.")
            .OverridePropertyName("name");

        RuleFor(command => input(command).Origin)
            .Must(raw => ReferenceDataRules.Tidy(raw).Length <= BrandRules.OriginMaxLength)
                .WithMessage($"The origin is at most {BrandRules.OriginMaxLength} characters.")
            .OverridePropertyName("origin");

        RuleFor(command => input(command).LogoUrl)
            .Must(raw => (raw ?? string.Empty).Trim().Length <= BrandRules.LogoUrlMaxLength)
                .WithMessage($"The logo address is at most {BrandRules.LogoUrlMaxLength} characters.")
            .Must(raw => (raw ?? string.Empty).Trim() is not { Length: > 0 } logo
                || ReferenceDataRules.IsImageReference(logo))
                .WithMessage("Use an uploaded image or a full http(s) address.")
            .OverridePropertyName("logoUrl");
    }
}
