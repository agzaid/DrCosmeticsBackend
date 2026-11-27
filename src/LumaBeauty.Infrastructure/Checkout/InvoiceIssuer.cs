using System.Data;
using LumaBeauty.Application.Common;
using LumaBeauty.Domain.Orders;
using LumaBeauty.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace LumaBeauty.Infrastructure.Checkout;

/// <summary>
/// Issues an order's invoice once, numbering it from <c>InvoiceNumberSeq</c>. The unique index on
/// <c>Invoices.OrderId</c> settles a race between two requests: the loser's insert is rejected and it reads the winner's.
/// A rejected insert burns one sequence value, so numbers are increasing and unique but can have a rare gap.
/// </summary>
public sealed class InvoiceIssuer : IInvoiceIssuer
{
    private readonly ApplicationDbContext _db;
    private readonly IClock _clock;

    public InvoiceIssuer(ApplicationDbContext db, IClock clock)
    {
        _db = db;
        _clock = clock;
    }

    public async Task EnsureIssuedAsync(string orderId, CancellationToken cancellationToken = default)
    {
        if (await _db.Invoices.AnyAsync(invoice => invoice.OrderId == orderId, cancellationToken))
        {
            return;
        }

        var invoice = new Invoice
        {
            Id = Guid.NewGuid().ToString("N"),
            OrderId = orderId,
            InvoiceNumber = await NextNumberAsync(cancellationToken),
            IssuedAtUtc = _clock.UtcNow
        };
        _db.Invoices.Add(invoice);

        try
        {
            await _db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception)
            when (exception.GetBaseException() is SqlException { Number: 2601 or 2627 })
        {
            _db.Entry(invoice).State = EntityState.Detached;
            if (!await _db.Invoices.AnyAsync(existing => existing.OrderId == orderId, cancellationToken))
            {
                throw;
            }
        }
    }

    private async Task<string> NextNumberAsync(CancellationToken cancellationToken)
    {
        var connection = _db.Database.GetDbConnection();
        var opened = connection.State != ConnectionState.Open;
        if (opened)
        {
            await connection.OpenAsync(cancellationToken);
        }

        try
        {
            await using var command = connection.CreateCommand();
            command.Transaction = _db.Database.CurrentTransaction?.GetDbTransaction();
            command.CommandText = "SELECT NEXT VALUE FOR InvoiceNumberSeq";

            var value = Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken));
            return $"INV-{value:D6}";
        }
        finally
        {
            if (opened)
            {
                await connection.CloseAsync();
            }
        }
    }
}
