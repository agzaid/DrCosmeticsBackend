using System.Net;
using System.Text;
using LumaBeauty.Application.Checkout;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;

namespace LumaBeauty.Application.UseCases.Inquiries.Commands.SendProductInquiry;

public sealed record SendProductInquiryCommand(string? Name, string? Phone, string? Message)
    : IRequest<Result>;

/// <summary>
/// A visitor asks for a product the shop does not list. The request is mailed to the owner with the visitor's phone
/// number, so the owner can continue the conversation on WhatsApp.
/// </summary>
public sealed class SendProductInquiryCommandHandler : IRequestHandler<SendProductInquiryCommand, Result>
{
    private const int MaxNameLength = 100;
    private const int MaxMessageLength = 2000;

    private readonly IEmailSender _email;
    private readonly OrderNotificationSettings _owner;

    public SendProductInquiryCommandHandler(IEmailSender email, OrderNotificationSettings owner)
    {
        _email = email;
        _owner = owner;
    }

    public async Task<Result> Handle(SendProductInquiryCommand command, CancellationToken cancellationToken)
    {
        var name = command.Name?.Trim() ?? string.Empty;
        var message = command.Message?.Trim() ?? string.Empty;
        var phone = NormalizePhone(command.Phone);

        var errors = new Dictionary<string, string[]>();
        if (name.Length is 0 or > MaxNameLength)
        {
            errors["name"] = new[] { "Please enter your name." };
        }

        if (phone is null)
        {
            errors["phone"] = new[] { "Please enter a valid mobile number." };
        }

        if (message.Length is 0 or > MaxMessageLength)
        {
            errors["message"] = new[] { "Please describe the product you are looking for." };
        }

        if (errors.Count > 0)
        {
            return Result.Fail(AppError.Validation(errors, "Please correct the highlighted fields"));
        }

        if (!_email.IsConfigured || !_owner.IsEnabled)
        {
            return Result.Fail(AppError.Of(
                ErrorCodes.EmailUnavailable,
                "Sending a request is not available right now. Please contact us on WhatsApp."));
        }

        await _email.SendAsync(Build(_owner.ToAddress!.Trim(), name, phone!, message), cancellationToken);
        return Result.Ok();
    }

    /// <summary>Digits only, optional leading +; 8 to 15 digits. Returns null when it cannot be a phone number.</summary>
    private static string? NormalizePhone(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var trimmed = raw.Trim();
        var digits = new string(trimmed.Where(char.IsAsciiDigit).ToArray());
        if (digits.Length is < 8 or > 15)
        {
            return null;
        }

        // Anything other than digits and ordinary phone punctuation is not a number.
        if (trimmed.Any(c => !char.IsAsciiDigit(c) && !" +-()".Contains(c)))
        {
            return null;
        }

        return trimmed.StartsWith('+') ? "+" + digits : digits;
    }

    private static EmailMessage Build(string toAddress, string name, string phone, string message)
    {
        var whatsAppNumber = ToWhatsAppNumber(phone);
        var link = $"https://wa.me/{whatsAppNumber}";

        var text = new StringBuilder();
        text.AppendLine("Product request from the website");
        text.AppendLine($"Name: {name}");
        text.AppendLine($"Phone / WhatsApp: {phone}");
        text.AppendLine($"Chat: {link}");
        text.AppendLine();
        text.AppendLine(message);

        var html = $"""
            <div style="font-family:Arial,sans-serif;font-size:14px;color:#2D1E2F;">
              <h2 style="margin:0 0 12px;">Product request from the website</h2>
              <p style="margin:2px 0;"><strong>Name:</strong> {Enc(name)}</p>
              <p style="margin:2px 0;"><strong>Phone / WhatsApp:</strong> {Enc(phone)}</p>
              <p style="margin:2px 0;"><a href="{Enc(link)}">Open WhatsApp chat</a></p>
              <p style="margin:12px 0 4px;"><strong>Request:</strong></p>
              <p style="margin:0;white-space:pre-wrap;">{Enc(message)}</p>
            </div>
            """;

        return new EmailMessage(toAddress, "Dr Cosmetics", $"Product request from {name}", html, text.ToString());
    }

    /// <summary>Egyptian local numbers (01xxxxxxxxx) become 201xxxxxxxxx; international numbers keep their digits.</summary>
    private static string ToWhatsAppNumber(string phone)
    {
        var digits = new string(phone.Where(char.IsAsciiDigit).ToArray());
        if (phone.StartsWith('+'))
        {
            return digits;
        }

        return digits.StartsWith("00") ? digits[2..]
            : digits.StartsWith('0') ? "20" + digits[1..]
            : digits;
    }

    private static string Enc(string value) => WebUtility.HtmlEncode(value);
}
