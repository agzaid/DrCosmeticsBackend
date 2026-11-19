using FluentValidation;
using LumaBeauty.Application.Administration;
using LumaBeauty.Application.UseCases.Categories.Commands.CreateCategory;
using LumaBeauty.Application.UseCases.Categories.Common;

namespace LumaBeauty.Application.UseCases.Categories.Validators;

/// <summary>
/// A new category's slug, which is chosen once and never changes afterwards: products and storefront links refer to
/// it. An update therefore has no slug rule at all.
/// </summary>
public sealed class CreateCategoryCommandValidator : CategoryWriteValidator<CreateCategoryCommand>
{
    public CreateCategoryCommandValidator()
        : base(command => command.Input)
    {
        RuleFor(command => command.Input.Slug)
            .Must(raw => CategoryRules.NormalizeSlug(raw).Length > 0)
                .WithMessage("Enter the category's address name (slug).")
            .Must(raw => CategoryRules.NormalizeSlug(raw).Length <= CategoryRules.SlugMaxLength)
                .WithMessage($"The slug is at most {CategoryRules.SlugMaxLength} characters.")
            .Must(raw => CategoryRules.IsSlug(CategoryRules.NormalizeSlug(raw)))
                .WithMessage("Use lower-case letters and digits, with single dashes between words.")
            .Must(raw => !string.Equals(
                CategoryRules.NormalizeSlug(raw), ReferenceDataRules.ReservedId, StringComparison.Ordinal))
                .WithMessage($"\"{ReferenceDataRules.ReservedId}\" is reserved by the storefront "
                    + "(it means every category). Choose another slug.")
            .OverridePropertyName("slug");
    }
}
