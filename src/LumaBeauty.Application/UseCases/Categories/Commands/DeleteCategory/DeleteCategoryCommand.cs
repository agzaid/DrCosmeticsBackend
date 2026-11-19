using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;
using LumaBeauty.Application.UseCases.Categories.Common;

namespace LumaBeauty.Application.UseCases.Categories.Commands.DeleteCategory;

public sealed record DeleteCategoryCommand(string Id) : IRequest<Result<CategoryAdminDto>>;

/// <summary>
/// Deletes a category nobody uses. A category with products (published or archived) is refused with the number of
/// products in the way: deleting it would orphan them, and the database would refuse it as well.
/// </summary>
public sealed class DeleteCategoryCommandHandler
    : IRequestHandler<DeleteCategoryCommand, Result<CategoryAdminDto>>
{
    public const string InUseCode = "CategoryInUse";

    private readonly ICategoryRepository _categories;
    private readonly ICategoryAdminReadQueries _reads;

    public DeleteCategoryCommandHandler(ICategoryRepository categories, ICategoryAdminReadQueries reads)
    {
        _categories = categories;
        _reads = reads;
    }

    public async Task<Result<CategoryAdminDto>> Handle(
        DeleteCategoryCommand command,
        CancellationToken cancellationToken)
    {
        var id = command.Id;
        var category = await _reads.FindCategoryAsync((id ?? string.Empty).Trim(), cancellationToken);
        if (category is null)
        {
            return Result<CategoryAdminDto>.Fail(AppError.Of(ErrorCodes.NotFound, "Category not found"));
        }

        var outcome = await _categories.TryDeleteAsync(category.Id, cancellationToken);
        switch (outcome)
        {
            case ReferenceDeleteOutcome.Deleted:
                return Result<CategoryAdminDto>.Ok(category);
            case ReferenceDeleteOutcome.NotFound:
                return Result<CategoryAdminDto>.Fail(AppError.Of(ErrorCodes.NotFound, "Category not found"));
            default:
                var count = (await _reads.FindCategoryAsync(category.Id, cancellationToken))?.ProductCount
                    ?? category.ProductCount;
                return Result<CategoryAdminDto>.Fail(AppError.Of(
                    InUseCode,
                    $"Category \"{category.Name.En}\" cannot be deleted: {count} product{(count == 1 ? " is" : "s are")} in it. "
                    + "Move those products to another category first."));
        }
    }
}
