using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;

namespace LumaBeauty.Application.UseCases.Products.Commands.ArchiveProduct;

public sealed record ArchiveProductCommand(string ProductId) : IRequest<Result<ProductDto>>;

public sealed class ArchiveProductCommandHandler
    : IRequestHandler<ArchiveProductCommand, Result<ProductDto>>
{
    private readonly IProductRepository _products;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IClock _clock;
    private readonly IProductReadQueries _reads;

    public ArchiveProductCommandHandler(
        IProductRepository products, IUnitOfWork unitOfWork, IClock clock, IProductReadQueries reads)
    {
        _products = products;
        _unitOfWork = unitOfWork;
        _clock = clock;
        _reads = reads;
    }

    public async Task<Result<ProductDto>> Handle(
        ArchiveProductCommand command,
        CancellationToken cancellationToken)
    {
        var productId = command.ProductId;
        var product = await _products.GetByIdAsync(productId, cancellationToken);
        if (product is null)
        {
            return Result<ProductDto>.Fail(AppError.Of(ErrorCodes.NotFound, "The requested resource was not found."));
        }

        product.Archive(_clock.UtcNow);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        var dto = await _reads.GetDetailAsync(productId, true, cancellationToken);
        return dto is null
            ? Result<ProductDto>.Fail(AppError.Of(ErrorCodes.InternalError, "The product could not be reloaded."))
            : Result<ProductDto>.Ok(dto);
    }
}
