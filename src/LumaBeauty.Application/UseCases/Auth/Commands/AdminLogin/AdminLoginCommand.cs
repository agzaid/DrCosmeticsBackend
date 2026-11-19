using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;
using LumaBeauty.Application.UseCases.Auth.Commands.Login;

namespace LumaBeauty.Application.UseCases.Auth.Commands.AdminLogin;

public sealed record AdminLoginCommand(string? Email, string? Password) : IRequest<Result<string>>;

/// <summary>
/// Sign-in for the administration pages. Correct credentials are not enough: the account must also hold the admin
/// role. A customer's correct password gets the same answer as a wrong one, and so does an account whose sign-in is
/// paused after too many wrong passwords, so the form cannot be used to find out which addresses belong to accounts,
/// what they are, or whether someone has just been guessing at them.
/// </summary>
public sealed class AdminLoginCommandHandler
    : IRequestHandler<AdminLoginCommand, Result<string>>
{
    private readonly IMediator _mediator;
    private readonly IAccountService _accounts;

    public AdminLoginCommandHandler(IMediator mediator, IAccountService accounts)
    {
        _mediator = mediator;
        _accounts = accounts;
    }

    public async Task<Result<string>> Handle(
        AdminLoginCommand command,
        CancellationToken cancellationToken)
    {
        var email = command.Email;
        var password = command.Password;

        var result = await _mediator.Send(new LoginCommand(email, password), cancellationToken);
        if (!result.IsSuccess)
        {
            return result.Error!.Code == "LockedOut"
                ? Result<string>.Fail(AppError.Of(ErrorCodes.NotAuthenticated, "Invalid email or password"))
                : result;
        }

        return await _accounts.HasRoleAsync(result.Value!, AccountRoles.Admin, cancellationToken)
            ? result
            : Result<string>.Fail(AppError.Of(ErrorCodes.NotAuthenticated, "Invalid email or password"));
    }
}
