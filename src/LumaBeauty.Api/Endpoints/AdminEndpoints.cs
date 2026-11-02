using LumaBeauty.Api.Common;
using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Catalog;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.Orders;

namespace LumaBeauty.Api.Endpoints;

public sealed record BannersRequest(List<BannerDto>? Banners);

public sealed record OrderStatusRequest(string? Status, string? Note);

public sealed record PaymentCollectRequest(decimal? Amount, string? Note);

public static class AdminEndpoints
{
    public static void MapAdminEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/admin").WithTags("Admin").RequireAuthorization("Admin");

        group.MapGet("/metrics", async (
            GetAdminMetricsQueryHandler handler,
            CancellationToken cancellationToken) =>
        {
            var metrics = await handler.HandleAsync(cancellationToken);
            return Results.Ok(new { metrics });
        }).WithName("GetAdminMetrics");

        group.MapGet("/orders", async (
            string? status,
            string? search,
            int? page,
            int? pageSize,
            HttpContext context,
            GetAdminOrdersQueryHandler handler,
            CancellationToken cancellationToken) =>
        {
            var result = await handler.HandleAsync(
                new AdminOrderSearchRequest
                {
                    Status = status,
                    Search = search,
                    Page = page ?? 1,
                    PageSize = pageSize ?? 20
                },
                cancellationToken);

            if (!result.IsSuccess)
            {
                return ApiResults.Problem(context, result.Error!);
            }

            var paged = result.Value!;
            return Results.Ok(new
            {
                orders = paged.Orders,
                page = paged.Page,
                pageSize = paged.PageSize,
                total = paged.Total,
                totalPages = paged.TotalPages
            });
        }).WithName("GetAdminOrders");

        group.MapPatch("/orders/{id}/status", async (
            string id,
            OrderStatusRequest request,
            HttpContext context,
            ICurrentUser currentUser,
            ChangeOrderStatusCommandHandler handler,
            CancellationToken cancellationToken) =>
        {
            var result = await handler.HandleAsync(
                id, request.Status, request.Note, currentUser.Id ?? "admin", cancellationToken);

            return result.IsSuccess
                ? Results.Ok(new { order = result.Value })
                : ApiResults.Problem(context, result.Error!);
        }).WithName("ChangeOrderStatus");

        group.MapPost("/orders/{id}/payment/collect", async (
            string id,
            PaymentCollectRequest request,
            HttpContext context,
            ICurrentUser currentUser,
            CollectPaymentCommandHandler handler,
            CancellationToken cancellationToken) =>
        {
            var result = await handler.HandleAsync(
                id, request.Amount, request.Note, currentUser.Id ?? "admin", cancellationToken);

            return result.IsSuccess
                ? Results.Ok(new { order = result.Value })
                : ApiResults.Problem(context, result.Error!);
        }).WithName("CollectPayment");

        group.MapGet("/products", async (
            string? status,
            string? search,
            string? category,
            string? brand,
            string? sort,
            int? page,
            int? pageSize,
            HttpContext context,
            GetAdminProductsQueryHandler handler,
            CancellationToken cancellationToken) =>
        {
            var request = new ProductSearchRequest
            {
                Status = string.IsNullOrWhiteSpace(status) ? "all" : status,
                IncludeVersions = true,
                Search = search,
                Category = category,
                Brand = brand,
                Sort = string.IsNullOrWhiteSpace(sort) ? "newest" : sort,
                Page = page ?? 1,
                PageSize = pageSize ?? 24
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
        }).WithName("GetAdminProducts");

        group.MapGet("/products/{id}", async (
            string id,
            HttpContext context,
            GetProductDetailsQueryHandler handler,
            CancellationToken cancellationToken) =>
        {
            var result = await handler.HandleAsync(id, includeArchived: true, cancellationToken);
            return result.IsSuccess
                ? Results.Ok(new { product = result.Value })
                : ApiResults.Problem(context, result.Error!);
        }).WithName("GetAdminProduct");

        group.MapPost("/products", async (
            ProductWriteDto request,
            HttpContext context,
            CreateProductCommandHandler handler,
            CancellationToken cancellationToken) =>
        {
            var result = await handler.HandleAsync(request, cancellationToken);
            return result.IsSuccess
                ? Results.Json(new { product = result.Value }, statusCode: StatusCodes.Status201Created)
                : ApiResults.Problem(context, result.Error!);
        }).WithName("CreateProduct");

        group.MapPut("/products/{id}", async (
            string id,
            ProductWriteDto request,
            HttpContext context,
            UpdateProductCommandHandler handler,
            CancellationToken cancellationToken) =>
        {
            var result = await handler.HandleAsync(id, request, cancellationToken);
            return result.IsSuccess
                ? Results.Ok(new { product = result.Value })
                : ApiResults.Problem(context, result.Error!);
        }).WithName("UpdateProduct");

        group.MapDelete("/products/{id}", async (
            string id,
            HttpContext context,
            ArchiveProductCommandHandler handler,
            CancellationToken cancellationToken) =>
        {
            var result = await handler.HandleAsync(id, cancellationToken);
            return result.IsSuccess
                ? Results.Ok(new { product = result.Value })
                : ApiResults.Problem(context, result.Error!);
        }).WithName("ArchiveProduct");

        group.MapPost("/inventory/adjust", async (
            InventoryAdjustRequest request,
            HttpContext context,
            ICurrentUser currentUser,
            AdjustInventoryCommandHandler handler,
            CancellationToken cancellationToken) =>
        {
            var result = await handler.HandleAsync(
                request, currentUser.Id ?? "admin", cancellationToken);

            return result.IsSuccess
                ? Results.Ok(new { product = result.Value })
                : ApiResults.Problem(context, result.Error!);
        }).WithName("AdjustInventory");

        group.MapGet("/discounts", async (
            GetDiscountsQueryHandler handler,
            CancellationToken cancellationToken) =>
        {
            var discounts = await handler.HandleAsync(cancellationToken);
            return Results.Ok(new { discounts });
        }).WithName("GetDiscounts");

        group.MapPost("/discounts", async (
            DiscountWriteDto request,
            HttpContext context,
            CreateDiscountCommandHandler handler,
            CancellationToken cancellationToken) =>
        {
            var result = await handler.HandleAsync(request, cancellationToken);
            return result.IsSuccess
                ? Results.Json(new { discount = result.Value }, statusCode: StatusCodes.Status201Created)
                : ApiResults.Problem(context, result.Error!);
        }).WithName("CreateDiscount");

        group.MapDelete("/discounts/{code}", async (
            string code,
            HttpContext context,
            ArchiveDiscountCommandHandler handler,
            CancellationToken cancellationToken) =>
        {
            var result = await handler.HandleAsync(code, cancellationToken);
            return result.IsSuccess
                ? Results.Ok(new { discount = result.Value })
                : ApiResults.Problem(context, result.Error!);
        }).WithName("ArchiveDiscount");

        group.MapGet("/banners", async (
            GetReferenceDataQueryHandler handler,
            CancellationToken cancellationToken) =>
        {
            var banners = await handler.GetBannersAsync(activeOnly: false, cancellationToken);
            return Results.Ok(new { banners });
        }).WithName("GetAdminBanners");

        group.MapPut("/banners", async (
            BannersRequest request,
            HttpContext context,
            SaveBannersCommandHandler handler,
            CancellationToken cancellationToken) =>
        {
            var result = await handler.HandleAsync(request.Banners ?? new List<BannerDto>(), cancellationToken);
            return result.IsSuccess
                ? Results.Ok(new { banners = result.Value })
                : ApiResults.Problem(context, result.Error!);
        }).WithName("SaveBanners");

        group.MapPost("/images", async (
            HttpContext context,
            UploadImageCommandHandler handler,
            CancellationToken cancellationToken) =>
        {
            if (!context.Request.HasFormContentType)
            {
                return ApiResults.Problem(context, AppError.Validation(
                    new Dictionary<string, string[]> { ["file"] = new[] { "Upload a JPEG, PNG or WebP image" } },
                    "Upload a JPEG, PNG or WebP image"));
            }

            var form = await context.Request.ReadFormAsync(cancellationToken);
            var file = form.Files.FirstOrDefault();
            if (file is null || file.Length == 0)
            {
                return ApiResults.Problem(context, AppError.Validation(
                    new Dictionary<string, string[]> { ["file"] = new[] { "Choose an image to upload" } },
                    "Choose an image to upload"));
            }

            await using var stream = file.OpenReadStream();
            var result = await handler.HandleAsync(stream, file.ContentType, cancellationToken);

            return result.IsSuccess
                ? Results.Json(new { url = result.Value!.Url }, statusCode: StatusCodes.Status201Created)
                : ApiResults.Problem(context, result.Error!);
        }).WithName("UploadImage");
    }
}
