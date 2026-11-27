using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;

namespace LumaBeauty.Application.UseCases.Orders.Commands.IssueInvoice;

/// <summary>
/// Returns the order with its invoice number, issuing the invoice first if this is the first request for it.
/// Staff (<paramref name="AsAdmin"/>) may invoice any order; everyone else only the order they own, and a stranger
/// gets the same 404 as for a missing order.
/// </summary>
public sealed record IssueInvoiceCommand(
    string OrderId, bool AsAdmin, string? CustomerId, string? GuestSessionId) : IRequest<Result<OrderDto>>;

public sealed class IssueInvoiceCommandHandler : IRequestHandler<IssueInvoiceCommand, Result<OrderDto>>
{
    private readonly IOrderReadQueries _orders;
    private readonly IAdminOrderReadQueries _adminOrders;
    private readonly IInvoiceIssuer _issuer;

    public IssueInvoiceCommandHandler(
        IOrderReadQueries orders, IAdminOrderReadQueries adminOrders, IInvoiceIssuer issuer)
    {
        _orders = orders;
        _adminOrders = adminOrders;
        _issuer = issuer;
    }

    public async Task<Result<OrderDto>> Handle(IssueInvoiceCommand command, CancellationToken cancellationToken)
    {
        var order = await LoadAsync(command, cancellationToken);
        if (order is null)
        {
            return Result<OrderDto>.Fail(AppError.Of(ErrorCodes.NotFound, "The requested resource was not found."));
        }

        if (order.InvoiceNumber is not null)
        {
            return Result<OrderDto>.Ok(order);
        }

        await _issuer.EnsureIssuedAsync(order.Id, cancellationToken);

        var issued = await LoadAsync(command, cancellationToken);
        return issued is null
            ? Result<OrderDto>.Fail(AppError.Of(ErrorCodes.InternalError, "The order could not be reloaded."))
            : Result<OrderDto>.Ok(issued);
    }

    private Task<OrderDto?> LoadAsync(IssueInvoiceCommand command, CancellationToken cancellationToken)
    {
        if (command.AsAdmin)
        {
            return _adminOrders.GetByIdAsync(command.OrderId, cancellationToken);
        }

        return _orders.GetForViewerAsync(
            command.OrderId, command.CustomerId, command.GuestSessionId, cancellationToken);
    }
}
