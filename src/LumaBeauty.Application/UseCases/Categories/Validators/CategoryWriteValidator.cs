using FluentValidation;
using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.UseCases.Categories.Common;

namespace LumaBeauty.Application.UseCases.Categories.Validators;

/// <summary>
/// The shape rules a category's written fields must satisfy. Every rule reads the raw value through
/// <see cref="CategoryRules.Normalize"/>, so "   " is judged as the empty text the handler would store.
/// <para>
/// The names are required in both languages because the storefront renders one or the other; the descriptions are
/// optional but bounded. Uniqueness of the slug is the database's answer, not a rule here.
/// </para>
/// </summary>
public abstract class CategoryWriteValidator<TCommand> : AbstractValidator<TCommand>
{
    // A body may leave out the whole name or description object. The selectors below run as expression trees, which
    // cannot use ?. — so a missing object is read as empty text, exactly as CategoryRules.Normalize reads it.
    private static readonly LocalizedDto NoText = new(string.Empty, string.Empty);

    protected CategoryWriteValidator(Func<TCommand, CategoryWriteDto> input)
    {
        RuleFor(command => input(command))
            .NotNull()
            .OverridePropertyName("input");

        RuleFor(command => (input(command).Name ?? NoText).En ?? string.Empty)
            .Must(raw => ReferenceDataRules.Tidy(raw).Length > 0)
                .WithMessage("Enter the English name.")
            .Must(raw => ReferenceDataRules.Tidy(raw).Length <= CategoryRules.NameMaxLength)
                .WithMessage($"The English name is at most {CategoryRules.NameMaxLength} characters.")
            .OverridePropertyName("name.en");

        RuleFor(command => (input(command).Name ?? NoText).Ar ?? string.Empty)
            .Must(raw => ReferenceDataRules.Tidy(raw).Length > 0)
                .WithMessage("Enter the Arabic name.")
            .Must(raw => ReferenceDataRules.Tidy(raw).Length <= CategoryRules.NameMaxLength)
                .WithMessage($"The Arabic name is at most {CategoryRules.NameMaxLength} characters.")
            .OverridePropertyName("name.ar");

        RuleFor(command => (input(command).Description ?? NoText).En ?? string.Empty)
            .Must(raw => (raw ?? string.Empty).Trim().Length <= CategoryRules.DescriptionMaxLength)
                .WithMessage($"The English description is at most {CategoryRules.DescriptionMaxLength} characters.")
            .OverridePropertyName("description.en");

        RuleFor(command => (input(command).Description ?? NoText).Ar ?? string.Empty)
            .Must(raw => (raw ?? string.Empty).Trim().Length <= CategoryRules.DescriptionMaxLength)
                .WithMessage($"The Arabic description is at most {CategoryRules.DescriptionMaxLength} characters.")
            .OverridePropertyName("description.ar");

        RuleFor(command => input(command).IconName ?? string.Empty)
            .Must(raw => (raw ?? string.Empty).Trim().Length > 0)
                .WithMessage("Enter the icon name.")
            .Must(raw => (raw ?? string.Empty).Trim() is { Length: > 0 } icon
                && icon.Length <= CategoryRules.IconNameMaxLength
                && CategoryRules.IsIconName(icon))
                .WithMessage($"Use a lucide-react icon name: letters and digits starting with a capital, "
                    + $"at most {CategoryRules.IconNameMaxLength} characters (for example Sparkles).")
            .OverridePropertyName("iconName");

        RuleFor(command => input(command).ImageUrl ?? string.Empty)
            .Must(raw => (raw ?? string.Empty).Trim().Length > 0)
                .WithMessage("Upload an image or paste its address.")
            .Must(raw => (raw ?? string.Empty).Trim().Length <= CategoryRules.ImageUrlMaxLength)
                .WithMessage($"The image address is at most {CategoryRules.ImageUrlMaxLength} characters.")
            .Must(raw => (raw ?? string.Empty).Trim() is not { Length: > 0 } image
                || ReferenceDataRules.IsImageReference(image))
                .WithMessage("Use an uploaded image or a full http(s) address.")
            .OverridePropertyName("imageUrl");
    }
}
