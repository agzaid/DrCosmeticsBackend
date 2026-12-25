using LumaBeauty.Domain.Customers;
using LumaBeauty.Domain.Orders;

namespace LumaBeauty.Application.Administration;

/// <summary>
/// What an administrator sends to put an account or phone number on the COD watchlist. With
/// <paramref name="SourceOrderId"/> the identifiers come from that order; otherwise a phone number or an existing
/// customer account's email is needed.
/// </summary>
public sealed record CodWatchEntryWrite(
    string? Phone,
    string? Email,
    string? SourceOrderId,
    string? Reason,
    string? Note);

public sealed record CodWatchEntryDto(
    string Id,
    string? CustomerId,
    string? CustomerEmail,
    string? CustomerName,
    string? Phone,
    string Reason,
    string? Note,
    string? SourceOrderId,
    string? SourceOrderNumber,
    DateTime CreatedAtUtc,
    string? CreatedBy,
    DateTime UpdatedAtUtc,
    string? UpdatedBy);

public sealed record PagedCodWatchEntriesDto(
    IReadOnlyList<CodWatchEntryDto> Entries,
    int Page,
    int PageSize,
    int Total);

public sealed record CodWatchAlertDto(
    long Id,
    string OrderId,
    string OrderNumber,
    string? CustomerId,
    string? CustomerEmail,
    string? CustomerName,
    string Phone,
    string MatchedBy,
    string Reason,
    decimal Total,
    DateTime CreatedAtUtc,
    DateTime? ReadAtUtc,
    string? ReadBy);

/// <param name="Unread">All unread alerts, even when <c>Alerts</c> was cut to the requested limit.</param>
public sealed record CodWatchAlertsDto(IReadOnlyList<CodWatchAlertDto> Alerts, int Unread);

/// <summary>A customer account found by email, used to attach an account flag for a manual watchlist entry.</summary>
public sealed record CodWatchCustomerDto(string Id, string FullName, string Email, string? MobileNumber);

public static class CodWatchlistMapping
{
    public static CodWatchEntryDto ToDto(CodWatchEntry entry) => new(
        entry.Id,
        entry.CustomerId,
        entry.CustomerEmail,
        entry.CustomerName,
        entry.Phone,
        entry.Reason.ToString(),
        entry.Note,
        entry.SourceOrderId,
        entry.SourceOrderNumber,
        entry.CreatedAtUtc,
        entry.CreatedBy,
        entry.UpdatedAtUtc,
        entry.UpdatedBy);

    public static CodWatchAlertDto ToDto(CodWatchAlert alert) => new(
        alert.Id,
        alert.OrderId,
        alert.OrderNumber,
        alert.CustomerId,
        alert.CustomerEmail,
        alert.CustomerName,
        alert.Phone,
        alert.MatchedBy,
        alert.Reason.ToString(),
        alert.Total,
        alert.CreatedAtUtc,
        alert.ReadAtUtc,
        alert.ReadBy);
}

/// <summary>Reads the COD watchlist and its unread order alerts for the administration console.</summary>
public interface ICodWatchlistQueries
{
    Task<PagedCodWatchEntriesDto> ListEntriesAsync(
        string? search, int page, int pageSize, CancellationToken cancellationToken = default);

    Task<CodWatchAlertsDto> ListAlertsAsync(
        bool unreadOnly, int take, CancellationToken cancellationToken = default);

    /// <summary>The customer account with this email, or null when no customer uses it.</summary>
    Task<CodWatchCustomerDto?> FindCustomerByEmailAsync(string email, CancellationToken cancellationToken = default);
}

/// <summary>Stores watchlist entries and records an alert when an order matches one.</summary>
public interface ICodWatchlistRepository
{
    /// <summary>
    /// Adds an alert to the current unit of work when the order's account or phone number is on the watchlist.
    /// The caller saves; call it in the same transaction that creates the order.
    /// </summary>
    Task RecordOrderAsync(Order order, CancellationToken cancellationToken = default);

    /// <summary>Watch entries matching either identifier, tracked so a caller can update the chosen one.</summary>
    Task<IReadOnlyList<CodWatchEntry>> FindMatchesAsync(
        string? customerId, string? normalizedPhone, CancellationToken cancellationToken = default);

    Task<CodWatchEntry?> GetEntryAsync(string id, CancellationToken cancellationToken = default);

    Task AddEntryAsync(CodWatchEntry entry, CancellationToken cancellationToken = default);

    void RemoveEntry(CodWatchEntry entry);

    Task<CodWatchAlert?> GetAlertAsync(long id, CancellationToken cancellationToken = default);

    Task<int> MarkAllAlertsReadAsync(
        string actorId, DateTime nowUtc, CancellationToken cancellationToken = default);
}
