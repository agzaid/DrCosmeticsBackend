using LumaBeauty.Application.Common;

namespace LumaBeauty.Application.Administration;

public sealed class ListCustomersQueryHandler
{
    public const int PageSize = 25;

    private readonly ICustomerAdminReadQueries _reads;

    public ListCustomersQueryHandler(ICustomerAdminReadQueries reads) => _reads = reads;

    /// <summary>Clamps the paging to what exists: a page beyond the last one shows the last one.</summary>
    public async Task<PagedCustomersDto> HandleAsync(
        string? search, string? state, int page, CancellationToken cancellationToken = default)
    {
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

public sealed class GetCustomerDetailsQueryHandler
{
    private readonly ICustomerAdminReadQueries _reads;

    public GetCustomerDetailsQueryHandler(ICustomerAdminReadQueries reads) => _reads = reads;

    public async Task<Result<CustomerDetailsDto>> HandleAsync(
        string customerId, int recentOrders = 20, CancellationToken cancellationToken = default)
    {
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

/// <summary>
/// Blocks a customer: the account is locked out until further notice and its sessions end at once. Administrator
/// accounts are not customers here, so a request naming one is answered as "not found".
/// </summary>
public sealed class BlockCustomerCommandHandler
{
    private readonly ICustomerAccountAdmin _accounts;

    public BlockCustomerCommandHandler(ICustomerAccountAdmin accounts) => _accounts = accounts;

    public Task<Result<CustomerIdentityDto>> HandleAsync(string customerId, CancellationToken cancellationToken = default) =>
        string.IsNullOrWhiteSpace(customerId)
            ? Task.FromResult(Result<CustomerIdentityDto>.Fail(AppError.Of(ErrorCodes.NotFound, "Customer not found")))
            : _accounts.BlockAsync(customerId, cancellationToken);
}

public sealed class UnblockCustomerCommandHandler
{
    private readonly ICustomerAccountAdmin _accounts;

    public UnblockCustomerCommandHandler(ICustomerAccountAdmin accounts) => _accounts = accounts;

    public Task<Result<CustomerIdentityDto>> HandleAsync(string customerId, CancellationToken cancellationToken = default) =>
        string.IsNullOrWhiteSpace(customerId)
            ? Task.FromResult(Result<CustomerIdentityDto>.Fail(AppError.Of(ErrorCodes.NotFound, "Customer not found")))
            : _accounts.UnblockAsync(customerId, cancellationToken);
}
