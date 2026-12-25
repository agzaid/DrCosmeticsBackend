using LumaBeauty.Application.Checkout;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;
using LumaBeauty.Application.Settings;
using LumaBeauty.Application.UseCases.Checkout.Common;
using LumaBeauty.Domain.Orders;

namespace LumaBeauty.Application.UseCases.Checkout.Commands.PlaceOrder;

public sealed record PlaceOrderCommand(
    PlaceOrderRequest Request,
    string? CustomerId,
    string? GuestSessionId,
    string IdempotencyKey) : IRequest<Result<PlaceOrderResponse>>;

public sealed class PlaceOrderCommandHandler
    : IRequestHandler<PlaceOrderCommand, Result<PlaceOrderResponse>>
{
    private readonly ITransactionRunner _runner;
    private readonly IOrderReadQueries _orderReads;
    private readonly IQuoteTokenService _tokens;
    private readonly IIdempotencyStore _idempotency;
    private readonly IClock _clock;
    private readonly QuoteSettings _settings;
    private readonly IDeliverySettingsStore _deliverySettings;
    private readonly IEmailSender _email;
    private readonly OrderNotificationSettings _notifications;

    public PlaceOrderCommandHandler(
        ITransactionRunner runner,
        IOrderReadQueries orderReads,
        IQuoteTokenService tokens,
        IIdempotencyStore idempotency,
        IClock clock,
        QuoteSettings settings,
        IDeliverySettingsStore deliverySettings,
        IEmailSender email,
        OrderNotificationSettings notifications)
    {
        _runner = runner;
        _orderReads = orderReads;
        _tokens = tokens;
        _idempotency = idempotency;
        _clock = clock;
        _settings = settings;
        _deliverySettings = deliverySettings;
        _email = email;
        _notifications = notifications;
    }

    public async Task<Result<PlaceOrderResponse>> Handle(
        PlaceOrderCommand command,
        CancellationToken cancellationToken)
    {
        var request = command.Request;
        var customerId = command.CustomerId;
        var guestSessionId = command.GuestSessionId;
        var idempotencyKey = command.IdempotencyKey;

        var scope = CheckoutScope.Build(customerId, guestSessionId);
        if (scope is null)
        {
            return Result<PlaceOrderResponse>.Fail(
                AppError.Of(ErrorCodes.NotAuthenticated, "Create a guest session or sign in before checkout."));
        }

        if (string.IsNullOrWhiteSpace(idempotencyKey)
            || idempotencyKey.Length is < 16 or > 64
            || idempotencyKey.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '-' or '_')))
        {
            return Result<PlaceOrderResponse>.Fail(
                AppError.Of(ErrorCodes.InvalidIdempotencyKey, "Idempotency key must be 16-64 characters of A-Z, a-z, 0-9, '-' or '_'."));
        }

        if (!_tokens.TryRead(request.QuoteToken, out var payload) || payload is null)
        {
            return Result<PlaceOrderResponse>.Fail(AppError.Validation(
                new Dictionary<string, string[]> { ["quoteToken"] = new[] { "Request a quote before placing an order." } },
                "The quote is invalid."));
        }

        if (request.Items is null || request.Items.Count == 0)
        {
            return Result<PlaceOrderResponse>.Fail(
                AppError.Of(ErrorCodes.EmptyCart, "Your cart is empty. Please add items before checkout."));
        }

        if (!CheckoutLines.TryMerge(
                request.Items.Select(item => (item.VariantId, item.Quantity)).ToList(),
                out var merged,
                out var lineError))
        {
            return Result<PlaceOrderResponse>.Fail(lineError!);
        }

        var addressErrors = AddressValidator.Validate(request.ShippingAddress.ToAddressInput());
        if (addressErrors.Count > 0)
        {
            return Result<PlaceOrderResponse>.Fail(
                AppError.Validation(addressErrors, "Please complete all required shipping information"));
        }

        var fingerprint = CheckoutFingerprint.Compute(request, merged, payload);
        var reservation = await _idempotency.ReserveAsync(scope, idempotencyKey, fingerprint, cancellationToken);

        switch (reservation.Kind)
        {
            case IdempotencyOutcomeKind.Replay:
            {
                var existing = await _orderReads.GetForViewerAsync(
                    reservation.OrderId!, customerId, guestSessionId, cancellationToken);
                return existing is null
                    ? Result<PlaceOrderResponse>.Fail(
                        AppError.Of(ErrorCodes.NotFound, "The requested resource was not found."))
                    : Result<PlaceOrderResponse>.Ok(new PlaceOrderResponse(existing, true, GuestHint(guestSessionId)));
            }
            case IdempotencyOutcomeKind.PayloadConflict:
                return Result<PlaceOrderResponse>.Fail(new AppError(
                    ErrorCodes.IdempotencyKeyReuse,
                    "This idempotency key was already used for a different request. Start a new checkout attempt.",
                    Context: new Dictionary<string, object?> { ["existingOrderId"] = reservation.OrderId }));
            case IdempotencyOutcomeKind.InProgress:
                return Result<PlaceOrderResponse>.Fail(new AppError(
                    ErrorCodes.CheckoutInProgress,
                    "A checkout with this key is still being processed. Retry in a moment."));
        }

        var recordId = reservation.RecordId!;
        var delivery = await _deliverySettings.GetAsync(cancellationToken);

        try
        {
            var outcome = await _runner.ExecuteAsync(async (attempt, ct) =>
            {
                var now = attempt.Clock.UtcNow;

                if (payload.ExpiresAtUtc <= now)
                {
                    return Result<string>.Fail(
                        AppError.Of(ErrorCodes.QuoteExpired, "This quote has expired. Request a new quote to continue."));
                }

                var infos = await attempt.Products.GetCheckoutVariantsAsync(merged.Keys, ct);
                var byId = infos.ToDictionary(info => info.VariantId, StringComparer.Ordinal);

                var unavailable = CheckoutAvailability.Check(merged.Keys, byId);
                if (unavailable is not null)
                {
                    return Result<string>.Fail(unavailable);
                }

                var orderedLines = merged
                    .OrderBy(pair => pair.Key, StringComparer.Ordinal)
                    .Select(pair => (Info: byId[pair.Key], Quantity: pair.Value))
                    .ToList();

                Domain.Promotions.DiscountCode? coupon = null;
                if (!string.IsNullOrWhiteSpace(request.DiscountCode))
                {
                    coupon = await attempt.Discounts.GetByCodeAsync(
                        Domain.Promotions.DiscountCode.NormalizeCode(request.DiscountCode), ct);
                }

                var pricingLines = orderedLines
                    .Select(line => new PricingLineInput(line.Info.VariantId, line.Info.Price, line.Quantity))
                    .ToList();

                var pricingDiscount = coupon is null
                    ? null
                    : new PricingDiscount(
                        coupon.Code, coupon.Type, coupon.Value, coupon.MinOrderAmount, coupon.MaxDiscount,
                        coupon.ExpiryDateUtc, coupon.UsageLimit, coupon.CurrentUsage, coupon.IsActive);

                var totals = PricingService.Calculate(
                    pricingLines, pricingDiscount, now, delivery.FreeShippingThreshold,
                    delivery.FeeFor(request.ShippingAddress.Governorate));

                var mismatch = QuoteMismatch(payload, orderedLines, totals);
                if (mismatch is not null)
                {
                    var freshLines = orderedLines
                        .Select(line => new QuoteLineDto(
                            line.Info.VariantId, line.Info.ProductId, line.Info.ProductName.ToDto(), line.Info.Brand,
                            line.Info.Sku, line.Info.ShadeName.ToDtoOrNull(), line.Info.ShadeHex, line.Info.Size,
                            line.Info.Price, line.Quantity,
                            PricingService.Round2(line.Info.Price * line.Quantity), line.Info.Stock, line.Info.Image))
                        .ToList();

                    var freshQuote = new CheckoutQuoteDto
                    {
                        Lines = freshLines,
                        Subtotal = totals.Subtotal,
                        DiscountAmount = totals.DiscountAmount,
                        AppliedDiscountCode = totals.AppliedDiscountCode,
                        DeliveryFee = totals.DeliveryFee,
                        FreeDeliveryThreshold = totals.FreeDeliveryThreshold,
                        AmountNeededForFreeDelivery = totals.AmountNeededForFreeDelivery,
                        Total = totals.Total,
                        Currency = "EGP"
                    };

                    var expiresAt = now.AddMinutes(_settings.QuoteLifetimeMinutes);
                    var freshToken = _tokens.Create(new QuotePayload(
                        freshLines.Select(l => new QuotePayloadLine(l.VariantId, l.Quantity, l.UnitPrice, l.LineTotal)).ToList(),
                        freshQuote.Subtotal, freshQuote.DiscountAmount, freshQuote.AppliedDiscountCode,
                        freshQuote.DeliveryFee, freshQuote.Total, freshQuote.Currency, now, expiresAt));

                    return Result<string>.Fail(new AppError(
                        ErrorCodes.QuoteChanged,
                        $"The total is now {totals.Total:0.##} EGP instead of {payload.Total:0.##} EGP. Review and accept the updated quote to continue.",
                        Context: new Dictionary<string, object?>
                        {
                            ["previousTotal"] = payload.Total,
                            ["currentTotal"] = totals.Total,
                            ["changedFields"] = mismatch
                        },
                        Body: new { quote = freshQuote, quoteToken = freshToken, expiresAt }));
                }

                var orderId = $"ord-{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}-{Random.Shared.Next(100000, 999999)}";
                var movements = new Dictionary<string, StockMovement>(StringComparer.Ordinal);

                foreach (var line in orderedLines)
                {
                    var movement = await attempt.Products.TryDeductStockAsync(
                        line.Info.VariantId, line.Quantity, now, ct);

                    if (movement is null)
                    {
                        var label = line.Info.ShadeName?.En ?? line.Info.Size ?? line.Info.Sku;
                        return Result<string>.Fail(new AppError(
                            ErrorCodes.InsufficientStock,
                            $"Only {line.Info.Stock} remaining for \"{line.Info.ProductName.En}\" ({label}).",
                            new Dictionary<string, string[]>
                            {
                                ["items"] = new[] { $"Only {line.Info.Stock} remaining for \"{line.Info.ProductName.En}\" ({label})." }
                            },
                            new Dictionary<string, object?>
                            {
                                ["variantId"] = line.Info.VariantId,
                                ["requested"] = line.Quantity,
                                ["available"] = line.Info.Stock
                            }));
                    }

                    movements[line.Info.VariantId] = movement.Value;

                    await attempt.Inventory.AddAdjustmentAsync(new Domain.Inventory.InventoryAdjustment
                    {
                        ProductId = line.Info.ProductId,
                        VariantId = line.Info.VariantId,
                        Delta = -line.Quantity,
                        PreviousStock = movement.Value.PreviousStock,
                        NewStock = movement.Value.NewStock,
                        Reason = "Order placed",
                        ActorId = customerId ?? "guest",
                        OrderId = orderId,
                        OccurredAtUtc = now
                    }, ct);
                }

                if (totals.AppliedDiscountCode is not null)
                {
                    var redeemed = await attempt.Discounts.TryRedeemAsync(totals.AppliedDiscountCode, now, ct);
                    if (redeemed == 0)
                    {
                        return Result<string>.Fail(new AppError(
                            ErrorCodes.CouponNotApplicable,
                            "This coupon usage limit has been reached.",
                            Context: new Dictionary<string, object?> { ["code"] = totals.AppliedDiscountCode }));
                    }
                }

                var orderNumber = await attempt.Numbers.NextAsync(ct);

                var order = new Order
                {
                    Id = orderId,
                    OrderNumber = orderNumber,
                    CustomerId = customerId,
                    CustomerEmail = string.IsNullOrWhiteSpace(request.CustomerEmail)
                        ? null
                        : request.CustomerEmail.Trim().ToLowerInvariant(),
                    GuestSessionId = customerId is null ? guestSessionId : null,
                    Origin = customerId is not null ? OrderOrigin.Customer : OrderOrigin.Guest,
                    ShippingAddress = request.ShippingAddress!.ToDomain(),
                    Subtotal = totals.Subtotal,
                    DiscountAmount = totals.DiscountAmount,
                    DiscountCode = totals.AppliedDiscountCode,
                    DeliveryFee = totals.DeliveryFee,
                    Total = totals.Total,
                    Currency = "EGP",
                    PaymentMethod = "cash_on_delivery",
                    PaymentStatus = PaymentStatus.Unpaid,
                    Status = FulfillmentStatus.Pending,
                    StockRestored = false,
                    CreatedAtUtc = now,
                    UpdatedAtUtc = now,
                    StatusHistory =
                    {
                        new OrderStatusHistory
                        {
                            Status = FulfillmentStatus.Pending,
                            ChangedAtUtc = now,
                            Note = "Order placed (cash on delivery)"
                        }
                    }
                };

                foreach (var line in orderedLines)
                {
                    order.Items.Add(new OrderItem
                    {
                        Id = $"{orderId}_{line.Info.ProductId}_{line.Info.VariantId}",
                        LineKey = $"{line.Info.ProductId}_{line.Info.VariantId}",
                        OrderId = orderId,
                        ProductId = line.Info.ProductId,
                        ProductName = line.Info.ProductName,
                        Brand = line.Info.Brand,
                        VariantId = line.Info.VariantId,
                        VariantSku = line.Info.Sku,
                        ShadeName = line.Info.ShadeName,
                        ShadeHex = line.Info.ShadeHex,
                        Size = line.Info.Size,
                        UnitPrice = line.Info.Price,
                        Quantity = line.Quantity,
                        Image = line.Info.Image,
                        StockAtPurchase = movements[line.Info.VariantId].PreviousStock
                    });
                }

                await attempt.Orders.AddAsync(order, ct);
                await attempt.CodWatchlist.RecordOrderAsync(order, ct);

                if (totals.AppliedDiscountCode is not null)
                {
                    await attempt.Discounts.AddRedemptionAsync(new Domain.Promotions.DiscountRedemption
                    {
                        Code = totals.AppliedDiscountCode,
                        OrderId = orderId,
                        Amount = totals.DiscountAmount,
                        RedeemedAtUtc = now
                    }, ct);
                }

                await attempt.Idempotency.CompleteAsync(recordId, orderId, ct);
                await attempt.UnitOfWork.SaveChangesAsync(ct);

                return Result<string>.Ok(orderId);
            },
            cancellationToken,
            // COMMIT may succeed on the server while its acknowledgement is lost. The durable idempotency
            // record is the proof: if it is completed the order exists and must not be created again.
            async (attempt, ct) =>
            {
                var committedOrderId = await attempt.Idempotency.FindOrderIdAsync(scope, idempotencyKey, ct);
                return committedOrderId is null ? null : Result<string>.Ok(committedOrderId);
            });

            if (!outcome.IsSuccess)
            {
                await _idempotency.ReleaseAsync(recordId, cancellationToken);
                return Result<PlaceOrderResponse>.Fail(outcome.Error!);
            }

            var dto = await _orderReads.GetForViewerAsync(outcome.Value!, customerId, guestSessionId, cancellationToken);
            if (dto is null)
            {
                return Result<PlaceOrderResponse>.Fail(
                    AppError.Of(ErrorCodes.InternalError, "The order could not be loaded after placement."));
            }

            // A new order (not a replay of one already announced) is announced to the shop owner. The order is
            // committed by now, so nothing here may fail the request or release the idempotency record.
            if (_notifications.IsEnabled && _email.IsConfigured)
            {
                try
                {
                    await _email.SendAsync(
                        OrderNotificationEmail.Build(_notifications.ToAddress!.Trim(), dto), CancellationToken.None);
                }
                catch
                {
                    // Mail trouble must never change the answer to the customer.
                }
            }

            return Result<PlaceOrderResponse>.Ok(
                new PlaceOrderResponse(dto, false, GuestHint(guestSessionId)));
        }
        catch
        {
            await _idempotency.ReleaseAsync(recordId, cancellationToken);
            throw;
        }
    }

    private static string? GuestHint(string? guestSessionId) =>
        guestSessionId is null ? null : "This order is accessible from this browser for 30 days.";

    private static List<string>? QuoteMismatch(
        QuotePayload payload,
        IReadOnlyList<(CheckoutVariantInfo Info, int Quantity)> lines,
        PricingResult totals)
    {
        var changed = new List<string>();

        if (payload.Subtotal != totals.Subtotal) changed.Add("subtotal");
        if (payload.DiscountAmount != totals.DiscountAmount) changed.Add("discountAmount");
        if (payload.DeliveryFee != totals.DeliveryFee) changed.Add("deliveryFee");
        if (payload.Total != totals.Total) changed.Add("total");
        if (!string.Equals(payload.AppliedDiscountCode, totals.AppliedDiscountCode, StringComparison.Ordinal))
        {
            changed.Add("discountCode");
        }

        var quoted = payload.Lines.OrderBy(l => l.VariantId, StringComparer.Ordinal).ToList();
        for (var i = 0; i < lines.Count; i++)
        {
            var current = lines[i];
            if (i >= quoted.Count)
            {
                changed.Add($"lines[{i}]");
                continue;
            }

            var saved = quoted[i];
            if (saved.VariantId != current.Info.VariantId
                || saved.Quantity != current.Quantity
                || saved.UnitPrice != current.Info.Price
                || saved.LineTotal != PricingService.Round2(current.Info.Price * current.Quantity))
            {
                changed.Add($"lines[{i}].unitPrice");
            }
        }

        if (quoted.Count != lines.Count)
        {
            changed.Add("lines");
        }

        return changed.Count == 0 ? null : changed;
    }
}
