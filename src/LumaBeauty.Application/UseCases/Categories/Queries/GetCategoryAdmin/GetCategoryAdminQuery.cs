using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;
using LumaBeauty.Application.UseCases.Categories.Common;

namespace LumaBeauty.Application.UseCases.Categories.Queries.GetCategoryAdmin;

public sealed record GetCategoryAdminQuery(string Id) : IRequest<Result<CategoryAdminDto>>;

public sealed class GetCategoryAdminQueryHandler
    : IRequestHandler<GetCategoryAdminQuery, Result<CategoryAdminDto>>
{
    private readonly ICategoryAdminReadQueries _reads;

    public GetCategoryAdminQueryHandler(ICategoryAdminReadQueries reads)
    {
        _reads = reads;
    }

    public async Task<Result<CategoryAdminDto>> Handle(
        GetCategoryAdminQuery query,
        CancellationToken cancellationToken)
    {
        var id = query.Id;
        var category = await _reads.FindCategoryAsync((id ?? string.Empty).Trim(), cancellationToken);
        return category is null
            ? Result<CategoryAdminDto>.Fail(AppError.Of(ErrorCodes.NotFound, "Category not found"))
            : Result<CategoryAdminDto>.Ok(category);
    }
}
