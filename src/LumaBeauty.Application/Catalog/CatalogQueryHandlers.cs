using LumaBeauty.Application.Common;

namespace LumaBeauty.Application.Catalog;

public sealed class GetProductsQueryHandler
{
    private static readonly HashSet<string> AllowedSorts = new(StringComparer.Ordinal)
    {
        "featured", "priceAsc", "priceDesc", "newest", "bestSellers"
    };

    private readonly IProductReadQueries _queries;

    public GetProductsQueryHandler(IProductReadQueries queries) => _queries = queries;

    public async Task<Result<PagedProductsDto>> HandleAsync(ProductSearchRequest request, CancellationToken cancellationToken = default)
    {
        if (!AllowedSorts.Contains(request.Sort))
        {
            return Result<PagedProductsDto>.Fail(
                AppError.Of(ErrorCodes.InvalidSort, $"Unknown sort '{request.Sort}'."));
        }

        if (request.Page < 1 || request.PageSize is < 1 or > 60)
        {
            return Result<PagedProductsDto>.Fail(
                AppError.Of(ErrorCodes.InvalidPaging, "page must be >= 1 and pageSize between 1 and 60."));
        }

        var page = await _queries.SearchAsync(request, cancellationToken);
        return Result<PagedProductsDto>.Ok(page);
    }
}

public sealed class GetProductDetailsQueryHandler
{
    private readonly IProductReadQueries _queries;

    public GetProductDetailsQueryHandler(IProductReadQueries queries) => _queries = queries;

    public async Task<Result<ProductDto>> HandleAsync(
        string productId, bool includeArchived = false, CancellationToken cancellationToken = default)
    {
        var product = await _queries.GetDetailAsync(productId, includeArchived, cancellationToken);
        return product is null
            ? Result<ProductDto>.Fail(AppError.Of(ErrorCodes.NotFound, "The requested resource was not found."))
            : Result<ProductDto>.Ok(product);
    }
}

public sealed class GetReferenceDataQueryHandler
{
    private readonly IProductReadQueries _queries;

    public GetReferenceDataQueryHandler(IProductReadQueries queries) => _queries = queries;

    public Task<IReadOnlyList<CategoryDto>> GetCategoriesAsync(CancellationToken cancellationToken = default) =>
        _queries.GetCategoriesAsync(cancellationToken);

    public Task<IReadOnlyList<BrandDto>> GetBrandsAsync(CancellationToken cancellationToken = default) =>
        _queries.GetBrandsAsync(cancellationToken);

    public Task<IReadOnlyList<BannerDto>> GetBannersAsync(bool activeOnly, CancellationToken cancellationToken = default) =>
        _queries.GetBannersAsync(activeOnly, cancellationToken);
}
