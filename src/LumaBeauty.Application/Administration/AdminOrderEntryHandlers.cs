using System.Security.Cryptography;
using System.Text;
using LumaBeauty.Application.Checkout;
using LumaBeauty.Application.Common;
using LumaBeauty.Domain.Orders;

namespace LumaBeauty.Application.Administration;

public sealed record AdminOrderEntryLine(string? VariantId, decimal Quantity);

/// <summary>
/// What an administrator enters to place an order on a customer's behalf (a phone call, a message, someone at the
/// counter). There are no prices in it: the server prices the order.
/// </summary>
/// <param name="CustomerId">An existing customer account the order is placed for, or null for a customer without one.</param>
/// <param name="WaiveDeliveryFee">Charge no delivery fee (a courtesy, or the customer collects the order).</param>
/// <param name="Note">Recorded with the order's first status entry.</param>
public sealed record AdminOrderEntry(
    IReadOnlyList<AdminOrderEntryLine>? Items,
    ShippingAddressDto? ShippingAddress,
    string? CustomerId,
    string? DiscountCode,
    bool WaiveDeliveryFee,
    string? Note);

public sealed record AdminOrderEntryResult(OrderDto Order, bool IsReplay);

/// <summary>
/// The totals the server would charge for an order being entered, without writing anything. It is the same pricing as
/// checkout (the entry form shows these figures; nothing the form sends is trusted when the order is placed).
/// </summary>
public sealed class PreviewAdminOrderQueryHandler
{
    private readonly QuoteCheckoutQueryHandler _quote;

    public PreviewAdminOrderQueryHandler(QuoteCheckoutQueryHandler quote) => _quote = quote;

    public async Task<Result<CheckoutQuoteDto>> HandleAsync(
        IReadOnlyList<AdminOrderEntryLine>? items,
        string? discountCode,
        bool waiveDeliveryFee,
        CancellationToken cancellationToken = default)
    {
        var request = new QuoteCheckoutRequest(
            items?.Select(line => new QuoteLineRequest(line.VariantId, line.Quantity)).ToList(),
            discountCode,
            Governorate: null);

        var result = await _quote.HandleAsync(request, cancellationToken);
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

/// <summary>
/// Places an order for a customer from the administration pages. It follows the checkout's rules where they matter: the
/// server prices every line and the coupon, stock is taken with guarded updates inside one transaction (so two orders
/// can never sell the same last unit), each unit leaves a ledger row, and the coupon use is counted. What differs: no
/// quote token (the administrator is looking at live prices), and a submission id makes a double click harmless (the
/// same id returns the same order and takes stock once).
/// </summary>
public sealed class PlaceAdminOrderCommandHandler
{
    private const string AddressPrefix = "shippingAddress.";

    private readonly ITransactionRunner _runner;
    private readonly IAdminOrderReadQueries _orders;
    private readonly IIdempotencyStore _idempotency;
    private readonly IAccountService _accounts;
    private readonly PricingSettings _settings;

    public PlaceAdminOrderCommandHandler(
        ITransactionRunner runner,
        IAdminOrderReadQueries orders,
        IIdempotencyStore idempotency,
        IAccountService accounts,
        PricingSettings settings)
    {
        _runner = runner;
        _orders = orders;
        _idempotency = idempotency;
        _accounts = accounts;
        _settings = settings;
    }

    public async Task<Result<AdminOrderEntryResult>> HandleAsync(
        AdminOrderEntry entry,
        string actorId,
        string submissionId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(submissionId)
            || submissionId.Length is < 16 or > 64
            || submissionId.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '-' or '_')))
        {
            return Result<AdminOrderEntryResult>.Fail(AppError.Validation(
                new Dictionary<string, string[]> { ["submissionId"] = new[] { "Reload the page and try again." } },
                "The form is out of date. Reload the page and try again."));
        }

        if (entry.Items is not { Count: > 0 })
        {
            return Result<AdminOrderEntryResult>.Fail(AppError.Validation(
                new Dictionary<string, string[]> { ["items"] = new[] { "Add at least one item to the order." } },
                "Add at least one item to the order."));
        }

        if (!CheckoutLines.TryMerge(
                entry.Items.Select(line => (line.VariantId, line.Quantity)).ToList(), out var merged, out var lineError))
        {
            return Result<AdminOrderEntryResult>.Fail(lineError!);
        }

        var errors = ValidateAddress(entry.ShippingAddress);
        if (errors.Count > 0)
        {
            return Result<AdminOrderEntryResult>.Fail(
                AppError.Validation(errors, "Please complete the customer and delivery details."));
        }

        AccountProfile? customer = null;
        if (!string.IsNullOrWhiteSpace(entry.CustomerId))
        {
            customer = await _accounts.GetProfileAsync(entry.CustomerId, cancellationToken);
            if (customer is null || customer.Role != AccountRoles.Customer)
            {
                return Result<AdminOrderEntryResult>.Fail(AppError.Validation(
                    new Dictionary<string, string[]> { ["customerId"] = new[] { "Choose an existing customer account, or leave it empty." } },
                    "Choose an existing customer account, or leave it empty."));
            }
        }

        var couponCode = Domain.Promotions.DiscountCode.NormalizeCode(entry.DiscountCode);
        var scope = $"admin:{actorId}";
        var reservation = await _idempotency.ReserveAsync(
            scope, submissionId, Fingerprint(entry, merged, couponCode, customer?.Id), cancellationToken);

        switch (reservation.Kind)
        {
            case IdempotencyOutcomeKind.Replay:
            {
                var existing = await _orders.GetByIdAsync(reservation.OrderId!, cancellationToken);
                return existing is null
                    ? Result<AdminOrderEntryResult>.Fail(AppError.Of(ErrorCodes.NotFound, "The order was not found."))
                    : Result<AdminOrderEntryResult>.Ok(new AdminOrderEntryResult(existing, IsReplay: true));
            }
            case IdempotencyOutcomeKind.PayloadConflict:
                return Result<AdminOrderEntryResult>.Fail(AppError.Of(
                    ErrorCodes.IdempotencyKeyReuse,
                    "This form was already submitted with different content. Reload the page and enter the order again."));
            case IdempotencyOutcomeKind.InProgress:
                return Result<AdminOrderEntryResult>.Fail(AppError.Of(
                    ErrorCodes.CheckoutInProgress, "This order is still being saved. Wait a moment and reload the page."));
        }

        var recordId = reservation.RecordId!;

        try
        {
            var outcome = await _runner.ExecuteAsync(
                async (attempt, ct) =>
                {
                    var now = attempt.Clock.UtcNow;

                    var infos = await attempt.Products.GetCheckoutVariantsAsync(merged.Keys, ct);
                    var byId = infos.ToDictionary(info => info.VariantId, StringComparer.Ordinal);
                    if (byId.Count != merged.Count
                        || merged.Keys.Any(id => !byId.ContainsKey(id))
                        || byId.Values.Any(info => !info.ProductPublished || !info.VariantActive))
                    {
                        return Result<string>.Fail(AppError.Validation(
                            new Dictionary<string, string[]> { ["items"] = new[] { "One or more items are no longer available." } },
                            "One or more items are no longer available."));
                    }

                    var lines = merged
                        .OrderBy(pair => pair.Key, StringComparer.Ordinal)
                        .Select(pair => (Info: byId[pair.Key], Quantity: pair.Value))
                        .ToList();

                    var pricingLines = lines
                        .Select(line => new PricingLineInput(line.Info.VariantId, line.Info.Price, line.Quantity))
                        .ToList();
                    var subtotal = pricingLines.Sum(line => line.UnitPrice * line.Quantity);

                    PricingDiscount? discount = null;
                    if (couponCode.Length > 0)
                    {
                        var coupon = await attempt.Discounts.GetByCodeAsync(couponCode, ct);
                        var problem = QuoteCheckoutQueryHandler.EvaluateCoupon(coupon, subtotal, now);
                        if (problem is not null)
                        {
                            return Result<string>.Fail(AppError.Validation(
                                new Dictionary<string, string[]> { ["discountCode"] = new[] { problem } }, problem));
                        }

                        discount = new PricingDiscount(
                            coupon!.Code, coupon.Type, coupon.Value, coupon.MinOrderAmount, coupon.MaxDiscount,
                            coupon.ExpiryDateUtc, coupon.UsageLimit, coupon.CurrentUsage, coupon.IsActive);
                    }

                    // A waived delivery fee is "free shipping from a subtotal of zero".
                    var totals = PricingService.Calculate(
                        pricingLines,
                        discount,
                        now,
                        entry.WaiveDeliveryFee ? 0m : _settings.FreeShippingThreshold,
                        _settings.StandardShippingFee);

                    var orderId = $"ord-{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}-{Random.Shared.Next(100000, 999999)}";
                    var movements = new Dictionary<string, StockMovement>(StringComparer.Ordinal);

                    foreach (var line in lines)
                    {
                        var movement = await attempt.Products.TryDeductStockAsync(
                            line.Info.VariantId, line.Quantity, now, ct);

                        if (movement is null)
                        {
                            var label = line.Info.ShadeName?.En ?? line.Info.Size ?? line.Info.Sku;
                            var message = $"Only {line.Info.Stock} remaining for \"{line.Info.ProductName.En}\" ({label}).";
                            return Result<string>.Fail(new AppError(
                                ErrorCodes.InsufficientStock,
                                message,
                                new Dictionary<string, string[]> { ["items"] = new[] { message } }));
                        }

                        movements[line.Info.VariantId] = movement.Value;

                        await attempt.Inventory.AddAdjustmentAsync(new Domain.Inventory.InventoryAdjustment
                        {
                            ProductId = line.Info.ProductId,
                            VariantId = line.Info.VariantId,
                            Delta = -line.Quantity,
                            PreviousStock = movement.Value.PreviousStock,
                            NewStock = movement.Value.NewStock,
                            Reason = "Order placed by an administrator",
                            ActorId = actorId,
                            OrderId = orderId,
                            OccurredAtUtc = now
                        }, ct);
                    }

                    if (totals.AppliedDiscountCode is not null)
                    {
                        if (await attempt.Discounts.TryRedeemAsync(totals.AppliedDiscountCode, now, ct) == 0)
                        {
                            return Result<string>.Fail(AppError.Validation(
                                new Dictionary<string, string[]> { ["discountCode"] = new[] { "This coupon usage limit has been reached." } },
                                "This coupon usage limit has been reached."));
                        }
                    }

                    var order = new Order
                    {
                        Id = orderId,
                        OrderNumber = await attempt.Numbers.NextAsync(ct),
                        CustomerId = customer?.Id,
                        CustomerEmail = customer?.Email.ToLowerInvariant(),
                        GuestSessionId = null,
                        Origin = OrderOrigin.Admin,
                        ShippingAddress = entry.ShippingAddress!.ToDomain(),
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
                                Note = HistoryNote(entry.Note, entry.WaiveDeliveryFee)
                            }
                        }
                    };

                    foreach (var line in lines)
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
                // A lost COMMIT acknowledgement: the completed idempotency record proves the order exists.
                async (attempt, ct) =>
                {
                    var committed = await attempt.Idempotency.FindOrderIdAsync(scope, submissionId, ct);
                    return committed is null ? null : Result<string>.Ok(committed);
                });

            if (!outcome.IsSuccess)
            {
                await _idempotency.ReleaseAsync(recordId, cancellationToken);
                return Result<AdminOrderEntryResult>.Fail(outcome.Error!);
            }

            var dto = await _orders.GetByIdAsync(outcome.Value!, cancellationToken);
            return dto is null
                ? Result<AdminOrderEntryResult>.Fail(
                    AppError.Of(ErrorCodes.InternalError, "The order was saved but could not be loaded."))
                : Result<AdminOrderEntryResult>.Ok(new AdminOrderEntryResult(dto, IsReplay: false));
        }
        catch
        {
            await _idempotency.ReleaseAsync(recordId, cancellationToken);
            throw;
        }
    }

    private static Dictionary<string, string[]> ValidateAddress(ShippingAddressDto? address)
    {
        var errors = AddressValidator.Validate(address.ToAddressInput())
            .ToDictionary(pair => AddressPrefix + pair.Key, pair => pair.Value, StringComparer.Ordinal);

        if (address is null)
        {
            return errors;
        }

        // The columns are bounded; a friendly message beats a database error.
        void Limit(string field, string? value, int max)
        {
            if (value is not null && value.Trim().Length > max && !errors.ContainsKey(AddressPrefix + field))
            {
                errors[AddressPrefix + field] = new[] { $"At most {max} characters." };
            }
        }

        Limit("fullName", address.FullName, 200);
        Limit("mobileNumber", address.MobileNumber, 32);
        Limit("governorate", address.Governorate, 120);
        Limit("city", address.City, 120);
        Limit("streetAddress", address.StreetAddress, 400);
        Limit("buildingApt", address.BuildingApt, 200);
        Limit("deliveryNotes", address.DeliveryNotes, 500);
        return errors;
    }

    /// <summary>
    /// What the order's first history entry says. The history is shown to the customer, so it says plainly that an
    /// administrator entered the order and that the delivery fee was waived (the total alone would not tell why).
    /// </summary>
    private static string HistoryNote(string? note, bool deliveryFeeWaived)
    {
        var prefix = deliveryFeeWaived
            ? "Order entered by an administrator (cash on delivery, delivery fee waived)"
            : "Order entered by an administrator (cash on delivery)";
        var text = string.IsNullOrWhiteSpace(note) ? prefix : $"{prefix}: {note.Trim()}";
        return text.Length <= 500 ? text : text[..500];
    }

    /// <summary>Identifies the content of a submission so the same id with other content is told apart from a replay.</summary>
    private static string Fingerprint(
        AdminOrderEntry entry, IReadOnlyDictionary<string, int> merged, string couponCode, string? customerId)
    {
        var address = entry.ShippingAddress;
        var canonical = string.Join(
            "\n",
            string.Join(";", merged.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => $"{pair.Key}={pair.Value}")),
            couponCode,
            customerId ?? string.Empty,
            entry.WaiveDeliveryFee ? "waive" : "charge",
            entry.Note?.Trim() ?? string.Empty,
            address?.FullName?.Trim(),
            address?.MobileNumber?.Trim(),
            address?.Governorate?.Trim(),
            address?.City?.Trim(),
            address?.StreetAddress?.Trim(),
            address?.BuildingApt?.Trim(),
            address?.DeliveryNotes?.Trim());

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
    }
}
