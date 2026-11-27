using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using LumaBeauty.Api.Hosting;
using LumaBeauty.Infrastructure.Identity;
using LumaBeauty.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;

namespace LumaBeauty.IntegrationTests;

/// <summary>The rules that only apply outside Development, as pure checks of the validator.</summary>
public sealed class ProductionConfigurationTests
{
    private static readonly string AppFolder = Path.Combine(Path.GetTempPath(), "luma-app");

    private sealed class FakeEnvironment : IHostEnvironment
    {
        public FakeEnvironment(string name) => EnvironmentName = name;

        public string EnvironmentName { get; set; }
        public string ApplicationName { get; set; } = "LumaBeauty.Api";
        public string ContentRootPath { get; set; } = AppFolder;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private static Dictionary<string, string?> Valid() => new()
    {
        ["ConnectionStrings:Default"] = "Server=sql;Database=LumaBeauty;Trusted_Connection=True",
        ["Quotes:SigningKey"] = new string('f', 64),
        ["DataProtection:KeysPath"] = Path.Combine(Path.GetTempPath(), "luma-keys"),
        ["FileStorage:RootPath"] = Path.Combine(Path.GetTempPath(), "luma-storage"),
        ["AllowedHosts"] = "shop.example.com"
    };

    private static IReadOnlyList<string> Validate(Dictionary<string, string?> settings, string environment = "Production") =>
        ProductionSettings.Validate(
            new ConfigurationBuilder().AddInMemoryCollection(settings).Build(),
            new FakeEnvironment(environment));

    [Fact]
    public void A_complete_configuration_has_no_problems() => Assert.Empty(Validate(Valid()));

    [Fact]
    public void Development_needs_nothing()
    {
        Assert.Empty(Validate(new Dictionary<string, string?>(), "Development"));
    }

    [Theory]
    [InlineData("ConnectionStrings:Default", null, "ConnectionStrings:Default")]
    [InlineData("Quotes:SigningKey", null, "Quotes:SigningKey")]
    [InlineData("Quotes:SigningKey", "too-short", "Quotes:SigningKey")]
    [InlineData("DataProtection:KeysPath", null, "DataProtection:KeysPath")]
    [InlineData("DataProtection:KeysPath", "keys", "DataProtection:KeysPath must be an absolute path")]
    [InlineData("FileStorage:RootPath", "uploads", "FileStorage:RootPath must be an absolute path")]
    [InlineData("AllowedHosts", "*", "AllowedHosts")]
    [InlineData("AllowedHosts", "shop.example.com;*", "AllowedHosts")]
    [InlineData("AllowedHosts", null, "AllowedHosts")]
    [InlineData("DemoSeed:Enabled", "true", "DemoSeed:Enabled")]
    public void An_unsafe_setting_is_refused_with_a_message_naming_it(string key, string? value, string expected)
    {
        var settings = Valid();
        settings[key] = value;

        var problems = Validate(settings);

        Assert.Contains(problems, problem => problem.Contains(expected, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("http://shop.example.com")]
    [InlineData("shop.example.com")]
    public void A_reset_link_base_that_is_not_an_absolute_https_address_is_refused(string value)
    {
        var settings = Valid();
        settings["PasswordReset:LinkBaseUrl"] = value;

        var problems = Validate(settings);

        Assert.Contains(problems, problem => problem.Contains("PasswordReset:LinkBaseUrl", StringComparison.Ordinal));
    }

    [Fact]
    public void A_https_reset_link_base_is_accepted()
    {
        var settings = Valid();
        settings["PasswordReset:LinkBaseUrl"] = "https://shop.example.com";

        Assert.Empty(Validate(settings));
    }

    [Fact]
    public void Key_ring_must_not_live_inside_the_application_folder()
    {
        var settings = Valid();
        settings["DataProtection:KeysPath"] = Path.Combine(AppFolder, "data");

        Assert.Contains(Validate(settings), problem =>
            problem.Contains("DataProtection:KeysPath must be outside the application folder"));
    }

    [Fact]
    public void File_storage_may_be_left_empty_or_live_inside_the_application_folder()
    {
        var settings = Valid();
        settings["FileStorage:RootPath"] = null;
        Assert.Empty(Validate(settings));

        settings["FileStorage:RootPath"] = Path.Combine(AppFolder, "uploads");
        Assert.Empty(Validate(settings));
    }

    [Fact]
    public void Every_problem_is_reported_in_one_pass()
    {
        var problems = Validate(new Dictionary<string, string?>());

        Assert.True(problems.Count >= 4, string.Join(Environment.NewLine, problems));
    }
}

/// <summary>
/// The real application running as a deployment would: Staging environment, production rules, schema applied
/// outside the application.
/// </summary>
public sealed class ProductionHostingTests : IClassFixture<StagingFactory>
{
    private readonly StagingFactory _factory;

    public ProductionHostingTests(StagingFactory factory) => _factory = factory;

    private HttpClient Client(string host = "localhost") => _factory.CreateClient(new WebApplicationFactoryClientOptions
    {
        BaseAddress = new Uri($"https://{host}"),
        AllowAutoRedirect = false,
        HandleCookies = true
    });

    [Fact]
    public async Task Ready_reports_every_dependency_and_the_release_version()
    {
        var response = await Client().GetAsync("/health/ready");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        Assert.Equal("Healthy", body["status"]!.GetValue<string>());
        Assert.Equal(AppVersion.Current, body["version"]!.GetValue<string>());
        Assert.Equal(
            new[] { "database", "schema", "uploads" },
            body["checks"]!.AsArray().Select(check => check!["name"]!.GetValue<string>()).Order().ToArray());
    }

    [Fact]
    public async Task Live_reports_the_version_without_touching_dependencies()
    {
        var body = await Client().GetFromJsonAsync<JsonNode>("/health/live");

        Assert.Equal("Healthy", body!["status"]!.GetValue<string>());
        Assert.Equal(AppVersion.Current, body["version"]!.GetValue<string>());
    }

    [Fact]
    public async Task Ready_goes_unhealthy_while_a_migration_is_missing_and_recovers_when_it_is_applied()
    {
        string lastMigration;
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<LumaBeauty.Infrastructure.Persistence.ApplicationDbContext>();
            lastMigration = (await db.Database.GetAppliedMigrationsAsync()).Last();
            await db.Database.ExecuteSqlRawAsync(
                "DELETE FROM __EFMigrationsHistory WHERE MigrationId = {0}", lastMigration);
        }

        try
        {
            var behind = await Client().GetAsync("/health/ready");

            Assert.Equal(HttpStatusCode.ServiceUnavailable, behind.StatusCode);
            var body = JsonNode.Parse(await behind.Content.ReadAsStringAsync())!;
            var schema = body["checks"]!.AsArray().Single(check => check!["name"]!.GetValue<string>() == "schema")!;
            Assert.Equal("Unhealthy", schema["status"]!.GetValue<string>());
            Assert.Contains("migration", schema["description"]!.GetValue<string>());
            Assert.DoesNotContain("Exception", await behind.Content.ReadAsStringAsync());
        }
        finally
        {
            await using var scope = _factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<LumaBeauty.Infrastructure.Persistence.ApplicationDbContext>();
            await db.Database.ExecuteSqlRawAsync(
                "INSERT INTO __EFMigrationsHistory (MigrationId, ProductVersion) VALUES ({0}, {1})",
                lastMigration, "10.0.14");
        }

        Assert.Equal(HttpStatusCode.OK, (await Client().GetAsync("/health/ready")).StatusCode);
    }

    [Fact]
    public async Task Ready_refuses_a_database_created_with_the_wrong_collation()
    {
        // Arabic names would sort and match differently under another collation; the schema can be applied to
        // such a database without any error, so only the readiness check can notice.
        var wrong = TestDatabase.NewName();
        await TestDatabase.CreateAsync(wrong, "Latin1_General_100_CI_AS");

        try
        {
            await using var factory = StagingFactory.With(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Default"] = TestDatabase.ConnectionStringFor(wrong)
            });
            await ((IAsyncLifetime)factory).InitializeAsync();

            var response = await factory.CreateClient(new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"),
                AllowAutoRedirect = false
            }).GetAsync("/health/ready");

            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            var body = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
            var schema = body["checks"]!.AsArray().Single(check => check!["name"]!.GetValue<string>() == "schema")!;
            Assert.Equal("Unhealthy", schema["status"]!.GetValue<string>());
            Assert.Contains("Arabic_100_CI_AI", schema["description"]!.GetValue<string>());
            Assert.Contains("Latin1_General_100_CI_AS", schema["description"]!.GetValue<string>());
        }
        finally
        {
            await TestDatabase.DropAsync(wrong);
        }
    }

    [Fact]
    public async Task Sign_in_attempts_are_limited_per_client_address_and_the_refusal_is_a_problem_response()
    {
        await using var limited = StagingFactory.With(new Dictionary<string, string?> { ["RateLimits:AuthPermitLimit"] = "3" });
        await ((IAsyncLifetime)limited).InitializeAsync();
        var client = limited.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false,
            HandleCookies = true
        });

        var csrf = (await client.GetFromJsonAsync<JsonNode>("/api/v1/auth/csrf"))!["token"]!.GetValue<string>();
        async Task<HttpResponseMessage> SignInAsync()
        {
            var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/login")
            {
                Content = JsonContent.Create(new { email = "nobody@example.com", password = "Wrong!Pass-123" })
            };
            request.Headers.Add("X-XSRF-TOKEN", csrf);
            return await client.SendAsync(request);
        }

        var statuses = new List<HttpStatusCode>();
        HttpResponseMessage last = null!;
        for (var attempt = 0; attempt < 5; attempt++)
        {
            last = await SignInAsync();
            statuses.Add(last.StatusCode);
        }

        Assert.Equal(
            new[]
            {
                HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized,
                HttpStatusCode.TooManyRequests, HttpStatusCode.TooManyRequests
            },
            statuses);

        // The refusal is the same problem document as every other error, and says when to come back.
        Assert.Equal("application/problem+json", last.Content.Headers.ContentType!.MediaType);
        var problem = await ApiSession.ReadJsonAsync(last);
        Assert.Equal("RateLimited", problem["errorCode"]!.GetValue<string>());
        Assert.False(string.IsNullOrEmpty(problem["traceId"]?.GetValue<string>()));
        Assert.True(int.Parse(last.Headers.GetValues("Retry-After").Single()) is >= 1 and <= 60);

        // Only the limited endpoints are affected.
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/products?pageSize=1")).StatusCode);
    }

    [Fact]
    public async Task The_api_description_is_not_exposed_outside_development()
    {
        var response = await Client().GetAsync("/openapi/v1.json");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.DoesNotContain("openapi", await response.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("/swagger")]
    [InlineData("/swagger/index.html")]
    public async Task Swagger_ui_is_not_exposed_outside_development(string path)
    {
        // Without the UI mapped, an unknown path is just another client route: the storefront shell, never Swagger.
        var response = await Client().GetAsync(path);
        var body = await response.Content.ReadAsStringAsync();

        Assert.DoesNotContain("swagger-ui", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("SwaggerUIBundle", body, StringComparison.OrdinalIgnoreCase);
        Assert.True(
            response.StatusCode == HttpStatusCode.NotFound || body.Contains("<div id=\"root\">"),
            $"Unexpected {response.StatusCode} response for {path}.");
    }

    [Fact]
    public async Task Responses_carry_the_security_headers_and_a_content_security_policy()
    {
        var response = await Client().GetAsync("/health/live");

        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("DENY", response.Headers.GetValues("X-Frame-Options").Single());
        Assert.Equal("strict-origin-when-cross-origin", response.Headers.GetValues("Referrer-Policy").Single());
        Assert.Contains("camera=()", response.Headers.GetValues("Permissions-Policy").Single());

        var policy = response.Headers.GetValues("Content-Security-Policy").Single();
        Assert.Contains("default-src 'self'", policy);
        Assert.Contains("script-src 'self'", policy);
        Assert.Contains("frame-ancestors 'none'", policy);
        Assert.Contains("object-src 'none'", policy);
        Assert.DoesNotContain("'unsafe-eval'", policy);
        Assert.DoesNotContain("script-src 'self' 'unsafe-inline'", policy);
    }

    [Fact]
    public async Task Api_and_health_responses_are_never_stored_by_a_browser_or_an_intermediary()
    {
        var client = Client();

        foreach (var path in new[] { "/api/v1/products?pageSize=1", "/api/v1/auth/csrf", "/api/v1/does-not-exist", "/health/ready", "/health/live" })
        {
            var response = await client.GetAsync(path);
            Assert.True(
                response.Headers.CacheControl?.NoStore == true,
                $"{path} ({(int)response.StatusCode}) must say Cache-Control: no-store, but said '{response.Headers.CacheControl}'.");
        }
    }

    [Fact]
    public async Task Https_requests_get_hsts_and_plain_http_is_redirected_except_health_probes()
    {
        await using var secured = StagingFactory.With(new Dictionary<string, string?>
        {
            ["Hosting:RedirectToHttps"] = "true",
            ["Hosting:HttpsPort"] = "443"
        });
        await ((IAsyncLifetime)secured).InitializeAsync();

        var https = secured.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://shop.example.com"),
            AllowAutoRedirect = false
        });
        var http = secured.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("http://shop.example.com"),
            AllowAutoRedirect = false
        });

        var secureResponse = await https.GetAsync("/health/live");
        Assert.Contains("max-age=2592000", secureResponse.Headers.GetValues("Strict-Transport-Security").Single());

        var redirected = await http.GetAsync("/api/v1/products");
        Assert.Equal(HttpStatusCode.RedirectKeepVerb, redirected.StatusCode);
        Assert.Equal("https://shop.example.com/api/v1/products", redirected.Headers.Location!.ToString());

        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/health/live")).StatusCode);
    }

    [Fact]
    public async Task Cookies_are_secure_and_the_key_ring_is_persisted_encrypted()
    {
        var email = $"staging-{Guid.NewGuid():N}@example.com";
        const string password = "Staging!Pass-123";
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
            await AccountProvisioning.EnsureRolesAsync(roles);
            var created = await users.CreateAsync(
                new ApplicationUser { UserName = email, Email = email, FullName = "Staging", EmailConfirmed = true },
                password);
            Assert.True(created.Succeeded);
        }

        var client = Client();
        var csrf = (await client.GetFromJsonAsync<JsonNode>("/api/v1/auth/csrf"))!["token"]!.GetValue<string>();
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/login")
        {
            Content = JsonContent.Create(new { email, password })
        };
        request.Headers.Add("X-XSRF-TOKEN", csrf);
        var login = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var cookie = login.Headers.GetValues("Set-Cookie").Single(value => value.StartsWith("luma_auth=", StringComparison.Ordinal));
        Assert.Contains("secure", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=lax", cookie, StringComparison.OrdinalIgnoreCase);

        var keyFiles = Directory.GetFiles(_factory.KeysPath, "key-*.xml");
        Assert.NotEmpty(keyFiles);
        if (OperatingSystem.IsWindows())
        {
            var xml = await File.ReadAllTextAsync(keyFiles[0]);
            Assert.Contains("encryptedSecret", xml);
            Assert.DoesNotContain("<masterKey", xml);
        }
    }

    [Fact]
    public async Task The_storefront_is_served_with_client_routes_falling_back_and_api_misses_staying_json()
    {
        var client = Client();

        var route = await client.GetAsync("/shop/some/client/route");
        Assert.Equal(HttpStatusCode.OK, route.StatusCode);
        Assert.Equal("text/html", route.Content.Headers.ContentType!.MediaType);
        Assert.Contains("<div id=\"root\">", await route.Content.ReadAsStringAsync());
        Assert.Contains("no-cache", route.Headers.CacheControl!.ToString());

        var asset = await client.GetAsync("/assets/app-3f9a1c.js");
        Assert.Equal(HttpStatusCode.OK, asset.StatusCode);
        var assetCache = asset.Headers.CacheControl!;
        Assert.True(assetCache.Public);
        Assert.Equal(TimeSpan.FromDays(365), assetCache.MaxAge);
        Assert.Contains("immutable", assetCache.ToString());

        // A file that does not exist is a 404, not the HTML shell (a stale page asking for an old hashed script).
        foreach (var missing in new[] { "/assets/app-0ld000.js", "/media/deleted-upload.png", "/favicon-missing.ico" })
        {
            var gone = await client.GetAsync(missing);
            Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);
            Assert.DoesNotContain("<div id=\"root\">", await gone.Content.ReadAsStringAsync());
        }

        var miss = await client.GetAsync("/api/v1/does-not-exist");
        Assert.Equal(HttpStatusCode.NotFound, miss.StatusCode);
        Assert.Equal("application/problem+json", miss.Content.Headers.ContentType!.MediaType);
        Assert.Equal(
            "NotFound",
            (await ApiSession.ReadJsonAsync(miss))["errorCode"]!.GetValue<string>());
    }

    [Fact]
    public async Task Uploaded_images_are_served_immutably_from_the_configured_folder()
    {
        var name = $"{Guid.NewGuid():N}.png";
        Directory.CreateDirectory(_factory.ImagesPath);
        await File.WriteAllBytesAsync(Path.Combine(_factory.ImagesPath, name), new byte[] { 0x89, 0x50, 0x4E, 0x47 });

        var response = await Client().GetAsync($"/media/{name}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("immutable", response.Headers.CacheControl!.ToString());
        Assert.Equal(4, (await response.Content.ReadAsByteArrayAsync()).Length);
    }

    [Fact]
    public async Task The_storage_folders_and_the_public_path_follow_the_settings_and_documents_are_never_served()
    {
        await using var factory = StagingFactory.With(new Dictionary<string, string?>
        {
            ["FileStorage:ImagesFolder"] = "pictures",
            ["FileStorage:DocumentsFolder"] = "papers",
            ["FileStorage:PublicBasePath"] = "/pics"
        });
        await ((IAsyncLifetime)factory).InitializeAsync();
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false
        });

        // Both folders exist as soon as the host is up, under the one configured root, before anything is uploaded.
        Assert.True(Directory.Exists(Path.Combine(factory.StoragePath, "pictures")));
        Assert.True(Directory.Exists(Path.Combine(factory.StoragePath, "papers")));
        await File.WriteAllBytesAsync(Path.Combine(factory.StoragePath, "pictures", "x.png"), new byte[] { 0x89, 0x50, 0x4E, 0x47 });
        await File.WriteAllBytesAsync(Path.Combine(factory.StoragePath, "papers", "y.pdf"), new byte[] { 0x25, 0x50, 0x44, 0x46 });

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/pics/x.png")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/media/x.png")).StatusCode);
        foreach (var path in new[] { "/pics/y.pdf", "/papers/y.pdf", "/pics/../papers/y.pdf", "/pics/%2e%2e/papers/y.pdf" })
        {
            Assert.NotEqual(HttpStatusCode.OK, (await client.GetAsync(path)).StatusCode);
        }
    }

    [Theory]
    [InlineData("ImagesFolder", "../escape", "FileStorage:ImagesFolder")]
    [InlineData("DocumentsFolder", "a/b", "FileStorage:DocumentsFolder")]
    [InlineData("PublicBasePath", "media", "FileStorage:PublicBasePath")]
    public async Task Startup_refuses_a_storage_setting_that_cannot_work_and_names_it(string key, string value, string expected)
    {
        await using var factory = StagingFactory.With(new Dictionary<string, string?> { [$"FileStorage:{key}"] = value });
        await ((IAsyncLifetime)factory).InitializeAsync();

        var failure = Assert.ThrowsAny<Exception>(() => factory.CreateClient());

        Assert.Contains(expected, failure.ToString());
    }

    [Fact]
    public async Task Startup_refuses_unsafe_settings_and_names_every_one()
    {
        await using var unsafeFactory = StagingFactory.With(new Dictionary<string, string?>
        {
            ["Quotes:SigningKey"] = null,
            ["AllowedHosts"] = "*",
            ["DataProtection:KeysPath"] = null
        });
        await ((IAsyncLifetime)unsafeFactory).InitializeAsync();

        var failure = Assert.ThrowsAny<Exception>(() => unsafeFactory.CreateClient());

        var text = failure.ToString();
        Assert.Contains("Quotes:SigningKey", text);
        Assert.Contains("AllowedHosts", text);
        Assert.Contains("DataProtection:KeysPath", text);
    }
}
