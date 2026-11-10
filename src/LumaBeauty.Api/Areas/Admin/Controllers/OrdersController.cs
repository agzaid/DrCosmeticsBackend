using LumaBeauty.Api.Areas.Admin.Infrastructure;
using LumaBeauty.Api.Areas.Admin.Models.Orders;
using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.Orders;
using Microsoft.AspNetCore.Mvc;

namespace LumaBeauty.Api.Areas.Admin.Controllers;

/// <summary>
/// Customer orders: the list with a tab per status, an order's page with the actions its status allows (move it along,
/// cancel it, record the cash taken on delivery), a printable slip, and the form for entering an order on a customer's
/// behalf (see OrdersController.Entry.cs). Every change goes through the order command handlers, which own the status
/// machine, stock and payment rules; the page only shows what they allow and shows their refusals instead of failing.
/// </summary>
[AdminNav("Orders", "receipt", 300, Group = "Sales")]
public sealed partial class OrdersController : AdminControllerBase
{
    private const int PageSize = 20;

    private static readonly string[] Statuses = { "Pending", "Confirmed", "Shipped", "Delivered", "Cancelled" };

    private readonly GetAdminOrdersQueryHandler _list;
    private readonly GetAdminMetricsQueryHandler _metrics;
    private readonly GetAdminOrderQueryHandler _details;
    private readonly ChangeOrderStatusCommandHandler _changeStatus;
    private readonly CollectPaymentCommandHandler _collectPayment;
    private readonly PreviewAdminOrderQueryHandler _preview;
    private readonly PlaceAdminOrderCommandHandler _place;
    private readonly SearchOrderEntryVariantsQueryHandler _variants;
    private readonly ListCustomersQueryHandler _customers;
    private readonly GetCustomerDetailsQueryHandler _customerDetails;

    public OrdersController(
        GetAdminOrdersQueryHandler list,
        GetAdminMetricsQueryHandler metrics,
        GetAdminOrderQueryHandler details,
        ChangeOrderStatusCommandHandler changeStatus,
        CollectPaymentCommandHandler collectPayment,
        PreviewAdminOrderQueryHandler preview,
        PlaceAdminOrderCommandHandler place,
        SearchOrderEntryVariantsQueryHandler variants,
        ListCustomersQueryHandler customers,
        GetCustomerDetailsQueryHandler customerDetails)
    {
        _list = list;
        _metrics = metrics;
        _details = details;
        _changeStatus = changeStatus;
        _collectPayment = collectPayment;
        _preview = preview;
        _place = place;
        _variants = variants;
        _customers = customers;
        _customerDetails = customerDetails;
    }

    [HttpGet]
    public async Task<IActionResult> Index(string? status, string? q, int page = 1, CancellationToken cancellationToken = default)
    {
        var filter = Statuses.FirstOrDefault(known => string.Equals(known, status, StringComparison.OrdinalIgnoreCase)) ?? "all";
        var search = string.IsNullOrWhiteSpace(q) ? null : q.Trim();

        var result = await _list.HandleAsync(
            new AdminOrderSearchRequest
            {
                Status = filter,
                Search = search,
                Page = Paging.ClampPage(page),
                PageSize = PageSize
            },
            cancellationToken);

        if (!result.IsSuccess)
        {
            // The filter and page size are normalised above, so only an absurd page number can get here.
            return NotFound();
        }

        var metrics = await _metrics.HandleAsync(cancellationToken);
        var counts = Statuses.ToDictionary(known => known, known => metrics.OrdersByStatus.GetValueOrDefault(known));
        counts["all"] = metrics.TotalOrders;

        var paged = result.Value!;
        return View(new OrderIndexModel(paged.Orders, filter, search, paged.Page, paged.PageSize, paged.Total, counts));
    }

    [HttpGet]
    public async Task<IActionResult> Details(string id, CancellationToken cancellationToken)
    {
        var result = await _details.HandleAsync(id, cancellationToken);
        if (!result.IsSuccess)
        {
            return NotFound();
        }

        return View(new OrderDetailsModel(result.Value!, new CollectPaymentForm { Amount = result.Value!.Order.Total }));
    }

    /// <summary>The order slip: a clean page for the printer, without the administration menu.</summary>
    [HttpGet]
    public async Task<IActionResult> Print(string id, CancellationToken cancellationToken)
    {
        var result = await _details.HandleAsync(id, cancellationToken);
        return result.IsSuccess ? View(result.Value!) : NotFound();
    }

    [HttpPost]
    public async Task<IActionResult> ChangeStatus(string id, StatusChangeForm form, CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
        {
            Flash(FlashLevel.Error, FirstModelError());
            return RedirectToAction(nameof(Details), new { id });
        }

        var note = string.IsNullOrWhiteSpace(form.Note) ? null : form.Note.Trim();
        var result = await _changeStatus.HandleAsync(id, form.Status, note, ActorId, cancellationToken);

        if (result.IsSuccess)
        {
            var order = result.Value!;
            Flash(
                FlashLevel.Success,
                order.Status == "Cancelled"
                    ? $"Order {order.OrderNumber} was cancelled and its reserved stock returned to inventory."
                    : $"Order {order.OrderNumber} is now {order.Status}.");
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

    [HttpPost]
    public async Task<IActionResult> CollectPayment(string id, CollectPaymentForm form, CancellationToken cancellationToken)
    {
        // The amount is checked against the order's total by the handler; a missing or unreadable amount must never
        // fall through to the handler's "no amount means the total" default.
        if (!ModelState.IsValid || form.Amount is null)
        {
            Flash(FlashLevel.Error, ModelState.IsValid ? "Enter the amount collected." : FirstModelError());
            return RedirectToAction(nameof(Details), new { id });
        }

        var result = await _collectPayment.HandleAsync(id, form.Amount, null, ActorId, cancellationToken);

        if (result.IsSuccess)
        {
            var order = result.Value!;
            Flash(
                FlashLevel.Success,
                $"Cash on delivery of {AdminFormat.Money(order.PaymentCollectedAmount ?? order.Total)} is recorded for order {order.OrderNumber}.");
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

    private string FirstModelError() =>
        ModelState.Values
            .SelectMany(entry => entry.Errors)
            .Select(error => string.IsNullOrWhiteSpace(error.ErrorMessage) ? "The value is not valid." : error.ErrorMessage)
            .FirstOrDefault() ?? "The request is not valid.";
}
