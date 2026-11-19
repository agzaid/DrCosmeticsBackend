using System.Reflection;
using LumaBeauty.Infrastructure.Persistence;
using LumaBeauty.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace LumaBeauty.Api.Hosting;

public static class AppVersion
{
    /// <summary>The build's informational version without the source-revision suffix.</summary>
    public static string Current { get; } =
        (Assembly.GetEntryAssembly()?
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
            .InformationalVersion ?? "unknown")
        .Split('+')[0];
}

/// <summary>
/// Unhealthy while the database has the wrong collation (Arabic text would sort and match incorrectly) or is
/// missing migrations the application needs.
/// </summary>
public sealed class SchemaCurrentHealthCheck : IHealthCheck
{
    private readonly ApplicationDbContext _db;

    public SchemaCurrentHealthCheck(ApplicationDbContext db) => _db = db;

    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var collation = await DatabaseCollation.ReadAsync(_db.Database, cancellationToken);
        if (!DatabaseCollation.IsRequired(collation))
        {
            return HealthCheckResult.Unhealthy(DatabaseCollation.Describe(collation));
        }

        var pending = (await _db.Database.GetPendingMigrationsAsync(cancellationToken)).Count();
        return pending == 0
            ? HealthCheckResult.Healthy()
            : HealthCheckResult.Unhealthy(
                $"The database schema is {pending} migration(s) behind this release. Apply db/LumaBeauty.sql with the deployment account.");
    }
}

/// <summary>
/// Unhealthy when an upload folder cannot be written, which would break every upload of that kind. Both folders are
/// probed: they may be on different disks, and a missing documents folder must not hide behind a healthy images one.
/// </summary>
public sealed class UploadStorageHealthCheck : IHealthCheck
{
    private readonly FileStorageOptions _options;

    public UploadStorageHealthCheck(FileStorageOptions options) => _options = options;

    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            foreach (var folder in new[] { _options.ImagesPath, _options.DocumentsPath })
            {
                Directory.CreateDirectory(folder);
                var probe = Path.Combine(folder, $".health-{Guid.NewGuid():N}");
                await File.WriteAllBytesAsync(probe, new byte[] { 1 }, cancellationToken);
                File.Delete(probe);
            }

            return HealthCheckResult.Healthy();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return HealthCheckResult.Unhealthy(
                "The upload folders (FileStorage:RootPath) are missing or not writable by the application identity.");
        }
    }
}

public static class HealthResponseWriter
{
    /// <summary>JSON summary for operators; never includes exception details.</summary>
    public static Task WriteAsync(HttpContext context, HealthReport report) =>
        context.Response.WriteAsJsonAsync(new
        {
            status = report.Status.ToString(),
            version = AppVersion.Current,
            checks = report.Entries.Select(entry => new
            {
                name = entry.Key,
                status = entry.Value.Status.ToString(),
                description = entry.Value.Status == HealthStatus.Healthy ? null : entry.Value.Description
            })
        });
}
