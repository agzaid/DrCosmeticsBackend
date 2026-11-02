using System.Collections.Concurrent;
using System.Data.Common;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace LumaBeauty.IntegrationTests.Infrastructure;

public enum FaultPhase
{
    /// <summary>Throws instead of executing a matching SQL command (failure mid-transaction).</summary>
    CommandExecuting,

    /// <summary>Throws immediately before COMMIT is sent: the transaction is certainly not durable.</summary>
    BeforeCommit,

    /// <summary>Throws after COMMIT succeeded on the server: the work is durable but the caller sees a failure.</summary>
    AfterCommit
}

public sealed record CommandTraceEntry(string? Operation, string CommandText);

/// <summary>One armed fault. <see cref="Fired"/> counts how many times it actually triggered.</summary>
public sealed class FaultRule
{
    private int _remaining;
    private int _fired;

    internal FaultRule(
        FaultPhase phase, Func<Exception> exception, string? operation, string? commandContains, int times)
    {
        Phase = phase;
        Exception = exception;
        Operation = operation;
        CommandContains = commandContains;
        _remaining = times;
    }

    public FaultPhase Phase { get; }
    public Func<Exception> Exception { get; }
    public string? Operation { get; }
    public string? CommandContains { get; }
    public int Fired => Volatile.Read(ref _fired);

    internal bool TryConsume()
    {
        while (true)
        {
            var current = Volatile.Read(ref _remaining);
            if (current <= 0)
            {
                return false;
            }

            if (Interlocked.CompareExchange(ref _remaining, current - 1, current) == current)
            {
                Interlocked.Increment(ref _fired);
                return true;
            }
        }
    }
}

/// <summary>
/// Test-only fault injection and command tracing for the real SQL Server pipeline. Requests are correlated by
/// the <c>X-Test-Op</c> header so a fault can target exactly one request while others run concurrently.
/// </summary>
public sealed class FaultPlan
{
    public const string OperationHeader = "X-Test-Op";

    private readonly object _gate = new();
    private readonly List<FaultRule> _rules = new();
    private readonly ConcurrentQueue<CommandTraceEntry> _trace = new();

    public FaultRule Arm(
        FaultPhase phase,
        Func<Exception> exception,
        string? operation = null,
        string? commandContains = null,
        int times = 1)
    {
        var rule = new FaultRule(phase, exception, operation, commandContains, times);
        lock (_gate)
        {
            _rules.Add(rule);
        }

        return rule;
    }

    public void Reset()
    {
        lock (_gate)
        {
            _rules.Clear();
        }

        _trace.Clear();
    }

    public IReadOnlyList<CommandTraceEntry> Trace => _trace.ToArray();

    public async Task WaitForCommandAsync(
        string operation, string commandContains, TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(30));
        while (!_trace.Any(entry =>
                   entry.Operation == operation
                   && entry.CommandText.Contains(commandContains, StringComparison.OrdinalIgnoreCase)))
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException(
                    $"Operation '{operation}' never executed a command containing '{commandContains}'.");
            }

            await Task.Delay(5);
        }
    }

    internal void Record(string? operation, string commandText) =>
        _trace.Enqueue(new CommandTraceEntry(operation, commandText));

    internal void MaybeThrow(FaultPhase phase, string? operation, string? commandText)
    {
        FaultRule[] snapshot;
        lock (_gate)
        {
            snapshot = _rules.ToArray();
        }

        foreach (var rule in snapshot)
        {
            if (rule.Phase != phase)
            {
                continue;
            }

            if (rule.Operation is not null && rule.Operation != operation)
            {
                continue;
            }

            if (rule.CommandContains is not null
                && (commandText is null
                    || !commandText.Contains(rule.CommandContains, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            if (rule.TryConsume())
            {
                throw rule.Exception();
            }
        }
    }
}

internal static class FaultOperation
{
    public static string? Current(IHttpContextAccessor accessor) =>
        accessor.HttpContext?.Request.Headers[FaultPlan.OperationHeader].FirstOrDefault();
}

public sealed class FaultCommandInterceptor : DbCommandInterceptor
{
    private readonly FaultPlan _plan;
    private readonly IHttpContextAccessor _accessor;

    public FaultCommandInterceptor(FaultPlan plan, IHttpContextAccessor accessor)
    {
        _plan = plan;
        _accessor = accessor;
    }

    private void Observe(DbCommand command)
    {
        var operation = FaultOperation.Current(_accessor);
        _plan.Record(operation, command.CommandText);
        _plan.MaybeThrow(FaultPhase.CommandExecuting, operation, command.CommandText);
    }

    public override InterceptionResult<DbDataReader> ReaderExecuting(
        DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
    {
        Observe(command);
        return result;
    }

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<DbDataReader> result,
        CancellationToken cancellationToken = default)
    {
        Observe(command);
        return ValueTask.FromResult(result);
    }

    public override InterceptionResult<int> NonQueryExecuting(
        DbCommand command, CommandEventData eventData, InterceptionResult<int> result)
    {
        Observe(command);
        return result;
    }

    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        Observe(command);
        return ValueTask.FromResult(result);
    }

    public override InterceptionResult<object> ScalarExecuting(
        DbCommand command, CommandEventData eventData, InterceptionResult<object> result)
    {
        Observe(command);
        return result;
    }

    public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<object> result,
        CancellationToken cancellationToken = default)
    {
        Observe(command);
        return ValueTask.FromResult(result);
    }
}

public sealed class FaultTransactionInterceptor : DbTransactionInterceptor
{
    private readonly FaultPlan _plan;
    private readonly IHttpContextAccessor _accessor;

    public FaultTransactionInterceptor(FaultPlan plan, IHttpContextAccessor accessor)
    {
        _plan = plan;
        _accessor = accessor;
    }

    public override InterceptionResult TransactionCommitting(
        DbTransaction transaction, TransactionEventData eventData, InterceptionResult result)
    {
        _plan.MaybeThrow(FaultPhase.BeforeCommit, FaultOperation.Current(_accessor), null);
        return result;
    }

    public override ValueTask<InterceptionResult> TransactionCommittingAsync(
        DbTransaction transaction,
        TransactionEventData eventData,
        InterceptionResult result,
        CancellationToken cancellationToken = default)
    {
        _plan.MaybeThrow(FaultPhase.BeforeCommit, FaultOperation.Current(_accessor), null);
        return ValueTask.FromResult(result);
    }

    public override void TransactionCommitted(DbTransaction transaction, TransactionEndEventData eventData) =>
        _plan.MaybeThrow(FaultPhase.AfterCommit, FaultOperation.Current(_accessor), null);

    public override Task TransactionCommittedAsync(
        DbTransaction transaction,
        TransactionEndEventData eventData,
        CancellationToken cancellationToken = default)
    {
        _plan.MaybeThrow(FaultPhase.AfterCommit, FaultOperation.Current(_accessor), null);
        return Task.CompletedTask;
    }
}
