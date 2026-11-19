using LumaBeauty.Application.UseCases.Categories.Commands.UpdateCategory;

namespace LumaBeauty.Application.UseCases.Categories.Validators;

public sealed class UpdateCategoryCommandValidator : CategoryWriteValidator<UpdateCategoryCommand>
{
    public UpdateCategoryCommandValidator()
        : base(command => command.Input)
    {
    }
}
