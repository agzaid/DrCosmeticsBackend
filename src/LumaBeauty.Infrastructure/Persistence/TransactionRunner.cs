using System.Runtime.ExceptionServices;
using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace LumaBeauty.Infrastructure.Persistence;

/// <summary>
/// Result-aware transaction boundary (R01). A failed <see cref="Result"/> rolls back; only a successful
/// result is saved and committed. Every execution-strategy attempt runs in a fresh DI scope with a fresh
/// <see cref="ApplicationDbContext"/> (R02).
/// <para>
/// Retry safety (R02): a transient failure before COMMIT was sent is retried as a whole. Once COMMIT has been
/// issued the outcome is unknown, and blindly re-running the operation would repeat its effects (a relative
/// stock adjustment, for instance, would apply twice). After that point the operation is never re-executed:
/// the caller-supplied verifier consults durable state in a fresh scope, and without one the failure surfaces
/// as <see cref="CommitOutcomeUnknownException"/>.
/// </para>
/// </summary>
public sealed class TransactionRunner : ITransactionRunner
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<TransactionRunner> _logger;

    public TransactionRunner(IServiceScopeFactory scopeFactory, ILogger<TransactionRunner> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    public async Task<Result<T>> ExecuteAsync<T>(
        Func<TransactionAttempt, CancellationToken, Task<Result<T>>> operation,
        CancellationToken cancellationToken = default,
        Func<TransactionAttempt, CancellationToken, Task<Result<T>?>>? verifyCommitted = null)
    {
        // The execution strategy is bound to its context instance, so that context must outlive the call.
        await using var strategyScope = _scopeFactory.CreateAsyncScope();
        var strategyContext = strategyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var strategy = strategyContext.Database.CreateExecutionStrategy();

        return await strategy.ExecuteAsync(async () =>
        {
            await using var scope = _scopeFactory.CreateAsyncScope();
            var services = scope.ServiceProvider;
            var context = services.GetRequiredService<ApplicationDbContext>();

            await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);

            var attempt = BuildAttempt(services);

            Result<T> result;
            try
            {
                result = await operation(attempt, cancellationToken);
            }
            catch
            {
                await SafeRollbackAsync(transaction);
                throw;
            }

            if (!result.IsSuccess)
            {
                await SafeRollbackAsync(transaction);
                return result;
            }

            var commitIssued = false;
            try
            {
                await attempt.UnitOfWork.SaveChangesAsync(cancellationToken);
                commitIssued = true;
                await transaction.CommitAsync(cancellationToken);
                return result;
            }
            catch (Exception exception)
            {
                await SafeRollbackAsync(transaction);

                if (!commitIssued)
                {
                    // Nothing was sent to COMMIT: the work is certainly not durable, so a transient failure
                    // may be retried by the strategy and anything else simply propagates.
                    throw;
                }

                return await ResolveUnknownOutcomeAsync(exception, verifyCommitted, cancellationToken);
            }
        });
    }

    private static TransactionAttempt BuildAttempt(IServiceProvider services) => new()
    {
        Products = services.GetRequiredService<IProductRepository>(),
        Orders = services.GetRequiredService<IOrderRepository>(),
        Discounts = services.GetRequiredService<IDiscountRepository>(),
        Inventory = services.GetRequiredService<IInventoryRepository>(),
        Idempotency = services.GetRequiredService<IIdempotencyStore>(),
        CodWatchlist = services.GetRequiredService<ICodWatchlistRepository>(),
        Numbers = services.GetRequiredService<IOrderNumberGenerator>(),
        UnitOfWork = services.GetRequiredService<IUnitOfWork>(),
        Clock = services.GetRequiredService<IClock>()
    };

    private async Task<Result<T>> ResolveUnknownOutcomeAsync<T>(
        Exception commitFailure,
        Func<TransactionAttempt, CancellationToken, Task<Result<T>?>>? verifyCommitted,
        CancellationToken cancellationToken)
    {
        if (verifyCommitted is null)
        {
            _logger.LogError(
                commitFailure,
                "COMMIT failed with an unknown outcome and the operation has no verifier; it will not be re-executed.");
            throw new CommitOutcomeUnknownException(commitFailure);
        }

        Result<T>? committed;
        try
        {
            await using var scope = _scopeFactory.CreateAsyncScope();
            committed = await verifyCommitted(BuildAttempt(scope.ServiceProvider), cancellationToken);
        }
        catch (Exception verificationFailure) when (verificationFailure is not OperationCanceledException)
        {
            _logger.LogError(
                verificationFailure,
                "COMMIT failed with an unknown outcome and the durable state could not be read to verify it.");
            throw new CommitOutcomeUnknownException(commitFailure, verificationFailure);
        }

        if (committed is not null)
        {
            _logger.LogWarning(
                commitFailure,
                "COMMIT acknowledgement was lost but the transaction is durable; returning the committed result.");
            return committed;
        }

        // Verified: the earlier attempt did not commit, so re-running (transient) or failing (anything else)
        // is safe.
        ExceptionDispatchInfo.Capture(commitFailure).Throw();
        return default!;
    }

    private async Task SafeRollbackAsync(IDbContextTransaction transaction)
    {
        try
        {
            await transaction.RollbackAsync(CancellationToken.None);
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Rollback failed; the transaction will be disposed.");
        }
    }
}
