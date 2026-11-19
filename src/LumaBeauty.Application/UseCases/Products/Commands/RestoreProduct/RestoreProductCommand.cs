using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;
using LumaBeauty.Application.UseCases.Products.Commands.ArchiveProduct;
using LumaBeauty.Domain.Catalog;

namespace LumaBeauty.Application.UseCases.Products.Commands.RestoreProduct;

public sealed record RestoreProductCommand(string ProductId) : IRequest<Result<ProductDto>>;

/// <summary>
/// Brings an archived product back to the storefront (the counterpart of <see cref="ArchiveProductCommandHandler"/>).
/// Restoring a product that is already published changes nothing.
/// </summary>
public sealed class RestoreProductCommandHandler
    : IRequestHandler<RestoreProductCommand, Result<ProductDto>>
{
    private readonly IProductRepository _products;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IClock _clock;
    private readonly IProductReadQueries _reads;

    public RestoreProductCommandHandler(
        IProductRepository products, IUnitOfWork unitOfWork, IClock clock, IProductReadQueries reads)
    {
        _products = products;
        _unitOfWork = unitOfWork;
        _clock = clock;
        _reads = reads;
    }

    public async Task<Result<ProductDto>> Handle(
        RestoreProductCommand command,
        CancellationToken cancellationToken)
    {
        var productId = command.ProductId;
        var product = await _products.GetByIdAsync(productId, cancellationToken);
        if (product is null)
        {
            return Result<ProductDto>.Fail(AppError.Of(ErrorCodes.NotFound, "The requested resource was not found."));
        }

        if (product.Status != ProductStatus.Published)
        {
            product.Status = ProductStatus.Published;
            product.UpdatedAtUtc = _clock.UtcNow;
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }

        var dto = await _reads.GetDetailAsync(productId, true, cancellationToken);
        return dto is null
            ? Result<ProductDto>.Fail(AppError.Of(ErrorCodes.InternalError, "The product could not be reloaded."))
            : Result<ProductDto>.Ok(dto);
    }
}
