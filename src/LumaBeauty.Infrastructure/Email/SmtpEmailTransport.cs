using LumaBeauty.Application.Common;
using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;

namespace LumaBeauty.Infrastructure.Email;

/// <summary>
/// One SMTP conversation per message: connect, sign in, send, disconnect. Mail here is a handful of messages a day, so
/// a pooled connection would only add state to get wrong. A failure is thrown to the caller (the dispatcher logs it).
/// </summary>
public sealed class SmtpEmailTransport
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private readonly EmailOptions _options;

    public SmtpEmailTransport(EmailOptions options) => _options = options;

    public async Task SendAsync(EmailMessage message, CancellationToken cancellationToken)
    {
        var smtp = _options.Smtp;

        using var client = new SmtpClient { Timeout = (int)Timeout.TotalMilliseconds };
        await client.ConnectAsync(smtp.Host.Trim(), smtp.Port, SocketOptionsFor(smtp.Security), cancellationToken);

        if (!string.IsNullOrWhiteSpace(smtp.UserName))
        {
            await client.AuthenticateAsync(smtp.UserName.Trim(), _options.SmtpPassword, cancellationToken);
        }

        await client.SendAsync(Build(message), cancellationToken);
        await client.DisconnectAsync(quit: true, cancellationToken);
    }

    private MimeMessage Build(EmailMessage message)
    {
        var mime = new MimeMessage();
        mime.From.Add(new MailboxAddress(_options.FromName, _options.SenderAddress));
        mime.To.Add(new MailboxAddress(message.ToName, message.ToAddress));
        mime.Subject = message.Subject;
        mime.Body = new BodyBuilder { HtmlBody = message.HtmlBody, TextBody = message.TextBody }.ToMessageBody();
        return mime;
    }

    private static SecureSocketOptions SocketOptionsFor(SmtpSecurity security) => security switch
    {
        SmtpSecurity.SslOnConnect => SecureSocketOptions.SslOnConnect,
        SmtpSecurity.None => SecureSocketOptions.None,
        _ => SecureSocketOptions.StartTls
    };
}
