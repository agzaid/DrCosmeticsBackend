using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;
using LumaBeauty.Domain.Inventory;

namespace LumaBeauty.Application.UseCases.Stock.Commands.AdjustInventory;

public sealed record AdjustInventoryCommand(InventoryAdjustRequest Input, string ActorId) : IRequest<Result<ProductDto>>;

public sealed class AdjustInventoryCommandHandler
    : IRequestHandler<AdjustInventoryCommand, Result<ProductDto>>
{
    private readonly ITransactionRunner _runner;
    private readonly IProductReadQueries _reads;

    public AdjustInventoryCommandHandler(ITransactionRunner runner, IProductReadQueries reads)
    {
        _runner = runner;
        _reads = reads;
    }

    public async Task<Result<ProductDto>> Handle(
        AdjustInventoryCommand command,
        CancellationToken cancellationToken)
    {
        var input = command.Input;
        var actorId = command.ActorId;
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);

        if (string.IsNullOrWhiteSpace(input.ProductId))
        {
            errors["productId"] = new[] { "Product is required" };
        }

        if (string.IsNullOrWhiteSpace(input.VariantId))
        {
            errors["variantId"] = new[] { "Variant is required" };
        }

        if (input.Delta is null && input.NewStock is null)
        {
            errors["delta"] = new[] { "Provide either delta or newStock" };
        }

        if (input.Delta is not null && input.NewStock is not null)
        {
            errors["delta"] = new[] { "Provide either delta or newStock, not both" };
        }

        if (input.Delta is 0)
        {
            errors["delta"] = new[] { "Delta cannot be zero" };
        }

        if (input.NewStock is < 0)
        {
            errors["newStock"] = new[] { "Stock cannot be negative" };
        }

        byte[]? expectedVersion = null;
        if (!string.IsNullOrWhiteSpace(input.ExpectedVersion))
        {
            try
            {
                expectedVersion = Convert.FromBase64String(input.ExpectedVersion);
            }
            catch (FormatException)
            {
                errors["expectedVersion"] = new[] { "Invalid row version" };
            }
        }

        if (errors.Count > 0)
        {
            return Result<ProductDto>.Fail(AppError.Validation(errors, "Please correct the highlighted fields"));
        }

        var reason = string.IsNullOrWhiteSpace(input.Reason) ? "Manual adjustment" : input.Reason.Trim();

        var outcome = await _runner.ExecuteAsync(async (attempt, ct) =>
        {
            var now = attempt.Clock.UtcNow;
            var adjust = await attempt.Products.TryAdjustStockAsync(
                input.ProductId!, input.VariantId!, input.Delta, input.NewStock, expectedVersion, now, ct);

            if (adjust.Status == StockAdjustStatus.NotFound)
            {
                return Result<Unit>.Fail(AppError.Of(ErrorCodes.NotFound, "Product or variant not found"));
            }

            if (adjust.Status == StockAdjustStatus.Conflict)
            {
                return Result<Unit>.Fail(new AppError(
                    ErrorCodes.InventoryConflict,
                    "The variant stock was modified by another operation. Reload and try again.",
                    Context: new Dictionary<string, object?>
                    {
                        ["variantId"] = input.VariantId,
                        ["expectedVersion"] = input.ExpectedVersion
                    }));
            }

            var result = adjust.Result!;
            await attempt.Inventory.AddAdjustmentAsync(new InventoryAdjustment
            {
                ProductId = input.ProductId!,
                VariantId = input.VariantId!,
                Delta = result.NewStock - result.PreviousStock,
                PreviousStock = result.PreviousStock,
                NewStock = result.NewStock,
                Reason = reason,
                ActorId = actorId,
                OccurredAtUtc = now
            }, ct);

            await attempt.UnitOfWork.SaveChangesAsync(ct);
            return Result<Unit>.Ok(Unit.Value);
        }, cancellationToken);

        if (!outcome.IsSuccess)
        {
            return Result<ProductDto>.Fail(outcome.Error!);
        }

        var dto = await _reads.GetDetailAsync(input.ProductId!, true, cancellationToken);
        return dto is null
            ? Result<ProductDto>.Fail(AppError.Of(ErrorCodes.InternalError, "The product could not be reloaded."))
            : Result<ProductDto>.Ok(dto);
    }
}
