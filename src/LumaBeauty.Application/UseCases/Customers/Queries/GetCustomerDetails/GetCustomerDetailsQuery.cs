using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;

namespace LumaBeauty.Application.UseCases.Customers.Queries.GetCustomerDetails;

public sealed record GetCustomerDetailsQuery(string CustomerId, int RecentOrders = 20)
    : IRequest<Result<CustomerDetailsDto>>;

public sealed class GetCustomerDetailsQueryHandler
    : IRequestHandler<GetCustomerDetailsQuery, Result<CustomerDetailsDto>>
{
    private readonly ICustomerAdminReadQueries _reads;

    public GetCustomerDetailsQueryHandler(ICustomerAdminReadQueries reads)
    {
        _reads = reads;
    }

    public async Task<Result<CustomerDetailsDto>> Handle(
        GetCustomerDetailsQuery query,
        CancellationToken cancellationToken)
    {
        var customerId = query.CustomerId;
        var recentOrders = query.RecentOrders;
        if (string.IsNullOrWhiteSpace(customerId))
        {
            return Result<CustomerDetailsDto>.Fail(AppError.Of(ErrorCodes.NotFound, "Customer not found"));
        }

        var details = await _reads.GetDetailsAsync(customerId, Math.Clamp(recentOrders, 0, 100), cancellationToken);
        return details is null
            ? Result<CustomerDetailsDto>.Fail(AppError.Of(ErrorCodes.NotFound, "Customer not found"))
            : Result<CustomerDetailsDto>.Ok(details);
    }
}
