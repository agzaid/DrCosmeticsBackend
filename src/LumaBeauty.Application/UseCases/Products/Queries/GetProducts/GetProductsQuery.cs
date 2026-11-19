using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;

namespace LumaBeauty.Application.UseCases.Products.Queries.GetProducts;

public sealed record GetProductsQuery(
    List<string>? Ids,
    string? Category,
    string? Brand,
    string? Search,
    string? SkinType,
    string? Finish,
    string? Coverage,
    string? ShadeFamily,
    bool InStockOnly,
    decimal? MinPrice,
    decimal? MaxPrice,
    string Sort = "featured",
    int Page = 1,
    int PageSize = 24) : IRequest<Result<PagedProductsDto>>;

public sealed class GetProductsQueryHandler
    : IRequestHandler<GetProductsQuery, Result<PagedProductsDto>>
{
    private static readonly HashSet<string> AllowedSorts = new(StringComparer.Ordinal)
    {
        "featured", "priceAsc", "priceDesc", "newest", "bestSellers"
    };

    private readonly IProductReadQueries _queries;

    public GetProductsQueryHandler(IProductReadQueries queries)
    {
        _queries = queries;
    }

    public async Task<Result<PagedProductsDto>> Handle(
        GetProductsQuery query,
        CancellationToken cancellationToken)
    {
        if (!AllowedSorts.Contains(query.Sort))
        {
            return Result<PagedProductsDto>.Fail(
                AppError.Of(ErrorCodes.InvalidSort, $"Unknown sort '{query.Sort}'."));
        }

        if (query.Page < 1 || query.PageSize is < 1 or > 60)
        {
            return Result<PagedProductsDto>.Fail(
                AppError.Of(ErrorCodes.InvalidPaging, "page must be >= 1 and pageSize between 1 and 60."));
        }

        // The storefront may only ever read published products.
        var request = new ProductSearchRequest
        {
            Ids = query.Ids,
            Category = query.Category,
            Brand = query.Brand,
            Search = query.Search,
            SkinType = query.SkinType,
            Finish = query.Finish,
            Coverage = query.Coverage,
            ShadeFamily = query.ShadeFamily,
            InStockOnly = query.InStockOnly,
            MinPrice = query.MinPrice,
            MaxPrice = query.MaxPrice,
            Sort = query.Sort,
            Page = query.Page,
            PageSize = query.PageSize,
            Status = "published"
        };

        var page = await _queries.SearchAsync(request, cancellationToken);
        return Result<PagedProductsDto>.Ok(page);
    }
}
