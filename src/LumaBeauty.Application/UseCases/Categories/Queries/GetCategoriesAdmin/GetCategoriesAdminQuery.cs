using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Common.Mediation;

namespace LumaBeauty.Application.UseCases.Categories.Queries.GetCategoriesAdmin;

public sealed record GetCategoriesAdminQuery : IRequest<IReadOnlyList<CategoryAdminDto>>;

public sealed class GetCategoriesAdminQueryHandler
    : IRequestHandler<GetCategoriesAdminQuery, IReadOnlyList<CategoryAdminDto>>
{
    private readonly ICategoryAdminReadQueries _reads;

    public GetCategoriesAdminQueryHandler(ICategoryAdminReadQueries reads)
    {
        _reads = reads;
    }

    public Task<IReadOnlyList<CategoryAdminDto>> Handle(
        GetCategoriesAdminQuery query,
        CancellationToken cancellationToken)
        => _reads.GetCategoriesAsync(cancellationToken);
}
