using LumaBeauty.Application.Administration;
using LumaBeauty.Domain.Customers;
using LumaBeauty.Domain.Orders;
using LumaBeauty.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace LumaBeauty.Infrastructure.Repositories;

public sealed class CodWatchlistRepository : ICodWatchlistRepository
{
    private readonly ApplicationDbContext _db;

    public CodWatchlistRepository(ApplicationDbContext db) => _db = db;

    public async Task RecordOrderAsync(Order order, CancellationToken cancellationToken = default)
    {
        var hasPhone = CodWatchPhone.TryNormalize(order.ShippingAddress.MobileNumber, out var normalizedPhone);
        var customerId = string.IsNullOrWhiteSpace(order.CustomerId) ? null : order.CustomerId;
        var phone = hasPhone ? normalizedPhone : null;

        if (customerId is null && phone is null)
        {
            return;
        }

        var entries = await _db.CodWatchEntries
            .AsNoTracking()
            .Where(entry =>
                (customerId != null && entry.CustomerId == customerId)
                || (phone != null && entry.NormalizedPhone == phone))
            .ToListAsync(cancellationToken);

        if (entries.Count == 0)
        {
            return;
        }

        var accountHit = customerId is not null && entries.Any(entry => entry.CustomerId == customerId);
        var phoneHit = phone is not null && entries.Any(entry => entry.NormalizedPhone == phone);
        var chosen = entries
            .OrderByDescending(entry =>
                (customerId is not null && entry.CustomerId == customerId ? 2 : 0)
                + (phone is not null && entry.NormalizedPhone == phone ? 1 : 0))
            .ThenBy(entry => entry.CreatedAtUtc)
            .First();

        var matchedBy = accountHit && phoneHit ? "both" : accountHit ? "account" : "phone";

        await _db.CodWatchAlerts.AddAsync(
            new CodWatchAlert
            {
                OrderId = order.Id,
                OrderNumber = order.OrderNumber,
                WatchEntryId = chosen.Id,
                CustomerId = customerId,
                CustomerEmail = order.CustomerEmail,
                CustomerName = order.ShippingAddress.FullName,
                Phone = order.ShippingAddress.MobileNumber,
                MatchedBy = matchedBy,
                Reason = chosen.Reason,
                Total = order.Total,
                CreatedAtUtc = order.CreatedAtUtc
            },
            cancellationToken);
    }

    public async Task<IReadOnlyList<CodWatchEntry>> FindMatchesAsync(
        string? customerId, string? normalizedPhone, CancellationToken cancellationToken = default)
    {
        customerId = string.IsNullOrWhiteSpace(customerId) ? null : customerId;
        normalizedPhone = string.IsNullOrWhiteSpace(normalizedPhone) ? null : normalizedPhone;
        if (customerId is null && normalizedPhone is null)
        {
            return Array.Empty<CodWatchEntry>();
        }

        return await _db.CodWatchEntries
            .Where(entry =>
                (customerId != null && entry.CustomerId == customerId)
                || (normalizedPhone != null && entry.NormalizedPhone == normalizedPhone))
            .OrderBy(entry => entry.CreatedAtUtc)
            .ToListAsync(cancellationToken);
    }

    public Task<CodWatchEntry?> GetEntryAsync(string id, CancellationToken cancellationToken = default) =>
        _db.CodWatchEntries.FirstOrDefaultAsync(entry => entry.Id == id, cancellationToken);

    public async Task AddEntryAsync(CodWatchEntry entry, CancellationToken cancellationToken = default) =>
        await _db.CodWatchEntries.AddAsync(entry, cancellationToken);

    public void RemoveEntry(CodWatchEntry entry) => _db.CodWatchEntries.Remove(entry);

    public Task<CodWatchAlert?> GetAlertAsync(long id, CancellationToken cancellationToken = default) =>
        _db.CodWatchAlerts.FirstOrDefaultAsync(alert => alert.Id == id, cancellationToken);

    public Task<int> MarkAllAlertsReadAsync(
        string actorId, DateTime nowUtc, CancellationToken cancellationToken = default) =>
        _db.CodWatchAlerts
            .Where(alert => alert.ReadAtUtc == null)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(alert => alert.ReadAtUtc, nowUtc)
                    .SetProperty(alert => alert.ReadBy, actorId),
                cancellationToken);
}
