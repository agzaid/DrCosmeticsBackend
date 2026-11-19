using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;

namespace LumaBeauty.Application.UseCases.Stock.Queries.GetStockVariant;

public sealed record GetStockVariantQuery(string VariantId) : IRequest<Result<StockVariantDto>>;

public sealed class GetStockVariantQueryHandler : IRequestHandler<GetStockVariantQuery, Result<StockVariantDto>>
{
    private readonly IStockListReadQueries _reads;

    public GetStockVariantQueryHandler(IStockListReadQueries reads)
    {
        _reads = reads;
    }

    public async Task<Result<StockVariantDto>> Handle(
        GetStockVariantQuery query,
        CancellationToken cancellationToken)
    {
        var variantId = query.VariantId;
        var variant = string.IsNullOrWhiteSpace(variantId)
            ? null
            : await _reads.GetVariantAsync(variantId, cancellationToken);

        return variant is null
            ? Result<StockVariantDto>.Fail(AppError.Of(ErrorCodes.NotFound, "Variant not found"))
            : Result<StockVariantDto>.Ok(variant);
    }
}
