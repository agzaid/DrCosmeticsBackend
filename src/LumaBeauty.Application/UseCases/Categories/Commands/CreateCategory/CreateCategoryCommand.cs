using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;
using LumaBeauty.Application.UseCases.Categories.Common;
using LumaBeauty.Domain.Catalog;

namespace LumaBeauty.Application.UseCases.Categories.Commands.CreateCategory;

public sealed record CreateCategoryCommand(CategoryWriteDto Input) : IRequest<Result<CategoryDto>>;

/// <summary>
/// Creates a category. Its key is minted here and means nothing. The slug is chosen by the administrator, stored
/// lower-case and never changes afterwards: storefront links refer to it. A new category goes to the end of the
/// storefront's list.
/// </summary>
public sealed class CreateCategoryCommandHandler
    : IRequestHandler<CreateCategoryCommand, Result<CategoryDto>>
{
    private readonly ICategoryRepository _categories;

    public CreateCategoryCommandHandler(ICategoryRepository categories)
    {
        _categories = categories;
    }

    public async Task<Result<CategoryDto>> Handle(
        CreateCategoryCommand command,
        CancellationToken cancellationToken)
    {
        var input = command.Input;
        var slug = CategoryRules.NormalizeSlug(input.Slug);
        var checkedInput = CategoryRules.Normalize(input);

        if (await _categories.SlugInUseAsync(slug, cancellationToken))
        {
            return Result<CategoryDto>.Fail(CategoryRules.SlugTaken(slug));
        }

        var category = new Category
        {
            Id = $"cat-{Guid.NewGuid():N}",
            Slug = slug,
            Name = checkedInput.Name,
            Description = checkedInput.Description,
            IconName = checkedInput.IconName,
            ImageUrl = checkedInput.ImageUrl,
            Active = input.Active,
            SortOrder = await _categories.NextSortOrderAsync(cancellationToken)
        };

        return await _categories.TryAddAsync(category, cancellationToken)
            ? Result<CategoryDto>.Ok(CategoryRules.ToDto(category))
            : Result<CategoryDto>.Fail(CategoryRules.SlugTaken(slug));
    }
}
