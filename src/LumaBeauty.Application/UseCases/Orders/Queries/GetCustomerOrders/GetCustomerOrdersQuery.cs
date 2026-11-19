using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;

namespace LumaBeauty.Application.UseCases.Orders.Queries.GetCustomerOrders;

public sealed record GetCustomerOrdersQuery(
    string CustomerId, int Page, int PageSize) : IRequest<Result<PagedOrdersDto>>;

public sealed class GetCustomerOrdersQueryHandler
    : IRequestHandler<GetCustomerOrdersQuery, Result<PagedOrdersDto>>
{
    private readonly IOrderReadQueries _queries;

    public GetCustomerOrdersQueryHandler(IOrderReadQueries queries)
    {
        _queries = queries;
    }

    public async Task<Result<PagedOrdersDto>> Handle(
        GetCustomerOrdersQuery query,
        CancellationToken cancellationToken)
    {
        var customerId = query.CustomerId;
        var page = query.Page;
        var pageSize = query.PageSize;

        if (page < 1 || pageSize is < 1 or > 100)
        {
            return Result<PagedOrdersDto>.Fail(
                AppError.Of(ErrorCodes.InvalidPaging, "page must be >= 1 and pageSize between 1 and 100."));
        }

        var orders = await _queries.GetCustomerOrdersAsync(customerId, page, pageSize, cancellationToken);
        return Result<PagedOrdersDto>.Ok(orders);
    }
}
