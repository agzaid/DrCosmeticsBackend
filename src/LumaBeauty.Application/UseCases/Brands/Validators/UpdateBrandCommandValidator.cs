using LumaBeauty.Application.UseCases.Brands.Commands.UpdateBrand;

namespace LumaBeauty.Application.UseCases.Brands.Validators;

public sealed class UpdateBrandCommandValidator : BrandWriteValidator<UpdateBrandCommand>
{
    public UpdateBrandCommandValidator()
        : base(command => command.Input)
    {
    }
}
