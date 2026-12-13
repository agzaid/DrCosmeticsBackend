using LumaBeauty.Application.Chatbot;
using LumaBeauty.Domain.Chat;
using LumaBeauty.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace LumaBeauty.Infrastructure.Repositories;

public sealed class ChatSessionRepository : IChatSessionRepository
{
    private readonly ApplicationDbContext _db;

    public ChatSessionRepository(ApplicationDbContext db) => _db = db;

    public async Task<ChatSession?> FindAsync(string? secret, DateTime nowUtc, CancellationToken cancellationToken = default)
    {
        // A value that is not the shape of a secret we issue never costs a query.
        if (!ChatSessionSecret.HasValidShape(secret))
        {
            return null;
        }

        var hash = ChatSessionSecret.Hash(secret!);
        return await _db.ChatSessions
            .FirstOrDefaultAsync(session => session.SecretHash == hash && session.ExpiresAtUtc > nowUtc, cancellationToken);
    }

    public Task AddAsync(ChatSession session, CancellationToken cancellationToken = default)
    {
        _db.ChatSessions.Add(session);
        return Task.CompletedTask;
    }

    public Task AddRecommendationsAsync(
        Guid sessionId,
        IReadOnlyCollection<string> productIds,
        DateTime nowUtc,
        CancellationToken cancellationToken = default)
    {
        foreach (var productId in productIds)
        {
            _db.ChatRecommendations.Add(new ChatRecommendation
            {
                SessionId = sessionId,
                ProductId = productId,
                CreatedAtUtc = nowUtc
            });
        }

        return Task.CompletedTask;
    }

    public Task AddEventAsync(
        Guid sessionId,
        ChatEventType type,
        string productId,
        DateTime nowUtc,
        CancellationToken cancellationToken = default)
    {
        _db.ChatEvents.Add(new ChatEvent
        {
            SessionId = sessionId,
            Type = type,
            ProductId = productId,
            CreatedAtUtc = nowUtc
        });
        return Task.CompletedTask;
    }

    public Task<bool> WasRecommendedAsync(Guid sessionId, string productId, CancellationToken cancellationToken = default) =>
        _db.ChatRecommendations
            .AsNoTracking()
            .AnyAsync(row => row.SessionId == sessionId && row.ProductId == productId, cancellationToken);

    public Task<int> CountEventsAsync(Guid sessionId, CancellationToken cancellationToken = default) =>
        _db.ChatEvents.AsNoTracking().CountAsync(row => row.SessionId == sessionId, cancellationToken);

    public Task AddUsageAsync(Guid sessionId, long tokens, CancellationToken cancellationToken = default) =>
        _db.ChatSessions
            .Where(session => session.Id == sessionId)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(session => session.TokensUsed, session => session.TokensUsed + tokens)
                    .SetProperty(session => session.DayTokenCount, session => session.DayTokenCount + tokens),
                cancellationToken);

    public async Task<bool> DeleteAsync(string? secret, CancellationToken cancellationToken = default)
    {
        if (!ChatSessionSecret.HasValidShape(secret))
        {
            return false;
        }

        // The recommendations and events go with it: the foreign keys cascade.
        var hash = ChatSessionSecret.Hash(secret!);
        return await _db.ChatSessions
            .Where(session => session.SecretHash == hash)
            .ExecuteDeleteAsync(cancellationToken) > 0;
    }
}

public sealed class ChatUsageStore : IChatUsageStore
{
    private readonly ApplicationDbContext _db;

    public ChatUsageStore(ApplicationDbContext db) => _db = db;

    public async Task<ChatUsageDay> GetDayAsync(DateTime nowUtc, CancellationToken cancellationToken = default)
    {
        var date = nowUtc.Date;
        return await _db.ChatUsageDays.AsNoTracking().FirstOrDefaultAsync(day => day.Date == date, cancellationToken)
            ?? new ChatUsageDay { Date = date };
    }

    /// <summary>
    /// Adds to the day's row, creating it if this is the day's first use, in one transaction: the range lock the update takes
    /// is held until the insert has happened, so two requests that find no row cannot both insert one.
    /// </summary>
    public Task AddAsync(
        DateTime nowUtc,
        AiUsage usage,
        decimal estimatedCostUsd,
        bool failed,
        CancellationToken cancellationToken = default)
    {
        // The cost is a decimal(18,6): declared explicitly, because a raw-SQL decimal parameter would otherwise be sent
        // with two decimals and a fraction of a cent would be lost on every call.
        var parameters = new[]
        {
            new SqlParameter("@date", System.Data.SqlDbType.Date) { Value = nowUtc.Date },
            new SqlParameter("@failed", System.Data.SqlDbType.Int) { Value = failed ? 1 : 0 },
            new SqlParameter("@input", System.Data.SqlDbType.BigInt) { Value = (long)usage.InputTokens },
            new SqlParameter("@output", System.Data.SqlDbType.BigInt) { Value = (long)usage.OutputTokens },
            new SqlParameter("@cost", System.Data.SqlDbType.Decimal) { Precision = 18, Scale = 6, Value = estimatedCostUsd }
        };

        return _db.Database.ExecuteSqlRawAsync(
            """
            SET XACT_ABORT ON;
            BEGIN TRANSACTION;
            UPDATE [chat].[UsageDaily] WITH (UPDLOCK, SERIALIZABLE)
               SET [Requests] = [Requests] + 1,
                   [FailedRequests] = [FailedRequests] + @failed,
                   [InputTokens] = [InputTokens] + @input,
                   [OutputTokens] = [OutputTokens] + @output,
                   [EstimatedCostUsd] = [EstimatedCostUsd] + @cost
             WHERE [Date] = @date;
            IF @@ROWCOUNT = 0
                INSERT INTO [chat].[UsageDaily] ([Date], [Requests], [FailedRequests], [InputTokens], [OutputTokens], [EstimatedCostUsd])
                VALUES (@date, 1, @failed, @input, @output, @cost);
            COMMIT TRANSACTION;
            """,
            parameters,
            cancellationToken);
    }
}

public sealed class ChatbotSettingsRepository : IChatbotSettingsRepository
{
    private readonly ApplicationDbContext _db;

    public ChatbotSettingsRepository(ApplicationDbContext db) => _db = db;

    public Task<ChatbotSettings?> GetAsync(CancellationToken cancellationToken = default) =>
        _db.ChatbotSettings.FirstOrDefaultAsync(settings => settings.Id == ChatbotSettings.SingletonId, cancellationToken);

    public Task AddAsync(ChatbotSettings settings, CancellationToken cancellationToken = default)
    {
        _db.ChatbotSettings.Add(settings);
        return Task.CompletedTask;
    }
}
