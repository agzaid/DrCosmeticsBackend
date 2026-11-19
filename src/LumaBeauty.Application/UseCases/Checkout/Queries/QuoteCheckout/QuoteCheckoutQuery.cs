using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;
using LumaBeauty.Application.Checkout;
using LumaBeauty.Application.Settings;
using LumaBeauty.Domain.Promotions;

namespace LumaBeauty.Application.UseCases.Checkout.Queries.QuoteCheckout;

public sealed record QuoteCheckoutQuery(QuoteCheckoutRequest Request) : IRequest<Result<CheckoutQuoteResponse>>;

public sealed class QuoteCheckoutQueryHandler
    : IRequestHandler<QuoteCheckoutQuery, Result<CheckoutQuoteResponse>>
{
    private readonly IProductRepository _products;
    private readonly IDiscountRepository _discounts;
    private readonly IQuoteTokenService _tokens;
    private readonly IClock _clock;
    private readonly QuoteSettings _settings;
    private readonly IDeliverySettingsStore _deliverySettings;

    public QuoteCheckoutQueryHandler(
        IProductRepository products,
        IDiscountRepository discounts,
        IQuoteTokenService tokens,
        IClock clock,
        QuoteSettings settings,
        IDeliverySettingsStore deliverySettings)
    {
        _products = products;
        _discounts = discounts;
        _tokens = tokens;
        _clock = clock;
        _settings = settings;
        _deliverySettings = deliverySettings;
    }

    public async Task<Result<CheckoutQuoteResponse>> Handle(
        QuoteCheckoutQuery query,
        CancellationToken cancellationToken)
    {
        var request = query.Request;

        if (request.Items is null || request.Items.Count == 0)
        {
            return Result<CheckoutQuoteResponse>.Fail(
                AppError.Of(ErrorCodes.EmptyCart, "Your cart is empty. Please add items before checkout."));
        }

        if (!CheckoutLines.TryMerge(
                request.Items.Select(item => (item.VariantId, item.Quantity)).ToList(),
                out var merged,
                out var lineError))
        {
            return Result<CheckoutQuoteResponse>.Fail(lineError!);
        }

        var infos = await _products.GetCheckoutVariantsAsync(merged.Keys, cancellationToken);
        var byId = infos.ToDictionary(info => info.VariantId, StringComparer.Ordinal);

        if (byId.Count != merged.Count || merged.Keys.Any(id => !byId.ContainsKey(id)))
        {
            return Result<CheckoutQuoteResponse>.Fail(
                AppError.Validation(
                    new Dictionary<string, string[]> { ["items"] = new[] { "One or more items are no longer available." } },
                    "One or more items are no longer available."));
        }

        if (byId.Values.Any(info => !info.ProductPublished || !info.VariantActive))
        {
            return Result<CheckoutQuoteResponse>.Fail(
                AppError.Validation(
                    new Dictionary<string, string[]> { ["items"] = new[] { "One or more items are no longer available." } },
                    "One or more items are no longer available."));
        }

        var now = _clock.UtcNow;
        var lines = merged
            .OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => (Info: byId[pair.Key], Quantity: pair.Value))
            .ToList();

        var pricingLines = lines
            .Select(line => new PricingLineInput(line.Info.VariantId, line.Info.Price, line.Quantity))
            .ToList();

        var issues = new List<QuoteIssueDto>();
        DiscountCode? coupon = null;

        if (!string.IsNullOrWhiteSpace(request.DiscountCode))
        {
            var code = DiscountCode.NormalizeCode(request.DiscountCode);
            coupon = await _discounts.GetByCodeAsync(code, cancellationToken);
            var subtotalPreview = pricingLines.Sum(l => l.UnitPrice * l.Quantity);
            var message = EvaluateCoupon(coupon, subtotalPreview, now);
            if (message is not null)
            {
                issues.Add(new QuoteIssueDto(ErrorCodes.CouponNotApplicable, message));
                coupon = null;
            }
        }

        var pricingDiscount = coupon is null
            ? null
            : new PricingDiscount(
                coupon.Code,
                coupon.Type,
                coupon.Value,
                coupon.MinOrderAmount,
                coupon.MaxDiscount,
                coupon.ExpiryDateUtc,
                coupon.UsageLimit,
                coupon.CurrentUsage,
                coupon.IsActive);

        var delivery = await _deliverySettings.GetAsync(cancellationToken);
        var totals = PricingService.Calculate(
            pricingLines,
            pricingDiscount,
            now,
            delivery.FreeShippingThreshold,
            delivery.DeliveryFee);

        foreach (var line in lines)
        {
            if (line.Quantity > line.Info.Stock)
            {
                var label = line.Info.ShadeName?.En ?? line.Info.Size ?? line.Info.Sku;
                issues.Add(new QuoteIssueDto(
                    ErrorCodes.InsufficientStock,
                    $"Only {line.Info.Stock} remaining for \"{line.Info.ProductName.En}\" ({label}).",
                    line.Info.VariantId));
            }
        }

        var quoteLines = lines
            .Select(line => new QuoteLineDto(
                line.Info.VariantId,
                line.Info.ProductId,
                line.Info.ProductName.ToDto(),
                line.Info.Brand,
                line.Info.Sku,
                line.Info.ShadeName.ToDtoOrNull(),
                line.Info.ShadeHex,
                line.Info.Size,
                line.Info.Price,
                line.Quantity,
                PricingService.Round2(line.Info.Price * line.Quantity),
                line.Info.Stock,
                line.Info.Image))
            .ToList();

        var quote = new CheckoutQuoteDto
        {
            Lines = quoteLines,
            Subtotal = totals.Subtotal,
            DiscountAmount = totals.DiscountAmount,
            AppliedDiscountCode = totals.AppliedDiscountCode,
            DeliveryFee = totals.DeliveryFee,
            FreeDeliveryThreshold = totals.FreeDeliveryThreshold,
            AmountNeededForFreeDelivery = totals.AmountNeededForFreeDelivery,
            Total = totals.Total,
            Currency = "EGP",
            Issues = issues
        };

        var expiresAt = now.AddMinutes(_settings.QuoteLifetimeMinutes);
        var payload = new QuotePayload(
            quoteLines
                .Select(line => new QuotePayloadLine(line.VariantId, line.Quantity, line.UnitPrice, line.LineTotal))
                .ToList(),
            quote.Subtotal,
            quote.DiscountAmount,
            quote.AppliedDiscountCode,
            quote.DeliveryFee,
            quote.Total,
            quote.Currency,
            now,
            expiresAt);

        var token = _tokens.Create(payload);
        return Result<CheckoutQuoteResponse>.Ok(new CheckoutQuoteResponse(quote, token, expiresAt));
    }

    internal static string? EvaluateCoupon(DiscountCode? coupon, decimal subtotal, DateTime now)
    {
        if (coupon is null || !coupon.IsActive)
        {
            return "Invalid or inactive discount code";
        }

        if (coupon.ExpiryDateUtc <= now)
        {
            return "This discount code has expired";
        }

        if (coupon.UsageLimit > 0 && coupon.CurrentUsage >= coupon.UsageLimit)
        {
            return "This coupon usage limit has been reached";
        }

        if (subtotal < coupon.MinOrderAmount)
        {
            return $"Minimum order amount of {coupon.MinOrderAmount} EGP required for this coupon";
        }

        return null;
    }
}
