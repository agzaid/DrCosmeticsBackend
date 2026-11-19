using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;

namespace LumaBeauty.Application.UseCases.Customers.Queries.ListCustomers;

public sealed record ListCustomersQuery(string? Search, string? State, int Page) : IRequest<PagedCustomersDto>;

public sealed class ListCustomersQueryHandler : IRequestHandler<ListCustomersQuery, PagedCustomersDto>
{
    public const int PageSize = 25;

    private readonly ICustomerAdminReadQueries _reads;

    public ListCustomersQueryHandler(ICustomerAdminReadQueries reads)
    {
        _reads = reads;
    }

    /// <summary>Clamps the paging to what exists: a page beyond the last one shows the last one.</summary>
    public async Task<PagedCustomersDto> Handle(
        ListCustomersQuery query,
        CancellationToken cancellationToken)
    {
        var search = query.Search;
        var state = query.State;
        var page = query.Page;
        var term = string.IsNullOrWhiteSpace(search) ? null : search.Trim();
        var filter = CustomerStateFilter.Normalize(state);
        var requested = Paging.ClampPage(page);

        var result = await _reads.SearchAsync(new CustomerSearchRequest(term, filter, requested, PageSize), cancellationToken);
        var lastPage = Math.Max(1, (int)Math.Ceiling(result.Total / (double)PageSize));
        if (result.Page <= lastPage)
        {
            return result;
        }

        return await _reads.SearchAsync(new CustomerSearchRequest(term, filter, lastPage, PageSize), cancellationToken);
    }
}
