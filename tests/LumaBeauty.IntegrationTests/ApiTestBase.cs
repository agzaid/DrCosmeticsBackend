using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using LumaBeauty.Application.Common;
using LumaBeauty.Infrastructure.Identity;
using LumaBeauty.IntegrationTests.Infrastructure;
using LumaBeauty.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LumaBeauty.IntegrationTests;

/// <summary>One browser-like actor: its own cookie jar and antiforgery token.</summary>
public sealed class ApiSession
{
    public ApiSession(HttpClient client) => Client = client;

    public HttpClient Client { get; }

    public string Csrf { get; private set; } = string.Empty;

    /// <summary>Raw Set-Cookie header values this session has received (for credential-hygiene checks).</summary>
    public List<string> SetCookieValues { get; } = new();

    private void Capture(HttpResponseMessage response)
    {
        if (response.Headers.TryGetValues("Set-Cookie", out var cookies))
        {
            lock (SetCookieValues)
            {
                SetCookieValues.AddRange(cookies);
            }
        }
    }

    public async Task RefreshCsrfAsync()
    {
        var response = await Client.GetAsync("/api/v1/auth/csrf");
        Capture(response);
        response.EnsureSuccessStatusCode();
        var json = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        Csrf = json["token"]!.GetValue<string>();
    }

    public async Task<HttpResponseMessage> SendAsync(
        HttpMethod method,
        string path,
        object? body = null,
        string? idempotencyKey = null,
        string? testOperation = null)
    {
        var request = new HttpRequestMessage(method, path);

        if (body is not null)
        {
            request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        }

        request.Headers.TryAddWithoutValidation("X-XSRF-TOKEN", Csrf);

        if (idempotencyKey is not null)
        {
            request.Headers.TryAddWithoutValidation("X-Idempotency-Key", idempotencyKey);
        }

        if (testOperation is not null)
        {
            request.Headers.TryAddWithoutValidation(FaultPlan.OperationHeader, testOperation);
        }

        var response = await Client.SendAsync(request);
        Capture(response);
        return response;
    }

    public static async Task<JsonNode> ReadJsonAsync(HttpResponseMessage response) =>
        JsonNode.Parse(await response.Content.ReadAsStringAsync())!;

    public async Task LoginAsync(string email, string password)
    {
        await RefreshCsrfAsync();
        var response = await SendAsync(HttpMethod.Post, "/api/v1/auth/login", new { email, password });
        if (response.StatusCode != HttpStatusCode.OK)
        {
            throw new InvalidOperationException($"Login failed with {response.StatusCode}.");
        }

        await RefreshCsrfAsync();
    }

    public async Task<string> CreateGuestSessionAsync()
    {
        await RefreshCsrfAsync();
        var response = await SendAsync(HttpMethod.Post, "/api/v1/guest/session");
        if (response.StatusCode != HttpStatusCode.OK)
        {
            throw new InvalidOperationException($"Guest session failed with {response.StatusCode}.");
        }

        var json = await ReadJsonAsync(response);
        return json["guestSessionId"]!.GetValue<string>();
    }

    public async Task<JsonNode> QuoteAsync(
        (string VariantId, int Quantity)[] items, string? discountCode = null)
    {
        await RefreshCsrfAsync();
        var response = await SendAsync(
            HttpMethod.Post,
            "/api/v1/checkout/quote",
            new
            {
                items = items.Select(item => new { variantId = item.VariantId, quantity = item.Quantity }).ToArray(),
                discountCode
            });

        if (response.StatusCode != HttpStatusCode.OK)
        {
            throw new InvalidOperationException($"Quote failed with {response.StatusCode}.");
        }

        return await ReadJsonAsync(response);
    }

    public static object Address() => new
    {
        fullName = "Sara Ahmed",
        mobileNumber = "01012345678",
        governorate = "Cairo",
        city = "Nasr City",
        streetAddress = "12 El-Nasr Street, Apt 4",
        buildingApt = "Apt 4",
        deliveryNotes = "Call first"
    };

    public Task<HttpResponseMessage> PlaceOrderAsync(
        string quoteToken,
        string idempotencyKey,
        (string VariantId, int Quantity)[] items,
        string? discountCode = null,
        string customerEmail = "buyer@example.com",
        string? testOperation = null) =>
        SendAsync(
            HttpMethod.Post,
            "/api/v1/orders",
            new
            {
                items = items.Select(item => new { variantId = item.VariantId, quantity = item.Quantity }).ToArray(),
                shippingAddress = Address(),
                discountCode,
                customerEmail,
                quoteToken
            },
            idempotencyKey,
            testOperation);
}

public abstract class ApiTestBase : IClassFixture<LumaBeautyApiFixture>
{
    protected LumaBeautyApiFixture Fixture { get; }

    protected ApiTestBase(LumaBeautyApiFixture fixture) => Fixture = fixture;

    protected ApiSession NewSession() => new(Fixture.CreateClient(new WebApplicationFactoryClientOptions
    {
        HandleCookies = true,
        AllowAutoRedirect = false
    }));

    protected async Task<(ApiSession Session, string UserId)> NewLoggedInSessionAsync(bool admin = false)
    {
        var email = $"user-{Guid.NewGuid():N}@example.com";
        var (userId, _, password) = await CreateUserAsync(email, admin: admin);
        var session = NewSession();
        await session.LoginAsync(email, password);
        return (session, userId);
    }

    protected async Task<(string UserId, string Email, string Password)> CreateUserAsync(
        string email, string password = "TestPass!123", bool admin = false)
    {
        using var scope = Fixture.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();

        var role = admin ? AccountRoles.Admin : AccountRoles.Customer;
        if (!await roles.RoleExistsAsync(role))
        {
            await roles.CreateAsync(new IdentityRole(role));
        }

        var user = new ApplicationUser
        {
            UserName = email,
            Email = email,
            FullName = "Integration Tester",
            EmailConfirmed = true
        };

        var created = await users.CreateAsync(user, password);
        if (!created.Succeeded)
        {
            throw new InvalidOperationException(string.Join("; ", created.Errors.Select(error => error.Description)));
        }

        await users.AddToRoleAsync(user, role);
        return (user.Id, email, password);
    }

    protected async Task SetStockAsync(string variantId, int stock)
    {
        using var scope = Fixture.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await dbContext.Database.ExecuteSqlRawAsync(
            "UPDATE ProductVariants SET Stock = {0} WHERE Id = {1}", stock, variantId);
    }

    protected async Task<int> StockOfAsync(string variantId)
    {
        using var scope = Fixture.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await dbContext.ProductVariants
            .Where(variant => variant.Id == variantId)
            .Select(variant => variant.Stock)
            .FirstAsync();
    }

    protected async Task<int> OrderCountAsync()
    {
        using var scope = Fixture.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await dbContext.Orders.CountAsync();
    }

    protected async Task<int> CouponUsageAsync(string code)
    {
        using var scope = Fixture.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await dbContext.DiscountCodes
            .Where(discount => discount.Code == code)
            .Select(discount => discount.CurrentUsage)
            .FirstAsync();
    }

    protected static string NewIdempotencyKey() => Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");

    /// <summary>One audit row of the stock ledger.</summary>
    protected sealed record LedgerRow(
        long Id, int Delta, int PreviousStock, int NewStock, string Reason, string? OrderId);

    protected async Task<T> ScalarAsync<T>(string sql, params (string Name, object Value)[] arguments)
    {
        await using var connection = new SqlConnection(Fixture.ApplicationConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in arguments)
        {
            command.Parameters.AddWithValue(name, value);
        }

        var result = await command.ExecuteScalarAsync();
        return result is null or DBNull ? default! : (T)Convert.ChangeType(result, Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T));
    }

    protected async Task<int> ExecuteSqlAsync(string sql, params (string Name, object Value)[] arguments)
    {
        await using var connection = new SqlConnection(Fixture.ApplicationConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in arguments)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return await command.ExecuteNonQueryAsync();
    }

    protected Task<string> ProductIdOfAsync(string variantId) =>
        ScalarAsync<string>("SELECT ProductId FROM ProductVariants WHERE Id = @id", ("@id", variantId));

    /// <summary>
    /// The seeded brand's key, found by the name a person reads. A brand's and a category's key are minted when the
    /// fixture's database is seeded, so no test can spell one out; one lookup per database is enough, because nothing
    /// renames a seeded row underneath a test.
    /// </summary>
    protected Task<string> BrandKeyAsync(string name) =>
        ReferenceKeyAsync($"brand:{name}", "SELECT Id FROM Brands WHERE Name = @value", name);

    /// <summary>The category's key, found by the slug the storefront links to.</summary>
    protected Task<string> CategoryKeyAsync(string slug) =>
        ReferenceKeyAsync($"category:{slug}", "SELECT Id FROM Categories WHERE Slug = @value", slug);

    private static readonly ConcurrentDictionary<string, string> ReferenceKeys = new(StringComparer.Ordinal);

    private async Task<string> ReferenceKeyAsync(string what, string sql, string value)
    {
        var cacheKey = $"{Fixture.DatabaseName}/{what}";
        if (ReferenceKeys.TryGetValue(cacheKey, out var known))
        {
            return known;
        }

        var key = await ScalarAsync<string>(sql, ("@value", value));
        Assert.False(string.IsNullOrEmpty(key), $"the seeded catalog has no {what}");
        return ReferenceKeys.GetOrAdd(cacheKey, key);
    }

    protected async Task<long> LedgerHighWaterAsync(string variantId) =>
        await ScalarAsync<long?>(
            "SELECT MAX(Id) FROM InventoryAdjustments WHERE VariantId = @id", ("@id", variantId)) ?? 0;

    protected async Task<IReadOnlyList<LedgerRow>> LedgerSinceAsync(string variantId, long afterId)
    {
        await using var connection = new SqlConnection(Fixture.ApplicationConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT Id, Delta, PreviousStock, NewStock, Reason, OrderId
            FROM InventoryAdjustments
            WHERE VariantId = @id AND Id > @after
            ORDER BY Id
            """;
        command.Parameters.AddWithValue("@id", variantId);
        command.Parameters.AddWithValue("@after", afterId);

        var rows = new List<LedgerRow>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            rows.Add(new LedgerRow(
                reader.GetInt64(0),
                reader.GetInt32(1),
                reader.GetInt32(2),
                reader.GetInt32(3),
                reader.GetString(4),
                reader.IsDBNull(5) ? null : reader.GetString(5)));
        }

        return rows;
    }

    /// <summary>Asserts the ledger is a gap-free chain from <paramref name="startStock"/> to the live stock.</summary>
    protected static void AssertLedgerChain(IReadOnlyList<LedgerRow> rows, int startStock, int finalStock)
    {
        var running = startStock;
        foreach (var row in rows)
        {
            Assert.Equal(running, row.PreviousStock);
            Assert.Equal(row.PreviousStock + row.Delta, row.NewStock);
            running = row.NewStock;
        }

        Assert.Equal(finalStock, running);
    }

    protected async Task<string> CreateCouponAsync(
        ApiSession admin, string code, int usageLimit, decimal percent = 10m)
    {
        await admin.RefreshCsrfAsync();
        var response = await admin.SendAsync(
            HttpMethod.Post,
            "/api/v1/admin/discounts",
            new
            {
                code,
                type = "percentage",
                value = percent,
                minOrderAmount = 0m,
                maxDiscount = (decimal?)null,
                expiryDate = DateTime.UtcNow.AddYears(2),
                usageLimit,
                active = true
            });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return code;
    }

    /// <summary>A logged-in customer holding a fresh quote token for the given lines.</summary>
    protected async Task<(ApiSession Session, string Token)> QuotedBuyerAsync(
        (string VariantId, int Quantity)[] items, string? coupon = null)
    {
        var (session, _) = await NewLoggedInSessionAsync();
        var quote = await session.QuoteAsync(items, coupon);
        return (session, quote["quoteToken"]!.GetValue<string>());
    }

    protected async Task<HttpResponseMessage> AdminAdjustStockAsync(
        ApiSession admin,
        string variantId,
        int? delta = null,
        int? newStock = null,
        string? expectedVersion = null,
        string? testOperation = null)
    {
        var productId = await ProductIdOfAsync(variantId);
        await admin.RefreshCsrfAsync();
        return await admin.SendAsync(
            HttpMethod.Post,
            "/api/v1/admin/inventory/adjust",
            new { productId, variantId, delta, newStock, expectedVersion, reason = "integration test" },
            testOperation: testOperation);
    }

    protected Task<string> RowVersionOfAsync(string variantId) =>
        ScalarAsync<string>(
            "SELECT CAST(N'' AS xml).value('xs:base64Binary(sql:column(\"v.RowVersion\"))', 'varchar(max)') FROM ProductVariants v WHERE v.Id = @id",
            ("@id", variantId));
}
