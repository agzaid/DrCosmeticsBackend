using System.Security.Cryptography;
using System.Text;
using LumaBeauty.Domain.Chat;

namespace LumaBeauty.Application.Chatbot;

/// <summary>
/// The secret in a visitor's cookie: 256 random bits from the operating system's generator, URL-safe, 43 characters.
/// Only its SHA-256 is stored, so a copy of the database cannot open anyone's session.
/// </summary>
public static class ChatSessionSecret
{
    public const int Length = 43;

    public static string Generate() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>64 lowercase hex characters.</summary>
    public static string Hash(string secret) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(secret)));

    /// <summary>Is this the shape of a secret we issue? A cookie that is not never reaches the database.</summary>
    public static bool HasValidShape(string? secret)
    {
        if (secret is not { Length: Length })
        {
            return false;
        }

        foreach (var character in secret)
        {
            if (!(char.IsAsciiLetterOrDigit(character) || character is '-' or '_'))
            {
                return false;
            }
        }

        return true;
    }
}

public enum ChatLimitViolation
{
    None,

    /// <summary>The visitor's allowance of messages for the day is used.</summary>
    DailyMessages,

    /// <summary>The visitor's allowance of model tokens for the day is used.</summary>
    DailyTokens,

    /// <summary>The conversation has reached its length.</summary>
    ConversationFull,

    /// <summary>Another message came too soon after the last.</summary>
    TooFast
}

public readonly record struct ChatLimitDecision(ChatLimitViolation Violation, int RetryAfterSeconds)
{
    public bool Allowed => Violation == ChatLimitViolation.None;
}

/// <summary>
/// The per-visitor allowances, as one pure function over the session row. A message either takes its place in all of
/// them or in none: nothing changes when it is refused.
/// </summary>
public static class ChatLimitRules
{
    /// <summary>The daily allowance counts the 24 hours from a visitor's first message in them, not a calendar day.</summary>
    public static readonly TimeSpan DayWindow = TimeSpan.FromHours(24);

    /// <summary>The most clicks and bag additions recorded for one visitor; a bound on the table, not a feature.</summary>
    public const int MaxEventsPerSession = 500;

    public static ChatLimitDecision TryBeginMessage(
        ChatSession session, DateTime nowUtc, Guid conversationId, ChatLimits limits)
    {
        var windowOpen = session.DayWindowStartUtc is { } start && nowUtc < start + DayWindow;
        var dayMessages = windowOpen ? session.DayMessageCount : 0;
        var dayTokens = windowOpen ? session.DayTokenCount : 0;

        // The ones a wait cannot fix soon come first, so a visitor is told the truth rather than "too fast".
        if (limits.MaxMessagesPerDay > 0 && dayMessages >= limits.MaxMessagesPerDay)
        {
            return new ChatLimitDecision(ChatLimitViolation.DailyMessages, SecondsUntilWindowEnds(session, nowUtc));
        }

        if (limits.MaxTokensPerSessionPerDay > 0 && dayTokens >= limits.MaxTokensPerSessionPerDay)
        {
            return new ChatLimitDecision(ChatLimitViolation.DailyTokens, SecondsUntilWindowEnds(session, nowUtc));
        }

        var sameConversation = session.ConversationId == conversationId;
        var conversationMessages = sameConversation ? session.ConversationMessageCount : 0;
        if (limits.MaxConversationMessages > 0 && conversationMessages >= limits.MaxConversationMessages)
        {
            return new ChatLimitDecision(ChatLimitViolation.ConversationFull, 0);
        }

        if (limits.MinSecondsBetweenMessages > 0 && session.LastMessageAtUtc is { } last)
        {
            var wait = last.AddSeconds(limits.MinSecondsBetweenMessages) - nowUtc;
            if (wait > TimeSpan.Zero)
            {
                return new ChatLimitDecision(ChatLimitViolation.TooFast, Math.Max(1, (int)Math.Ceiling(wait.TotalSeconds)));
            }
        }

        // Allowed: take the place.
        if (!windowOpen)
        {
            session.DayWindowStartUtc = nowUtc;
            session.DayMessageCount = 0;
            session.DayTokenCount = 0;
        }

        session.DayMessageCount++;
        session.ConversationId = conversationId;
        session.ConversationMessageCount = conversationMessages + 1;
        session.MessageCount++;
        session.LastMessageAtUtc = nowUtc;
        return new ChatLimitDecision(ChatLimitViolation.None, 0);
    }

    public static int MessagesLeftInConversation(ChatSession session, ChatLimits limits) =>
        limits.MaxConversationMessages <= 0
            ? int.MaxValue
            : Math.Max(0, limits.MaxConversationMessages - session.ConversationMessageCount);

    private static int SecondsUntilWindowEnds(ChatSession session, DateTime nowUtc)
    {
        var end = (session.DayWindowStartUtc ?? nowUtc) + DayWindow;
        return Math.Max(1, (int)Math.Ceiling((end - nowUtc).TotalSeconds));
    }
}
