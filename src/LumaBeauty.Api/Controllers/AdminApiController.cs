using LumaBeauty.Api.Common;
using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;
using LumaBeauty.Application.UseCases.Banners.Commands.SaveBanners;
using LumaBeauty.Application.UseCases.Banners.Queries.GetBanners;
using LumaBeauty.Application.UseCases.Brands.Commands.CreateBrand;
using LumaBeauty.Application.UseCases.Brands.Commands.DeleteBrand;
using LumaBeauty.Application.UseCases.Brands.Commands.UpdateBrand;
using LumaBeauty.Application.UseCases.Brands.Queries.GetBrandsAdmin;
using LumaBeauty.Application.UseCases.Categories.Queries.GetCategories;
using LumaBeauty.Application.UseCases.Dashboard.Queries.GetAdminMetrics;
using LumaBeauty.Application.UseCases.Discounts.Commands.ArchiveDiscount;
using LumaBeauty.Application.UseCases.Discounts.Commands.CreateDiscount;
using LumaBeauty.Application.UseCases.Discounts.Queries.GetDiscounts;
using LumaBeauty.Application.UseCases.Orders.Commands.ChangeOrderStatus;
using LumaBeauty.Application.UseCases.Orders.Commands.CollectPayment;
using LumaBeauty.Application.UseCases.Orders.Commands.IssueInvoice;
using LumaBeauty.Application.UseCases.Orders.Queries.GetAdminOrders;
using LumaBeauty.Application.UseCases.Products.Commands.ArchiveProduct;
using LumaBeauty.Application.UseCases.Products.Commands.CreateProduct;
using LumaBeauty.Application.UseCases.Products.Commands.UpdateProduct;
using LumaBeauty.Application.UseCases.Products.Queries.GetAdminProducts;
using LumaBeauty.Application.UseCases.Products.Queries.GetProductDetails;
using LumaBeauty.Application.UseCases.Settings.Commands.UpdateDeliverySettings;
using LumaBeauty.Application.UseCases.Settings.Queries.GetDeliverySettings;
using LumaBeauty.Application.UseCases.Stock.Commands.AdjustInventory;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace LumaBeauty.Api.Controllers;

public sealed record BannersRequest(List<BannerDto>? Banners);

public sealed record OrderStatusRequest(string? Status, string? Note);

public sealed record PaymentCollectRequest(decimal? Amount, string? Note);

public sealed record DeliveryZoneFeeRequest(string? Governorate, decimal? Fee);

public sealed record DeliverySettingsRequest(
    decimal? DeliveryFee,
    decimal? FreeShippingThreshold,
    List<DeliveryZoneFeeRequest>? ZoneFees);

/// <summary>
/// The JSON surface the storefront's administration client uses. The same use cases back the server-rendered
/// pages under /admin, so both surfaces answer from one implementation.
/// </summary>
[Route("api/v1/admin")]
[Tags("Admin")]
[Authorize(Policy = "Admin")]
public sealed class AdminApiController : ApiControllerBase
{
    private readonly IMediator _mediator;
    private readonly ICurrentUser _currentUser;

    public AdminApiController(IMediator mediator, ICurrentUser currentUser)
    {
        _mediator = mediator;
        _currentUser = currentUser;
    }

    [HttpGet("metrics", Name = "GetAdminMetrics")]
    public async Task<IActionResult> GetMetrics(CancellationToken cancellationToken)
    {
        var metrics = await _mediator.Send(new GetAdminMetricsQuery(), cancellationToken);
        return Ok(new { metrics });
    }

    [HttpGet("brands", Name = "GetAdminBrands")]
    public async Task<IActionResult> GetBrands(CancellationToken cancellationToken)
    {
        var brands = await _mediator.Send(new GetBrandsAdminQuery(), cancellationToken);
        return Ok(new { brands });
    }

    /// <summary>Every category, hidden ones included: the storefront endpoint lists only the active ones.</summary>
    [HttpGet("categories", Name = "GetAdminCategories")]
    public async Task<IActionResult> GetCategories(CancellationToken cancellationToken)
    {
        var categories = await _mediator.Send(new GetCategoriesQuery(), cancellationToken);
        return Ok(new { categories });
    }

    [HttpPost("brands", Name = "CreateBrand")]
    public async Task<IActionResult> CreateBrand(
        [FromBody] BrandWriteDto request,
        CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new CreateBrandCommand(request), cancellationToken);
        return result.IsSuccess
            ? StatusCode(StatusCodes.Status201Created, new { brand = result.Value })
            : ProblemFrom(result.Error!);
    }

    [HttpPut("brands/{id}", Name = "UpdateBrand")]
    public async Task<IActionResult> UpdateBrand(
        [FromRoute] string id,
        [FromBody] BrandWriteDto request,
        CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new UpdateBrandCommand(id, request), cancellationToken);
        return result.IsSuccess
            ? Ok(new { brand = result.Value })
            : ProblemFrom(result.Error!);
    }

    [HttpDelete("brands/{id}", Name = "DeleteBrand")]
    public async Task<IActionResult> DeleteBrand([FromRoute] string id, CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new DeleteBrandCommand(id), cancellationToken);
        return result.IsSuccess
            ? Ok(new { brand = result.Value })
            : ProblemFrom(result.Error!);
    }

    [HttpGet("orders", Name = "GetAdminOrders")]
    public async Task<IActionResult> GetOrders(
        [FromQuery] string? status,
        [FromQuery] string? search,
        [FromQuery] int? page,
        [FromQuery] int? pageSize,
        CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(
            new GetAdminOrdersQuery(status, search, page ?? 1, pageSize ?? 20),
            cancellationToken);
        if (!result.IsSuccess)
        {
            return ProblemFrom(result.Error!);
        }

        var paged = result.Value!;
        return Ok(new
        {
            orders = paged.Orders,
            page = paged.Page,
            pageSize = paged.PageSize,
            total = paged.Total,
            totalPages = paged.TotalPages
        });
    }

    [HttpPatch("orders/{id}/status", Name = "ChangeOrderStatus")]
    public async Task<IActionResult> ChangeOrderStatus(
        [FromRoute] string id,
        [FromBody] OrderStatusRequest request,
        CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(
            new ChangeOrderStatusCommand(id, request.Status, request.Note, _currentUser.Id ?? "admin"),
            cancellationToken);

        return result.IsSuccess
            ? Ok(new { order = result.Value })
            : ProblemFrom(result.Error!);
    }

    [HttpPost("orders/{id}/payment/collect", Name = "CollectPayment")]
    public async Task<IActionResult> CollectPayment(
        [FromRoute] string id,
        [FromBody] PaymentCollectRequest request,
        CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(
            new CollectPaymentCommand(id, request.Amount, request.Note, _currentUser.Id ?? "admin"),
            cancellationToken);

        return result.IsSuccess
            ? Ok(new { order = result.Value })
            : ProblemFrom(result.Error!);
    }

    [HttpPost("orders/{id}/invoice", Name = "IssueAdminOrderInvoice")]
    public async Task<IActionResult> IssueInvoice([FromRoute] string id, CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new IssueInvoiceCommand(id, true, null, null), cancellationToken);
        return result.IsSuccess
            ? Ok(new { order = result.Value })
            : ProblemFrom(result.Error!);
    }

    [HttpGet("products", Name = "GetAdminProducts")]
    public async Task<IActionResult> GetProducts(
        [FromQuery] string? status,
        [FromQuery] string? search,
        [FromQuery] string? category,
        [FromQuery] string? brand,
        [FromQuery] string? sort,
        [FromQuery] int? page,
        [FromQuery] int? pageSize,
        CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(
            new GetAdminProductsQuery(
                string.IsNullOrWhiteSpace(status) ? "all" : status,
                search,
                category,
                brand,
                string.IsNullOrWhiteSpace(sort) ? "newest" : sort,
                page ?? 1,
                pageSize ?? 24,
                IncludeVersions: true),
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

    [HttpGet("products/{id}", Name = "GetAdminProduct")]
    public async Task<IActionResult> GetProduct([FromRoute] string id, CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(
            new GetProductDetailsQuery(id, IncludeArchived: true), cancellationToken);

        return result.IsSuccess
            ? Ok(new { product = result.Value })
            : ProblemFrom(result.Error!);
    }

    [HttpPost("products", Name = "CreateProduct")]
    public async Task<IActionResult> CreateProduct(
        [FromBody] ProductWriteDto request,
        CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new CreateProductCommand(request), cancellationToken);
        return result.IsSuccess
            ? StatusCode(StatusCodes.Status201Created, new { product = result.Value })
            : ProblemFrom(result.Error!);
    }

    [HttpPut("products/{id}", Name = "UpdateProduct")]
    public async Task<IActionResult> UpdateProduct(
        [FromRoute] string id,
        [FromBody] ProductWriteDto request,
        CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new UpdateProductCommand(id, request), cancellationToken);
        return result.IsSuccess
            ? Ok(new { product = result.Value })
            : ProblemFrom(result.Error!);
    }

    [HttpDelete("products/{id}", Name = "ArchiveProduct")]
    public async Task<IActionResult> ArchiveProduct([FromRoute] string id, CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new ArchiveProductCommand(id), cancellationToken);
        return result.IsSuccess
            ? Ok(new { product = result.Value })
            : ProblemFrom(result.Error!);
    }

    [HttpPost("inventory/adjust", Name = "AdjustInventory")]
    public async Task<IActionResult> AdjustInventory(
        [FromBody] InventoryAdjustRequest request,
        CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(
            new AdjustInventoryCommand(request, _currentUser.Id ?? "admin"), cancellationToken);

        return result.IsSuccess
            ? Ok(new { product = result.Value })
            : ProblemFrom(result.Error!);
    }

    [HttpGet("settings/delivery", Name = "GetAdminDeliverySettings")]
    public async Task<IActionResult> GetDeliverySettings(CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new GetDeliverySettingsQuery(), cancellationToken);
        return result.IsSuccess
            ? Ok(new { settings = result.Value })
            : ProblemFrom(result.Error!);
    }

    [HttpPut("settings/delivery", Name = "UpdateDeliverySettings")]
    public async Task<IActionResult> UpdateDeliverySettings(
        [FromBody] DeliverySettingsRequest request,
        CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(
            new UpdateDeliverySettingsCommand(
                request.DeliveryFee,
                request.FreeShippingThreshold,
                request.ZoneFees?.Select(zone => new DeliveryZoneFeeInput(zone.Governorate, zone.Fee)).ToList(),
                _currentUser.Id ?? "admin"),
            cancellationToken);

        return result.IsSuccess
            ? Ok(new { settings = result.Value })
            : ProblemFrom(result.Error!);
    }

    [HttpGet("discounts", Name = "GetDiscounts")]
    public async Task<IActionResult> GetDiscounts(CancellationToken cancellationToken)
    {
        var discounts = await _mediator.Send(new GetDiscountsQuery(), cancellationToken);
        return Ok(new { discounts });
    }

    [HttpPost("discounts", Name = "CreateDiscount")]
    public async Task<IActionResult> CreateDiscount(
        [FromBody] DiscountWriteDto request,
        CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new CreateDiscountCommand(request), cancellationToken);
        return result.IsSuccess
            ? StatusCode(StatusCodes.Status201Created, new { discount = result.Value })
            : ProblemFrom(result.Error!);
    }

    [HttpDelete("discounts/{code}", Name = "ArchiveDiscount")]
    public async Task<IActionResult> ArchiveDiscount(
        [FromRoute] string code,
        CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new ArchiveDiscountCommand(code), cancellationToken);
        return result.IsSuccess
            ? Ok(new { discount = result.Value })
            : ProblemFrom(result.Error!);
    }

    [HttpGet("banners", Name = "GetAdminBanners")]
    public async Task<IActionResult> GetBanners(CancellationToken cancellationToken)
    {
        var banners = await _mediator.Send(new GetBannersQuery(ActiveOnly: false), cancellationToken);
        return Ok(new { banners });
    }

    [HttpPut("banners", Name = "SaveBanners")]
    public async Task<IActionResult> SaveBanners(
        [FromBody] BannersRequest request,
        CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(
            new SaveBannersCommand(request.Banners ?? new List<BannerDto>()), cancellationToken);

        return result.IsSuccess
            ? Ok(new { banners = result.Value })
            : ProblemFrom(result.Error!);
    }
}
