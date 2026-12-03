using LumaBeauty.Application.Checkout;
using LumaBeauty.Application.Common;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace LumaBeauty.Infrastructure.Email;

public static class EmailServices
{
    /// <summary>
    /// Outgoing email: the options, the in-memory outbox, the SMTP transport that delivers from it and the sender the
    /// application code uses. Nothing here needs configuration to start; <see cref="IEmailSender.IsConfigured"/> says
    /// whether mail can actually be sent.
    /// </summary>
    public static IServiceCollection AddEmail(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton(EmailOptions.Load(configuration));
        var email = EmailOptions.Load(configuration);
        var notifyTo = configuration["Email:OrderNotificationTo"];
        services.AddSingleton(new OrderNotificationSettings(
            string.IsNullOrWhiteSpace(notifyTo) ? email.SenderAddress : notifyTo.Trim()));
        services.AddSingleton<EmailOutbox>();
        services.AddSingleton<SmtpEmailTransport>();
        services.AddSingleton<IEmailSender, QueuedEmailSender>();
        services.AddHostedService<EmailDispatchService>();
        return services;
    }
}
