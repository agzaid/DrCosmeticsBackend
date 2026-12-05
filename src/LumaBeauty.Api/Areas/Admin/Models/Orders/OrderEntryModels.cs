using System.ComponentModel.DataAnnotations;
using LumaBeauty.Api.Areas.Admin.Infrastructure;
using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Checkout;
using LumaBeauty.Application.Common;

namespace LumaBeauty.Api.Areas.Admin.Models.Orders;

/// <summary>
/// The new-order form. It carries no prices and no totals: the server prices every line when the order is placed, so
/// the only things an administrator can send about money are the coupon code and "waive the delivery fee".
/// </summary>
public sealed class OrderEntryForm
{
    /// <summary>The most different items one order may hold (a guard on the size of the post, not a business rule).</summary>
    public const int MaxLines = 50;

    /// <summary>Identifies this form, so posting it twice (a double click, a reload) places one order.</summary>
    [StringLength(64, ErrorMessage = "Reload the page and try again.")]
    public string? SubmissionId { get; set; }

    /// <summary>The customer account the order is attached to, or empty for a customer without one.</summary>
    [StringLength(450)]
    public string? CustomerId { get; set; }

    [StringLength(200, ErrorMessage = "At most 200 characters.")]
    public string? FullName { get; set; }

    [StringLength(32, ErrorMessage = "At most 32 characters.")]
    public string? MobileNumber { get; set; }

    [StringLength(120, ErrorMessage = "At most 120 characters.")]
    public string? Governorate { get; set; }

    [StringLength(120, ErrorMessage = "At most 120 characters.")]
    public string? City { get; set; }

    [StringLength(400, ErrorMessage = "At most 400 characters.")]
    public string? StreetAddress { get; set; }

    [StringLength(200, ErrorMessage = "At most 200 characters.")]
    public string? BuildingApt { get; set; }

    [StringLength(500, ErrorMessage = "At most 500 characters.")]
    public string? DeliveryNotes { get; set; }

    [StringLength(64, ErrorMessage = "At most 64 characters.")]
    public string? DiscountCode { get; set; }

    public bool WaiveDeliveryFee { get; set; }

    /// <summary>Recorded with the order's first status entry (the order's history shows it).</summary>
    [StringLength(400, ErrorMessage = "At most 400 characters.")]
    public string? Note { get; set; }

    [MaxLength(MaxLines, ErrorMessage = "An order can hold at most 50 different items.")]
    public List<OrderEntryLineForm> Lines { get; set; } = new();

    public AdminOrderEntry ToEntry() => new(
        Lines.Select(line => new AdminOrderEntryLine(line.VariantId, line.Quantity)).ToList(),
        new ShippingAddressDto(
            FullName ?? string.Empty,
            MobileNumber ?? string.Empty,
            Governorate ?? string.Empty,
            City ?? string.Empty,
            StreetAddress ?? string.Empty,
            BuildingApt,
            DeliveryNotes),
        string.IsNullOrWhiteSpace(CustomerId) ? null : CustomerId.Trim(),
        DiscountCode,
        WaiveDeliveryFee,
        Note);

    /// <summary>Starts the form for a customer: the account, their name and mobile, and their default (or first) address.</summary>
    public void StartFor(CustomerDetailsDto customer)
    {
        CustomerId = customer.Id;
        FullName = customer.FullName;
        MobileNumber = customer.MobileNumber;

        var address = customer.Addresses.FirstOrDefault(candidate => candidate.IsDefault) ?? customer.Addresses.FirstOrDefault();
        if (address is null)
        {
            return;
        }

        FullName = address.FullName;
        MobileNumber = address.MobileNumber;
        Governorate = address.Governorate;
        City = address.City;
        StreetAddress = address.StreetAddress;
        BuildingApt = address.BuildingApt;
        DeliveryNotes = address.DeliveryNotes;
    }
}

public sealed class OrderEntryLineForm
{
    [StringLength(64)]
    public string? VariantId { get; set; }

    /// <summary>Checked by the handler (whole numbers from 1 to 99), which words the refusal.</summary>
    public int Quantity { get; set; } = 1;
}

/// <summary>One row of the items table as the page shows it.</summary>
/// <param name="Info">What the quote knows about the variant; null when the variant could not be priced (it is gone, or off sale).</param>
public sealed record OrderEntryLineView(string VariantId, int Quantity, QuoteLineDto? Info)
{
    public decimal? LineTotal => Info is null ? null : Info.UnitPrice * Quantity;
}

/// <summary>What the new-order page shows besides the form's own fields.</summary>
/// <param name="Totals">The server's figures for the lines as they are now; null when there is nothing to price.</param>
/// <param name="Customer">The attached customer's name and e-mail, for the chip above the address fields.</param>
public sealed record OrderEntryDisplay(
    IReadOnlyList<OrderEntryLineView> Lines,
    OrderTotalsView? Totals,
    CustomerIdentityDto? Customer,
    IReadOnlyList<string> Governorates);

/// <summary>The figures of a preview, already formatted for the page (the server owns how money is written).</summary>
/// <param name="Discount">The discount as a negative amount, or null when none applies.</param>
/// <param name="Delivery">The fee, or "Free".</param>
public sealed record OrderTotalsView(
    string Subtotal,
    string? Discount,
    string? DiscountCode,
    string Delivery,
    string Total,
    IReadOnlyList<string> Issues,
    IReadOnlyList<OrderTotalsLine> Lines)
{
    public static OrderTotalsView From(CheckoutQuoteDto quote) => new(
        AdminFormat.Money(quote.Subtotal),
        quote.DiscountAmount > 0m ? "-" + AdminFormat.Money(quote.DiscountAmount) : null,
        quote.AppliedDiscountCode,
        quote.DeliveryFee == 0m ? "Free" : AdminFormat.Money(quote.DeliveryFee),
        AdminFormat.Money(quote.Total),
        quote.Issues.Select(issue => issue.Message).ToList(),
        quote.Lines
            .Select(line => new OrderTotalsLine(
                line.VariantId,
                line.Quantity,
                AdminFormat.Money(line.UnitPrice),
                AdminFormat.Money(line.LineTotal),
                line.AvailableStock))
            .ToList());
}

public sealed record OrderTotalsLine(string VariantId, int Quantity, string UnitPrice, string LineTotal, int Stock);

/// <summary>The body the page's script posts to ask for the figures of the lines it is showing.</summary>
public sealed record OrderPreviewRequest(
    IReadOnlyList<OrderPreviewLine>? Lines,
    string? DiscountCode,
    bool WaiveDeliveryFee,
    string? Governorate = null);

public sealed record OrderPreviewLine(string? VariantId, int Quantity);

/// <summary>An expected "no" (an empty list, an item gone) is <c>Ok = false</c> with a message, not an HTTP error.</summary>
public sealed record OrderPreviewResponse(bool Ok, string? Message, OrderTotalsView? Totals);

/// <summary>A variant offered by the item search.</summary>
public sealed record VariantOption(
    string VariantId,
    string Name,
    string Brand,
    string Sku,
    string? Shade,
    string? Size,
    string Price,
    int Stock,
    string? Image)
{
    public static VariantOption From(OrderEntryVariantDto variant) => new(
        variant.VariantId,
        variant.ProductName,
        variant.Brand,
        variant.Sku,
        variant.Shade,
        variant.Size,
        AdminFormat.Money(variant.Price),
        variant.Stock,
        variant.Image);
}

/// <summary>A customer offered by the customer search.</summary>
/// <param name="CannotSignIn">Blocked or temporarily locked out: still a customer an order can be placed for, but worth a warning.</param>
public sealed record CustomerOption(string Id, string FullName, string Email, string? Mobile, bool CannotSignIn);

/// <summary>A chosen customer's contact details and saved addresses, to fill the address fields from.</summary>
public sealed record CustomerAddressBook(
    string Id,
    string FullName,
    string Email,
    string? Mobile,
    IReadOnlyList<SavedAddress> Addresses);

public sealed record SavedAddress(
    string Id,
    string Label,
    string FullName,
    string MobileNumber,
    string Governorate,
    string City,
    string StreetAddress,
    string? BuildingApt,
    string? DeliveryNotes,
    bool IsDefault);

/// <summary>The governorates the storefront's checkout offers, by the English name it stores on an order.</summary>
public static class EgyptGovernorates
{
    public static readonly IReadOnlyList<string> Names = new[]
    {
        "Cairo",
        "Giza",
        "Alexandria",
        "Qalyubia",
        "Dakahlia (Mansoura)",
        "Gharbia (Tanta)",
        "Sharqia (Zagazig)",
        "Monufia",
        "Beheira",
        "Kafr El Sheikh",
        "Damietta",
        "Port Said",
        "Ismailia",
        "Suez",
        "Fayoum",
        "Beni Suef",
        "Minya",
        "Assiut",
        "Sohag",
        "Qena",
        "Luxor",
        "Aswan",
        "Red Sea (Hurghada / Gouna)",
        "South Sinai (Sharm El Sheikh)"
    };
}
