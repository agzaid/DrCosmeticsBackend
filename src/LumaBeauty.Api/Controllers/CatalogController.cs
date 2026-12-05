using LumaBeauty.Api.Common;
using LumaBeauty.Application.Common.Mediation;
using LumaBeauty.Application.UseCases.Banners.Queries.GetBanners;
using LumaBeauty.Application.UseCases.Brands.Queries.GetBrands;
using LumaBeauty.Application.UseCases.Categories.Queries.GetCategories;
using LumaBeauty.Application.UseCases.Products.Queries.GetProductDetails;
using LumaBeauty.Application.UseCases.Products.Queries.GetProducts;
using LumaBeauty.Application.UseCases.Settings.Queries.GetDeliverySettings;
using Microsoft.AspNetCore.Mvc;

namespace LumaBeauty.Api.Controllers;

/// <summary>
/// The storefront's read-only catalogue: the product list with its filters, one product, and the reference lists
/// the navigation and the filters are built from.
/// </summary>
[Route("api/v1")]
[Tags("Catalog")]
public sealed class CatalogController : ApiControllerBase
{
    private readonly IMediator _mediator;

    public CatalogController(IMediator mediator) => _mediator = mediator;

    [HttpGet("products", Name = "GetProducts")]
    public async Task<IActionResult> GetProducts(
        [FromQuery] string? ids,
        [FromQuery] string? category,
        [FromQuery] string? brand,
        [FromQuery] string? search,
        [FromQuery] string? skinType,
        [FromQuery] string? finish,
        [FromQuery] string? coverage,
        [FromQuery] string? shadeFamily,
        [FromQuery] bool? inStock,
        [FromQuery] decimal? minPrice,
        [FromQuery] decimal? maxPrice,
        [FromQuery] string? sort,
        [FromQuery] int? page,
        [FromQuery] int? pageSize,
        CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(
            new GetProductsQuery(
                string.IsNullOrWhiteSpace(ids)
                    ? null
                    : ids.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList(),
                category,
                brand,
                search,
                skinType,
                finish,
                coverage,
                shadeFamily,
                inStock ?? false,
                minPrice,
                maxPrice,
                string.IsNullOrWhiteSpace(sort) ? "featured" : sort,
                page ?? 1,
                pageSize ?? 24),
            cancellationToken);
        if (!result.IsSuccess)
        {
            return ProblemFrom(result.Error!);
        }

        var paged = result.Value!;
        return Ok(new
        {
            products = paged.Products,
            page = paged.Page,
            pageSize = paged.PageSize,
            total = paged.Total,
            totalPages = paged.TotalPages
        });
    }

    [HttpGet("products/{id}", Name = "GetProductDetails")]
    public async Task<IActionResult> GetProductDetails(
        [FromRoute] string id,
        CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new GetProductDetailsQuery(id), cancellationToken);
        return result.IsSuccess
            ? Ok(new { product = result.Value })
            : ProblemFrom(result.Error!);
    }

    [HttpGet("categories", Name = "GetCategories")]
    public async Task<IActionResult> GetCategories(CancellationToken cancellationToken)
    {
        var categories = await _mediator.Send(new GetCategoriesQuery(ActiveOnly: true), cancellationToken);
        return Ok(new { categories });
    }

    [HttpGet("brands", Name = "GetBrands")]
    public async Task<IActionResult> GetBrands(CancellationToken cancellationToken)
    {
        var brands = await _mediator.Send(new GetBrandsQuery(), cancellationToken);
        return Ok(new { brands });
    }

    [HttpGet("banners", Name = "GetBanners")]
    public async Task<IActionResult> GetBanners(CancellationToken cancellationToken)
    {
        var banners = await _mediator.Send(new GetBannersQuery(ActiveOnly: true), cancellationToken);
        return Ok(new { banners });
    }

    /// <summary>The delivery terms the storefront prints before a cart has been quoted. No audit fields.</summary>
    [HttpGet("settings/delivery", Name = "GetPublicDeliverySettings")]
    public async Task<IActionResult> GetDeliverySettings(CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new GetDeliverySettingsQuery(), cancellationToken);
        if (!result.IsSuccess)
        {
            return ProblemFrom(result.Error!);
        }

        var settings = result.Value!;
        return Ok(new
        {
            settings = new
            {
                settings.DeliveryFee,
                settings.FreeShippingThreshold,
                settings.ZoneFees
            }
        });
    }
}
