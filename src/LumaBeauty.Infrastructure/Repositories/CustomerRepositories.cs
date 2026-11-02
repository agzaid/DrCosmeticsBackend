using LumaBeauty.Application.Common;
using LumaBeauty.Domain.Customers;
using LumaBeauty.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace LumaBeauty.Infrastructure.Repositories;

public sealed class CustomerAddressRepository : ICustomerAddressRepository
{
    private readonly ApplicationDbContext _db;

    public CustomerAddressRepository(ApplicationDbContext db) => _db = db;

    public async Task<IReadOnlyList<CustomerAddress>> GetByUserAsync(
        string userId, CancellationToken cancellationToken = default) =>
        await _db.CustomerAddresses
            .AsNoTracking()
            .Where(address => address.UserId == userId)
            .OrderByDescending(address => address.IsDefault)
            .ThenBy(address => address.CreatedAtUtc)
            .ToListAsync(cancellationToken);

    public Task<CustomerAddress?> GetAsync(
        string id, string userId, CancellationToken cancellationToken = default) =>
        _db.CustomerAddresses.FirstOrDefaultAsync(
            address => address.Id == id && address.UserId == userId, cancellationToken);

    public Task<bool> AnyAsync(string userId, CancellationToken cancellationToken = default) =>
        _db.CustomerAddresses.AnyAsync(address => address.UserId == userId, cancellationToken);

    public async Task AddAsync(CustomerAddress address, CancellationToken cancellationToken = default) =>
        await _db.CustomerAddresses.AddAsync(address, cancellationToken);

    public Task ClearDefaultAsync(string userId, CancellationToken cancellationToken = default) =>
        _db.CustomerAddresses
            .Where(address => address.UserId == userId && address.IsDefault)
            .ExecuteUpdateAsync(
                setters => setters.SetProperty(address => address.IsDefault, false),
                cancellationToken);

    public void Remove(CustomerAddress address) => _db.CustomerAddresses.Remove(address);
}

public sealed class WishlistRepository : IWishlistRepository
{
    private readonly ApplicationDbContext _db;

    public WishlistRepository(ApplicationDbContext db) => _db = db;

    public async Task<IReadOnlyList<string>> GetProductIdsAsync(
        string userId, CancellationToken cancellationToken = default) =>
        await _db.WishlistItems
            .AsNoTracking()
            .Where(item => item.UserId == userId)
            .Join(
                _db.Products.Where(product => product.Status == Domain.Catalog.ProductStatus.Published),
                item => item.ProductId,
                product => product.Id,
                (item, _) => item.ProductId)
            .OrderBy(id => id)
            .ToListAsync(cancellationToken);

    public Task<bool> ExistsAsync(
        string userId, string productId, CancellationToken cancellationToken = default) =>
        _db.WishlistItems.AnyAsync(
            item => item.UserId == userId && item.ProductId == productId, cancellationToken);

    public Task<bool> ProductExistsAsync(string productId, CancellationToken cancellationToken = default) =>
        _db.Products.AnyAsync(
            product => product.Id == productId && product.Status == Domain.Catalog.ProductStatus.Published,
            cancellationToken);

    public async Task AddAsync(WishlistItem item, CancellationToken cancellationToken = default) =>
        await _db.WishlistItems.AddAsync(item, cancellationToken);

    public async Task<bool> RemoveAsync(
        string userId, string productId, CancellationToken cancellationToken = default)
    {
        var affected = await _db.WishlistItems
            .Where(item => item.UserId == userId && item.ProductId == productId)
            .ExecuteDeleteAsync(cancellationToken);

        return affected > 0;
    }
}
