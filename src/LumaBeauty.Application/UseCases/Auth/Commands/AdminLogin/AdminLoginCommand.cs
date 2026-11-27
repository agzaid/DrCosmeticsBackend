using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;
using LumaBeauty.Application.UseCases.Auth.Commands.Login;

namespace LumaBeauty.Application.UseCases.Auth.Commands.AdminLogin;

public sealed record AdminLoginCommand(string? Email, string? Password) : IRequest<Result<string>>;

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
