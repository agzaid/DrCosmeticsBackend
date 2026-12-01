using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;
using LumaBeauty.Application.UseCases.Categories.Common;

namespace LumaBeauty.Application.UseCases.Categories.Commands.UpdateCategory;

public sealed record UpdateCategoryCommand(string Id, CategoryWriteDto Input) : IRequest<Result<CategoryDto>>;

/// <summary>Changes a category's names, descriptions, icon and image. Its slug (<c>input.Id</c> is ignored) and its place in the list stay.</summary>
public sealed class UpdateCategoryCommandHandler
    : IRequestHandler<UpdateCategoryCommand, Result<CategoryDto>>
{
    private readonly ICategoryRepository _categories;
    private readonly IUnitOfWork _unitOfWork;

    public UpdateCategoryCommandHandler(ICategoryRepository categories, IUnitOfWork unitOfWork)
    {
        _categories = categories;
        _unitOfWork = unitOfWork;
    }

    public async Task<Result<CategoryDto>> Handle(
        UpdateCategoryCommand command,
        CancellationToken cancellationToken)
    {
        var id = command.Id;
        var input = command.Input;
        var category = await _categories.GetForUpdateAsync((id ?? string.Empty).Trim(), cancellationToken);
        if (category is null)
        {
            return Result<CategoryDto>.Fail(AppError.Of(ErrorCodes.NotFound, "Category not found"));
        }

        var checkedInput = CategoryRules.Normalize(input);

        category.Name = checkedInput.Name;
        category.Description = checkedInput.Description;
        category.IconName = checkedInput.IconName;
        category.ImageUrl = checkedInput.ImageUrl;
        category.Active = input.Active;

        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return Result<CategoryDto>.Ok(CategoryRules.ToDto(category));
    }
}
