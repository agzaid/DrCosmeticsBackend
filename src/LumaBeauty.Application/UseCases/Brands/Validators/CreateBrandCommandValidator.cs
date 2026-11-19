using LumaBeauty.Application.UseCases.Brands.Commands.CreateBrand;

namespace LumaBeauty.Application.UseCases.Brands.Validators;

public sealed class CreateBrandCommandValidator : BrandWriteValidator<CreateBrandCommand>
{
    public CreateBrandCommandValidator()
        : base(command => command.Input)
    {
    }
}
