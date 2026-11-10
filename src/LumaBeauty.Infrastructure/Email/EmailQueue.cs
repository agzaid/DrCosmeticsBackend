using System.Threading.Channels;
using LumaBeauty.Application.Common;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace LumaBeauty.Infrastructure.Email;

/// <summary>
/// The hand-over between the request that wants an email sent and the SMTP conversation that sends it. It lives in
/// memory: a message that was queued but not yet sent is lost when the process stops, which for a reset link means the
/// customer asks again.
/// </summary>
public sealed class EmailOutbox
{
    public const int Capacity = 200;

    private readonly Channel<EmailMessage> _channel = Channel.CreateBounded<EmailMessage>(
        new BoundedChannelOptions(Capacity) { FullMode = BoundedChannelFullMode.Wait, SingleReader = true });

    /// <summary>False when the queue is full (the message is not kept).</summary>
    public bool TryEnqueue(EmailMessage message) => _channel.Writer.TryWrite(message);

    public IAsyncEnumerable<EmailMessage> ReadAllAsync(CancellationToken cancellationToken) =>
        _channel.Reader.ReadAllAsync(cancellationToken);
}

/// <summary>
/// Accepts a message into the <see cref="EmailOutbox"/> and returns at once. Delivery happens on the dispatcher, so what
/// a request costs, and what it answers, does not depend on whether the account has mail to send or on how the mail
/// server is doing.
/// </summary>
public sealed class QueuedEmailSender : IEmailSender
{
    private readonly EmailOptions _options;
    private readonly EmailOutbox _outbox;
    private readonly ILogger<QueuedEmailSender> _logger;

    public QueuedEmailSender(EmailOptions options, EmailOutbox outbox, ILogger<QueuedEmailSender> logger)
    {
        _options = options;
        _outbox = outbox;
        _logger = logger;
    }

    public bool IsConfigured => _options.IsConfigured;

    public ValueTask SendAsync(EmailMessage message, CancellationToken cancellationToken = default)
    {
        if (_options.IsConfigured && !_outbox.TryEnqueue(message))
        {
            _logger.LogWarning("The email queue is full ({Capacity} messages); a message was dropped.", EmailOutbox.Capacity);
        }

        return ValueTask.CompletedTask;
    }
}

/// <summary>Delivers queued messages one at a time. A failed delivery is logged and the next message goes on.</summary>
public sealed class EmailDispatchService : BackgroundService
{
    private readonly EmailOutbox _outbox;
    private readonly SmtpEmailTransport _transport;
    private readonly EmailOptions _options;
    private readonly ILogger<EmailDispatchService> _logger;

    public EmailDispatchService(
        EmailOutbox outbox, SmtpEmailTransport transport, EmailOptions options, ILogger<EmailDispatchService> logger)
    {
        _outbox = outbox;
        _transport = transport;
        _options = options;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            if (!_options.IsConfigured)
            {
                _logger.LogInformation(
                    "Email is not configured (Email:Smtp:*), so password reset by email is unavailable.");
            }

            await foreach (var message in _outbox.ReadAllAsync(stoppingToken))
            {
                await DeliverAsync(message, stoppingToken);
            }
        }
        catch (OperationCanceledException)
        {
            // Host is stopping.
        }
        catch (Exception exception)
        {
            // An unhandled exception here would stop the whole host, and mail is not worth that.
            _logger.LogError(exception, "The email dispatcher stopped; no further email will be sent until the application restarts.");
        }
    }

    private async Task DeliverAsync(EmailMessage message, CancellationToken cancellationToken)
    {
        try
        {
            await _transport.SendAsync(message, cancellationToken);
            _logger.LogInformation("An email was handed to the mail server.");
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Never the message itself: a reset email carries a live token.
            _logger.LogError(exception, "Sending an email failed.");
        }
    }
}
