using LumaBeauty.Application.Auth;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;

namespace LumaBeauty.Application.UseCases.Auth.Commands.ResetPassword;

public sealed record ResetPasswordCommand(
    string? Email, string? Token, string? NewPassword) : IRequest<Result>;

/// <summary>
/// Sets the new password. A token that does not fit (wrong, expired, already used, or for an account that cannot be
/// reset) gets one answer, so the endpoint cannot be used to find out which addresses have accounts.
/// </summary>
public sealed class ResetPasswordCommandHandler
    : IRequestHandler<ResetPasswordCommand, Result>
{
    private readonly IAccountService _accounts;

    public ResetPasswordCommandHandler(IAccountService accounts)
    {
        _accounts = accounts;
    }

    public async Task<Result> Handle(
        ResetPasswordCommand command,
        CancellationToken cancellationToken)
    {
        var email = command.Email;
        var token = command.Token;
        var newPassword = command.NewPassword;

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
