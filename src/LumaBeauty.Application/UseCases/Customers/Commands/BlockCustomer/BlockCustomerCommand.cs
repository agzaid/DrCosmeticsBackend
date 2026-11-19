using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;

namespace LumaBeauty.Application.UseCases.Customers.Commands.BlockCustomer;

public sealed record BlockCustomerCommand(string CustomerId) : IRequest<Result<CustomerIdentityDto>>;

/// <summary>
/// Blocks a customer: the account is locked out until further notice and its sessions end at once. Administrator
/// accounts are not customers here, so a request naming one is answered as "not found".
/// </summary>
public sealed class BlockCustomerCommandHandler
    : IRequestHandler<BlockCustomerCommand, Result<CustomerIdentityDto>>
{
    private readonly ICustomerAccountAdmin _accounts;

    public BlockCustomerCommandHandler(ICustomerAccountAdmin accounts)
    {
        _accounts = accounts;
    }

    public Task<Result<CustomerIdentityDto>> Handle(
        BlockCustomerCommand command,
        CancellationToken cancellationToken)
        => string.IsNullOrWhiteSpace(command.CustomerId)
            ? Task.FromResult(Result<CustomerIdentityDto>.Fail(AppError.Of(ErrorCodes.NotFound, "Customer not found")))
            : _accounts.BlockAsync(command.CustomerId, cancellationToken);
}
