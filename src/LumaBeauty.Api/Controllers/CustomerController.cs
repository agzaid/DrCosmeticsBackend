using LumaBeauty.Api.Common;
using LumaBeauty.Application.Checkout;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;
using LumaBeauty.Application.UseCases.Addresses.Commands.AddAddress;
using LumaBeauty.Application.UseCases.Addresses.Commands.DeleteAddress;
using LumaBeauty.Application.UseCases.Addresses.Queries.GetAddresses;
using LumaBeauty.Application.UseCases.Orders.Queries.GetCustomerOrders;
using LumaBeauty.Application.UseCases.Wishlist.Commands.AddWishlist;
using LumaBeauty.Application.UseCases.Wishlist.Commands.RemoveWishlist;
using LumaBeauty.Application.UseCases.Wishlist.Queries.GetWishlist;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace LumaBeauty.Api.Controllers;

/// <summary>One signed-in customer's own orders, address book and wishlist.</summary>
[Route("api/v1")]
[Tags("Customer")]
[Authorize(Policy = "Customer")]
public sealed class CustomerController : ApiControllerBase
{
    private readonly IMediator _mediator;
    private readonly ICurrentUser _currentUser;

    public CustomerController(IMediator mediator, ICurrentUser currentUser)
    {
        _mediator = mediator;
        _currentUser = currentUser;
    }

    [HttpGet("customer/orders", Name = "GetCustomerOrders")]
    public async Task<IActionResult> GetOrders(
        [FromQuery] int? page,
        [FromQuery] int? pageSize,
        CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(
            new GetCustomerOrdersQuery(_currentUser.Id!, page ?? 1, pageSize ?? 10), cancellationToken);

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

    [HttpGet("customer/addresses", Name = "GetCustomerAddresses")]
    public async Task<IActionResult> GetAddresses(CancellationToken cancellationToken)
    {
        var addresses = await _mediator.Send(new GetAddressesQuery(_currentUser.Id!), cancellationToken);
        return Ok(new { addresses });
    }

    [HttpPost("customer/addresses", Name = "AddCustomerAddress")]
    public async Task<IActionResult> AddAddress(
        [FromBody] AddressDto request,
        CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(
            new AddAddressCommand(_currentUser.Id!, request), cancellationToken);

        return result.IsSuccess
            ? StatusCode(StatusCodes.Status201Created, new { addresses = result.Value })
            : ProblemFrom(result.Error!);
    }

    [HttpDelete("customer/addresses/{id}", Name = "DeleteCustomerAddress")]
    public async Task<IActionResult> DeleteAddress([FromRoute] string id, CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(
            new DeleteAddressCommand(_currentUser.Id!, id), cancellationToken);

        return result.IsSuccess
            ? Ok(new { addresses = result.Value })
            : ProblemFrom(result.Error!);
    }

    [HttpGet("customer/wishlist", Name = "GetWishlist")]
    public async Task<IActionResult> GetWishlist(CancellationToken cancellationToken)
    {
        var productIds = await _mediator.Send(new GetWishlistQuery(_currentUser.Id!), cancellationToken);
        return Ok(new { productIds });
    }

    [HttpPut("customer/wishlist/{productId}", Name = "AddWishlistItem")]
    public async Task<IActionResult> AddWishlistItem(
        [FromRoute] string productId,
        CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(
            new AddWishlistCommand(_currentUser.Id!, productId), cancellationToken);

        return result.IsSuccess ? NoContent() : ProblemFrom(result.Error!);
    }

    [HttpDelete("customer/wishlist/{productId}", Name = "RemoveWishlistItem")]
    public async Task<IActionResult> RemoveWishlistItem(
        [FromRoute] string productId,
        CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(
            new RemoveWishlistCommand(_currentUser.Id!, productId), cancellationToken);

        return result.IsSuccess ? NoContent() : ProblemFrom(result.Error!);
    }
}
