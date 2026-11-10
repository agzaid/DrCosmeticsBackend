using LumaBeauty.Application.Common;

namespace LumaBeauty.Application.Auth;

/// <param name="LinkBaseUrl">The storefront's public address, as written in a reset link. Empty when not configured.</param>
/// <param name="TokenLifetimeMinutes">
/// How long a reset link works. The identity token provider is given the same lifetime, so the text of the email and the
/// token agree.
/// </param>
public sealed record PasswordResetSettings(string? LinkBaseUrl, int TokenLifetimeMinutes)
{
    /// <summary>
    /// True when the link base is an absolute http or https address. Anything else would put a link into the mail that no
    /// mail program can open, so it counts as not configured.
    /// </summary>
    public bool HasLinkBase =>
        Uri.TryCreate(LinkBaseUrl?.Trim(), UriKind.Absolute, out var address)
        && (address.Scheme == Uri.UriSchemeHttps || address.Scheme == Uri.UriSchemeHttp);

    /// <summary>
    /// The address the customer opens. The data sits in the fragment, so it never reaches a server log or a Referer
    /// header; the storefront reads it and removes it from the address bar.
    /// </summary>
    public string BuildLink(string email, string token) =>
        $"{LinkBaseUrl!.Trim().TrimEnd('/')}/#reset-password?email={Uri.EscapeDataString(email)}&token={Uri.EscapeDataString(token)}";
}

/// <summary>
/// Sends the reset link. The reply never depends on whether the address has an account: the same success comes back for
/// a stranger's address, an administrator-blocked account and an account that was mailed a moment ago. The only
/// refusals are about the request itself (a malformed address) and about the shop (mail is not set up), neither of
/// which says anything about an account.
/// </summary>
public sealed class RequestPasswordResetCommandHandler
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

    public async Task<Result> HandleAsync(
        string? email, string? language, CancellationToken cancellationToken = default)
    {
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

/// <summary>
/// Sets the new password. A token that does not fit (wrong, expired, already used, or for an account that cannot be
/// reset) gets one answer, so the endpoint cannot be used to find out which addresses have accounts.
/// </summary>
public sealed class ResetPasswordCommandHandler
{
    private readonly IAccountService _accounts;

    public ResetPasswordCommandHandler(IAccountService accounts) => _accounts = accounts;

    public async Task<Result> HandleAsync(
        string? email, string? token, string? newPassword, CancellationToken cancellationToken = default)
    {
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);

        if (!AuthInput.IsPlausibleEmail(email))
        {
            errors["email"] = new[] { AuthInput.EmailMessage };
        }

        if (!AuthInput.IsAcceptablePassword(newPassword))
        {
            errors["newPassword"] = new[] { AuthInput.PasswordMessage };
        }

        if (errors.Count > 0)
        {
            return Result.Fail(AppError.Validation(errors, "Please correct the highlighted fields"));
        }

        if (string.IsNullOrWhiteSpace(token))
        {
            return InvalidToken();
        }

        var result = await _accounts.ResetPasswordAsync(email!.Trim(), token, newPassword!, cancellationToken);
        if (result.Succeeded)
        {
            return Result.Ok();
        }

        return result.InvalidToken
            ? InvalidToken()
            : Result.Fail(AppError.Validation(
                new Dictionary<string, string[]> { ["newPassword"] = result.Errors.ToArray() },
                "The password could not be changed"));
    }

    private static Result InvalidToken() => Result.Fail(AppError.Of(
        ErrorCodes.InvalidResetToken, "This reset link is invalid or has expired. Please request a new one."));
}
