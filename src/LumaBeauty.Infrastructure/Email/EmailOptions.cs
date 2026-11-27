using Microsoft.Extensions.Configuration;
using MimeKit;

namespace LumaBeauty.Infrastructure.Email;

public enum SmtpSecurity
{
    /// <summary>Plain connection upgraded to TLS before anything is sent (port 587; what Gmail expects).</summary>
    StartTls,

    /// <summary>TLS from the first byte (port 465).</summary>
    SslOnConnect,

    /// <summary>No encryption: only for a mail catcher on this machine (smtp4dev, Papercut).</summary>
    None
}

/// <summary>The <c>Email:Smtp</c> configuration section. The defaults are Gmail's.</summary>
public sealed class SmtpOptions
{
    public string Host { get; init; } = "smtp.gmail.com";

    public int Port { get; init; } = 587;

    public SmtpSecurity Security { get; init; } = SmtpSecurity.StartTls;

    /// <summary>The Gmail address. Empty only for a mail catcher (<see cref="SmtpSecurity.None"/>).</summary>
    public string UserName { get; init; } = string.Empty;

    /// <summary>A Gmail App Password; the account's own password does not work over SMTP.</summary>
    public string Password { get; init; } = string.Empty;
}

/// <summary>The <c>Email</c> configuration section.</summary>
public sealed class EmailOptions
{
    public string FromAddress { get; init; } = string.Empty;

    public string FromName { get; init; } = "Dr Cosmetics";

    public SmtpOptions Smtp { get; init; } = new();

    public static EmailOptions Load(IConfiguration configuration) =>
        configuration.GetSection("Email").Get<EmailOptions>() ?? new EmailOptions();

    /// <summary>The address mail is sent as. Gmail only sends as the signed-in account (or a verified alias of it).</summary>
    public string SenderAddress => string.IsNullOrWhiteSpace(FromAddress) ? Smtp.UserName.Trim() : FromAddress.Trim();

    /// <summary>
    /// Google shows an App Password in four groups of four; the spaces are not part of it, so they are dropped for
    /// Google's own servers (another provider's password may contain a space).
    /// </summary>
    public string SmtpPassword =>
        IsGoogleHost ? string.Concat(Smtp.Password.Where(character => !char.IsWhiteSpace(character))) : Smtp.Password;

    private bool IsGoogleHost =>
        Smtp.Host.Trim().EndsWith("gmail.com", StringComparison.OrdinalIgnoreCase)
        || Smtp.Host.Trim().EndsWith("googlemail.com", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// True when mail can be sent: a server, a valid sender, and either credentials or (for a local mail catcher) none.
    /// Credentials are never optional over an encrypted connection, so a Gmail setup with only the address filled in
    /// is reported as not configured instead of failing later, where nobody sees it.
    /// </summary>
    public bool IsConfigured
    {
        get
        {
            if (string.IsNullOrWhiteSpace(Smtp.Host) || Smtp.Port is < 1 or > 65535)
            {
                return false;
            }

            if (!MailboxAddress.TryParse(SenderAddress, out _))
            {
                return false;
            }

            var hasUserName = !string.IsNullOrWhiteSpace(Smtp.UserName);
            var hasPassword = !string.IsNullOrWhiteSpace(Smtp.Password);
            return hasUserName ? hasPassword : !hasPassword && Smtp.Security == SmtpSecurity.None;
        }
    }
}
