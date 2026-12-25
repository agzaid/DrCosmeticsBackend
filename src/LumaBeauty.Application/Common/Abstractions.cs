using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Checkout;

namespace LumaBeauty.Application.Common;

public interface IClock
{
    DateTime UtcNow { get; }
}

public interface ICurrentUser
{
    string? Id { get; }
    string? Role { get; }
    bool IsAuthenticated { get; }
    bool IsAdmin { get; }
}

/// <summary>
/// The write boundary. A use case stages its changes through repositories and then saves once, so a half-finished
/// change is never visible.
/// <para>
/// A repository method named <c>Try…</c> is the exception: it is a single guarded statement that saves itself,
/// because its answer — "the database refused this" — only exists after the write is attempted. Calling
/// <see cref="SaveChangesAsync"/> again after one of those is harmless (nothing is pending) but unnecessary.
/// </para>
/// <para>
/// Work that spans more than one aggregate, or that must survive a transient failure, goes through
/// <see cref="ITransactionRunner"/> instead, which owns the transaction and the retry decision.
/// </para>
/// </summary>
public interface IUnitOfWork
{
    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Result-aware transaction boundary. A returned failed <see cref="Result"/> rolls back; only a
/// successful result is saved and committed. Each execution attempt gets a fresh dependency scope.
/// <para>
/// Transient failures raised <b>before</b> COMMIT is sent are retried as a whole. A failure while COMMIT is
/// in flight leaves the outcome unknown (the server may have committed), and re-running the operation could
/// apply its effects twice. The runner therefore never re-executes after COMMIT was issued: it asks
/// <paramref name="verifyCommitted"/> (in a fresh scope) whether the earlier attempt is durable and returns
/// that result if so. Without a verifier the outcome stays unknown and
/// <see cref="CommitOutcomeUnknownException"/> is thrown.
/// </para>
/// </summary>
public interface ITransactionRunner
{
    Task<Result<T>> ExecuteAsync<T>(
        Func<TransactionAttempt, CancellationToken, Task<Result<T>>> operation,
        CancellationToken cancellationToken = default,
        Func<TransactionAttempt, CancellationToken, Task<Result<T>?>>? verifyCommitted = null);
}

/// <summary>
/// COMMIT was issued but its outcome could not be established. The operation may or may not be durable.
/// </summary>
public sealed class CommitOutcomeUnknownException : Exception
{
    public CommitOutcomeUnknownException(Exception commitFailure, Exception? verificationFailure = null)
        : base(
            "The transaction commit outcome is unknown; the operation was not re-executed.",
            verificationFailure is null ? commitFailure : new AggregateException(commitFailure, verificationFailure))
    {
    }
}

/// <summary>
/// A save found that a row had changed since it was loaded (its row version no longer matched); nothing was written.
/// The caller is told to reload and apply the change again.
/// </summary>
public sealed class ConcurrencyConflictException : Exception
{
    public ConcurrencyConflictException(Exception inner)
        : base("The record was changed by someone else since it was loaded.", inner)
    {
    }
}

/// <summary>Services resolved from one attempt's fresh scope; all share a single DbContext.</summary>
public sealed class TransactionAttempt
{
    public required IProductRepository Products { get; init; }
    public required IOrderRepository Orders { get; init; }
    public required IDiscountRepository Discounts { get; init; }
    public required IInventoryRepository Inventory { get; init; }
    public required IIdempotencyStore Idempotency { get; init; }
    public required ICodWatchlistRepository CodWatchlist { get; init; }
    public required IOrderNumberGenerator Numbers { get; init; }
    public required IUnitOfWork UnitOfWork { get; init; }
    public required IClock Clock { get; init; }
}

public interface IOrderNumberGenerator
{
    Task<string> NextAsync(CancellationToken cancellationToken = default);
}

/// <summary>Issues an order's invoice number exactly once; later calls return the stored one.</summary>
public interface IInvoiceIssuer
{
    Task EnsureIssuedAsync(string orderId, CancellationToken cancellationToken = default);
}

public sealed record QuotePayloadLine(string VariantId, int Quantity, decimal UnitPrice, decimal LineTotal);

public sealed record QuotePayload(
    IReadOnlyList<QuotePayloadLine> Lines,
    decimal Subtotal,
    decimal DiscountAmount,
    string? AppliedDiscountCode,
    decimal DeliveryFee,
    decimal Total,
    string Currency,
    DateTime IssuedAtUtc,
    DateTime ExpiresAtUtc);

public interface IQuoteTokenService
{
    string Create(QuotePayload payload);

    /// <summary>Verifies the signature and parses the payload. Expiry is evaluated by the caller.</summary>
    bool TryRead(string? token, out QuotePayload? payload);
}

/// <summary>One email for one recipient. The HTML and the plain-text body say the same thing.</summary>
public sealed record EmailMessage(string ToAddress, string ToName, string Subject, string HtmlBody, string TextBody);

/// <summary>
/// Outgoing email. A message is handed over for delivery; whether it arrives is the sender's concern, never the
/// caller's, so a mail server's trouble cannot change what a caller answers.
/// </summary>
public interface IEmailSender
{
    /// <summary>False until a mail server is configured; <see cref="SendAsync"/> then sends nothing.</summary>
    bool IsConfigured { get; }

    ValueTask SendAsync(EmailMessage message, CancellationToken cancellationToken = default);
}

public sealed record AccountProfile(string Id, string Email, string FullName, string? MobileNumber, string Role);

public sealed record AccountCreateResult(bool Succeeded, string? UserId, bool EmailTaken, IReadOnlyList<string> Errors);

/// <param name="LockedOut">The sign-in protection has paused the account (too many wrong passwords), whatever was typed.</param>
/// <param name="Blocked">An administrator has blocked the account and the password typed was the right one.</param>
public sealed record CredentialCheckResult(bool Succeeded, string? UserId, bool LockedOut, bool Blocked = false);

/// <summary>What the reset email needs: whom to write to, how to address them, and the single-use token for the link.</summary>
public sealed record PasswordResetTicket(string Email, string FullName, string Token);

/// <param name="InvalidToken">
/// The token is wrong, expired or already used, or the account cannot be reset: one answer for all of them.
/// </param>
/// <param name="Errors">Why the new password was refused (the token is then still valid).</param>
public sealed record PasswordResetResult(bool Succeeded, bool InvalidToken, IReadOnlyList<string> Errors);

public interface IAccountService
{
    Task<AccountCreateResult> CreateCustomerAsync(
        string email, string password, string fullName, string? mobileNumber, CancellationToken cancellationToken = default);

    Task<CredentialCheckResult> CheckCredentialsAsync(
        string email, string password, CancellationToken cancellationToken = default);

    Task<AccountProfile?> GetProfileAsync(string userId, CancellationToken cancellationToken = default);

    Task<bool> HasRoleAsync(string userId, string role, CancellationToken cancellationToken = default);

    /// <summary>
    /// Issues a reset token for the account with this email, or returns null when none may be issued: no such account,
    /// an administrator's block, or a token was issued for the account moments ago. The caller answers every null the
    /// same way, so the reply never tells whether an address has an account.
    /// </summary>
    Task<PasswordResetTicket?> CreatePasswordResetTicketAsync(string email, CancellationToken cancellationToken = default);

    /// <summary>
    /// Sets a new password when <paramref name="token"/> is the account's current, unexpired reset token. Success ends
    /// every session of the account.
    /// </summary>
    Task<PasswordResetResult> ResetPasswordAsync(
        string email, string token, string newPassword, CancellationToken cancellationToken = default);
}
