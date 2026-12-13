using System.Linq.Expressions;
using LumaBeauty.Application.Common;
using LumaBeauty.Domain.Catalog;
using Microsoft.EntityFrameworkCore;

namespace LumaBeauty.Infrastructure.ReadQueries;

public sealed class ProductReadQueries : IProductReadQueries
{
    private static readonly Expression<Func<Product, decimal>> MinActivePrice =
        product => product.Variants
            .Where(variant => variant.IsActive)
            .Min(variant => (decimal?)variant.Price) ?? product.Price;

    private readonly Persistence.ApplicationDbContext _db;

    public ProductReadQueries(Persistence.ApplicationDbContext db) => _db = db;

    public async Task<PagedProductsDto> SearchAsync(
        ProductSearchRequest request, CancellationToken cancellationToken = default)
    {
        var query = _db.Products.AsNoTracking();

        query = request.Status.ToLowerInvariant() switch
        {
            "all" => query,
            "archived" => query.Where(product => product.Status == ProductStatus.Archived),
            _ => query.Where(product => product.Status == ProductStatus.Published)
        };

        if (request.Ids is { Count: > 0 })
        {
            query = query.Where(product => request.Ids.Contains(product.Id));
        }

        // The storefront names a department and a make by their slug: that is what its links carry.
        if (!string.IsNullOrWhiteSpace(request.Category) && request.Category != "all")
        {
            var category = request.Category.Trim();
            query = query.Where(product => product.Category!.Slug == category);
        }

        if (!string.IsNullOrWhiteSpace(request.Brand) && request.Brand != "all")
        {
            var brand = request.Brand.Trim();
            query = query.Where(product => product.Brand!.Slug == brand);
        }

        if (!string.IsNullOrWhiteSpace(request.SkinType) && request.SkinType != "all")
        {
            var skin = request.SkinType.Trim().ToLowerInvariant();
            query = query.Where(product => product.SkinTypes.Contains(skin));
        }

        if (!string.IsNullOrWhiteSpace(request.Finish) && request.Finish != "all"
            && Enum.TryParse<MakeupFinish>(request.Finish, true, out var finish))
        {
            query = query.Where(product => product.Finish == finish);
        }

        if (!string.IsNullOrWhiteSpace(request.Coverage) && request.Coverage != "all"
            && Enum.TryParse<Coverage>(request.Coverage, true, out var coverage))
        {
            query = query.Where(product => product.Coverage == coverage);
        }

        if (!string.IsNullOrWhiteSpace(request.ShadeFamily) && request.ShadeFamily != "all")
        {
            var shade = request.ShadeFamily.Trim().ToLowerInvariant();
            query = query.Where(product => product.ShadeFamily != null && product.ShadeFamily == shade);
        }

        if (!string.IsNullOrWhiteSpace(request.Search))
        {
            var needle = SearchText.Containing(request.Search.Trim());
            query = query.Where(product =>
                EF.Functions.Like(product.Name.En, needle)
                || EF.Functions.Like(product.Name.Ar, needle)
                || EF.Functions.Like(product.Description.En, needle)
                || EF.Functions.Like(product.Description.Ar, needle)
                || EF.Functions.Like(product.Brand!.Name, needle)
                || (product.SubCategory != null && EF.Functions.Like(product.SubCategory, needle)));
        }

        if (request.InStockOnly)
        {
            query = query.Where(product => product.Variants.Any(variant => variant.IsActive && variant.Stock > 0));
        }

        if (request.MinPrice is { } minPrice)
        {
            query = query.Where(product => product.Price >= minPrice);
        }

        if (request.MaxPrice is { } maxPrice)
        {
            query = query.Where(product => product.Price <= maxPrice);
        }

        var total = await query.CountAsync(cancellationToken);

        IOrderedQueryable<Product> ordered = request.Sort switch
        {
            "priceAsc" => query.OrderBy(MinActivePrice).ThenBy(product => product.Id),
            "priceDesc" => query.OrderByDescending(MinActivePrice).ThenBy(product => product.Id),
            "newest" => query.OrderByDescending(product => product.CreatedAtUtc).ThenBy(product => product.Id),
            "bestSellers" => query
                .OrderByDescending(product => product.IsBestSeller)
                .ThenByDescending(product => product.Rating)
                .ThenBy(product => product.Id),
            _ => query
                .OrderByDescending(product => product.IsFeatured)
                .ThenByDescending(product => product.IsBestSeller)
                .ThenByDescending(product => product.CreatedAtUtc)
                .ThenBy(product => product.Id)
        };

        var page = Paging.ClampPage(request.Page);
        var pageSize = Math.Clamp(request.PageSize, 1, 60);

        var rows = await ordered
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(ProductRow.Projection)
            .ToListAsync(cancellationToken);

        return new PagedProductsDto(
            rows.Select(row => Map(row, request.IncludeVersions)).ToList(),
            page,
            pageSize,
            total,
            total == 0 ? 0 : (int)Math.Ceiling(total / (double)pageSize));
    }

    public async Task<ProductDto?> GetDetailAsync(
        string productId, bool adminView, CancellationToken cancellationToken = default)
    {
        var query = _db.Products.AsNoTracking().Where(product => product.Id == productId);

        if (!adminView)
        {
            query = query.Where(product => product.Status == ProductStatus.Published);
        }

        var row = await query.Select(ProductRow.Projection).FirstOrDefaultAsync(cancellationToken);
        return row is null ? null : Map(row, adminView);
    }

    public async Task<IReadOnlyList<CategoryDto>> GetCategoriesAsync(
        bool activeOnly, CancellationToken cancellationToken = default)
    {
        var categories = _db.Categories.AsNoTracking();
        if (activeOnly)
        {
            categories = categories.Where(category => category.Active);
        }

        var rows = await categories
            .AsNoTracking()
            .OrderBy(category => category.SortOrder)
            .Select(category => new
            {
                category.Id,
                category.Slug,
                NameEn = category.Name.En,
                NameAr = category.Name.Ar,
                DescriptionEn = category.Description.En,
                DescriptionAr = category.Description.Ar,
                category.IconName,
                category.ImageUrl,
                category.Active
            })
            .ToListAsync(cancellationToken);

        return rows.Select(row => new CategoryDto(
                row.Id,
                row.Slug,
                new LocalizedDto(row.NameEn, row.NameAr),
                new LocalizedDto(row.DescriptionEn, row.DescriptionAr),
                row.IconName,
                row.ImageUrl,
                row.Active))
            .ToList();
    }

    public async Task<IReadOnlyList<BrandDto>> GetBrandsAsync(CancellationToken cancellationToken = default)
    {
        var rows = await _db.Brands
            .AsNoTracking()
            .OrderBy(brand => brand.Name)
            .Select(brand => new { brand.Id, brand.Slug, brand.Name, brand.Origin, brand.LogoUrl })
            .ToListAsync(cancellationToken);

        return rows.Select(row => new BrandDto(row.Id, row.Slug, row.Name, row.Origin, row.LogoUrl)).ToList();
    }

    public async Task<IReadOnlyList<BannerDto>> GetBannersAsync(
        bool activeOnly, CancellationToken cancellationToken = default)
    {
        var query = _db.PromotionalBanners.AsNoTracking();
        if (activeOnly)
        {
            query = query.Where(banner => banner.Active);
        }

        var rows = await query
            .OrderBy(banner => banner.SortOrder)
            .Select(banner => new
            {
                banner.Id,
                TitleEn = banner.Title.En,
                TitleAr = banner.Title.Ar,
                SubtitleEn = banner.Subtitle.En,
                SubtitleAr = banner.Subtitle.Ar,
                BadgeEn = banner.Badge.En,
                BadgeAr = banner.Badge.Ar,
                CtaEn = banner.CtaText.En,
                CtaAr = banner.CtaText.Ar,
                banner.CtaCategory,
                banner.ImageUrl,
                banner.DiscountCode,
                banner.Active,
                banner.SortOrder
            })
            .ToListAsync(cancellationToken);

        // The storefront must not advertise a coupon customers cannot use: switched off, expired or used up.
        var liveCodes = new HashSet<string>(StringComparer.Ordinal);
        if (activeOnly)
        {
            var advertised = rows
                .Where(row => !string.IsNullOrEmpty(row.DiscountCode))
                .Select(row => row.DiscountCode!)
                .Distinct()
                .ToList();
            if (advertised.Count > 0)
            {
                var now = DateTime.UtcNow;
                var live = await _db.DiscountCodes
                    .AsNoTracking()
                    .Where(discount => advertised.Contains(discount.Code)
                        && discount.IsActive
                        && discount.ExpiryDateUtc > now
                        && (discount.UsageLimit == 0 || discount.CurrentUsage < discount.UsageLimit))
                    .Select(discount => discount.Code)
                    .ToListAsync(cancellationToken);
                liveCodes.UnionWith(live);
            }
        }

        return rows.Select(row => new BannerDto(
                row.Id,
                new LocalizedDto(row.TitleEn, row.TitleAr),
                new LocalizedDto(row.SubtitleEn, row.SubtitleAr),
                new LocalizedDto(row.BadgeEn, row.BadgeAr),
                new LocalizedDto(row.CtaEn, row.CtaAr),
                row.CtaCategory,
                row.ImageUrl,
                activeOnly && row.DiscountCode is not null && !liveCodes.Contains(row.DiscountCode)
                    ? null
                    : row.DiscountCode,
                row.Active,
                row.SortOrder))
            .ToList();
    }

    private static ProductDto Map(ProductRow row, bool includeVersions) => new()
    {
        Id = row.Id,
        Name = new LocalizedDto(row.NameEn, row.NameAr),
        BrandId = row.BrandId,
        Brand = row.BrandName,
        CategoryId = row.CategoryId,
        Category = row.CategorySlug,
        SubCategory = row.SubCategory,
        Description = new LocalizedDto(row.DescriptionEn, row.DescriptionAr),
        Ingredients = new LocalizedDto(row.IngredientsEn, row.IngredientsAr),
        HowToUse = new LocalizedDto(row.HowToUseEn, row.HowToUseAr),
        Price = row.Price,
        OriginalPrice = row.OriginalPrice,
        Rating = row.Rating,
        ReviewsCount = row.ReviewsCount,
        Images = row.Images,
        Variants = row.Variants.Select(variant => new VariantDto(
                variant.Id,
                variant.Sku,
                variant.ShadeEn is null && variant.ShadeAr is null
                    ? null
                    : new LocalizedDto(variant.ShadeEn ?? string.Empty, variant.ShadeAr ?? string.Empty),
                variant.ShadeHex,
                variant.Size,
                variant.Price,
                variant.Stock,
                variant.IsActive,
                includeVersions ? Convert.ToBase64String(variant.RowVersion) : null))
            .ToList(),
        SkinType = row.SkinTypes,
        Finish = row.Finish?.ToString().ToLowerInvariant(),
        Coverage = row.Coverage?.ToString().ToLowerInvariant(),
        ShadeFamily = row.ShadeFamily,
        IsFeatured = row.IsFeatured,
        IsNewArrival = row.IsNewArrival,
        IsBestSeller = row.IsBestSeller,
        Status = row.Status == ProductStatus.Archived ? "archived" : "published",
        CreatedAt = Utc(row.CreatedAtUtc)
    };

    private static DateTime Utc(DateTime value) =>
        value.Kind == DateTimeKind.Utc ? value : DateTime.SpecifyKind(value, DateTimeKind.Utc);

    private sealed class ProductRow
    {
        public static readonly Expression<Func<Product, ProductRow>> Projection = product => new ProductRow
        {
            Id = product.Id,
            NameEn = product.Name.En,
            NameAr = product.Name.Ar,
            BrandId = product.BrandId,
            BrandName = product.Brand!.Name,
            CategoryId = product.CategoryId,
            CategorySlug = product.Category!.Slug,
            SubCategory = product.SubCategory,
            DescriptionEn = product.Description.En,
            DescriptionAr = product.Description.Ar,
            IngredientsEn = product.Ingredients.En,
            IngredientsAr = product.Ingredients.Ar,
            HowToUseEn = product.HowToUse.En,
            HowToUseAr = product.HowToUse.Ar,
            Price = product.Price,
            OriginalPrice = product.OriginalPrice,
            Rating = product.Rating,
            ReviewsCount = product.ReviewsCount,
            SkinTypes = product.SkinTypes,
            Finish = product.Finish,
            Coverage = product.Coverage,
            ShadeFamily = product.ShadeFamily,
            IsFeatured = product.IsFeatured,
            IsNewArrival = product.IsNewArrival,
            IsBestSeller = product.IsBestSeller,
            Status = product.Status,
            CreatedAtUtc = product.CreatedAtUtc,
            Images = product.Images.OrderBy(image => image.SortOrder).Select(image => image.Url).ToList(),
            Variants = product.Variants
                .OrderBy(variant => variant.SortOrder)
                .ThenBy(variant => variant.Id)
                .Select(variant => new VariantRow
                {
                    Id = variant.Id,
                    Sku = variant.Sku,
                    ShadeEn = variant.ShadeName != null ? variant.ShadeName.En : null,
                    ShadeAr = variant.ShadeName != null ? variant.ShadeName.Ar : null,
                    ShadeHex = variant.ShadeHex,
                    Size = variant.Size,
                    Price = variant.Price,
                    Stock = variant.Stock,
                    IsActive = variant.IsActive,
                    RowVersion = variant.RowVersion
                })
                .ToList()
        };

        public string Id { get; set; } = string.Empty;
        public string NameEn { get; set; } = string.Empty;
        public string NameAr { get; set; } = string.Empty;
        public string BrandId { get; set; } = string.Empty;
        public string BrandName { get; set; } = string.Empty;
        public string CategoryId { get; set; } = string.Empty;
        public string CategorySlug { get; set; } = string.Empty;
        public string? SubCategory { get; set; }
        public string DescriptionEn { get; set; } = string.Empty;
        public string DescriptionAr { get; set; } = string.Empty;
        public string IngredientsEn { get; set; } = string.Empty;
        public string IngredientsAr { get; set; } = string.Empty;
        public string HowToUseEn { get; set; } = string.Empty;
        public string HowToUseAr { get; set; } = string.Empty;
        public decimal Price { get; set; }
        public decimal? OriginalPrice { get; set; }
        public decimal Rating { get; set; }
        public int ReviewsCount { get; set; }
        public List<string> SkinTypes { get; set; } = new();
        public MakeupFinish? Finish { get; set; }
        public Coverage? Coverage { get; set; }
        public string? ShadeFamily { get; set; }
        public bool IsFeatured { get; set; }
        public bool IsNewArrival { get; set; }
        public bool IsBestSeller { get; set; }
        public ProductStatus Status { get; set; }
        public DateTime CreatedAtUtc { get; set; }
        public List<string> Images { get; set; } = new();
        public List<VariantRow> Variants { get; set; } = new();
    }

    private sealed class VariantRow
    {
        public string Id { get; set; } = string.Empty;
        public string Sku { get; set; } = string.Empty;
        public string? ShadeEn { get; set; }
        public string? ShadeAr { get; set; }
        public string? ShadeHex { get; set; }
        public string? Size { get; set; }
        public decimal Price { get; set; }
        public int Stock { get; set; }
        public bool IsActive { get; set; }
        public byte[] RowVersion { get; set; } = Array.Empty<byte>();
    }
}
