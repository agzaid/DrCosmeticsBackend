using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;

namespace LumaBeauty.Application.UseCases.Auth.Commands.Login;

public sealed record LoginCommand(string? Email, string? Password) : IRequest<Result<string>>;

public sealed class LoginCommandHandler
    : IRequestHandler<LoginCommand, Result<string>>
{
    private readonly IAccountService _accounts;

    public LoginCommandHandler(IAccountService accounts)
    {
        _accounts = accounts;
    }

    public async Task<Result<string>> Handle(
        LoginCommand command,
        CancellationToken cancellationToken)
    {
        var email = command.Email;
        var password = command.Password;

        if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(password))
        {
            return Result<string>.Fail(AppError.Validation(
                new Dictionary<string, string[]>
                {
                    ["email"] = new[] { "Email and password are required" }
                },
                "Email and password are required"));
        }

        var check = await _accounts.CheckCredentialsAsync(email.Trim(), password, cancellationToken);
        if (check.Succeeded && check.UserId is not null)
        {
            return Result<string>.Ok(check.UserId);
        }

        if (check.Blocked)
        {
            return Result<string>.Fail(AppError.Of(
                "LockedOut", "This account has been blocked. Please contact the store."));
        }

        if (check.LockedOut)
        {
            return Result<string>.Fail(AppError.Of(
                "LockedOut", "Too many failed attempts. Try again in 15 minutes."));
        }

        return Result<string>.Fail(AppError.Of(ErrorCodes.NotAuthenticated, "Invalid email or password"));
    }
}
