using System.Globalization;
using System.Text.RegularExpressions;
using LumaBeauty.Infrastructure.Seed;

namespace LumaBeauty.LegacyData.Reconcile;

/// <summary>
/// What SQL Server must hold, computed straight from the raw source document. This deliberately does not use
/// the importer; it applies only the documented normalisation rules: SKUs and coupon codes upper-cased,
/// timestamps as UTC, optional address fields trimmed (blank becomes NULL), payment inferred from the order
/// status (Delivered means collected, at <c>updatedAt</c>, by <c>legacy-import</c>), the brand a product
/// references but the source lacks created as <c>{slug, name, "Egypt"}</c>, and category/banner sort orders
/// taken from the document order.
/// Brands and categories are keyed by slug, never by row id: the id is an opaque key minted at import time
/// that the source cannot know, so a product row compares the brand's name and the category's slug instead.
/// </summary>
internal sealed partial class ExpectedState
{
    private static readonly string[] Finishes = ["Matte", "Dewy", "Radiant", "Satin", "Natural"];
    private static readonly string[] Coverages = ["Sheer", "Medium", "Full"];
    private static readonly string[] OrderStatuses = ["Pending", "Confirmed", "Shipped", "Delivered", "Cancelled"];

    private readonly List<string> _problems = new();

    private ExpectedState()
    {
    }

    public RowSet Categories { get; } = new("categories");
    public RowSet Brands { get; } = new("brands");
    public RowSet Banners { get; } = new("banners");
    public RowSet Coupons { get; } = new("coupons");
    public RowSet Products { get; } = new("products");
    public RowSet ProductImages { get; } = new("product images");
    public RowSet SkinTypes { get; } = new("product skin types");
    public RowSet Variants { get; } = new("variants");
    public RowSet Orders { get; } = new("orders");
    public RowSet OrderItems { get; } = new("order items");
    public RowSet OrderHistory { get; } = new("order status history");

    /// <summary>Source values the import cannot represent faithfully (so equality can never be proven for them).</summary>
    public IReadOnlyList<string> SourceProblems => _problems;

    /// <summary>Highest numeric suffix among source order numbers shaped like <c>LUM-123456</c>.</summary>
    public long HighestOrderNumber { get; private set; }

    [GeneratedRegex(@"\ALUM-(?<n>\d+)\z", RegexOptions.CultureInvariant)]
    private static partial Regex OrderNumberPattern();

    public static ExpectedState Build(LegacyDataset source, bool includeOrders, bool ignoreStock)
    {
        var state = new ExpectedState();
        state.AddCatalog(source, ignoreStock);
        if (includeOrders)
        {
            state.AddOrders(source);
        }

        return state;
    }

    private void AddCatalog(LegacyDataset source, bool ignoreStock)
    {
        var brandNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var brand in source.Brands)
        {
            Brands.Add(brand.Id, new Row()
                .Set("Slug", brand.Id)
                .Set("Name", brand.Name)
                .Set("Origin", brand.Origin ?? string.Empty)
                .Set("LogoUrl", brand.LogoUrl));
            brandNames.Add(brand.Name);
        }

        foreach (var product in source.Products)
        {
            if (brandNames.Add(product.Brand))
            {
                var slug = Slug(product.Brand);
                Brands.Add(slug, new Row()
                    .Set("Slug", slug)
                    .Set("Name", product.Brand)
                    .Set("Origin", "Egypt")
                    .Set("LogoUrl", null));
            }
        }

        var categoryIndex = 0;
        foreach (var category in source.Categories)
        {
            Categories.Add(category.Id, new Row()
                .Set("Slug", category.Id)
                .Set("NameEn", category.Name.En)
                .Set("NameAr", category.Name.Ar)
                .Set("DescriptionEn", category.Description.En)
                .Set("DescriptionAr", category.Description.Ar)
                .Set("IconName", category.IconName ?? string.Empty)
                .Set("ImageUrl", category.ImageUrl ?? string.Empty)
                .Set("SortOrder", categoryIndex++));
        }

        var bannerIndex = 0;
        foreach (var banner in source.Banners)
        {
            Banners.Add(banner.Id, new Row()
                .Set("TitleEn", banner.Title.En)
                .Set("TitleAr", banner.Title.Ar)
                .Set("SubtitleEn", banner.Subtitle.En)
                .Set("SubtitleAr", banner.Subtitle.Ar)
                .Set("BadgeEn", banner.Badge.En)
                .Set("BadgeAr", banner.Badge.Ar)
                .Set("CtaTextEn", banner.CtaText.En)
                .Set("CtaTextAr", banner.CtaText.Ar)
                .Set("CtaCategory", banner.CtaCategory)
                .Set("ImageUrl", banner.ImageUrl ?? string.Empty)
                .Set("DiscountCode", banner.DiscountCode)
                .Set("Active", banner.Active)
                .Set("SortOrder", banner.Order == 0 ? bannerIndex++ : banner.Order));
        }

        foreach (var coupon in source.DiscountCodes)
        {
            var code = NormalizeKey(coupon.Code);
            Coupons.Add(code, new Row()
                .Set("Type", string.Equals(coupon.Type, "percentage", StringComparison.OrdinalIgnoreCase) ? "Percentage" : "Fixed")
                .Set("Value", coupon.Value)
                .Set("MinOrderAmount", coupon.MinOrderAmount)
                .Set("MaxDiscount", coupon.MaxDiscount)
                .Set("ExpiryDateUtc", Utc(coupon.ExpiryDate, $"coupons[{code}].expiryDate"))
                .Set("UsageLimit", coupon.UsageLimit)
                .Set("CurrentUsage", coupon.CurrentUsage)
                .Set("IsActive", coupon.Active));
        }

        foreach (var product in source.Products)
        {
            var createdAt = Utc(product.CreatedAt, $"products[{product.Id}].createdAt");
            Products.Add(product.Id, new Row()
                .Set("NameEn", product.Name.En)
                .Set("NameAr", product.Name.Ar)
                .Set("DescriptionEn", product.Description.En)
                .Set("DescriptionAr", product.Description.Ar)
                .Set("IngredientsEn", product.Ingredients.En)
                .Set("IngredientsAr", product.Ingredients.Ar)
                .Set("HowToUseEn", product.HowToUse.En)
                .Set("HowToUseAr", product.HowToUse.Ar)
                .Set("BrandName", product.Brand)
                .Set("CategorySlug", product.Category)
                .Set("SubCategory", product.SubCategory)
                .Set("Price", product.Price)
                .Set("OriginalPrice", product.OriginalPrice)
                .Set("Rating", product.Rating)
                .Set("ReviewsCount", product.ReviewsCount)
                .Set("Finish", Canonical(product.Finish, Finishes, $"products[{product.Id}].finish"))
                .Set("Coverage", Canonical(product.Coverage, Coverages, $"products[{product.Id}].coverage"))
                .Set("ShadeFamily", product.ShadeFamily)
                .Set("IsFeatured", product.IsFeatured ?? false)
                .Set("IsNewArrival", product.IsNewArrival ?? false)
                .Set("IsBestSeller", product.IsBestSeller ?? false)
                .Set("Status", string.Equals(product.Status, "archived", StringComparison.OrdinalIgnoreCase) ? "Archived" : "Published")
                .Set("CreatedAtUtc", createdAt));

            for (var index = 0; index < product.Images.Count; index++)
            {
                ProductImages.Add($"{product.Id}#{index}", new Row()
                    .Set("Url", product.Images[index])
                    .Set("SortOrder", index));
            }

            var skinTypes = product.SkinType ?? [];
            for (var index = 0; index < skinTypes.Count; index++)
            {
                SkinTypes.Add($"{product.Id}#{index}", new Row().Set("Value", skinTypes[index].ToLowerInvariant()));
            }

            foreach (var variant in product.Variants)
            {
                var row = new Row()
                    .Set("ProductId", product.Id)
                    .Set("Sku", NormalizeKey(variant.Sku))
                    .Set("ShadeNameEn", variant.ShadeName?.En)
                    .Set("ShadeNameAr", variant.ShadeName?.Ar)
                    .Set("ShadeHex", variant.ShadeHex)
                    .Set("Size", variant.Size)
                    .Set("Price", variant.Price)
                    .Set("IsActive", true)
                    .Set("CreatedAtUtc", createdAt);
                if (!ignoreStock)
                {
                    row.Set("Stock", variant.Stock);
                }

                Variants.Add(variant.Id, row);
            }
        }
    }

    private void AddOrders(LegacyDataset source)
    {
        foreach (var order in source.Orders)
        {
            var context = $"orders[{order.Id}]";
            var status = Canonical(order.Status, OrderStatuses, $"{context}.status") ?? "Pending";
            var collected = status == "Delivered";
            var updatedAt = Utc(order.UpdatedAt, $"{context}.updatedAt");
            var address = order.ShippingAddress;

            var match = OrderNumberPattern().Match(order.OrderNumber);
            if (match.Success
                && long.TryParse(match.Groups["n"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var suffix))
            {
                HighestOrderNumber = Math.Max(HighestOrderNumber, suffix);
            }

            Orders.Add(order.Id, new Row()
                .Set("OrderNumber", order.OrderNumber)
                .Set("CustomerId", order.CustomerId)
                .Set("CustomerEmail", order.CustomerEmail)
                .Set("GuestSessionId", null)
                .Set("Origin", order.CustomerId is null ? "LegacyImport" : "Customer")
                .Set("AddressFullName", Trimmed(address.FullName))
                .Set("AddressMobileNumber", Trimmed(address.MobileNumber))
                .Set("AddressGovernorate", Trimmed(address.Governorate))
                .Set("AddressCity", Trimmed(address.City))
                .Set("AddressStreetAddress", Trimmed(address.StreetAddress))
                .Set("AddressBuildingApt", BlankToNull(address.BuildingApt))
                .Set("AddressDeliveryNotes", BlankToNull(address.DeliveryNotes))
                .Set("Subtotal", order.Subtotal)
                .Set("DiscountAmount", order.DiscountAmount)
                .Set("DiscountCode", order.DiscountCode)
                .Set("DeliveryFee", order.DeliveryFee)
                .Set("Total", order.Total)
                .Set("Currency", "EGP")
                .Set("PaymentMethod", order.PaymentMethod ?? "cash_on_delivery")
                .Set("PaymentStatus", collected ? "Collected" : "Unpaid")
                .Set("PaymentCollectedAtUtc", collected ? updatedAt : null)
                .Set("PaymentCollectedBy", collected ? "legacy-import" : null)
                .Set("PaymentCollectedAmount", collected ? order.Total : null)
                .Set("Status", status)
                .Set("StockRestored", order.StockRestored ?? false)
                .Set("CreatedAtUtc", Utc(order.CreatedAt, $"{context}.createdAt"))
                .Set("UpdatedAtUtc", updatedAt));

            foreach (var item in order.Items)
            {
                OrderItems.Add($"{order.Id}_{item.ProductId}_{item.VariantId}", new Row()
                    .Set("OrderId", order.Id)
                    .Set("LineKey", $"{item.ProductId}_{item.VariantId}")
                    .Set("ProductId", item.ProductId)
                    .Set("ProductNameEn", item.ProductName.En)
                    .Set("ProductNameAr", item.ProductName.Ar)
                    .Set("Brand", item.Brand)
                    .Set("VariantId", item.VariantId)
                    .Set("VariantSku", item.VariantSku)
                    .Set("ShadeNameEn", item.ShadeName?.En)
                    .Set("ShadeNameAr", item.ShadeName?.Ar)
                    .Set("ShadeHex", item.ShadeHex)
                    .Set("Size", item.Size)
                    .Set("UnitPrice", item.UnitPrice)
                    .Set("Quantity", item.Quantity)
                    .Set("Image", item.Image ?? string.Empty)
                    .Set("StockAtPurchase", item.Stock));
            }

            for (var index = 0; index < order.StatusHistory.Count; index++)
            {
                var history = order.StatusHistory[index];
                var historyContext = $"{context}.statusHistory[{index}]";
                OrderHistory.Add($"{order.Id}#{index}", new Row()
                    .Set("Status", Canonical(history.Status, OrderStatuses, $"{historyContext}.status"))
                    .Set("ChangedAtUtc", Utc(history.ChangedAt, $"{historyContext}.changedAt"))
                    .Set("Note", history.Note));
            }
        }
    }

    private DateTime? Utc(string? value, string context)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            _problems.Add($"{context}: the source has no timestamp (an import would substitute the time of import, which cannot be verified)");
            return null;
        }

        if (!DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed))
        {
            _problems.Add($"{context}: '{value}' is not a valid timestamp");
            return null;
        }

        return parsed.UtcDateTime;
    }

    private string? Canonical(string? value, string[] names, string context)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var canonical = names.FirstOrDefault(name => string.Equals(name, value, StringComparison.OrdinalIgnoreCase));
        if (canonical is null)
        {
            _problems.Add($"{context}: '{value}' is not one of {string.Join(", ", names)} (the import would drop or replace it)");
        }

        return canonical;
    }

    private static string NormalizeKey(string? value) => (value ?? string.Empty).Trim().ToUpperInvariant();

    private static string Trimmed(string? value) => (value ?? string.Empty).Trim();

    private static string? BlankToNull(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string Slug(string value) =>
        new string(value.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : '-').ToArray()).Trim('-');
}
