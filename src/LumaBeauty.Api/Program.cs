using System.Net;
using System.Threading.RateLimiting;
using LumaBeauty.Api.Areas.Admin.Infrastructure;
using LumaBeauty.Api.Common;
using LumaBeauty.Api.Endpoints;
using LumaBeauty.Api.Hosting;
using LumaBeauty.Application.Common;
using LumaBeauty.Infrastructure;
using LumaBeauty.Infrastructure.Identity;
using LumaBeauty.Infrastructure.Persistence;
using LumaBeauty.Infrastructure.Seed;
using LumaBeauty.Infrastructure.Storage;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.FileProviders;

var setupAdmin = args.Contains(AdminSetupCommand.Flag);
var builder = WebApplication.CreateBuilder(args.Where(arg => arg != AdminSetupCommand.Flag).ToArray());

var isDevelopment = builder.Environment.IsDevelopment();
var secureCookies = !isDevelopment;

var configurationProblems = ProductionSettings.Validate(builder.Configuration, builder.Environment);
if (configurationProblems.Count > 0)
{
    throw new InvalidOperationException(
        $"Invalid configuration for the '{builder.Environment.EnvironmentName}' environment:{Environment.NewLine}"
        + string.Join(Environment.NewLine, configurationProblems.Select(problem => $" - {problem}")));
}

builder.Services.AddLumaBeautyInfrastructure(
    builder.Configuration, builder.Environment.ContentRootPath, isDevelopment);
builder.Services.AddLumaDataProtection(builder.Configuration);

builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<ICurrentUser, HttpCurrentUser>();
builder.Services.AddScoped<ViewerResolver>();

builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.Converters.Add(new UtcDateTimeJsonConverter());
});

builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<GlobalExceptionHandler>();
builder.Services.AddOpenApi();

// The administration pages (Areas/Admin): server-rendered MVC beside the JSON API. Every unsafe request to a
// controller needs the antiforgery token; there is no opt-in to forget.
builder.Services.AddControllersWithViews(options =>
{
    options.Filters.Add(new AutoValidateAntiforgeryTokenAttribute());
    options.Conventions.Add(new RouteIdParameterConvention());
});
builder.Services.AddRouting(options => options.LowercaseUrls = true);
builder.Services.Configure<CookieTempDataProviderOptions>(options =>
{
    options.Cookie.Name = "luma_flash";
    options.Cookie.SecurePolicy = secureCookies ? CookieSecurePolicy.Always : CookieSecurePolicy.None;
    options.Cookie.SameSite = SameSiteMode.Lax;
});
builder.Services.AddScoped<BrowserSession>();
builder.Services.AddSingleton<AdminNavigation>();

builder.Services.AddAntiforgery(options =>
{
    options.HeaderName = "X-XSRF-TOKEN";
    options.Cookie.Name = "luma_csrf";
    options.Cookie.HttpOnly = true;
    options.Cookie.SecurePolicy = secureCookies ? CookieSecurePolicy.Always : CookieSecurePolicy.None;
    options.Cookie.SameSite = SameSiteMode.Lax;
});

builder.Services
    .AddAuthentication(IdentityConstants.ApplicationScheme)
    .AddIdentityCookies();

builder.Services.ConfigureApplicationCookie(options =>
{
    options.Cookie.Name = "luma_auth";
    options.Cookie.HttpOnly = true;
    options.Cookie.SecurePolicy = secureCookies ? CookieSecurePolicy.Always : CookieSecurePolicy.None;
    options.Cookie.SameSite = SameSiteMode.Lax;
    options.ExpireTimeSpan = TimeSpan.FromDays(7);
    options.SlidingExpiration = true;
    // The API answers an unauthenticated or unauthorised call with the bare status. A browser opening an
    // administration page is sent to the sign-in or access-denied page instead (see AdminArea.ChallengeAsync).
    options.LoginPath = AdminArea.LoginPath;
    options.AccessDeniedPath = AdminArea.AccessDeniedPath;
    options.Events.OnRedirectToLogin = context =>
        AdminArea.ChallengeAsync(context, StatusCodes.Status401Unauthorized);
    options.Events.OnRedirectToAccessDenied = context =>
        AdminArea.ChallengeAsync(context, StatusCodes.Status403Forbidden);
});

// Validate the account's security stamp on every authenticated request (not every 30 minutes) so a rotated
// stamp, a lockout, or a removed role takes effect immediately and a copied cookie dies at logout.
builder.Services.Configure<SecurityStampValidatorOptions>(options =>
    options.ValidationInterval = TimeSpan.Zero);

builder.Services.AddAuthorization(options =>
{
    options.AddPolicy(AdminArea.Policy, policy => policy.RequireRole(AccountRoles.Admin));
    options.AddPolicy("Customer", policy => policy.RequireAuthenticatedUser());
});

var authPermitLimit = builder.Configuration.GetValue("RateLimits:AuthPermitLimit", 10);
var checkoutPermitLimit = builder.Configuration.GetValue("RateLimits:CheckoutPermitLimit", 5);

builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

    // A rejected request gets the same problem-details body as every other API error, and says when to retry.
    options.OnRejected = async (rejection, cancellationToken) =>
    {
        var retryAfter = rejection.Lease.TryGetMetadata(MetadataName.RetryAfter, out var wait)
            ? ((int)Math.Ceiling(wait.TotalSeconds)).ToString(System.Globalization.CultureInfo.InvariantCulture)
            : null;

        // An administration page answers a refusal with its own error page: the area's status-code middleware renders
        // it from this bare 429.
        if (AdminArea.Owns(rejection.HttpContext.Request.Path))
        {
            if (retryAfter is not null)
            {
                rejection.HttpContext.Response.Headers.RetryAfter = retryAfter;
            }

            return;
        }

        await ApiResults.WriteProblemAsync(
            rejection.HttpContext,
            AppError.Of(ErrorCodes.RateLimited, "Too many requests. Please wait a moment and try again."),
            StatusCodes.Status429TooManyRequests,
            cancellationToken,
            retryAfter);
    };

    options.AddPolicy("auth", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = authPermitLimit,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0
        }));

    options.AddPolicy("checkout", context => RateLimitPartition.GetFixedWindowLimiter(
        context.User.Identity?.Name
            ?? context.Connection.RemoteIpAddress?.ToString()
            ?? "unknown",
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = checkoutPermitLimit,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0
        }));
});

builder.Services.AddHealthChecks()
    .AddDbContextCheck<ApplicationDbContext>("database")
    .AddCheck<SchemaCurrentHealthCheck>("schema")
    .AddCheck<UploadStorageHealthCheck>("uploads");
builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = 10 * 1024 * 1024);

// Under IIS in-process hosting Kestrel is not the server, so the same cap is set on IIS's options (web.config
// enforces it first; this keeps the application's own 413 answer identical).
builder.Services.Configure<IISServerOptions>(options => options.MaxRequestBodySize = 10 * 1024 * 1024);

// Behind a reverse proxy the client address and scheme arrive in X-Forwarded-* headers. They are honoured only
// when enabled and only from the listed proxies; otherwise a client could spoof its address (rate limits) and
// scheme. IIS in-process hosting needs none of this.
var forwardedHeadersEnabled = builder.Configuration.GetValue("ForwardedHeaders:Enabled", false);
if (forwardedHeadersEnabled)
{
    builder.Services.Configure<ForwardedHeadersOptions>(options =>
    {
        options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
        options.KnownProxies.Clear();

        foreach (var proxy in builder.Configuration.GetSection("ForwardedHeaders:KnownProxies").Get<string[]>()
                 ?? Array.Empty<string>())
        {
            options.KnownProxies.Add(IPAddress.Parse(proxy));
        }
    });
}

var redirectToHttps = !isDevelopment && builder.Configuration.GetValue("Hosting:RedirectToHttps", true);
if (redirectToHttps)
{
    builder.Services.AddHsts(options =>
    {
        options.MaxAge = TimeSpan.FromDays(builder.Configuration.GetValue("Hosting:HstsMaxAgeDays", 30));
        options.IncludeSubDomains = false;
    });
    builder.Services.AddHttpsRedirection(options =>
        options.HttpsPort = builder.Configuration.GetValue<int?>("Hosting:HttpsPort"));
}

var allowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>()
    ?? Array.Empty<string>();

if (allowedOrigins.Length > 0)
{
    builder.Services.AddCors(options => options.AddPolicy("spa", policy => policy
        .WithOrigins(allowedOrigins)
        .AllowAnyHeader()
        .AllowAnyMethod()
        .AllowCredentials()));
}

var app = builder.Build();

if (setupAdmin)
{
    return await AdminSetupCommand.RunAsync(app.Services, app.Configuration);
}

if (forwardedHeadersEnabled)
{
    app.UseForwardedHeaders();
}

app.UseExceptionHandler();

// An exception below /admin is answered with the area's HTML error page: this second handler re-executes the request
// at /admin/error. (The JSON handler registered above steps aside for those paths.)
app.UseWhen(context => AdminArea.Owns(context.Request.Path), admin => admin.UseExceptionHandler(AdminArea.ErrorPath));

if (redirectToHttps)
{
    app.UseHsts();

    // Load-balancer probes may use plain HTTP; everything else is sent to HTTPS.
    app.UseWhen(
        context => !context.Request.Path.StartsWithSegments("/health"),
        branch => branch.UseHttpsRedirection());
}

app.UseLumaSecurityHeaders(
    isDevelopment
        ? null
        : app.Configuration["Security:ContentSecurityPolicy"] is { Length: > 0 } custom
            ? custom
            : SecurityHeaders.DefaultContentSecurityPolicy);

// Nothing the API, the administration pages or the health endpoints say may be stored by a browser or an
// intermediary: orders, addresses and admin lists are personal, and prices and stock change. (Assets and uploads
// below are cached because their names never repeat, administration assets are revalidated, and index.html is
// revalidated.)
app.Use(async (context, next) =>
{
    if (context.Request.Path.StartsWithSegments("/api")
        || context.Request.Path.StartsWithSegments("/health")
        || AdminArea.Owns(context.Request.Path))
    {
        context.Response.OnStarting(() =>
        {
            if (!context.Response.Headers.ContainsKey("Cache-Control"))
            {
                context.Response.Headers.CacheControl = "no-store";
            }

            return Task.CompletedTask;
        });
    }

    await next();
});

app.UseStatusCodePages(async statusContext =>
{
    var context = statusContext.HttpContext;
    if (!context.Request.Path.StartsWithSegments("/api"))
    {
        return;
    }

    var status = context.Response.StatusCode;
    if (status is StatusCodes.Status401Unauthorized or StatusCodes.Status403Forbidden)
    {
        var error = status == StatusCodes.Status401Unauthorized
            ? AppError.Of(ErrorCodes.NotAuthenticated, "Sign in to continue.")
            : AppError.Of(ErrorCodes.Forbidden, "You do not have access to this resource.");

        await ApiResults.WriteProblemAsync(context, error, status, context.RequestAborted);
    }
});

// A bare status below /admin (a failed forgery check, an unknown page, a refused method, a rate limit) is rendered by
// the area's error page.
app.UseWhen(
    context => AdminArea.Owns(context.Request.Path),
    admin => admin.UseStatusCodePagesWithReExecute(AdminArea.StatusPagePattern));
app.UseAdminCulture();

// Routing is explicit so that the two re-executing handlers above (exception handler, status-code pages) sit ahead of
// it: a request they re-execute at the area's error page then goes through routing again and finds that page. With
// the implicit routing, which runs first, a re-executed request would keep the endpoint of the request that failed.
app.UseRouting();

if (allowedOrigins.Length > 0)
{
    // The storefront's origin may call the JSON API and read uploads. The administration pages are never a cross-origin
    // resource, so they get no CORS answer at all.
    app.UseWhen(context => !AdminArea.Owns(context.Request.Path), cross => cross.UseCors("spa"));
}

// Uploaded file names are server-generated GUIDs, so a given URL never changes content: cache them for good.
var storageOptions = app.Services.GetRequiredService<ImageStorageOptions>();
Directory.CreateDirectory(storageOptions.RootPath);
app.UseStaticFiles(new StaticFileOptions
{
    FileProvider = new PhysicalFileProvider(storageOptions.RootPath),
    RequestPath = storageOptions.PublicBasePath,
    OnPrepareResponse = context =>
        context.Context.Response.Headers.CacheControl = "public,max-age=31536000,immutable"
});

// The area's own scripts and styles; before authentication so an asset never costs a security-stamp lookup.
app.UseAdminAssets(app.Environment.ContentRootPath);

app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();
app.UseMiddleware<AntiforgeryValidationMiddleware>();

if (isDevelopment && app.Configuration.GetValue("Database:MigrateOnStartup", true))
{
    using var scope = app.Services.CreateScope();
    var dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

    // Migrating would create a missing database with the server's default collation. Require it to exist, created
    // by backend/db/provision.sql, with the collation Arabic text depends on.
    if (!await dbContext.Database.CanConnectAsync())
    {
        throw new InvalidOperationException(
            "The database named in ConnectionStrings:Default does not exist or cannot be reached. Create it first: "
            + "sqlcmd -S <server> -E -C -b -v DatabaseName=<name> RecoveryModel=SIMPLE -i backend/db/provision.sql");
    }

    var collation = await DatabaseCollation.ReadAsync(dbContext.Database);
    if (!DatabaseCollation.IsRequired(collation))
    {
        throw new InvalidOperationException(DatabaseCollation.Describe(collation));
    }

    await dbContext.Database.MigrateAsync();
    await IdentitySeeder.SeedAsync(app.Services, app.Configuration, app.Logger);

    if (app.Configuration.GetValue("Seed:Catalog", true))
    {
        await scope.ServiceProvider.GetRequiredService<DevDataSeeder>().SeedAsync();
    }
}

// The API description and Swagger UI are for developers; they are off unless OpenApi:Enabled is set.
if (app.Configuration.GetValue("OpenApi:Enabled", isDevelopment))
{
    app.MapOpenApi();
    app.UseSwaggerUI(options =>
    {
        options.SwaggerEndpoint("/openapi/v1.json", "LumaBeauty API v1");
        options.RoutePrefix = "swagger";
    });
}

app.MapGet("/health/live", () => Results.Ok(new { status = "Healthy", version = AppVersion.Current }))
    .WithTags("Operations");
app.MapHealthChecks("/health/ready", new HealthCheckOptions { ResponseWriter = HealthResponseWriter.WriteAsync })
    .WithTags("Operations");

app.MapAuthEndpoints();
app.MapCatalogEndpoints();
app.MapCheckoutEndpoints();
app.MapCustomerEndpoints();
app.MapAdminEndpoints();

// The administration pages. Mapped ahead of the fallbacks, which would otherwise answer /admin with the storefront
// shell. Anything under /admin that is not a page ends as a bare 404, which the area's error page then renders.
app.MapAreaControllerRoute(
    name: "admin",
    areaName: AdminArea.Name,
    pattern: "admin/{controller=Dashboard}/{action=Index}/{id?}");
app.MapFallback($"{AdminArea.PathBase}/{{**path}}", context =>
{
    context.Response.StatusCode = StatusCodes.Status404NotFound;
    return Task.CompletedTask;
});

app.MapFallback("/api/{**slug}", (HttpContext context) =>
    ApiResults.Problem(context, AppError.Of(ErrorCodes.NotFound, "The requested resource was not found.")));

// The single-page app is served by this host when its build output is present in the web root. Hashed asset
// files never change, so they are cached for good; index.html must always be revalidated or a new release
// would keep loading the previous release's asset names.
var webRoot = app.Environment.WebRootPath;
if (!string.IsNullOrEmpty(webRoot) && File.Exists(Path.Combine(webRoot, "index.html")))
{
    static void ApplySpaCaching(StaticFileResponseContext context)
    {
        var immutable = context.Context.Request.Path.StartsWithSegments("/assets");
        context.Context.Response.Headers.CacheControl =
            immutable ? "public,max-age=31536000,immutable" : "no-cache";
    }

    app.UseDefaultFiles();
    app.UseStaticFiles(new StaticFileOptions { OnPrepareResponse = ApplySpaCaching });
    // Only extension-less paths are client routes. A missing file (an old hashed asset requested by a stale page,
    // a deleted upload) is a plain 404, never the HTML shell served as a script or an image.
    app.MapFallbackToFile(
        "{**path:nonfile}", "index.html", new StaticFileOptions { OnPrepareResponse = ApplySpaCaching });
}

app.Run();
return 0;

public partial class Program;
