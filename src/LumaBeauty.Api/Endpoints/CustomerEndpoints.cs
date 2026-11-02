using LumaBeauty.Api.Common;
using LumaBeauty.Application.Checkout;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.Customers;

namespace LumaBeauty.Api.Endpoints;

public static class CustomerEndpoints
{
    public static void MapCustomerEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1").WithTags("Customer").RequireAuthorization("Customer");

        group.MapGet("/customer/orders", async (
            int? page,
            int? pageSize,
            HttpContext context,
            ICurrentUser currentUser,
            GetCustomerOrdersQueryHandler handler,
            CancellationToken cancellationToken) =>
        {
            var result = await handler.HandleAsync(
                currentUser.Id!, page ?? 1, pageSize ?? 10, cancellationToken);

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
        }).WithName("GetCustomerOrders");

        group.MapGet("/customer/addresses", async (
            ICurrentUser currentUser,
            GetAddressesQueryHandler handler,
            CancellationToken cancellationToken) =>
        {
            var addresses = await handler.HandleAsync(currentUser.Id!, cancellationToken);
            return Results.Ok(new { addresses });
        }).WithName("GetCustomerAddresses");

        group.MapPost("/customer/addresses", async (
            AddressDto request,
            HttpContext context,
            ICurrentUser currentUser,
            AddAddressCommandHandler handler,
            CancellationToken cancellationToken) =>
        {
            var result = await handler.HandleAsync(currentUser.Id!, request, cancellationToken);
            return result.IsSuccess
                ? Results.Json(new { addresses = result.Value }, statusCode: StatusCodes.Status201Created)
                : ApiResults.Problem(context, result.Error!);
        }).WithName("AddCustomerAddress");

        group.MapDelete("/customer/addresses/{id}", async (
            string id,
            HttpContext context,
            ICurrentUser currentUser,
            DeleteAddressCommandHandler handler,
            CancellationToken cancellationToken) =>
        {
            var result = await handler.HandleAsync(currentUser.Id!, id, cancellationToken);
            return result.IsSuccess
                ? Results.Ok(new { addresses = result.Value })
                : ApiResults.Problem(context, result.Error!);
        }).WithName("DeleteCustomerAddress");

        group.MapGet("/customer/wishlist", async (
            ICurrentUser currentUser,
            GetWishlistQueryHandler handler,
            CancellationToken cancellationToken) =>
        {
            var productIds = await handler.HandleAsync(currentUser.Id!, cancellationToken);
            return Results.Ok(new { productIds });
        }).WithName("GetWishlist");

        group.MapPut("/customer/wishlist/{productId}", async (
            string productId,
            HttpContext context,
            ICurrentUser currentUser,
            AddWishlistCommandHandler handler,
            CancellationToken cancellationToken) =>
        {
            var result = await handler.HandleAsync(currentUser.Id!, productId, cancellationToken);
            return result.IsSuccess ? Results.NoContent() : ApiResults.Problem(context, result.Error!);
        }).WithName("AddWishlistItem");

        group.MapDelete("/customer/wishlist/{productId}", async (
            string productId,
            HttpContext context,
            ICurrentUser currentUser,
            RemoveWishlistCommandHandler handler,
            CancellationToken cancellationToken) =>
        {
            var result = await handler.HandleAsync(currentUser.Id!, productId, cancellationToken);
            return result.IsSuccess ? Results.NoContent() : ApiResults.Problem(context, result.Error!);
        }).WithName("RemoveWishlistItem");
    }
}
