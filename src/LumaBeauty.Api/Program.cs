using System.Net;
using System.Threading.RateLimiting;
using LumaBeauty.Api.Areas.Admin.Infrastructure;
using LumaBeauty.Api.Security;
using LumaBeauty.Api.Common;
using LumaBeauty.Api.Hosting;
using LumaBeauty.Application.Common;
using LumaBeauty.Infrastructure;
using LumaBeauty.Infrastructure.Identity;
using LumaBeauty.Infrastructure.Persistence;
using LumaBeauty.Infrastructure.Seed;
using LumaBeauty.Infrastructure.Storage;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.FileProviders;
using Serilog;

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

// Serilog replaces the default logger: everything ILogger receives (including GlobalExceptionHandler's unhandled
// exception entry) goes to the console and to a rolling file in <app folder>\logs, so on the host it is found beside
// the site files. Levels come from the "Logging:LogLevel" section already in appsettings.
builder.Host.UseSerilog((context, services, logger) =>
{
    var levels = context.Configuration.GetSection("Logging:LogLevel");
    var minimum = Enum.TryParse<Serilog.Events.LogEventLevel>(levels["Default"], true, out var parsed)
        ? parsed
        : Serilog.Events.LogEventLevel.Information;

    logger.MinimumLevel.Is(minimum);
    foreach (var entry in levels.GetChildren().Where(child => child.Key != "Default"))
    {
        if (Enum.TryParse<Serilog.Events.LogEventLevel>(entry.Value, true, out var level))
        {
            logger.MinimumLevel.Override(entry.Key, level);
        }
    }

    logger
        .Enrich.FromLogContext()
        .WriteTo.Console()
        .WriteTo.File(
            Path.Combine(context.HostingEnvironment.ContentRootPath, "logs", "luma-.log"),
            rollingInterval: RollingInterval.Day,
            retainedFileCountLimit: 30,
            shared: true);
});

builder.Services.AddLumaBeautyInfrastructure(
    builder.Configuration, builder.Environment.ContentRootPath, isDevelopment);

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
// controller needs the antiforgery token; there is no opt-in to forget. The JSON API controllers opt out through
// ApiControllerBase, because AntiforgeryValidationMiddleware already guards every /api request.
builder.Services
    .AddControllersWithViews(options =>
    {
        options.Filters.Add(new AutoValidateAntiforgeryTokenAttribute());
        options.Conventions.Add(new RouteIdParameterConvention());
    })
    // ConfigureHttpJsonOptions only reaches minimal endpoints. Controllers read these options, and without the
    // converter a timestamp SQL Server returns as Unspecified would lose its trailing Z.
    .AddJsonOptions(options => options.JsonSerializerOptions.Converters.Add(new UtcDateTimeJsonConverter()));

// [ApiController] otherwise treats every non-nullable reference-type property as [Required] and answers a missing
// value with a 400 before the use case runs. The API's own validators own those messages, and a DTO that may
// legitimately carry a null id (a banner being created) must reach the handler that reports it the way the client
// expects. Minimal endpoints never applied this rule, so switching to controllers must not introduce it.
builder.Services.Configure<MvcOptions>(options =>
    options.SuppressImplicitRequiredAttributeForNonNullableReferenceTypes = true);

// A model-binding failure on an API controller must look like every other API failure, not like MVC's own
// ValidationProblemDetails, which the storefront's error reader does not understand.
builder.Services.Configure<ApiBehaviorOptions>(options =>
{
    options.InvalidModelStateResponseFactory = context =>
    {
        var http = context.HttpContext;
        var invalid = ApiErrors.Text(http, ErrorMessages.InvalidValue);
        var fields = context.ModelState
            .Where(entry => entry.Value is { Errors.Count: > 0 })
            .ToDictionary(
                entry => entry.Key.Length == 0 ? "request" : char.ToLowerInvariant(entry.Key[0]) + entry.Key[1..],
                entry => entry.Value!.Errors
                    .Select(error => string.IsNullOrEmpty(error.ErrorMessage) ? invalid : error.ErrorMessage)
                    .ToArray());

        var error = AppError.Validation(fields, ApiErrors.Text(http, ErrorMessages.CorrectTheFields));
        return new JsonResult(ApiResults.BuildPayload(context.HttpContext, error, StatusCodes.Status400BadRequest))
        {
            StatusCode = StatusCodes.Status400BadRequest,
            ContentType = "application/problem+json"
        };
    };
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

// Forgery tokens and flash notices are signed with the configured secret (Jwt:SigningKey) rather than protected by
// the data-protection key ring, so no key folder has to survive a deployment. They replace the framework's
// implementations behind the same interfaces: forms, filters and scripts need no change.
builder.Services.Replace(ServiceDescriptor.Singleton<IAntiforgery, SignedAntiforgery>());
builder.Services.Replace(ServiceDescriptor.Singleton<ITempDataProvider, SignedCookieTempDataProvider>());

builder.Services.AddLumaSessionAuthentication();

builder.Services.AddAuthorization(options =>
{
    options.AddPolicy(AdminArea.Policy, policy => policy.RequireRole(AccountRoles.Admin));
    options.AddPolicy("Customer", policy => policy.RequireAuthenticatedUser());
});

var authPermitLimit = builder.Configuration.GetValue("RateLimits:AuthPermitLimit", 10);
var checkoutPermitLimit = builder.Configuration.GetValue("RateLimits:CheckoutPermitLimit", 5);

// The shopping assistant is limited per client address here and per visitor session inside the use case. Many customers can
// share one address (mobile carriers put thousands behind one), so these are generous floods-only ceilings; what bounds
// the cost is the per-session and per-day allowances (Chatbot:Limits).
var chatSessionPermitLimit = builder.Configuration.GetValue("RateLimits:ChatSessionPermitLimit", 20);
var chatMessagePermitLimit = builder.Configuration.GetValue("RateLimits:ChatMessagePermitLimit", 60);
var chatEventPermitLimit = builder.Configuration.GetValue("RateLimits:ChatEventPermitLimit", 240);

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
            ApiErrors.RateLimited(rejection.HttpContext),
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

    options.AddPolicy("chat-session", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = chatSessionPermitLimit,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0
        }));

    options.AddPolicy("chat-message", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = chatMessagePermitLimit,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0
        }));

    options.AddPolicy("chat-event", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = chatEventPermitLimit,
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

// The language of the request, before anything that can fail: an error answered by the handler below is worded in the
// language of the request that failed only because this runs outside it.
app.UseApiLocalization();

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
            ? ApiErrors.NotAuthenticated(context)
            : ApiErrors.Forbidden(context);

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

// Images are served from their own folder. Their names are server-generated GUIDs, so a given URL never changes
// content: cache them for good. The documents folder is created beside it and is deliberately not served: a document
// leaves the server only through the files API, which asks for an administrator.
var storage = app.Services.GetRequiredService<FileStorageOptions>();
try
{
    Directory.CreateDirectory(storage.ImagesPath);
    Directory.CreateDirectory(storage.DocumentsPath);
}
catch (Exception exception) when (exception is UnauthorizedAccessException or IOException)
{
    throw new InvalidOperationException(
        $"The upload folders under FileStorage:RootPath ('{storage.ImagesPath}' and '{storage.DocumentsPath}') cannot be created. "
        + $"Create the folder and give the identity this site runs as ({Environment.UserName}) Modify permission on it, "
        + "or point FileStorage:RootPath at a folder it can write.",
        exception);
}
app.UseStaticFiles(new StaticFileOptions
{
    FileProvider = new PhysicalFileProvider(storage.ImagesPath),
    RequestPath = storage.PublicBasePath,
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


// Attribute-routed JSON API controllers (/api/v1/...). Mapped before the area route and before the /api
// fallback, which would otherwise answer every one of them with a 404 problem document.
app.MapControllers();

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
    ApiResults.Problem(context, ApiErrors.ResourceNotFound(context)));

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
