using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;
using LumaBeauty.Domain.Orders;

namespace LumaBeauty.Application.UseCases.Orders.Queries.GetAdminOrders;

public sealed record GetAdminOrdersQuery(string? Status, string? Search, int Page = 1, int PageSize = 20)
    : IRequest<Result<PagedOrdersDto>>;

public sealed class GetAdminOrdersQueryHandler
    : IRequestHandler<GetAdminOrdersQuery, Result<PagedOrdersDto>>
{
    private readonly IAdminOrderReadQueries _queries;

    public GetAdminOrdersQueryHandler(IAdminOrderReadQueries queries)
    {
        _queries = queries;
    }

    public async Task<Result<PagedOrdersDto>> Handle(
        GetAdminOrdersQuery query,
        CancellationToken cancellationToken)
    {
        if (query.Page < 1 || query.PageSize is < 1 or > 100)
        {
            return Result<PagedOrdersDto>.Fail(
                AppError.Of(ErrorCodes.InvalidPaging, "page must be >= 1 and pageSize between 1 and 100."));
        }

        if (!string.IsNullOrWhiteSpace(query.Status)
            && query.Status != "all"
            && !Enum.TryParse<FulfillmentStatus>(query.Status, true, out _))
        {
            return Result<PagedOrdersDto>.Fail(
                AppError.Of(ErrorCodes.InvalidSort, $"Unknown order status '{query.Status}'."));
        }

        var page = await _queries.SearchAsync(query, cancellationToken);
        return Result<PagedOrdersDto>.Ok(page);
    }
}
