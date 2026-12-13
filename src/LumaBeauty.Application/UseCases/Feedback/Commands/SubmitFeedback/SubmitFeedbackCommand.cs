using System.Net;
using System.Text;
using LumaBeauty.Application.Checkout;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;

namespace LumaBeauty.Application.UseCases.Feedback.Commands.SubmitFeedback;

public sealed record SubmitFeedbackCommand(string? Name, string? Contact, int Rating, string? Message)
    : IRequest<Result>;

/// <summary>
/// A customer rates the shop and leaves a comment. Feedback is mailed to the owner; name and contact are optional so
/// the customer can stay anonymous.
/// </summary>
public sealed class SubmitFeedbackCommandHandler : IRequestHandler<SubmitFeedbackCommand, Result>
{
    private const int MaxNameLength = 100;
    private const int MaxContactLength = 100;
    private const int MaxMessageLength = 2000;

    private readonly IEmailSender _email;
    private readonly OrderNotificationSettings _owner;

    public SubmitFeedbackCommandHandler(IEmailSender email, OrderNotificationSettings owner)
    {
        _email = email;
        _owner = owner;
    }

    public async Task<Result> Handle(SubmitFeedbackCommand command, CancellationToken cancellationToken)
    {
        var name = command.Name?.Trim() ?? string.Empty;
        var contact = command.Contact?.Trim() ?? string.Empty;
        var message = command.Message?.Trim() ?? string.Empty;

        var errors = new Dictionary<string, string[]>();
        if (command.Rating is < 1 or > 5)
        {
            errors["rating"] = new[] { "Please choose a rating from 1 to 5." };
        }

        if (name.Length > MaxNameLength)
        {
            errors["name"] = new[] { "Name is too long." };
        }

        if (contact.Length > MaxContactLength)
        {
            errors["contact"] = new[] { "Contact is too long." };
        }

        if (message.Length is 0 or > MaxMessageLength)
        {
            errors["message"] = new[] { "Please write your feedback." };
        }

        if (errors.Count > 0)
        {
            return Result.Fail(AppError.Validation(errors, "Please correct the highlighted fields"));
        }

        if (!_email.IsConfigured || !_owner.IsEnabled)
        {
            return Result.Fail(AppError.Of(
                ErrorCodes.EmailUnavailable,
                "Sending feedback is not available right now. Please contact us on WhatsApp."));
        }

        await _email.SendAsync(Build(_owner.ToAddress!.Trim(), name, contact, command.Rating, message), cancellationToken);
        return Result.Ok();
    }

    private static EmailMessage Build(string toAddress, string name, string contact, int rating, string message)
    {
        var who = name.Length > 0 ? name : "Anonymous";
        var stars = new string('★', rating) + new string('☆', 5 - rating);

        var text = new StringBuilder();
        text.AppendLine("Customer feedback from the website");
        text.AppendLine($"Rating: {rating}/5");
        text.AppendLine($"Name: {who}");
        if (contact.Length > 0)
        {
            text.AppendLine($"Contact: {contact}");
        }

        text.AppendLine();
        text.AppendLine(message);

        var contactHtml = contact.Length > 0
            ? $"""<p style="margin:2px 0;"><strong>Contact:</strong> {Enc(contact)}</p>"""
            : string.Empty;

        var html = $"""
            <div style="font-family:Arial,sans-serif;font-size:14px;color:#2D1E2F;">
              <h2 style="margin:0 0 12px;">Customer feedback from the website</h2>
              <p style="margin:2px 0;"><strong>Rating:</strong> {stars} ({rating}/5)</p>
              <p style="margin:2px 0;"><strong>Name:</strong> {Enc(who)}</p>
              {contactHtml}
              <p style="margin:12px 0 4px;"><strong>Feedback:</strong></p>
              <p style="margin:0;white-space:pre-wrap;">{Enc(message)}</p>
            </div>
            """;

        return new EmailMessage(toAddress, "Dr Cosmetics", $"Feedback ({rating}/5) from {who}", html, text.ToString());
    }

    private static string Enc(string value) => WebUtility.HtmlEncode(value);
}
