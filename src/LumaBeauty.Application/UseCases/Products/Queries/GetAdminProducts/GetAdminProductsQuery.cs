using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;

namespace LumaBeauty.Application.UseCases.Products.Queries.GetAdminProducts;

public sealed record GetAdminProductsQuery(
    string Status,
    string? Search,
    string? Category,
    string? Brand,
    string Sort,
    int Page,
    int PageSize,
    bool IncludeVersions = false) : IRequest<Result<PagedProductsDto>>;

public sealed class GetAdminProductsQueryHandler
    : IRequestHandler<GetAdminProductsQuery, Result<PagedProductsDto>>
{
    private readonly IProductReadQueries _reads;

    public GetAdminProductsQueryHandler(IProductReadQueries reads)
    {
        _reads = reads;
    }

    public async Task<Result<PagedProductsDto>> Handle(
        GetAdminProductsQuery query,
        CancellationToken cancellationToken)
    {
        if (query.Page < 1 || query.PageSize is < 1 or > 60)
        {
            return Result<PagedProductsDto>.Fail(
                AppError.Of(ErrorCodes.InvalidPaging, "page must be >= 1 and pageSize between 1 and 60."));
        }

        var request = new ProductSearchRequest
        {
            Status = query.Status,
            Search = query.Search,
            Category = query.Category,
            Brand = query.Brand,
            Sort = query.Sort,
            Page = query.Page,
            PageSize = query.PageSize,
            IncludeVersions = query.IncludeVersions
        };

        var page = await _reads.SearchAsync(request, cancellationToken);
        return Result<PagedProductsDto>.Ok(page);
    }
}
