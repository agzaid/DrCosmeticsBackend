using LumaBeauty.Api.Common;
using LumaBeauty.Application.Catalog;
using LumaBeauty.Application.Common;

namespace LumaBeauty.Api.Endpoints;

public static class CatalogEndpoints
{
    public static void MapCatalogEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1").WithTags("Catalog");

        group.MapGet("/products", async (
            string? ids,
            string? category,
            string? brand,
            string? search,
            string? skinType,
            string? finish,
            string? coverage,
            string? shadeFamily,
            bool? inStock,
            decimal? minPrice,
            decimal? maxPrice,
            string? sort,
            int? page,
            int? pageSize,
            HttpContext context,
            GetProductsQueryHandler handler,
            CancellationToken cancellationToken) =>
        {
            var request = new ProductSearchRequest
            {
                Ids = string.IsNullOrWhiteSpace(ids)
                    ? null
                    : ids.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList(),
                Category = category,
                Brand = brand,
                Search = search,
                SkinType = skinType,
                Finish = finish,
                Coverage = coverage,
                ShadeFamily = shadeFamily,
                InStockOnly = inStock ?? false,
                MinPrice = minPrice,
                MaxPrice = maxPrice,
                Sort = string.IsNullOrWhiteSpace(sort) ? "featured" : sort,
                Page = page ?? 1,
                PageSize = pageSize ?? 24,
                Status = "published"
            };

            var result = await handler.HandleAsync(request, cancellationToken);
            if (!result.IsSuccess)
            {
                return ApiResults.Problem(context, result.Error!);
            }

            var paged = result.Value!;
            return Results.Ok(new
            {
                products = paged.Products,
                page = paged.Page,
                pageSize = paged.PageSize,
                total = paged.Total,
                totalPages = paged.TotalPages
            });
        }).WithName("GetProducts");

        group.MapGet("/products/{id}", async (
            string id,
            HttpContext context,
            GetProductDetailsQueryHandler handler,
            CancellationToken cancellationToken) =>
        {
            var result = await handler.HandleAsync(id, includeArchived: false, cancellationToken);
            return result.IsSuccess
                ? Results.Ok(new { product = result.Value })
                : ApiResults.Problem(context, result.Error!);
        }).WithName("GetProductDetails");

        group.MapGet("/categories", async (
            GetReferenceDataQueryHandler handler,
            CancellationToken cancellationToken) =>
        {
            var categories = await handler.GetCategoriesAsync(cancellationToken);
            return Results.Ok(new { categories });
        }).WithName("GetCategories");

        group.MapGet("/brands", async (
            GetReferenceDataQueryHandler handler,
            CancellationToken cancellationToken) =>
        {
            var brands = await handler.GetBrandsAsync(cancellationToken);
            return Results.Ok(new { brands });
        }).WithName("GetBrands");

        group.MapGet("/banners", async (
            GetReferenceDataQueryHandler handler,
            CancellationToken cancellationToken) =>
        {
            var banners = await handler.GetBannersAsync(activeOnly: true, cancellationToken);
            return Results.Ok(new { banners });
        }).WithName("GetBanners");
    }
}
