using LumaBeauty.Application.Orders;
using LumaBeauty.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace LumaBeauty.Infrastructure.ReadQueries;

public sealed class AdminOrderExtrasQueries : IAdminOrderExtrasQueries
{
    private readonly ApplicationDbContext _db;

    public AdminOrderExtrasQueries(ApplicationDbContext db) => _db = db;

    public async Task<AdminOrderExtrasDto> GetAsync(string orderId, CancellationToken cancellationToken = default)
    {
        var collectedBy = await _db.Orders
            .AsNoTracking()
            .Where(order => order.Id == orderId)
            .Select(order => order.PaymentCollectedBy)
            .FirstOrDefaultAsync(cancellationToken);

        string? collectedByName = null;
        if (!string.IsNullOrEmpty(collectedBy))
        {
            var user = await _db.Users
                .AsNoTracking()
                .Where(candidate => candidate.Id == collectedBy)
                .Select(candidate => new { candidate.FullName, candidate.Email })
                .FirstOrDefaultAsync(cancellationToken);

            collectedByName = user is null
                ? collectedBy
                : !string.IsNullOrWhiteSpace(user.FullName) ? user.FullName
                : user.Email ?? collectedBy;
        }

        var stock = await _db.OrderItems
            .AsNoTracking()
            .Where(item => item.OrderId == orderId)
            .Join(
                _db.ProductVariants.AsNoTracking(),
                item => item.VariantId,
                variant => variant.Id,
                (item, variant) => new { variant.Id, variant.Stock })
            .Distinct()
            .ToDictionaryAsync(row => row.Id, row => row.Stock, cancellationToken);

        return new AdminOrderExtrasDto(collectedByName, stock);
    }
}
