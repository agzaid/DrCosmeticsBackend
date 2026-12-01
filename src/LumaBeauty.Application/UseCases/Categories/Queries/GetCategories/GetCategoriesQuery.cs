using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;

namespace LumaBeauty.Application.UseCases.Categories.Queries.GetCategories;

public sealed record GetCategoriesQuery(bool ActiveOnly = false) : IRequest<IReadOnlyList<CategoryDto>>;

public sealed class GetCategoriesQueryHandler : IRequestHandler<GetCategoriesQuery, IReadOnlyList<CategoryDto>>
{
    private readonly IProductReadQueries _queries;

    public GetCategoriesQueryHandler(IProductReadQueries queries)
    {
        _queries = queries;
    }

    public Task<IReadOnlyList<CategoryDto>> Handle(
        GetCategoriesQuery query,
        CancellationToken cancellationToken)
        => _queries.GetCategoriesAsync(query.ActiveOnly, cancellationToken);
}
