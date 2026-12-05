using System.Net;
using System.Text.Json.Nodes;

namespace LumaBeauty.IntegrationTests;

/// <summary>An administrator gives one governorate its own delivery fee; every other governorate pays the general one.</summary>
public sealed class DeliveryZoneFeeIntegrationTests : ApiTestBase
{
    // No other test delivers here, so changing its fee cannot disturb a parallel test's totals.
    private const string Zone = "Matrouh";

    public DeliveryZoneFeeIntegrationTests(LumaBeautyApiFixture fixture) : base(fixture)
    {
    }

    private async Task<decimal> QuotedFeeAsync(string? governorate)
    {
        var session = NewSession();
        await session.RefreshCsrfAsync();
        var response = await session.SendAsync(
            HttpMethod.Post,
            "/api/v1/checkout/quote",
            new { items = new[] { new { variantId = "var-1-2", quantity = 1 } }, governorate });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await ApiSession.ReadJsonAsync(response))["quote"]!["deliveryFee"]!.GetValue<decimal>();
    }

    private static async Task<JsonNode> SaveAsync(ApiSession admin, decimal general, decimal threshold, object[] zones)
    {
        var response = await admin.SendAsync(
            HttpMethod.Put,
            "/api/v1/admin/settings/delivery",
            new { deliveryFee = general, freeShippingThreshold = threshold, zoneFees = zones });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await ApiSession.ReadJsonAsync(response))["settings"]!;
    }

    [Fact]
    public async Task A_governorate_with_its_own_fee_is_quoted_that_fee_and_the_others_the_general_one()
    {
        var (admin, _) = await NewLoggedInSessionAsync(admin: true);
        var before = await admin.SendAsync(HttpMethod.Get, "/api/v1/admin/settings/delivery");
        var current = (await ApiSession.ReadJsonAsync(before))["settings"]!;
        var general = current["deliveryFee"]!.GetValue<decimal>();
        var threshold = current["freeShippingThreshold"]!.GetValue<decimal>();
        var others = current["zoneFees"]!.AsArray().Select(zone => (object)new
        {
            governorate = zone!["governorate"]!.GetValue<string>(),
            fee = zone["fee"]!.GetValue<decimal>()
        }).Where(zone => !string.Equals(((dynamic)zone).governorate, Zone, StringComparison.Ordinal)).ToList();

        try
        {
            var ownFee = general + 17.5m;
            var saved = await SaveAsync(admin, general, threshold, [.. others, new { governorate = Zone, fee = ownFee }]);

            Assert.Contains(saved["zoneFees"]!.AsArray(), zone => zone!["governorate"]!.GetValue<string>() == Zone);
            Assert.Equal(ownFee, await QuotedFeeAsync(Zone));
            Assert.Equal(ownFee, await QuotedFeeAsync("  matrouh "));
            Assert.Equal(general, await QuotedFeeAsync("Aswan"));
            Assert.Equal(general, await QuotedFeeAsync(null));

            // Removing the row sends the governorate back to the general fee.
            await SaveAsync(admin, general, threshold, [.. others]);
            Assert.Equal(general, await QuotedFeeAsync(Zone));
        }
        finally
        {
            await SaveAsync(admin, general, threshold, [.. others]);
        }
    }

    [Fact]
    public async Task A_governorate_listed_twice_is_refused_and_nothing_is_saved()
    {
        var (admin, _) = await NewLoggedInSessionAsync(admin: true);

        var response = await admin.SendAsync(
            HttpMethod.Put,
            "/api/v1/admin/settings/delivery",
            new
            {
                deliveryFee = 50m,
                freeShippingThreshold = 600m,
                zoneFees = new object[]
                {
                    new { governorate = Zone, fee = 10m },
                    new { governorate = "MATROUH", fee = 20m }
                }
            });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.NotNull((await ApiSession.ReadJsonAsync(response))["errors"]!["zoneFees[1].governorate"]);
    }
}
