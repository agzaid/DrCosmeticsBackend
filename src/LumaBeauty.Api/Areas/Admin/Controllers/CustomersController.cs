using LumaBeauty.Api.Areas.Admin.Infrastructure;
using LumaBeauty.Api.Areas.Admin.Models.Customers;
using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Common;
using Microsoft.AspNetCore.Mvc;

namespace LumaBeauty.Api.Areas.Admin.Controllers;

/// <summary>
/// The store's customers: a searchable list, a detail page with orders and addresses, and blocking. Blocking is the
/// only change this page makes; it never edits a customer's data and never touches administrator accounts.
/// </summary>
[AdminNav("Customers", "people", 310, Group = "Sales")]
public sealed class CustomersController : AdminControllerBase
{
    private const int RecentOrders = 20;

    private readonly ListCustomersQueryHandler _list;
    private readonly GetCustomerDetailsQueryHandler _details;
    private readonly BlockCustomerCommandHandler _block;
    private readonly UnblockCustomerCommandHandler _unblock;

    public CustomersController(
        ListCustomersQueryHandler list,
        GetCustomerDetailsQueryHandler details,
        BlockCustomerCommandHandler block,
        UnblockCustomerCommandHandler unblock)
    {
        _list = list;
        _details = details;
        _block = block;
        _unblock = unblock;
    }

    [HttpGet]
    public async Task<IActionResult> Index(string? q, string? state, int page = 1, CancellationToken cancellationToken = default)
    {
        var result = await _list.HandleAsync(q, state, page, cancellationToken);
        return View(new CustomerIndexModel(result, string.IsNullOrWhiteSpace(q) ? null : q.Trim(), CustomerStateFilter.Normalize(state)));
    }

    [HttpGet]
    public async Task<IActionResult> Details(string id, CancellationToken cancellationToken)
    {
        var result = await _details.HandleAsync(id, RecentOrders, cancellationToken);
        return result.IsSuccess ? View(result.Value!) : NotFound();
    }

    [HttpPost]
    public async Task<IActionResult> Block(string id, CancellationToken cancellationToken)
    {
        var result = await _block.HandleAsync(id, cancellationToken);
        return Respond(result, id, c => $"{DisplayName(c)} is blocked. Their sessions ended and they cannot sign in.");
    }

    [HttpPost]
    public async Task<IActionResult> Unblock(string id, CancellationToken cancellationToken)
    {
        var result = await _unblock.HandleAsync(id, cancellationToken);
        return Respond(result, id, c => $"{DisplayName(c)} is unblocked and can sign in again.");
    }

    private IActionResult Respond(Result<CustomerIdentityDto> result, string id, Func<CustomerIdentityDto, string> success)
    {
        if (result.IsSuccess)
        {
            Flash(FlashLevel.Success, success(result.Value!));
        }
        else if (result.Error!.Code == ErrorCodes.NotFound)
        {
            return NotFound();
        }
        else
        {
            Flash(FlashLevel.Error, result.Error.Message);
        }

        return RedirectToAction(nameof(Details), new { id });
    }

    private static string DisplayName(CustomerIdentityDto customer) =>
        string.IsNullOrWhiteSpace(customer.FullName) ? customer.Email : customer.FullName;
}
