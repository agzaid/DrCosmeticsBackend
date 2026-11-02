using System.Data;
using LumaBeauty.Application.Common;
using LumaBeauty.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace LumaBeauty.Infrastructure.Checkout;

/// <summary>Allocates display order numbers from a SQL sequence. No random collisions, no truncation.</summary>
public sealed class OrderNumberGenerator : IOrderNumberGenerator
{
    private readonly ApplicationDbContext _db;

    public OrderNumberGenerator(ApplicationDbContext db) => _db = db;

    public async Task<string> NextAsync(CancellationToken cancellationToken = default)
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
            command.CommandText = "SELECT NEXT VALUE FOR OrderNumberSeq";

            var value = Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken));
            return $"LUM-{value:D6}";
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
