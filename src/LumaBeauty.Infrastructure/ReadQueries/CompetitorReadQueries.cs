using LumaBeauty.Application.Administration;
using LumaBeauty.Application.UseCases.Competitors.Queries.GetCompetitorLinks;
using LumaBeauty.Domain.Catalog;
using LumaBeauty.Domain.Competitors;
using LumaBeauty.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace LumaBeauty.Infrastructure.ReadQueries;

/// <summary>Variants with their link to another shop and the newest reading of it, for the price scraper pages.</summary>
public sealed class CompetitorReadQueries : ICompetitorReadQueries
{
    private const string Egp = CompetitorPriceRules.StoreCurrency;

    private readonly ApplicationDbContext _db;

    public CompetitorReadQueries(ApplicationDbContext db) => _db = db;

    public async Task<PagedCompetitorsDto> SearchAsync(
        GetCompetitorLinksQuery query, CancellationToken cancellationToken = default)
    {
        // Retired (archived) products are not priced any more; their variants stay reachable by address.
        var joined = Joined(_db.ProductVariants.AsNoTracking()
            .Where(variant => variant.Product!.Status != ProductStatus.Archived));

        joined = query.State switch
        {
            "linked" => joined.Where(row => row.Link != null),
            "unlinked" => joined.Where(row => row.Link == null),
            "failed" => joined.Where(row => row.Link != null && row.Link.LastError != null),
            "cheaper" => joined.Where(row =>
                row.Latest != null && row.Latest.Currency == Egp && row.Latest.Price < row.Variant.Price),
            "dearer" => joined.Where(row =>
                row.Latest != null && row.Latest.Currency == Egp && row.Latest.Price > row.Variant.Price),
            _ => joined
        };

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var term = query.Search.Trim();
            var sku = term.ToUpperInvariant();

            joined = joined.Where(row =>
                row.Variant.Sku.Contains(sku)
                || row.Variant.Product!.Name.En.Contains(term)
                || row.Variant.Product!.Name.Ar.Contains(term)
                || (row.Variant.ShadeName != null
                    && (row.Variant.ShadeName.En.Contains(term) || row.Variant.ShadeName.Ar.Contains(term))));
        }

        var total = await joined.CountAsync(cancellationToken);

        var ordered = query.Sort switch
        {
            // Where we are dearest first. A variant that cannot be compared (no reading, another currency, a free item)
            // goes last; the share is only worked out for a price above zero, so the division never meets a zero.
            "gap" => joined
                .OrderBy(row => row.Latest != null && row.Latest.Currency == Egp && row.Variant.Price > 0 ? 0 : 1)
                .ThenBy(row => row.Latest != null && row.Variant.Price > 0
                    ? (row.Latest.Price - row.Variant.Price) / row.Variant.Price
                    : 0m)
                .ThenBy(row => row.Variant.Sku),

            // Linked variants first, those never checked before those checked long ago.
            "checked" => joined
                .OrderBy(row => row.Link == null ? 1 : 0)
                .ThenBy(row => row.Link != null && row.Link.LastCheckedAtUtc == null ? 0 : 1)
                .ThenBy(row => row.Link != null ? row.Link.LastCheckedAtUtc : null)
                .ThenBy(row => row.Variant.Sku),

            _ => joined
                .OrderBy(row => row.Variant.Product!.Name.En)
                .ThenBy(row => row.Variant.Sku)
        };

        var rows = await Project(ordered.Skip((query.Page - 1) * query.PageSize).Take(query.PageSize))
            .ToListAsync(cancellationToken);

        return new PagedCompetitorsDto(rows.Select(Map).ToList(), query.Page, query.PageSize, total);
    }

    public async Task<IReadOnlyList<CompetitorTargetDto>> GetTargetsAsync(
        int max, CancellationToken cancellationToken = default)
    {
        var rows = await (
                from link in _db.CompetitorLinks.AsNoTracking()
                join variant in _db.ProductVariants.AsNoTracking() on link.VariantId equals variant.Id
                where variant.Product!.Status != ProductStatus.Archived
                orderby link.LastCheckedAtUtc == null ? 0 : 1, link.LastCheckedAtUtc, variant.Sku
                select new { variant.Id, variant.Sku })
            .Take(max)
            .ToListAsync(cancellationToken);

        return rows.Select(row => new CompetitorTargetDto(row.Id, row.Sku)).ToList();
    }

    public async Task<CompetitorHistoryDto?> GetHistoryAsync(
        string variantId, int take, CancellationToken cancellationToken = default)
    {
        var row = await Project(Joined(_db.ProductVariants.AsNoTracking().Where(variant => variant.Id == variantId)))
            .FirstOrDefaultAsync(cancellationToken);

        if (row is null)
        {
            return null;
        }

        var readings = await _db.CompetitorPrices
            .AsNoTracking()
            .Where(price => price.VariantId == variantId)
            .OrderByDescending(price => price.ReadAtUtc)
            .ThenByDescending(price => price.Id)
            .Take(take)
            .ToListAsync(cancellationToken);

        return new CompetitorHistoryDto(Map(row), readings.Select(ToDto).ToList());
    }

    public async Task<IReadOnlyList<CompetitorTargetDto>> GetBulkApplyCandidatesAsync(
        DateTime freshSinceUtc, CancellationToken cancellationToken = default)
    {
        var rows = await (
                from link in _db.CompetitorLinks.AsNoTracking()
                join variant in _db.ProductVariants.AsNoTracking() on link.VariantId equals variant.Id
                where variant.Product!.Status != ProductStatus.Archived
                    && link.LastPrice != null
                    && link.LastPrice.Currency == Egp
                    && link.LastPrice.ReadAtUtc >= freshSinceUtc
                    && link.LastPrice.AppliedAtUtc == null
                orderby variant.Sku
                select new { variant.Id, variant.Sku })
            .Take(CompetitorPriceRules.MaxTargets)
            .ToListAsync(cancellationToken);

        return rows.Select(row => new CompetitorTargetDto(row.Id, row.Sku)).ToList();
    }

    private IQueryable<JoinedRow> Joined(IQueryable<ProductVariant> variants) =>
        from variant in variants
        join link in _db.CompetitorLinks.AsNoTracking() on variant.Id equals link.VariantId into links
        from link in links.DefaultIfEmpty()
        select new JoinedRow { Variant = variant, Link = link, Latest = link.LastPrice };

    private static IQueryable<Row> Project(IQueryable<JoinedRow> query) =>
        query.Select(row => new Row
        {
            VariantId = row.Variant.Id,
            ProductId = row.Variant.ProductId,
            ProductNameEn = row.Variant.Product!.Name.En,
            ProductNameAr = row.Variant.Product!.Name.Ar,
            ImageUrl = row.Variant.Product!.Images.OrderBy(image => image.SortOrder).Select(image => image.Url).FirstOrDefault(),
            Sku = row.Variant.Sku,
            ShadeEn = row.Variant.ShadeName != null ? row.Variant.ShadeName.En : null,
            ShadeAr = row.Variant.ShadeName != null ? row.Variant.ShadeName.Ar : null,
            Size = row.Variant.Size,
            VariantActive = row.Variant.IsActive,
            Price = row.Variant.Price,
            Url = row.Link != null ? row.Link.Url : null,
            LastCheckedAtUtc = row.Link != null ? row.Link.LastCheckedAtUtc : null,
            LastError = row.Link != null ? row.Link.LastError : null,
            Latest = row.Latest
        });

    private static CompetitorRowDto Map(Row row) => new(
        row.VariantId,
        row.ProductId,
        row.ProductNameEn,
        row.ProductNameAr,
        row.ImageUrl,
        row.Sku,
        row.ShadeEn,
        row.ShadeAr,
        row.Size,
        row.VariantActive,
        row.Price,
        row.Url,
        row.LastCheckedAtUtc is { } checkedAt ? AsUtc(checkedAt) : null,
        row.LastError,
        row.Latest is null ? null : ToDto(row.Latest));

    private static CompetitorPriceDto ToDto(CompetitorPrice price) => new(
        price.Id,
        price.Price,
        price.Currency,
        price.Strategy,
        price.Engine,
        price.PageTitle,
        AsUtc(price.ReadAtUtc),
        price.AppliedPrice,
        price.AppliedAtUtc is { } appliedAt ? AsUtc(appliedAt) : null);

    private static DateTime AsUtc(DateTime value) =>
        value.Kind == DateTimeKind.Utc ? value : DateTime.SpecifyKind(value, DateTimeKind.Utc);

    private sealed class JoinedRow
    {
        public ProductVariant Variant { get; init; } = null!;
        public CompetitorLink? Link { get; init; }
        public CompetitorPrice? Latest { get; init; }
    }

    private sealed class Row
    {
        public string VariantId { get; init; } = string.Empty;
        public string ProductId { get; init; } = string.Empty;
        public string ProductNameEn { get; init; } = string.Empty;
        public string ProductNameAr { get; init; } = string.Empty;
        public string? ImageUrl { get; init; }
        public string Sku { get; init; } = string.Empty;
        public string? ShadeEn { get; init; }
        public string? ShadeAr { get; init; }
        public string? Size { get; init; }
        public bool VariantActive { get; init; }
        public decimal Price { get; init; }
        public string? Url { get; init; }
        public DateTime? LastCheckedAtUtc { get; init; }
        public string? LastError { get; init; }
        public CompetitorPrice? Latest { get; init; }
    }
}
