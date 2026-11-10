using System.Collections.Concurrent;
using LumaBeauty.Application.Common;

namespace LumaBeauty.IntegrationTests.Infrastructure;

/// <summary>
/// Stands in for the mail server: nothing is ever sent, the messages are kept for a test to read. Tests create their own
/// accounts, so each one looks only at the mail addressed to its own addresses.
/// </summary>
public sealed class FakeEmailSender : IEmailSender
{
    private readonly ConcurrentQueue<EmailMessage> _sent = new();

    /// <summary>A test sets this to false to see how a shop whose mail is not set up answers.</summary>
    public bool IsConfigured { get; set; } = true;

    public ValueTask SendAsync(EmailMessage message, CancellationToken cancellationToken = default)
    {
        _sent.Enqueue(message);
        return ValueTask.CompletedTask;
    }

    public IReadOnlyList<EmailMessage> SentTo(string address) =>
        _sent.Where(message => string.Equals(message.ToAddress, address, StringComparison.OrdinalIgnoreCase)).ToList();
}
