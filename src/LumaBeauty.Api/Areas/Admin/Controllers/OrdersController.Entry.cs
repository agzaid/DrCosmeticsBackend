using LumaBeauty.Api.Areas.Admin.Infrastructure;
using LumaBeauty.Api.Areas.Admin.Models.Orders;
using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Checkout;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.UseCases.Customers.Queries.GetCustomerDetails;
using LumaBeauty.Application.UseCases.Customers.Queries.ListCustomers;
using LumaBeauty.Application.UseCases.OrderEntry.Commands.PlaceAdminOrder;
using LumaBeauty.Application.UseCases.OrderEntry.Queries.PreviewAdminOrder;
using LumaBeauty.Application.UseCases.OrderEntry.Queries.SearchOrderEntryVariants;
using Microsoft.AspNetCore.Mvc;

namespace LumaBeauty.Api.Areas.Admin.Controllers;

/// <summary>
/// Entering an order for a customer who phoned or came in. The form sends products, quantities, a coupon code and the
/// delivery details, never a price or a total: the handlers price the order exactly as checkout does and take the
/// stock in one transaction. The small JSON actions feed the page's item search, customer search and live totals.
/// </summary>
public sealed partial class OrdersController
{
    private const int MinSearchLength = 2;
    private const int MaxSearchLength = 100;
    private const int CustomerSuggestions = 8;

    private const string ShippingAddressPrefix = "shippingAddress.";

    [HttpGet]
    public async Task<IActionResult> New(string? customer, CancellationToken cancellationToken)
    {
        var form = new OrderEntryForm { SubmissionId = Guid.NewGuid().ToString("N") };

        if (!string.IsNullOrWhiteSpace(customer))
        {
            var found = await _mediator.Send(new GetCustomerDetailsQuery(customer, 0), cancellationToken);
            if (found.IsSuccess)
            {
                form.StartFor(found.Value!);
            }
        }

        return await EntryPageAsync(form, cancellationToken);
    }

    [HttpPost]
    public async Task<IActionResult> Create(OrderEntryForm form, CancellationToken cancellationToken)
    {
        if (ModelState.IsValid)
        {
            var result = await _mediator.Send(
                new PlaceAdminOrderCommand(form.ToEntry(), ActorId, form.SubmissionId ?? string.Empty), cancellationToken);

            if (result.IsSuccess)
            {
                var order = result.Value!.Order;
                Flash(
                    FlashLevel.Success,
                    result.Value.IsReplay
                        ? $"Order {order.OrderNumber} was already placed from this form."
                        : $"Order {order.OrderNumber} placed. Its items are taken out of stock and it is waiting to be confirmed.");
                return RedirectToAction(nameof(Details), new { id = order.Id });
            }

            ModelState.AddAppError(OnTheForm(result.Error!));
        }

        return await EntryPageAsync(form, cancellationToken);
    }

    /// <summary>The figures for the lines the page is showing: what the server would charge, and any problem with them.</summary>
    [HttpPost]
    public async Task<IActionResult> Preview([FromBody] OrderPreviewRequest? request, CancellationToken cancellationToken)
    {
        if (request is null || request.Lines is { Count: > OrderEntryForm.MaxLines })
        {
            return Problem(detail: "The request could not be read.", statusCode: StatusCodes.Status400BadRequest);
        }

        var lines = (request.Lines ?? Array.Empty<OrderPreviewLine>())
            .Select(line => new AdminOrderEntryLine(line.VariantId, line.Quantity))
            .ToList();

        var result = await _mediator.Send(
            new PreviewAdminOrderQuery(lines, request.DiscountCode, request.WaiveDeliveryFee, request.Governorate?.Trim()),
            cancellationToken);

        return Json(result.IsSuccess
            ? new OrderPreviewResponse(true, null, OrderTotalsView.From(result.Value!))
            : new OrderPreviewResponse(false, result.Error!.Message, null));
    }

    [HttpGet]
    public async Task<IActionResult> FindVariants(string? q, CancellationToken cancellationToken)
    {
        var found = await _mediator.Send(new SearchOrderEntryVariantsQuery(Capped(q)), cancellationToken);
        return Json(found.Select(VariantOption.From).ToList());
    }

    [HttpGet]
    public async Task<IActionResult> FindCustomers(string? q, CancellationToken cancellationToken)
    {
        var term = Capped(q);
        if (term is null || term.Length < MinSearchLength)
        {
            return Json(Array.Empty<CustomerOption>());
        }

        var found = await _mediator.Send(new ListCustomersQuery(term, CustomerStateFilter.All, 1), cancellationToken);
        return Json(found.Items
            .Take(CustomerSuggestions)
            .Select(customer => new CustomerOption(
                customer.Id, customer.FullName, customer.Email, customer.MobileNumber, customer.Access != CustomerAccess.Active))
            .ToList());
    }

    /// <summary>A chosen customer's contact details and saved addresses, to fill the address fields from.</summary>
    [HttpGet]
    public async Task<IActionResult> CustomerAddresses(string? customerId, CancellationToken cancellationToken)
    {
        var found = await _mediator.Send(
            new GetCustomerDetailsQuery(customerId ?? string.Empty, 0), cancellationToken);
        if (!found.IsSuccess)
        {
            return Problem(detail: "Customer not found.", statusCode: StatusCodes.Status404NotFound);
        }

        var customer = found.Value!;
        return Json(new CustomerAddressBook(
            customer.Id,
            customer.FullName,
            customer.Email,
            customer.MobileNumber,
            customer.Addresses
                .Select(address => new SavedAddress(
                    address.Id,
                    string.IsNullOrWhiteSpace(address.Label) ? $"{address.City}, {address.StreetAddress}" : address.Label,
                    address.FullName,
                    address.MobileNumber,
                    address.Governorate,
                    address.City,
                    address.StreetAddress,
                    address.BuildingApt,
                    address.DeliveryNotes,
                    address.IsDefault))
                .ToList()));
    }

    /// <summary>The page: the form as it stands, with the lines described by what the server knows about them now.</summary>
    private async Task<IActionResult> EntryPageAsync(OrderEntryForm form, CancellationToken cancellationToken)
    {
        var asked = form.Lines.Where(line => !string.IsNullOrWhiteSpace(line.VariantId)).ToList();

        CheckoutQuoteDto? quote = null;
        if (asked.Count > 0)
        {
            var priced = await _mediator.Send(
                new PreviewAdminOrderQuery(
                    asked.Select(line => new AdminOrderEntryLine(line.VariantId, line.Quantity)).ToList(),
                    form.DiscountCode,
                    form.WaiveDeliveryFee),
                cancellationToken);
            quote = priced.IsSuccess ? priced.Value : null;
        }

        var known = quote?.Lines.ToDictionary(line => line.VariantId, StringComparer.Ordinal);
        var lines = asked
            .Select(line => new OrderEntryLineView(
                line.VariantId!,
                line.Quantity,
                known is not null && known.TryGetValue(line.VariantId!, out var info) ? info : null))
            .ToList();

        CustomerIdentityDto? customer = null;
        if (!string.IsNullOrWhiteSpace(form.CustomerId))
        {
            var found = await _mediator.Send(new GetCustomerDetailsQuery(form.CustomerId, 0), cancellationToken);
            if (found.IsSuccess)
            {
                customer = new CustomerIdentityDto(found.Value!.Id, found.Value.FullName, found.Value.Email);
            }
        }

        var governorates = EgyptGovernorates.Names.ToList();
        var chosen = form.Governorate?.Trim();
        if (!string.IsNullOrEmpty(chosen) && !governorates.Contains(chosen, StringComparer.OrdinalIgnoreCase))
        {
            // A governorate saved earlier (or typed through the API) that the list does not know stays selectable.
            governorates.Add(chosen);
        }

        ViewData["Display"] = new OrderEntryDisplay(
            lines, quote is null ? null : OrderTotalsView.From(quote), customer, governorates);
        return View("New", form);
    }

    /// <summary>
    /// The handler names fields by the request it was given (<c>shippingAddress.city</c>, <c>items</c>); the form's
    /// own fields are <c>City</c> and <c>Lines</c>. Anything that belongs to no field is a message for the whole form.
    /// </summary>
    private static AppError OnTheForm(AppError error)
    {
        if (error.Fields is not { Count: > 0 })
        {
            return error;
        }

        var fields = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var (field, messages) in error.Fields)
        {
            var name = field switch
            {
                "items" => nameof(OrderEntryForm.Lines),
                "submissionId" => string.Empty,
                _ when field.StartsWith(ShippingAddressPrefix, StringComparison.OrdinalIgnoreCase) => field[ShippingAddressPrefix.Length..],
                _ => field
            };

            fields[name] = fields.TryGetValue(name, out var existing) ? existing.Concat(messages).ToArray() : messages;
        }

        return new AppError(error.Code, error.Message, fields);
    }

    private static string? Capped(string? term)
    {
        var text = term?.Trim();
        return text is { Length: > MaxSearchLength } ? text[..MaxSearchLength] : text;
    }
}
