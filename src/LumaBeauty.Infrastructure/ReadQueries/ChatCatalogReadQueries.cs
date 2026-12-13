using System.Linq.Expressions;
using LumaBeauty.Application.Chatbot;
using LumaBeauty.Domain.Catalog;
using LumaBeauty.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace LumaBeauty.Infrastructure.ReadQueries;

/// <summary>
/// The shop as the assistant's tools see it: read-only, no tracking, and with one rule applied to every question before any
/// other: a product is visible only if it is published and has at least one variant that is active and in stock. Whatever a
/// model asks for, an archived, sold-out or non-existent product is simply not there. Prices are the lowest price at which a
/// customer could buy the product right now, and only buyable variants are listed.
/// </summary>
public sealed class ChatCatalogReadQueries : IChatCatalog
{
    private static readonly Expression<Func<Product, bool>> Purchasable =
        product => product.Status == ProductStatus.Published
            && product.Variants.Any(variant => variant.IsActive && variant.Stock > 0);

    private readonly ApplicationDbContext _db;

    public ChatCatalogReadQueries(ApplicationDbContext db) => _db = db;

    public async Task<IReadOnlyList<ChatProductFact>> SearchAsync(
        ChatProductQuery request, CancellationToken cancellationToken = default)
    {
        var query = _db.Products.AsNoTracking().Where(Purchasable);

        if (!string.IsNullOrWhiteSpace(request.Category))
        {
            var category = request.Category.Trim();
            query = query.Where(product => product.Category!.Slug == category);
        }

        if (!string.IsNullOrWhiteSpace(request.Brand))
        {
            var brand = request.Brand.Trim();
            var needle = SearchText.Containing(brand);
            query = query.Where(product =>
                EF.Functions.Like(product.Brand!.Name, needle) || product.Brand.Slug == brand);
        }

        if (!string.IsNullOrWhiteSpace(request.Origin))
        {
            var (first, second) = OriginNeedles(request.Origin.Trim());
            query = query.Where(product =>
                EF.Functions.Like(product.Brand!.Origin, first) || EF.Functions.Like(product.Brand.Origin, second));
        }

        if (!string.IsNullOrWhiteSpace(request.SkinType))
        {
            var skin = request.SkinType.Trim().ToLowerInvariant();
            query = query.Where(product => product.SkinTypes.Contains(skin) || product.SkinTypes.Contains("all"));
        }

        if (request.MinPrice is { } minPrice)
        {
            query = query.Where(product =>
                product.Variants.Where(variant => variant.IsActive && variant.Stock > 0)
                    .Min(variant => (decimal?)variant.Price) >= minPrice);
        }

        if (request.MaxPrice is { } maxPrice)
        {
            query = query.Where(product =>
                product.Variants.Where(variant => variant.IsActive && variant.Stock > 0)
                    .Min(variant => (decimal?)variant.Price) <= maxPrice);
        }

        if (request.ExcludeIds.Count > 0)
        {
            var excluded = request.ExcludeIds.ToList();
            query = query.Where(product => !excluded.Contains(product.Id));
        }

        if (request.Keywords.Count > 0)
        {
            query = query.Where(MatchesAnyKeyword(request.Keywords));
        }

        // The best candidates first, so that when more match than are fetched it is the ones worth ranking that are kept.
        var rows = await query
            .OrderByDescending(product => product.IsFeatured)
            .ThenByDescending(product => product.IsBestSeller)
            .ThenByDescending(product => product.Rating)
            .ThenBy(product => product.Id)
            .Take(Math.Clamp(request.MaxCandidates, 1, 200))
            .Select(Row.Projection)
            .ToListAsync(cancellationToken);

        return rows.Select(Map).ToList();
    }

    public async Task<IReadOnlyList<ChatProductFact>> GetAvailableAsync(
        IReadOnlyCollection<string> productIds, CancellationToken cancellationToken = default)
    {
        if (productIds.Count == 0)
        {
            return [];
        }

        var wanted = productIds.ToList();
        var rows = await _db.Products
            .AsNoTracking()
            .Where(Purchasable)
            .Where(product => wanted.Contains(product.Id))
            .Select(Row.Projection)
            .ToListAsync(cancellationToken);

        // In the order asked for, which is the order the customer will see them in.
        var byId = rows.ToDictionary(row => row.Id, StringComparer.Ordinal);
        return wanted
            .Where(id => byId.ContainsKey(id))
            .Distinct(StringComparer.Ordinal)
            .Select(id => Map(byId[id]))
            .ToList();
    }

    public async Task<IReadOnlyList<ChatBrandFact>> ListBrandsAsync(CancellationToken cancellationToken = default)
    {
        var brands = await _db.Products
            .AsNoTracking()
            .Where(Purchasable)
            .GroupBy(product => new { product.Brand!.Name, product.Brand.Origin })
            .Select(group => new { group.Key.Name, group.Key.Origin, Count = group.Count() })
            .OrderBy(brand => brand.Name)
            .ToListAsync(cancellationToken);

        return brands.Select(brand => new ChatBrandFact(brand.Name, brand.Origin, brand.Count)).ToList();
    }

    /// <summary>
    /// "Egyptian brands": a brand's origin is free text ("Egypt", "Egypt / France", "مصر"), so Egypt is matched in both
    /// languages. Any other origin is matched as the text it is.
    /// </summary>
    private static (string First, string Second) OriginNeedles(string origin)
    {
        var lowered = origin.ToLowerInvariant();
        return lowered.Contains("egypt") || origin.Contains("مصر")
            ? ("%egypt%", "%مصر%")
            : (SearchText.Containing(origin), SearchText.Containing(origin));
    }

    /// <summary>A product matches when any keyword occurs in its name, brand, type, description or ingredients, in either language.</summary>
    private static Expression<Func<Product, bool>> MatchesAnyKeyword(IReadOnlyList<string> keywords)
    {
        Expression<Func<Product, bool>>? combined = null;
        foreach (var keyword in keywords)
        {
            var needle = SearchText.Containing(keyword);
            Expression<Func<Product, bool>> one = product =>
                EF.Functions.Like(product.Name.En, needle)
                || EF.Functions.Like(product.Name.Ar, needle)
                || EF.Functions.Like(product.Brand!.Name, needle)
                || (product.SubCategory != null && EF.Functions.Like(product.SubCategory, needle))
                || EF.Functions.Like(product.Description.En, needle)
                || EF.Functions.Like(product.Description.Ar, needle)
                || EF.Functions.Like(product.Ingredients.En, needle)
                || EF.Functions.Like(product.Ingredients.Ar, needle);

            combined = combined is null ? one : OrElse(combined, one);
        }

        return combined!;
    }

    private static Expression<Func<T, bool>> OrElse<T>(Expression<Func<T, bool>> left, Expression<Func<T, bool>> right)
    {
        var parameter = left.Parameters[0];
        var rebound = new ParameterRebinder(right.Parameters[0], parameter).Visit(right.Body);
        return Expression.Lambda<Func<T, bool>>(Expression.OrElse(left.Body, rebound), parameter);
    }

    private sealed class ParameterRebinder : ExpressionVisitor
    {
        private readonly ParameterExpression _from;
        private readonly ParameterExpression _to;

        public ParameterRebinder(ParameterExpression from, ParameterExpression to)
        {
            _from = from;
            _to = to;
        }

        protected override Expression VisitParameter(ParameterExpression node) => node == _from ? _to : base.VisitParameter(node);
    }

    private static ChatProductFact Map(Row row)
    {
        var variants = row.Variants
            .Select(variant => new ChatVariantFact(variant.Id, variant.ShadeEn, variant.ShadeAr, variant.Size, variant.Price))
            .ToList();

        return new ChatProductFact(
            row.Id,
            row.NameEn,
            row.NameAr,
            row.BrandName,
            row.BrandOrigin,
            row.CategorySlug,
            row.SubCategory,
            variants.Count > 0 ? variants.Min(variant => variant.Price) : row.Price,
            row.OriginalPrice,
            row.Rating,
            row.ReviewsCount,
            row.SkinTypes,
            row.DescriptionEn,
            row.DescriptionAr,
            row.IngredientsEn,
            row.IngredientsAr,
            row.HowToUseEn,
            row.HowToUseAr,
            row.IsBestSeller,
            row.Variants.Sum(variant => variant.Stock),
            variants);
    }

    private sealed class Row
    {
        public static readonly Expression<Func<Product, Row>> Projection = product => new Row
        {
            Id = product.Id,
            NameEn = product.Name.En,
            NameAr = product.Name.Ar,
            BrandName = product.Brand!.Name,
            BrandOrigin = product.Brand.Origin,
            CategorySlug = product.Category!.Slug,
            SubCategory = product.SubCategory,
            Price = product.Price,
            OriginalPrice = product.OriginalPrice,
            Rating = product.Rating,
            ReviewsCount = product.ReviewsCount,
            SkinTypes = product.SkinTypes,
            DescriptionEn = product.Description.En,
            DescriptionAr = product.Description.Ar,
            IngredientsEn = product.Ingredients.En,
            IngredientsAr = product.Ingredients.Ar,
            HowToUseEn = product.HowToUse.En,
            HowToUseAr = product.HowToUse.Ar,
            IsBestSeller = product.IsBestSeller,
            Variants = product.Variants
                .Where(variant => variant.IsActive && variant.Stock > 0)
                .OrderBy(variant => variant.SortOrder)
                .ThenBy(variant => variant.Id)
                .Select(variant => new VariantRow
                {
                    Id = variant.Id,
                    ShadeEn = variant.ShadeName != null ? variant.ShadeName.En : null,
                    ShadeAr = variant.ShadeName != null ? variant.ShadeName.Ar : null,
                    Size = variant.Size,
                    Price = variant.Price,
                    Stock = variant.Stock
                })
                .ToList()
        };

        public string Id { get; set; } = string.Empty;
        public string NameEn { get; set; } = string.Empty;
        public string NameAr { get; set; } = string.Empty;
        public string BrandName { get; set; } = string.Empty;
        public string BrandOrigin { get; set; } = string.Empty;
        public string CategorySlug { get; set; } = string.Empty;
        public string? SubCategory { get; set; }
        public decimal Price { get; set; }
        public decimal? OriginalPrice { get; set; }
        public decimal Rating { get; set; }
        public int ReviewsCount { get; set; }
        public List<string> SkinTypes { get; set; } = new();
        public string DescriptionEn { get; set; } = string.Empty;
        public string DescriptionAr { get; set; } = string.Empty;
        public string IngredientsEn { get; set; } = string.Empty;
        public string IngredientsAr { get; set; } = string.Empty;
        public string HowToUseEn { get; set; } = string.Empty;
        public string HowToUseAr { get; set; } = string.Empty;
        public bool IsBestSeller { get; set; }
        public List<VariantRow> Variants { get; set; } = new();
    }

    private sealed class VariantRow
    {
        public string Id { get; set; } = string.Empty;
        public string? ShadeEn { get; set; }
        public string? ShadeAr { get; set; }
        public string? Size { get; set; }
        public decimal Price { get; set; }
        public int Stock { get; set; }
    }
}
