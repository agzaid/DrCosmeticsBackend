using LumaBeauty.Application.Auth;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;

namespace LumaBeauty.Application.UseCases.Auth.Commands.RequestPasswordReset;

public sealed record RequestPasswordResetCommand(string? Email, string? Language) : IRequest<Result>;

/// <summary>
/// Sends the reset link. The reply never depends on whether the address has an account: the same success comes back for
/// a stranger's address, an administrator-blocked account and an account that was mailed a moment ago. The only
/// refusals are about the request itself (a malformed address) and about the shop (mail is not set up), neither of
/// which says anything about an account.
/// </summary>
public sealed class RequestPasswordResetCommandHandler
    : IRequestHandler<RequestPasswordResetCommand, Result>
{
    private readonly IAccountService _accounts;
    private readonly IEmailSender _email;
    private readonly PasswordResetSettings _settings;

    public RequestPasswordResetCommandHandler(
        IAccountService accounts, IEmailSender email, PasswordResetSettings settings)
    {
        _accounts = accounts;
        _email = email;
        _settings = settings;
    }

    public async Task<Result> Handle(
        RequestPasswordResetCommand command,
        CancellationToken cancellationToken)
    {
        var email = command.Email;
        var language = command.Language;

        if (!AuthInput.IsPlausibleEmail(email))
        {
            return Result.Fail(AppError.Validation(
                new Dictionary<string, string[]> { ["email"] = new[] { AuthInput.EmailMessage } },
                "Please correct the highlighted fields"));
        }

        if (!_email.IsConfigured || !_settings.HasLinkBase)
        {
            return Result.Fail(AppError.Of(
                ErrorCodes.EmailUnavailable,
                "Password reset by email is not available right now. Please contact the store."));
        }

        var ticket = await _accounts.CreatePasswordResetTicketAsync(email!.Trim(), cancellationToken);
        if (ticket is not null)
        {
            await _email.SendAsync(
                PasswordResetEmail.Build(
                    ticket.Email,
                    ticket.FullName,
                    _settings.BuildLink(ticket.Email, ticket.Token),
                    _settings.TokenLifetimeMinutes,
                    language),
                cancellationToken);
        }

        return Result.Ok();
    }
}
