using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;

namespace LumaBeauty.Application.UseCases.Products.Queries.GetProductDetails;

public sealed record GetProductDetailsQuery(string Id, bool IncludeArchived = false) : IRequest<Result<ProductDto>>;

public sealed class GetProductDetailsQueryHandler
    : IRequestHandler<GetProductDetailsQuery, Result<ProductDto>>
{
    private readonly IProductReadQueries _queries;

    public GetProductDetailsQueryHandler(IProductReadQueries queries)
    {
        _queries = queries;
    }

    public async Task<Result<ProductDto>> Handle(
        GetProductDetailsQuery query,
        CancellationToken cancellationToken)
    {
        var productId = query.Id;
        var includeArchived = query.IncludeArchived;

        var product = await _queries.GetDetailAsync(productId, includeArchived, cancellationToken);
        return product is null
            ? Result<ProductDto>.Fail(AppError.Of(ErrorCodes.NotFound, "The requested resource was not found."))
            : Result<ProductDto>.Ok(product);
    }
}
