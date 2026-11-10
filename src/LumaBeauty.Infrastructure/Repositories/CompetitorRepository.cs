using LumaBeauty.Application.Administration;
using LumaBeauty.Domain.Catalog;
using LumaBeauty.Domain.Competitors;
using LumaBeauty.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace LumaBeauty.Infrastructure.Repositories;

public sealed class CompetitorRepository : ICompetitorRepository
{
    private readonly ApplicationDbContext _db;

    public CompetitorRepository(ApplicationDbContext db) => _db = db;

    public Task<bool> VariantExistsAsync(string variantId, CancellationToken cancellationToken = default) =>
        _db.ProductVariants.AnyAsync(variant => variant.Id == variantId, cancellationToken);

    public Task<decimal?> GetVariantPriceAsync(string variantId, CancellationToken cancellationToken = default) =>
        _db.ProductVariants
            .AsNoTracking()
            .Where(variant => variant.Id == variantId)
            .Select(variant => (decimal?)variant.Price)
            .FirstOrDefaultAsync(cancellationToken);

    public Task<CompetitorLink?> GetLinkForUpdateAsync(string variantId, CancellationToken cancellationToken = default) =>
        _db.CompetitorLinks
            .Include(link => link.LastPrice)
            .FirstOrDefaultAsync(link => link.VariantId == variantId, cancellationToken);

    public Task<string?> GetLinkUrlAsync(string variantId, CancellationToken cancellationToken = default) =>
        _db.CompetitorLinks
            .AsNoTracking()
            .Where(link => link.VariantId == variantId)
            .Select(link => link.Url)
            .FirstOrDefaultAsync(cancellationToken);

    public async Task AddLinkAsync(CompetitorLink link, CancellationToken cancellationToken = default) =>
        await _db.CompetitorLinks.AddAsync(link, cancellationToken);

    public void RemoveLink(CompetitorLink link) => _db.CompetitorLinks.Remove(link);

    public async Task AddPriceAsync(CompetitorPrice price, CancellationToken cancellationToken = default) =>
        await _db.CompetitorPrices.AddAsync(price, cancellationToken);

    public Task<ProductVariant?> GetVariantForPriceChangeAsync(
        string variantId, CancellationToken cancellationToken = default) =>
        _db.ProductVariants
            .Include(variant => variant.Product)
            .ThenInclude(product => product!.Variants)
            .FirstOrDefaultAsync(variant => variant.Id == variantId, cancellationToken);

    public void ForgetLoaded() => _db.ChangeTracker.Clear();
}
