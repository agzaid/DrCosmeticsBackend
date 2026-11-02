using LumaBeauty.Application.Common;
using LumaBeauty.Domain.Catalog;

namespace LumaBeauty.Application.Auth;

public sealed class RegisterCustomerCommandHandler
{
    private readonly IAccountService _accounts;

    public RegisterCustomerCommandHandler(IAccountService accounts) => _accounts = accounts;

    public async Task<Result<string>> HandleAsync(
        string? email, string? fullName, string? mobileNumber, string? password,
        CancellationToken cancellationToken = default)
    {
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);

        if (string.IsNullOrWhiteSpace(email) || !email.Contains('@') || email.Trim().Length < 5)
        {
            errors["email"] = new[] { "Please enter a valid email address" };
        }

        if (string.IsNullOrWhiteSpace(fullName) || fullName.Trim().Length < 3)
        {
            errors["fullName"] = new[] { "Full name must be at least 3 characters" };
        }

        if (string.IsNullOrWhiteSpace(password) || password.Length < 8)
        {
            errors["password"] = new[] { "Password must be at least 8 characters" };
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

public sealed class LoginCommandHandler
{
    private readonly IAccountService _accounts;

    public LoginCommandHandler(IAccountService accounts) => _accounts = accounts;

    public async Task<Result<string>> HandleAsync(
        string? email, string? password, CancellationToken cancellationToken = default)
    {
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

        if (check.LockedOut)
        {
            return Result<string>.Fail(AppError.Of(
                "LockedOut", "Too many failed attempts. Try again in 15 minutes."));
        }

        return Result<string>.Fail(AppError.Of(ErrorCodes.NotAuthenticated, "Invalid email or password"));
    }
}

public sealed class GetCurrentUserQueryHandler
{
    private readonly IAccountService _accounts;
    private readonly ICustomerAddressRepository _addresses;
    private readonly IWishlistRepository _wishlist;

    public GetCurrentUserQueryHandler(
        IAccountService accounts, ICustomerAddressRepository addresses, IWishlistRepository wishlist)
    {
        _accounts = accounts;
        _addresses = addresses;
        _wishlist = wishlist;
    }

    public async Task<Result<UserDto>> HandleAsync(string userId, CancellationToken cancellationToken = default)
    {
        var profile = await _accounts.GetProfileAsync(userId, cancellationToken);
        if (profile is null)
        {
            return Result<UserDto>.Fail(AppError.Of(ErrorCodes.NotFound, "User not found"));
        }

        var addresses = await _addresses.GetByUserAsync(userId, cancellationToken);
        var wishlist = await _wishlist.GetProductIdsAsync(userId, cancellationToken);

        return Result<UserDto>.Ok(new UserDto(
            profile.Id,
            profile.Email,
            profile.FullName,
            profile.MobileNumber,
            profile.Role,
            addresses.Select(address => address.ToDto()).ToList(),
            wishlist));
    }
}
