using LumaBeauty.Application.Auth;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;

namespace LumaBeauty.Application.UseCases.Auth.Commands.RegisterCustomer;

public sealed record RegisterCustomerCommand(
    string? Email, string? FullName, string? MobileNumber, string? Password) : IRequest<Result<string>>;

public sealed class RegisterCustomerCommandHandler
    : IRequestHandler<RegisterCustomerCommand, Result<string>>
{
    private readonly IAccountService _accounts;

    public RegisterCustomerCommandHandler(IAccountService accounts)
    {
        _accounts = accounts;
    }

    public async Task<Result<string>> Handle(
        RegisterCustomerCommand command,
        CancellationToken cancellationToken)
    {
        var email = command.Email;
        var fullName = command.FullName;
        var mobileNumber = command.MobileNumber;
        var password = command.Password;

        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);

        if (!AuthInput.IsPlausibleEmail(email))
        {
            errors["email"] = new[] { AuthInput.EmailMessage };
        }

        if (string.IsNullOrWhiteSpace(fullName) || fullName.Trim().Length < 3)
        {
            errors["fullName"] = new[] { "Full name must be at least 3 characters" };
        }

        if (!AuthInput.IsAcceptablePassword(password))
        {
            errors["password"] = new[] { AuthInput.PasswordMessage };
        }

        if (!string.IsNullOrWhiteSpace(mobileNumber) && !AddressValidator.IsValidMobile(mobileNumber))
        {
            errors["mobileNumber"] = new[] { AddressValidator.MobileMessage };
        }

        if (errors.Count > 0)
        {
            return Result<string>.Fail(AppError.Validation(errors, "Please correct the highlighted fields"));
        }

        var result = await _accounts.CreateCustomerAsync(
            email!.Trim(), password!, fullName!.Trim(),
            string.IsNullOrWhiteSpace(mobileNumber) ? null : mobileNumber.Trim(), cancellationToken);

        if (result.Succeeded && result.UserId is not null)
        {
            return Result<string>.Ok(result.UserId);
        }

        if (result.EmailTaken)
        {
            return Result<string>.Fail(new AppError(
                ErrorCodes.EmailAlreadyRegistered,
                "An account with this email already exists",
                new Dictionary<string, string[]> { ["email"] = new[] { "An account with this email already exists" } }));
        }

        return Result<string>.Fail(AppError.Validation(
            new Dictionary<string, string[]> { ["password"] = result.Errors.ToArray() },
            "The account could not be created"));
    }
}
