using LumaBeauty.Application.Administration;
using LumaBeauty.Domain.Customers;
using LumaBeauty.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace LumaBeauty.Infrastructure.ReadQueries;

public sealed class CodWatchlistReadQueries : ICodWatchlistQueries
{
    private readonly ApplicationDbContext _db;

    public CodWatchlistReadQueries(ApplicationDbContext db) => _db = db;

    public async Task<PagedCodWatchEntriesDto> ListEntriesAsync(
        string? search, int page, int pageSize, CancellationToken cancellationToken = default)
    {
        var query = _db.CodWatchEntries.AsNoTracking();

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            var normalized = CodWatchPhone.TryNormalize(term, out var phone) ? phone : term;

            query = query.Where(entry =>
                (entry.Phone != null && entry.Phone.Contains(term))
                || (entry.NormalizedPhone != null && entry.NormalizedPhone.Contains(normalized))
                || (entry.CustomerEmail != null && entry.CustomerEmail.Contains(term))
                || (entry.CustomerName != null && entry.CustomerName.Contains(term))
                || (entry.SourceOrderNumber != null && entry.SourceOrderNumber.Contains(term))
                || (entry.Note != null && entry.Note.Contains(term)));
        }

        var total = await query.CountAsync(cancellationToken);
        var lastPage = Math.Max(1, (int)Math.Ceiling(total / (double)pageSize));
        var effectivePage = Math.Min(Math.Max(1, page), lastPage);

        var entries = await query
            .OrderByDescending(entry => entry.UpdatedAtUtc)
            .ThenByDescending(entry => entry.CreatedAtUtc)
            .ThenBy(entry => entry.Id)
            .Skip((effectivePage - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);

        return new PagedCodWatchEntriesDto(
            entries.Select(CodWatchlistMapping.ToDto).ToList(), effectivePage, pageSize, total);
    }

    public async Task<CodWatchAlertsDto> ListAlertsAsync(
        bool unreadOnly, int take, CancellationToken cancellationToken = default)
    {
        var unread = await _db.CodWatchAlerts.CountAsync(alert => alert.ReadAtUtc == null, cancellationToken);

        var query = _db.CodWatchAlerts.AsNoTracking();
        if (unreadOnly)
        {
            query = query.Where(alert => alert.ReadAtUtc == null);
        }

        var alerts = await query
            .OrderByDescending(alert => alert.CreatedAtUtc)
            .ThenByDescending(alert => alert.Id)
            .Take(take)
            .ToListAsync(cancellationToken);

        return new CodWatchAlertsDto(alerts.Select(CodWatchlistMapping.ToDto).ToList(), unread);
    }

    public Task<CodWatchCustomerDto?> FindCustomerByEmailAsync(
        string email, CancellationToken cancellationToken = default)
    {
        var normalized = email.Trim().ToUpperInvariant();
        return CustomerAdminReadQueries.CustomerAccounts(_db)
            .Where(user => user.NormalizedEmail == normalized)
            .Select(user => new CodWatchCustomerDto(
                user.Id, user.FullName, user.Email ?? string.Empty, user.MobileNumber))
            .FirstOrDefaultAsync(cancellationToken);
    }
}
