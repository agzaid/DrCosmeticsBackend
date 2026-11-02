using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace LumaBeauty.Infrastructure.Persistence;

/// <summary>
/// Arabic and English names are compared and sorted by the database's collation. A database created with the
/// server default (for example by letting a migration create it) would silently sort and match Arabic text
/// differently from what the application and its tests expect, so the collation is checked, not assumed.
/// <c>backend/db/provision.sql</c> creates the database with the required collation.
/// </summary>
public static class DatabaseCollation
{
    public const string Required = "Arabic_100_CI_AI";

    public static async Task<string?> ReadAsync(DatabaseFacade database, CancellationToken cancellationToken = default)
    {
        var rows = await database
            .SqlQuery<string>($"SELECT CAST(DATABASEPROPERTYEX(DB_NAME(), 'Collation') AS nvarchar(128)) AS [Value]")
            .ToListAsync(cancellationToken);
        return rows.FirstOrDefault();
    }

    public static bool IsRequired(string? collation) =>
        string.Equals(collation, Required, StringComparison.OrdinalIgnoreCase);

    public static string Describe(string? collation) =>
        $"The database collation is '{collation ?? "unknown"}' but '{Required}' is required for Arabic text. "
        + "Create the database with backend/db/provision.sql before applying the schema.";
}
