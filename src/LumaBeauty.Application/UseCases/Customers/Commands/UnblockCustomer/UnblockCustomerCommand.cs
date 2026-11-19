using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;

namespace LumaBeauty.Application.UseCases.Customers.Commands.UnblockCustomer;

public sealed record UnblockCustomerCommand(string CustomerId) : IRequest<Result<CustomerIdentityDto>>;

public sealed class UnblockCustomerCommandHandler
    : IRequestHandler<UnblockCustomerCommand, Result<CustomerIdentityDto>>
{
    private readonly ICustomerAccountAdmin _accounts;

    public UnblockCustomerCommandHandler(ICustomerAccountAdmin accounts)
    {
        _accounts = accounts;
    }

    public Task<Result<CustomerIdentityDto>> Handle(
        UnblockCustomerCommand command,
        CancellationToken cancellationToken)
        => string.IsNullOrWhiteSpace(command.CustomerId)
            ? Task.FromResult(Result<CustomerIdentityDto>.Fail(AppError.Of(ErrorCodes.NotFound, "Customer not found")))
            : _accounts.UnblockAsync(command.CustomerId, cancellationToken);
}
