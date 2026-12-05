using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Checkout;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;
using LumaBeauty.Application.UseCases.Checkout.Queries.QuoteCheckout;

namespace LumaBeauty.Application.UseCases.OrderEntry.Queries.PreviewAdminOrder;

public sealed record PreviewAdminOrderQuery(
    IReadOnlyList<AdminOrderEntryLine>? Items,
    string? DiscountCode,
    bool WaiveDeliveryFee,
    string? Governorate = null) : IRequest<Result<CheckoutQuoteDto>>;

/// <summary>
/// The totals the server would charge for an order being entered, without writing anything. It is the same pricing as
/// checkout (the entry form shows these figures; nothing the form sends is trusted when the order is placed).
/// </summary>
public sealed class PreviewAdminOrderQueryHandler
    : IRequestHandler<PreviewAdminOrderQuery, Result<CheckoutQuoteDto>>
{
    private readonly IMediator _mediator;

    public PreviewAdminOrderQueryHandler(IMediator mediator)
    {
        _mediator = mediator;
    }

    public async Task<Result<CheckoutQuoteDto>> Handle(
        PreviewAdminOrderQuery query,
        CancellationToken cancellationToken)
    {
        var items = query.Items;
        var discountCode = query.DiscountCode;
        var waiveDeliveryFee = query.WaiveDeliveryFee;

        var request = new QuoteCheckoutRequest(
            items?.Select(line => new QuoteLineRequest(line.VariantId, line.Quantity)).ToList(),
            discountCode,
            query.Governorate);

        var result = await _mediator.Send(new QuoteCheckoutQuery(request), cancellationToken);
        if (!result.IsSuccess)
        {
            return Result<CheckoutQuoteDto>.Fail(result.Error!);
        }

        var quote = result.Value!.Quote;
        if (!waiveDeliveryFee || quote.DeliveryFee == 0m)
        {
            return Result<CheckoutQuoteDto>.Ok(quote);
        }

        return Result<CheckoutQuoteDto>.Ok(new CheckoutQuoteDto
        {
            Lines = quote.Lines,
            Subtotal = quote.Subtotal,
            DiscountAmount = quote.DiscountAmount,
            AppliedDiscountCode = quote.AppliedDiscountCode,
            DeliveryFee = 0m,
            FreeDeliveryThreshold = quote.FreeDeliveryThreshold,
            AmountNeededForFreeDelivery = 0m,
            Total = PricingService.Round2(quote.Total - quote.DeliveryFee),
            Currency = quote.Currency,
            Issues = quote.Issues
        });
    }
}
