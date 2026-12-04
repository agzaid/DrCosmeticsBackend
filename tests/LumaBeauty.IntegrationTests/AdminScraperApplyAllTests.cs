using System.Net;
using LumaBeauty.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace LumaBeauty.IntegrationTests;

/// <summary>
/// "Apply all recent prices" acts on every linked variant of the shop at once, so these tests own their database and
/// start each from an empty scraper: what an earlier test left behind would be applied too.
/// </summary>
public sealed class AdminScraperApplyAllTests : AdminScraperTestBase
{
    public AdminScraperApplyAllTests(LumaBeautyApiFixture fixture) : base(fixture)
    {
    }

    private Task ClearAsync() => ExecuteSqlAsync(
        "UPDATE CompetitorLinks SET LastPriceId = NULL; DELETE FROM CompetitorPrices; DELETE FROM CompetitorLinks;");

    private Task<HttpResponseMessage> ApplyAllAsync(Admin admin, string decrease = "0") =>
        PostAsync(admin, "/admin/scraper/applyall", new { Decrease = decrease, Return = string.Empty });

    private async Task AgeAsync(string variantId, int days) =>
        await ExecuteSqlAsync(
            "UPDATE CompetitorPrices SET ReadAtUtc = DATEADD(DAY, -@days, SYSUTCDATETIME()) WHERE VariantId = @id",
            ("@days", days), ("@id", variantId));

    private async Task<string> NoticesAsync(Admin admin) => Decode(await admin.Browser.GetHtmlAsync(ListPage));

    [Fact]
    public async Task Every_recent_unapplied_price_in_egp_is_applied_and_everything_else_is_left_alone_with_the_reason()
    {
        await ClearAsync();
        var admin = await NewScraperAdminAsync();
        var token = Token();
        // Applying a price moves the whole product, so each variant is its own product and moves (or not) on its own.
        var shelf = await NewShelfAsync(
            token, ("A", 100m), ("B", 100m), ("C", 100m), ("D", 100m), ("E", 100m), ("F", 100m), ("G", 100m));
        string Id(string key) => shelf.Variants[key].Id;

        await LinkAndCheckAsync(admin, Id("A"), 90m);                    // applied: 90 - 5
        await LinkAndCheckAsync(admin, Id("B"), 400m);                   // would move the price by 295 %: left alone
        await LinkAndCheckAsync(admin, Id("C"), 105m);                   // 105 - 5 is what it costs already
        await LinkAndCheckAsync(admin, Id("D"), 95m, currency: "USD");   // not our currency: not a candidate
        await LinkAndCheckAsync(admin, Id("E"), 80m);                    // read too long ago: not a candidate
        await AgeAsync(Id("E"), 8);
        await LinkAndCheckAsync(admin, Id("F"), 70m);                    // applied once already
        await ApplyAsync(admin, Id("F"));
        await ExecuteSqlAsync("UPDATE ProductVariants SET Price = 100 WHERE Id = @id", ("@id", Id("F")));   // set back by hand
        await ExecuteSqlAsync("UPDATE Products SET Price = 100 WHERE Id = @id", ("@id", shelf.ProductIds["F"]));
        await LinkAsync(admin, Id("G"), ShopUrl());                      // never checked: nothing to apply

        var response = await ApplyAllAsync(admin, decrease: "5");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal(85m, await VariantPriceAsync(Id("A")));
        Assert.Equal(85m, await ProductPriceAsync(shelf.ProductIds["A"]));
        foreach (var untouched in new[] { "B", "C", "D", "E", "F", "G" })
        {
            Assert.Equal(100m, await VariantPriceAsync(Id(untouched)));
            Assert.Equal(100m, await ProductPriceAsync(shelf.ProductIds[untouched]));
        }

        var notices = await NoticesAsync(admin);
        Assert.Contains("1 price applied; 1 variant already had that price.", notices);
        Assert.Contains($"1 variant left alone. SCR-{token}-B: It would move the price by more than 50%", notices);
        Assert.DoesNotContain($"SCR-{token}-D", notices);
        Assert.DoesNotContain($"SCR-{token}-E", notices);

        // What was applied is on its reading: what was set, by whom.
        Assert.Equal(85m, await ScalarAsync<decimal>("SELECT AppliedPrice FROM CompetitorPrices WHERE VariantId = @id", ("@id", Id("A"))));
        Assert.Equal(admin.UserId, await ScalarAsync<string>("SELECT AppliedBy FROM CompetitorPrices WHERE VariantId = @id", ("@id", Id("A"))));
        Assert.Equal(0, await ScalarAsync<int>("SELECT COUNT(*) FROM CompetitorPrices WHERE VariantId = @id AND AppliedAtUtc IS NOT NULL", ("@id", Id("B"))));

        // Doing it again applies nothing new (A and C are applied now); B is still left alone, for the same reason.
        await ApplyAllAsync(admin, decrease: "5");
        var again = await NoticesAsync(admin);
        Assert.DoesNotContain("flash-success", again);
        Assert.Contains("flash-warning", again);
        Assert.Contains($"SCR-{token}-B", again);
        Assert.Equal(85m, await VariantPriceAsync(Id("A")));
    }

    [Fact]
    public async Task A_move_of_exactly_half_is_applied_and_one_cent_more_is_left_alone()
    {
        await ClearAsync();
        var admin = await NewScraperAdminAsync();
        var token = Token();
        var shelf = await NewShelfAsync(token, ("A", 100m), ("B", 100m), ("C", 100m), ("D", 100m));

        await LinkAndCheckAsync(admin, shelf.Variants["A"].Id, 50m);       // -50 %: allowed
        await LinkAndCheckAsync(admin, shelf.Variants["B"].Id, 49.99m);    // -50.01 %: left alone
        await LinkAndCheckAsync(admin, shelf.Variants["C"].Id, 150m);      // +50 %: allowed
        await LinkAndCheckAsync(admin, shelf.Variants["D"].Id, 150.01m);   // +50.01 %: left alone

        await ApplyAllAsync(admin);

        var prices = new List<decimal>();
        foreach (var key in new[] { "A", "B", "C", "D" })
        {
            prices.Add(await ProductPriceAsync(shelf.ProductIds[key]));
        }

        Assert.Equal(new[] { 50m, 100m, 150m, 100m }, prices);
    }

    [Fact]
    public async Task One_variant_that_loses_a_race_is_reported_and_the_others_are_still_applied_clean()
    {
        await ClearAsync();
        var admin = await NewScraperAdminAsync();
        var token = Token();
        var shelf = await NewShelfAsync(token, ("A", 100m), ("B", 150m), ("C", 200m));
        string Id(string key) => shelf.Variants[key].Id;
        await LinkAndCheckAsync(admin, Id("A"), 90m);
        await LinkAndCheckAsync(admin, Id("B"), 120m);
        await LinkAndCheckAsync(admin, Id("C"), 180m);

        // The first variant (A) finds its row changed under it. The ones after it are saved by the same context, so a
        // half-changed A left in the unit of work would be saved with them: it must not be.
        Fixture.Faults.Reset();
        admin.Browser.Client.DefaultRequestHeaders.Add(FaultPlan.OperationHeader, "bulk-race");
        var rule = Fixture.Faults.Arm(
            FaultPhase.CommandExecuting,
            () => new DbUpdateConcurrencyException("simulated lost race"),
            operation: "bulk-race",
            commandContains: "UPDATE [ProductVariants]");

        try
        {
            await ApplyAllAsync(admin);

            Assert.Equal(1, rule.Fired);
            Assert.Equal(100m, await VariantPriceAsync(Id("A")));
            Assert.Equal(100m, await ProductPriceAsync(shelf.ProductIds["A"]));
            Assert.Equal(120m, await VariantPriceAsync(Id("B")));
            Assert.Equal(180m, await VariantPriceAsync(Id("C")));
            Assert.Equal(0, await ScalarAsync<int>("SELECT COUNT(*) FROM CompetitorPrices WHERE VariantId = @id AND AppliedAtUtc IS NOT NULL", ("@id", Id("A"))));
            Assert.Equal(2, await ScalarAsync<int>(
                "SELECT COUNT(*) FROM CompetitorPrices WHERE VariantId IN (@b, @c) AND AppliedAtUtc IS NOT NULL", ("@b", Id("B")), ("@c", Id("C"))));

            var notices = await NoticesAsync(admin);
            Assert.Contains("2 prices applied.", notices);
            Assert.Contains($"1 variant left alone. SCR-{token}-A: The price was changed by someone else", notices);
        }
        finally
        {
            admin.Browser.Client.DefaultRequestHeaders.Remove(FaultPlan.OperationHeader);
            Fixture.Faults.Reset();
        }
    }

    [Fact]
    public async Task Applying_all_with_nothing_to_apply_says_so()
    {
        await ClearAsync();
        var admin = await NewScraperAdminAsync();

        var response = await ApplyAllAsync(admin);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains("Nothing to apply", await NoticesAsync(admin));
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("1000001")]
    public async Task A_reduction_that_is_not_a_reduction_applies_nothing(string decrease)
    {
        await ClearAsync();
        var admin = await NewScraperAdminAsync();
        var item = await NewProductAsync(Token(), null, ("A", 100m));
        var variant = item.Variants["A"].Id;
        await LinkAndCheckAsync(admin, variant, 90m);

        await ApplyAllAsync(admin, decrease);

        Assert.Equal(100m, await VariantPriceAsync(variant));
        Assert.Contains("between 0 and 1,000,000", await NoticesAsync(admin));
    }
}
