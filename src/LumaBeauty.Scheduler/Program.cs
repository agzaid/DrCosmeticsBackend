using Hangfire;
using Hangfire.SqlServer;
using LumaBeauty.Application.Common;
using LumaBeauty.Infrastructure;
using LumaBeauty.Infrastructure.PriceScraping;
using LumaBeauty.Scheduler;

var builder = WebApplication.CreateBuilder(args);

var connectionString = builder.Configuration.GetConnectionString("Default");
if (string.IsNullOrWhiteSpace(connectionString))
{
    throw new InvalidOperationException(
        "ConnectionStrings:Default is not configured. Set it with user-secrets (shared with the API) or the "
        + "ConnectionStrings__Default environment variable.");
}

// The scheduler shares the API's data access and scraper. isDevelopment only lets the signing secrets the API uses for
// tokens fall back to throwaway values: this host never signs or verifies a token, so it needs none of them.
builder.Services.AddLumaBeautyInfrastructure(
    builder.Configuration, builder.Environment.ContentRootPath, isDevelopment: true);

builder.Services.AddScoped<ICurrentUser, SchedulerCurrentUser>();
builder.Services.AddScoped<ScraperJobs>();

builder.Services.AddHangfire(configuration => configuration
    .SetDataCompatibilityLevel(CompatibilityLevel.Version_180)
    .UseSimpleAssemblyNameTypeSerializer()
    .UseRecommendedSerializerSettings()
    .UseSqlServerStorage(connectionString, new SqlServerStorageOptions
    {
        // Hangfire keeps its own tables in the HangFire schema of the same database and creates them on first start.
        SchemaName = "HangFire",
        PrepareSchemaIfNecessary = true
    }));

// Two workers: the long scrape run holds one while the once-a-minute schedule check still gets the other.
builder.Services.AddHangfireServer(options =>
{
    options.ServerName = "luma-scheduler";
    options.WorkerCount = 2;
});

var app = builder.Build();

// A run that was going when an earlier scheduler stopped can never report its end; this closes it.
await app.Services.GetRequiredService<ScheduledScrapeRunner>().AbandonUnfinishedRunAsync(CancellationToken.None);

// When the check runs (on or off, which time) is the administrators' to change in the Scraper tab at any moment, so the
// schedule is read from the database every minute rather than turned into a fixed cron here.
app.Services.GetRequiredService<IRecurringJobManager>().AddOrUpdate<ScraperJobs>(
    ScraperJobs.ScheduleCheckJobId,
    jobs => jobs.CheckScheduleAsync(CancellationToken.None),
    Cron.Minutely());

// Hangfire's default authorization lets only requests from this machine in; the dashboard is never opened to the internet.
app.UseHangfireDashboard("/hangfire");
app.MapGet("/", () => "LumaBeauty scheduler. Dashboard: /hangfire");

app.Run();
