using System.Globalization;
using System.Net;
using System.Text;
using LumaBeauty.Application.Common;

namespace LumaBeauty.Application.Checkout;

/// <param name="ToAddress">The shop owner's inbox for new-order mail. Empty switches the notification off.</param>
public sealed record OrderNotificationSettings(string? ToAddress)
{
    public bool IsEnabled => !string.IsNullOrWhiteSpace(ToAddress);
}

/// <summary>
/// The "new order" email sent to the shop owner when a customer places an order. Customer-typed text (name, address,
/// notes, product names) is HTML-encoded for the HTML body.
/// </summary>
public static class OrderNotificationEmail
{
    public static EmailMessage Build(string toAddress, OrderDto order)
    {
        var address = order.ShippingAddress;
        var subject = $"New order {order.OrderNumber} - {Money(order.Total)} {order.Currency}";
        var location = string.Join(", ", new[] { address.StreetAddress, address.BuildingApt, address.City, address.Governorate }
            .Where(part => !string.IsNullOrWhiteSpace(part)));
        var customerEmail = string.IsNullOrWhiteSpace(order.CustomerEmail) ? "-" : order.CustomerEmail;
        var payment = order.PaymentMethod == "cash_on_delivery" ? "Cash on delivery" : order.PaymentMethod;

        var text = new StringBuilder();
        text.AppendLine($"New order {order.OrderNumber}");
        text.AppendLine($"Placed: {order.CreatedAt:yyyy-MM-dd HH:mm} UTC");
        text.AppendLine($"Payment: {payment}");
        text.AppendLine();
        text.AppendLine("Customer");
        text.AppendLine($"  {address.FullName}");
        text.AppendLine($"  Mobile: {address.MobileNumber}");
        text.AppendLine($"  Email: {customerEmail}");
        text.AppendLine($"  Address: {location}");
        if (!string.IsNullOrWhiteSpace(address.DeliveryNotes))
        {
            text.AppendLine($"  Notes: {address.DeliveryNotes}");
        }

        text.AppendLine();
        text.AppendLine("Items");
        foreach (var item in order.Items)
        {
            text.AppendLine($"  {item.Quantity} x {ItemLabel(item)} @ {Money(item.UnitPrice)} = {Money(item.UnitPrice * item.Quantity)}");
        }

        text.AppendLine();
        text.AppendLine($"Subtotal: {Money(order.Subtotal)} {order.Currency}");
        if (order.DiscountAmount > 0)
        {
            text.AppendLine($"Discount{(order.DiscountCode is null ? "" : $" ({order.DiscountCode})")}: -{Money(order.DiscountAmount)} {order.Currency}");
        }

        text.AppendLine($"Delivery: {Money(order.DeliveryFee)} {order.Currency}");
        text.AppendLine($"Total: {Money(order.Total)} {order.Currency}");

        var rows = new StringBuilder();
        foreach (var item in order.Items)
        {
            rows.Append("<tr>")
                .Append($"<td style=\"padding:6px 8px;border-bottom:1px solid #E8D6D1;\">{Enc(ItemLabel(item))}</td>")
                .Append($"<td style=\"padding:6px 8px;border-bottom:1px solid #E8D6D1;text-align:center;\">{item.Quantity}</td>")
                .Append($"<td style=\"padding:6px 8px;border-bottom:1px solid #E8D6D1;text-align:right;\">{Money(item.UnitPrice * item.Quantity)}</td>")
                .Append("</tr>");
        }

        var discountRow = order.DiscountAmount > 0
            ? $"<p style=\"margin:2px 0;\">Discount{(order.DiscountCode is null ? "" : $" ({Enc(order.DiscountCode)})")}: -{Money(order.DiscountAmount)} {Enc(order.Currency)}</p>"
            : string.Empty;
        var notesRow = string.IsNullOrWhiteSpace(address.DeliveryNotes)
            ? string.Empty
            : $"<br>Notes: {Enc(address.DeliveryNotes)}";

        var html = $$"""
            <!doctype html>
            <html lang="en"><head><meta charset="utf-8"></head>
            <body style="margin:0;padding:16px;background:#FAF7F5;font-family:Tahoma,Arial,sans-serif;font-size:15px;color:#2D1E2F;">
            <div style="max-width:560px;margin:0 auto;background:#FFFFFF;border:1px solid #E8D6D1;border-radius:12px;padding:24px;">
              <h2 style="margin:0 0 4px 0;color:#3B2332;">New order {{Enc(order.OrderNumber)}}</h2>
              <p style="margin:0 0 16px 0;color:#8B6E7E;">{{order.CreatedAt:yyyy-MM-dd HH:mm}} UTC &middot; {{Enc(payment)}}</p>
              <p style="margin:0 0 16px 0;"><strong>{{Enc(address.FullName)}}</strong><br>
                Mobile: {{Enc(address.MobileNumber)}}<br>
                Email: {{Enc(customerEmail)}}<br>
                Address: {{Enc(location)}}{{notesRow}}</p>
              <table role="presentation" width="100%" cellpadding="0" cellspacing="0" style="border-collapse:collapse;">
                <tr><th style="text-align:left;padding:6px 8px;">Item</th><th style="padding:6px 8px;">Qty</th><th style="text-align:right;padding:6px 8px;">Price</th></tr>
                {{rows}}
              </table>
              <p style="margin:16px 0 2px 0;">Subtotal: {{Money(order.Subtotal)}} {{Enc(order.Currency)}}</p>
              {{discountRow}}
              <p style="margin:2px 0;">Delivery: {{Money(order.DeliveryFee)}} {{Enc(order.Currency)}}</p>
              <p style="margin:6px 0 0 0;font-size:17px;"><strong>Total: {{Money(order.Total)}} {{Enc(order.Currency)}}</strong></p>
            </div>
            </body></html>
            """;

        return new EmailMessage(toAddress, "Dr Cosmetics", subject, html, text.ToString());
    }

    private static string ItemLabel(OrderItemDto item)
    {
        var parts = new List<string> { item.ProductName.En };
        if (!string.IsNullOrWhiteSpace(item.Brand))
        {
            parts.Insert(0, item.Brand);
        }

        var variant = item.ShadeName?.En ?? item.Size;
        if (!string.IsNullOrWhiteSpace(variant))
        {
            parts.Add($"({variant})");
        }

        return string.Join(' ', parts);
    }

    private static string Money(decimal value) => value.ToString("0.##", CultureInfo.InvariantCulture);

    private static string Enc(string? value) => WebUtility.HtmlEncode(value ?? string.Empty);
}
