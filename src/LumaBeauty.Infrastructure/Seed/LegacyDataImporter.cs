using System.Globalization;
using System.Text.RegularExpressions;
using LumaBeauty.Domain.Catalog;
using LumaBeauty.Domain.Common;
using LumaBeauty.Domain.Orders;
using LumaBeauty.Domain.Promotions;
using LumaBeauty.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace LumaBeauty.Infrastructure.Seed;

public enum LegacyImportScope
{
    /// <summary>Categories, brands (including the missing-brand fix), banners, coupons, products, variants, images.</summary>
    Catalog,

    /// <summary><see cref="Catalog"/> plus orders, order items and status history.</summary>
    Full
}

/// <summary>What one import wrote (or, for a dry run, would have written).</summary>
public sealed record LegacyImportResult(
    bool DryRun,
    int Categories,
    int Brands,
    int Banners,
    int DiscountCodes,
    int Products,
    int Variants,
    int ProductImages,
    int Orders,
    int OrderItems,
    int OrderStatusHistoryRows,
    long? OrderNumberSeqRestartedAt);

/// <summary>The target database cannot take the import (it already holds data).</summary>
public sealed class LegacyImportRefusedException : InvalidOperationException
{
    public LegacyImportRefusedException(string message) : base(message)
    {
    }
}

/// <summary>
/// Maps a <see cref="LegacyDataset"/> onto the domain model and writes it in ONE database transaction:
/// all-or-nothing, rolled back on any failure, and rolled back on purpose for a dry run. It refuses to run
/// against a database that already holds products or orders. After orders are written the order-number
/// sequence is moved past the highest imported <c>LUM-</c> number so a generated number can never collide.
/// </summary>
public sealed class LegacyDataImporter
{
    private const long FirstOrderNumber = 100001;
    private const string ImportActor = "legacy-import";

    private static readonly Regex OrderNumberSuffix = new(
        @"\ALUM-(?<n>\d+)\z", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private readonly ApplicationDbContext _db;
    private readonly ILogger _logger;

    public LegacyDataImporter(ApplicationDbContext db, ILogger logger)
    {
        _db = db;
        _logger = logger;
    }

    [Flags]
    private enum Parts
    {
        Catalog = 1,
        Orders = 2
    }

    /// <summary>Imports into a database that holds no products and no orders.</summary>
    public Task<LegacyImportResult> ImportAsync(
        LegacyDataset dataset,
        LegacyImportScope scope,
        bool dryRun = false,
        CancellationToken cancellationToken = default) =>
        RunAsync(
            dataset,
            scope == LegacyImportScope.Full ? Parts.Catalog | Parts.Orders : Parts.Catalog,
            dryRun,
            cancellationToken);

    /// <summary>Imports only the orders into an existing catalog; refuses when orders already exist.</summary>
    public Task<LegacyImportResult> ImportOrdersAsync(
        LegacyDataset dataset,
        CancellationToken cancellationToken = default) =>
        RunAsync(dataset, Parts.Orders, dryRun: false, cancellationToken);

    private Task<LegacyImportResult> RunAsync(
        LegacyDataset dataset, Parts parts, bool dryRun, CancellationToken cancellationToken)
    {
        var strategy = _db.Database.CreateExecutionStrategy();
        return strategy.ExecuteAsync(async token =>
        {
            _db.ChangeTracker.Clear();
            try
            {
                await using var transaction = await _db.Database.BeginTransactionAsync(token);
                await EnsureTargetIsEmptyAsync(parts, token);

                var now = DateTime.UtcNow;
                var result = new LegacyImportResult(dryRun, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, null);

                if (parts.HasFlag(Parts.Catalog))
                {
                    result = AddCatalog(dataset, now, result);
                    await _db.SaveChangesAsync(token);
                }

                if (parts.HasFlag(Parts.Orders))
                {
                    result = AddOrders(dataset, now, result);
                    await _db.SaveChangesAsync(token);
                    result = result with
                    {
                        OrderNumberSeqRestartedAt = await AdvanceOrderNumberSequenceAsync(dataset, token)
                    };
                }

                if (dryRun)
                {
                    await transaction.RollbackAsync(token);
                }
                else
                {
                    await transaction.CommitAsync(token);
                }

                _logger.LogInformation(
                    "{Mode} {Products} products, {Categories} categories, {Brands} brands, {Orders} orders.",
                    dryRun ? "Dry run of" : "Imported", result.Products, result.Categories, result.Brands, result.Orders);
                return result;
            }
            finally
            {
                // A rolled-back or failed attempt must not leave phantom "Unchanged" entities behind.
                _db.ChangeTracker.Clear();
            }
        }, cancellationToken);
    }

    private async Task EnsureTargetIsEmptyAsync(Parts parts, CancellationToken cancellationToken)
    {
        if (parts.HasFlag(Parts.Catalog) && await _db.Products.AnyAsync(cancellationToken))
        {
            throw new LegacyImportRefusedException(
                "Refusing to import: the target database already contains products. Nothing was written.");
        }

        if (await _db.Orders.AnyAsync(cancellationToken))
        {
            throw new LegacyImportRefusedException(
                "Refusing to import: the target database already contains orders. Nothing was written.");
        }
    }

    private LegacyImportResult AddCatalog(LegacyDataset dataset, DateTime now, LegacyImportResult result)
    {
        // The prototype names brands and categories by a slug. Each becomes a key of its own here; the slug stays on
        // the row, because storefront links and banner buttons carry it.
        var brandIds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var categoryIds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var brands = 0;

        foreach (var brand in dataset.Brands)
        {
            var id = $"brand-{Guid.NewGuid():N}";
            _db.Brands.Add(new Brand
            {
                Id = id,
                Slug = brand.Id,
                Name = brand.Name,
                Origin = brand.Origin ?? string.Empty,
                LogoUrl = brand.LogoUrl
            });
            brandIds[brand.Name] = id;
            brands++;
        }

        // The prototype references a brand that does not exist in its brand collection
        // ("Botanica Haircare"). Create any missing reference so the import is lossless.
        foreach (var product in dataset.Products)
        {
            if (!brandIds.ContainsKey(product.Brand))
            {
                var id = $"brand-{Guid.NewGuid():N}";
                _db.Brands.Add(new Brand
                {
                    Id = id,
                    Slug = Slug(product.Brand),
                    Name = product.Brand,
                    Origin = "Egypt"
                });
                brandIds[product.Brand] = id;
                brands++;
            }
        }

        var categoryIndex = 0;
        foreach (var category in dataset.Categories)
        {
            var id = $"cat-{Guid.NewGuid():N}";
            _db.Categories.Add(new Category
            {
                Id = id,
                Slug = category.Id,
                Name = Localized(category.Name),
                Description = Localized(category.Description),
                IconName = category.IconName ?? string.Empty,
                ImageUrl = category.ImageUrl ?? string.Empty,
                SortOrder = categoryIndex++
            });
            categoryIds[category.Id] = id;
        }

        var bannerIndex = 0;
        foreach (var banner in dataset.Banners)
        {
            _db.PromotionalBanners.Add(new PromotionalBanner
            {
                Id = banner.Id,
                Title = Localized(banner.Title),
                Subtitle = Localized(banner.Subtitle),
                Badge = Localized(banner.Badge),
                CtaText = Localized(banner.CtaText),
                CtaCategory = banner.CtaCategory,
                ImageUrl = banner.ImageUrl ?? string.Empty,
                DiscountCode = banner.DiscountCode,
                Active = banner.Active,
                SortOrder = banner.Order == 0 ? bannerIndex++ : banner.Order
            });
        }

        foreach (var discount in dataset.DiscountCodes)
        {
            _db.DiscountCodes.Add(new DiscountCode
            {
                Code = DiscountCode.NormalizeCode(discount.Code),
                Type = string.Equals(discount.Type, "percentage", StringComparison.OrdinalIgnoreCase)
                    ? DiscountType.Percentage
                    : DiscountType.Fixed,
                Value = discount.Value,
                MinOrderAmount = discount.MinOrderAmount,
                MaxDiscount = discount.MaxDiscount,
                ExpiryDateUtc = ParseDate(discount.ExpiryDate, now),
                UsageLimit = discount.UsageLimit,
                CurrentUsage = discount.CurrentUsage,
                IsActive = discount.Active,
                CreatedAtUtc = now
            });
        }

        var variants = 0;
        var images = 0;
        foreach (var product in dataset.Products)
        {
            var entity = new Product
            {
                Id = product.Id,
                Name = Localized(product.Name),
                BrandId = brandIds[product.Brand],
                CategoryId = categoryIds[product.Category],
                SubCategory = product.SubCategory,
                Description = Localized(product.Description),
                Ingredients = Localized(product.Ingredients),
                HowToUse = Localized(product.HowToUse),
                Price = product.Price,
                OriginalPrice = product.OriginalPrice,
                Rating = product.Rating,
                ReviewsCount = product.ReviewsCount,
                SkinTypes = product.SkinType?.Select(value => value.ToLowerInvariant()).ToList() ?? new List<string>(),
                Finish = ParseEnum<MakeupFinish>(product.Finish),
                Coverage = ParseEnum<Coverage>(product.Coverage),
                ShadeFamily = product.ShadeFamily,
                IsFeatured = product.IsFeatured ?? false,
                IsNewArrival = product.IsNewArrival ?? false,
                IsBestSeller = product.IsBestSeller ?? false,
                Status = string.Equals(product.Status, "archived", StringComparison.OrdinalIgnoreCase)
                    ? ProductStatus.Archived
                    : ProductStatus.Published,
                CreatedAtUtc = ParseDate(product.CreatedAt, now),
                UpdatedAtUtc = now
            };

            var imageIndex = 0;
            foreach (var image in product.Images)
            {
                entity.Images.Add(new ProductImage
                {
                    ProductId = product.Id,
                    Url = image,
                    SortOrder = imageIndex++
                });
                images++;
            }

            var variantIndex = 0;
            foreach (var variant in product.Variants)
            {
                entity.Variants.Add(new ProductVariant
                {
                    Id = variant.Id,
                    ProductId = product.Id,
                    SortOrder = variantIndex++,
                    Sku = ProductVariant.NormalizeSku(variant.Sku),
                    ShadeName = variant.ShadeName is null ? null : Localized(variant.ShadeName),
                    ShadeHex = variant.ShadeHex,
                    Size = variant.Size,
                    Price = variant.Price,
                    Stock = variant.Stock,
                    IsActive = true,
                    CreatedAtUtc = entity.CreatedAtUtc,
                    UpdatedAtUtc = now
                });
                variants++;
            }

            _db.Products.Add(entity);
        }

        return result with
        {
            Categories = dataset.Categories.Count,
            Brands = brands,
            Banners = dataset.Banners.Count,
            DiscountCodes = dataset.DiscountCodes.Count,
            Products = dataset.Products.Count,
            Variants = variants,
            ProductImages = images
        };
    }

    private LegacyImportResult AddOrders(LegacyDataset dataset, DateTime now, LegacyImportResult result)
    {
        var items = 0;
        var historyRows = 0;

        foreach (var order in dataset.Orders)
        {
            var status = ParseEnum<FulfillmentStatus>(order.Status) ?? FulfillmentStatus.Pending;
            var customerId = order.CustomerId;
            var collected = status == FulfillmentStatus.Delivered;

            var entity = new Order
            {
                Id = order.Id,
                OrderNumber = order.OrderNumber,
                CustomerId = customerId,
                CustomerEmail = order.CustomerEmail,
                GuestSessionId = null,
                Origin = customerId is null ? OrderOrigin.LegacyImport : OrderOrigin.Customer,
                ShippingAddress = ShippingAddress.Create(
                    order.ShippingAddress.FullName,
                    order.ShippingAddress.MobileNumber,
                    order.ShippingAddress.Governorate,
                    order.ShippingAddress.City,
                    order.ShippingAddress.StreetAddress,
                    order.ShippingAddress.BuildingApt,
                    order.ShippingAddress.DeliveryNotes),
                Subtotal = order.Subtotal,
                DiscountAmount = order.DiscountAmount,
                DiscountCode = order.DiscountCode,
                DeliveryFee = order.DeliveryFee,
                Total = order.Total,
                Currency = "EGP",
                PaymentMethod = order.PaymentMethod ?? "cash_on_delivery",
                PaymentStatus = collected ? PaymentStatus.Collected : PaymentStatus.Unpaid,
                PaymentCollectedAtUtc = collected ? ParseDate(order.UpdatedAt, now) : null,
                PaymentCollectedBy = collected ? ImportActor : null,
                PaymentCollectedAmount = collected ? order.Total : null,
                Status = status,
                StockRestored = order.StockRestored ?? false,
                CreatedAtUtc = ParseDate(order.CreatedAt, now),
                UpdatedAtUtc = ParseDate(order.UpdatedAt, now)
            };

            foreach (var item in order.Items)
            {
                entity.Items.Add(new OrderItem
                {
                    Id = $"{order.Id}_{item.ProductId}_{item.VariantId}",
                    LineKey = $"{item.ProductId}_{item.VariantId}",
                    OrderId = order.Id,
                    ProductId = item.ProductId,
                    ProductName = Localized(item.ProductName),
                    Brand = item.Brand,
                    VariantId = item.VariantId,
                    VariantSku = item.VariantSku,
                    ShadeName = item.ShadeName is null ? null : Localized(item.ShadeName),
                    ShadeHex = item.ShadeHex,
                    Size = item.Size,
                    UnitPrice = item.UnitPrice,
                    Quantity = item.Quantity,
                    Image = item.Image ?? string.Empty,
                    StockAtPurchase = item.Stock
                });
                items++;
            }

            foreach (var history in order.StatusHistory)
            {
                entity.StatusHistory.Add(new OrderStatusHistory
                {
                    OrderId = order.Id,
                    Status = ParseEnum<FulfillmentStatus>(history.Status) ?? status,
                    ChangedAtUtc = ParseDate(history.ChangedAt, now),
                    Note = history.Note
                });
                historyRows++;
            }

            _db.Orders.Add(entity);
        }

        return result with
        {
            Orders = dataset.Orders.Count,
            OrderItems = items,
            OrderStatusHistoryRows = historyRows
        };
    }

    /// <summary>
    /// Moves <c>OrderNumberSeq</c> to <c>max(100001, highest imported LUM- suffix + 1)</c>, and only ever forward.
    /// Returns the value the sequence was restarted at, or null when it already was far enough along.
    /// </summary>
    private async Task<long?> AdvanceOrderNumberSequenceAsync(LegacyDataset dataset, CancellationToken cancellationToken)
    {
        var highestImported = 0L;
        foreach (var order in dataset.Orders)
        {
            var match = OrderNumberSuffix.Match(order.OrderNumber);
            if (match.Success
                && long.TryParse(match.Groups["n"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var number))
            {
                highestImported = Math.Max(highestImported, number);
            }
        }

        var target = Math.Max(FirstOrderNumber, highestImported + 1);

        // current_value is the last value handed out (or the START value if none has been). Anything above it is safe.
        var current = await _db.Database
            .SqlQueryRaw<long>("SELECT CAST(current_value AS bigint) AS [Value] FROM sys.sequences WHERE name = N'OrderNumberSeq'")
            .SingleAsync(cancellationToken);
        if (target <= current)
        {
            return null;
        }

        // RESTART WITH cannot be parameterised; the value is a long formatted invariantly.
        await _db.Database.ExecuteSqlRawAsync(
            string.Create(CultureInfo.InvariantCulture, $"ALTER SEQUENCE OrderNumberSeq RESTART WITH {target}"),
            cancellationToken);
        return target;
    }

    private static LocalizedText Localized(LegacyLocalized? value) => LocalizedText.Create(value?.En, value?.Ar);

    private static DateTime ParseDate(string? value, DateTime now) =>
        string.IsNullOrWhiteSpace(value)
            ? now
            : DateTime.Parse(
                value,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);

    private static TEnum? ParseEnum<TEnum>(string? value) where TEnum : struct, Enum =>
        Enum.TryParse<TEnum>(value, true, out var parsed) ? parsed : null;

    private static string Slug(string value) =>
        new string(value.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : '-').ToArray())
            .Trim('-');
}
