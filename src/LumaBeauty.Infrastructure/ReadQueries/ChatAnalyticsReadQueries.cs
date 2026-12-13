using LumaBeauty.Application.Chatbot;
using LumaBeauty.Domain.Chat;
using LumaBeauty.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace LumaBeauty.Infrastructure.ReadQueries;

/// <summary>
/// The assistant's figures. Every number is a count or a sum over rows that hold no name, address or text, grouped by the
/// canonical answer codes; the most-recommended list names a product by its catalogue name. Sessions are counted in the
/// window they <em>started</em> in, and the products shown and tapped in the window they were shown and tapped in.
/// </summary>
public sealed class ChatAnalyticsReadQueries : IChatAnalyticsReadQueries
{
    private const int TopProducts = 10;

    /// <summary>What a visitor who skipped a question is counted as.</summary>
    public const string NotAnswered = "not_answered";

    private readonly ApplicationDbContext _db;

    public ChatAnalyticsReadQueries(ApplicationDbContext db) => _db = db;

    public async Task<ChatbotAnalyticsDto> GetAsync(
        DateTime fromUtc, DateTime toUtc, CancellationToken cancellationToken = default)
    {
        var sessions = _db.ChatSessions.AsNoTracking()
            .Where(session => session.CreatedAtUtc >= fromUtc && session.CreatedAtUtc < toUtc);

        var started = await sessions.CountAsync(cancellationToken);
        var withMessages = await sessions.CountAsync(session => session.MessageCount > 0, cancellationToken);
        var messages = await sessions.SumAsync(session => (int?)session.MessageCount, cancellationToken) ?? 0;

        var skinTypes = await sessions
            .GroupBy(session => session.SkinType)
            .Select(group => new { group.Key, Count = group.Count() })
            .ToListAsync(cancellationToken);
        var concerns = await sessions
            .GroupBy(session => session.Concern)
            .Select(group => new { group.Key, Count = group.Count() })
            .ToListAsync(cancellationToken);
        var bands = await sessions
            .GroupBy(session => session.BudgetBand)
            .Select(group => new { group.Key, Count = group.Count() })
            .ToListAsync(cancellationToken);

        var shown = _db.ChatRecommendations.AsNoTracking()
            .Where(row => row.CreatedAtUtc >= fromUtc && row.CreatedAtUtc < toUtc);
        var recommendations = await shown.CountAsync(cancellationToken);
        var distinctShown = await shown.Select(row => row.ProductId).Distinct().CountAsync(cancellationToken);

        var events = _db.ChatEvents.AsNoTracking()
            .Where(row => row.CreatedAtUtc >= fromUtc && row.CreatedAtUtc < toUtc);
        var clicks = await events.CountAsync(row => row.Type == ChatEventType.ProductClick, cancellationToken);
        var adds = await events.CountAsync(row => row.Type == ChatEventType.AddToCart, cancellationToken);

        var top = await TopProductsAsync(shown, events, cancellationToken);

        var days = await _db.ChatUsageDays.AsNoTracking()
            .Where(day => day.Date >= fromUtc.Date && day.Date <= toUtc.Date)
            .ToListAsync(cancellationToken);

        return new ChatbotAnalyticsDto(
            fromUtc,
            toUtc,
            started,
            withMessages,
            messages,
            recommendations,
            distinctShown,
            clicks,
            adds,
            Distribution(skinTypes.Select(row => (row.Key?.ToCode(), row.Count)), ChatCodes.SkinTypes.Select(value => value.ToCode())),
            Distribution(concerns.Select(row => (row.Key?.ToCode(), row.Count)), ChatCodes.Concerns.Select(value => value.ToCode())),
            Distribution(bands.Select(row => (row.Key?.ToCode(), row.Count)), ChatCodes.BudgetBands.Select(value => value.ToCode())),
            top,
            new ChatbotUsageDto(
                days.Sum(day => day.Requests),
                days.Sum(day => day.FailedRequests),
                days.Sum(day => day.InputTokens),
                days.Sum(day => day.OutputTokens),
                days.Sum(day => day.EstimatedCostUsd)));
    }

    /// <summary>Every choice of the question, including the ones nobody picked, in the question's order, then those who skipped it.</summary>
    private static IReadOnlyList<ChatCountDto> Distribution(
        IEnumerable<(string? Code, int Count)> counted, IEnumerable<string> allCodes)
    {
        var counts = counted.ToLookup(row => row.Code ?? NotAnswered, row => row.Count);
        return allCodes
            .Append(NotAnswered)
            .Select(code => new ChatCountDto(code, counts[code].Sum()))
            .ToList();
    }

    private async Task<IReadOnlyList<ChatProductStatDto>> TopProductsAsync(
        IQueryable<ChatRecommendation> shown, IQueryable<ChatEvent> events, CancellationToken cancellationToken)
    {
        var recommended = await shown
            .GroupBy(row => row.ProductId)
            .Select(group => new { ProductId = group.Key, Count = group.Count() })
            .OrderByDescending(row => row.Count)
            .ThenBy(row => row.ProductId)
            .Take(TopProducts)
            .ToListAsync(cancellationToken);

        if (recommended.Count == 0)
        {
            return [];
        }

        var ids = recommended.Select(row => row.ProductId).ToList();

        var tapped = await events
            .Where(row => ids.Contains(row.ProductId))
            .GroupBy(row => new { row.ProductId, row.Type })
            .Select(group => new { group.Key.ProductId, group.Key.Type, Count = group.Count() })
            .ToListAsync(cancellationToken);

        // A product that has since been removed shows by id alone.
        var names = await _db.Products.AsNoTracking()
            .Where(product => ids.Contains(product.Id))
            .Select(product => new { product.Id, En = product.Name.En, Ar = product.Name.Ar })
            .ToListAsync(cancellationToken);

        return recommended
            .Select(row =>
            {
                var name = names.FirstOrDefault(candidate => string.Equals(candidate.Id, row.ProductId, StringComparison.Ordinal));
                return new ChatProductStatDto(
                    row.ProductId,
                    name?.En,
                    name?.Ar,
                    row.Count,
                    tapped.Where(item => item.ProductId == row.ProductId && item.Type == ChatEventType.ProductClick).Sum(item => item.Count),
                    tapped.Where(item => item.ProductId == row.ProductId && item.Type == ChatEventType.AddToCart).Sum(item => item.Count));
            })
            .ToList();
    }
}
