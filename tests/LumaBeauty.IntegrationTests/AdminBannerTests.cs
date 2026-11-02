using System.Net;
using System.Text.Json.Nodes;

namespace LumaBeauty.IntegrationTests;

/// <summary>
/// A-39: banner administration. PUT replaces the whole set (absent rows are deactivated, never deleted), so every
/// test works with banner ids of its own and asserts only on those.
/// </summary>
public sealed class AdminBannerTests : AdminTestBase
{
    public AdminBannerTests(LumaBeautyApiFixture fixture) : base(fixture)
    {
    }

    private static string NewBannerId() => "banner-t-" + Guid.NewGuid().ToString("N")[..10];

    private static object Banner(
        string? id,
        string titleEn = "Title EN",
        string titleAr = "عنوان",
        string subtitleEn = "Subtitle EN",
        string subtitleAr = "عنوان فرعي",
        string badgeEn = "NEW",
        string badgeAr = "جديد",
        string ctaEn = "Shop now",
        string ctaAr = "تسوقي الآن",
        string? ctaCategory = "makeup",
        string imageUrl = "/media/banners/test.webp",
        string? discountCode = null,
        bool active = true,
        int order = 1) => new
        {
            id,
            title = new { en = titleEn, ar = titleAr },
            subtitle = new { en = subtitleEn, ar = subtitleAr },
            badge = new { en = badgeEn, ar = badgeAr },
            ctaText = new { en = ctaEn, ar = ctaAr },
            ctaCategory,
            imageUrl,
            discountCode,
            active,
            order
        };

    private Task<HttpResponseMessage> PutBannersAsync(ApiSession admin, params object[] banners) =>
        admin.SendAsync(HttpMethod.Put, "/api/v1/admin/banners", new { banners });

    private async Task<JsonNode[]> AdminBannersAsync(ApiSession admin)
    {
        var response = await admin.Client.GetAsync("/api/v1/admin/banners");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await ApiSession.ReadJsonAsync(response))["banners"]!.AsArray().Select(banner => banner!).ToArray();
    }

    private async Task<JsonNode[]> PublicBannersAsync()
    {
        var response = await NewSession().Client.GetAsync("/api/v1/banners");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await ApiSession.ReadJsonAsync(response))["banners"]!.AsArray().Select(banner => banner!).ToArray();
    }

    private static JsonNode? ById(JsonNode[] banners, string id) =>
        banners.SingleOrDefault(banner => banner["id"]!.GetValue<string>() == id);

    private static string[] IdsAmong(JsonNode[] banners, params string[] ids) =>
        banners.Select(banner => banner["id"]!.GetValue<string>()).Where(ids.Contains).ToArray();

    [Fact]
    public async Task Saved_banner_keeps_every_localized_field_in_both_languages_on_the_admin_and_public_reads()
    {
        var admin = await NewAdminAsync();
        var id = NewBannerId();

        var response = await PutBannersAsync(
            admin,
            Banner(
                id,
                titleEn: "Timeless Radiance", titleAr: "الإشراقة الخالدة",
                subtitleEn: "Hydrating tints.", subtitleAr: "لمسات مرطبة ولمعة ساتان.",
                badgeEn: "NEW SEASON", badgeAr: "الموسم الجديد",
                ctaEn: "Explore Collection", ctaAr: "تسوقي المجموعة",
                ctaCategory: "skincare", imageUrl: "/media/banners/summer.webp",
                discountCode: "welcome15", order: 7));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var returned = ById((await ApiSession.ReadJsonAsync(response))["banners"]!.AsArray().Select(b => b!).ToArray(), id);
        Assert.NotNull(returned);

        foreach (var read in new[] { ById(await AdminBannersAsync(admin), id), ById(await PublicBannersAsync(), id), returned })
        {
            Assert.NotNull(read);
            Assert.Equal("Timeless Radiance", read!["title"]!["en"]!.GetValue<string>());
            Assert.Equal("الإشراقة الخالدة", read["title"]!["ar"]!.GetValue<string>());
            Assert.Equal("Hydrating tints.", read["subtitle"]!["en"]!.GetValue<string>());
            Assert.Equal("لمسات مرطبة ولمعة ساتان.", read["subtitle"]!["ar"]!.GetValue<string>());
            Assert.Equal("NEW SEASON", read["badge"]!["en"]!.GetValue<string>());
            Assert.Equal("الموسم الجديد", read["badge"]!["ar"]!.GetValue<string>());
            Assert.Equal("Explore Collection", read["ctaText"]!["en"]!.GetValue<string>());
            Assert.Equal("تسوقي المجموعة", read["ctaText"]!["ar"]!.GetValue<string>());
            Assert.Equal("skincare", read["ctaCategory"]!.GetValue<string>());
            Assert.Equal("/media/banners/summer.webp", read["imageUrl"]!.GetValue<string>());
            Assert.Equal("WELCOME15", read["discountCode"]!.GetValue<string>());
            Assert.True(read["active"]!.GetValue<bool>());
            Assert.Equal(7, read["order"]!.GetValue<int>());
        }
    }

    [Fact]
    public async Task Updating_an_existing_banner_changes_only_what_was_sent_and_creates_no_duplicate()
    {
        var admin = await NewAdminAsync();
        var id = NewBannerId();
        Assert.Equal(HttpStatusCode.OK, (await PutBannersAsync(admin, Banner(id, titleEn: "Original", titleAr: "الأصلي"))).StatusCode);

        var update = await PutBannersAsync(admin, Banner(id, titleEn: "Original", titleAr: "العنوان الجديد", badgeEn: "HOT", badgeAr: "رائج"));

        Assert.Equal(HttpStatusCode.OK, update.StatusCode);
        var banners = await AdminBannersAsync(admin);
        Assert.Single(banners, banner => banner["id"]!.GetValue<string>() == id);
        var stored = ById(banners, id)!;
        Assert.Equal("Original", stored["title"]!["en"]!.GetValue<string>());
        Assert.Equal("العنوان الجديد", stored["title"]!["ar"]!.GetValue<string>());
        Assert.Equal("HOT", stored["badge"]!["en"]!.GetValue<string>());
        Assert.Equal("رائج", stored["badge"]!["ar"]!.GetValue<string>());
        Assert.Equal("Subtitle EN", stored["subtitle"]!["en"]!.GetValue<string>());
    }

    [Fact]
    public async Task Banner_without_an_id_is_created_with_a_server_generated_id()
    {
        var admin = await NewAdminAsync();
        var kept = NewBannerId();
        var title = "Fresh " + Guid.NewGuid().ToString("N")[..8];

        var response = await PutBannersAsync(admin, Banner(kept), Banner(null, titleEn: title, order: 9));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var created = Assert.Single(
            await AdminBannersAsync(admin),
            banner => banner["title"]!["en"]!.GetValue<string>() == title);
        var generatedId = created["id"]!.GetValue<string>();
        Assert.False(string.IsNullOrWhiteSpace(generatedId));
        Assert.NotEqual(kept, generatedId);
        Assert.StartsWith("banner-", generatedId);
        Assert.Equal(9, created["order"]!.GetValue<int>());
    }

    [Fact]
    public async Task Deactivated_banner_leaves_the_public_endpoint_but_stays_editable_in_the_admin_list()
    {
        var admin = await NewAdminAsync();
        var first = NewBannerId();
        var second = NewBannerId();

        // Supplied out of display order on purpose: the public list sorts by "order".
        await PutBannersAsync(admin, Banner(second, titleEn: "Second", order: 2), Banner(first, titleEn: "First", order: 1));
        Assert.Equal(new[] { first, second }, IdsAmong(await PublicBannersAsync(), first, second));

        await PutBannersAsync(
            admin,
            Banner(first, titleEn: "First", order: 1),
            Banner(second, titleEn: "Second", titleAr: "الثاني", active: false, order: 2));

        Assert.Equal(new[] { first }, IdsAmong(await PublicBannersAsync(), first, second));
        var inAdmin = ById(await AdminBannersAsync(admin), second);
        Assert.NotNull(inAdmin);
        Assert.False(inAdmin!["active"]!.GetValue<bool>());
        Assert.Equal("Second", inAdmin["title"]!["en"]!.GetValue<string>());
        Assert.Equal("الثاني", inAdmin["title"]!["ar"]!.GetValue<string>());
        Assert.Equal(2, inAdmin["order"]!.GetValue<int>());

        // Reactivation brings it back.
        await PutBannersAsync(
            admin,
            Banner(first, titleEn: "First", order: 1),
            Banner(second, titleEn: "Second", active: true, order: 2));
        Assert.Equal(new[] { first, second }, IdsAmong(await PublicBannersAsync(), first, second));
    }

    [Fact]
    public async Task Banners_absent_from_a_save_are_deactivated_never_deleted()
    {
        var admin = await NewAdminAsync();
        var kept = NewBannerId();
        var dropped = NewBannerId();
        await PutBannersAsync(admin, Banner(kept, order: 1), Banner(dropped, titleEn: "Dropped", titleAr: "محذوف", order: 2));

        var response = await PutBannersAsync(admin, Banner(kept, order: 1));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var inAdmin = await AdminBannersAsync(admin);
        Assert.True(ById(inAdmin, kept)!["active"]!.GetValue<bool>());
        var droppedRow = ById(inAdmin, dropped);
        Assert.NotNull(droppedRow);
        Assert.False(droppedRow!["active"]!.GetValue<bool>());
        Assert.Equal("محذوف", droppedRow["title"]!["ar"]!.GetValue<string>());
        Assert.Null(ById(await PublicBannersAsync(), dropped));
        Assert.Equal(1, await ScalarAsync<int>("SELECT COUNT(*) FROM PromotionalBanners WHERE Id = @id", ("@id", dropped)));
    }

    [Fact]
    public async Task Banner_naming_an_unknown_discount_code_is_rejected_and_nothing_is_saved()
    {
        var admin = await NewAdminAsync();
        var id = NewBannerId();

        var response = await PutBannersAsync(admin, Banner(id, discountCode: "NO-SUCH-CODE-" + Guid.NewGuid().ToString("N")[..6]));

        // admin.json banners.save.rules: "discountCode: must exist when supplied".
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await ApiSession.ReadJsonAsync(response);
        Assert.Equal("ValidationFailed", ErrorCodeOf(body));
        Assert.NotNull(body["errors"]);
        Assert.Null(ById(await AdminBannersAsync(admin), id));
    }

    [Fact]
    public async Task Customer_cannot_save_banners_and_the_stored_set_is_unchanged()
    {
        var admin = await NewAdminAsync();
        var id = NewBannerId();
        await PutBannersAsync(admin, Banner(id, titleEn: "Untouched"));
        var (customer, _) = await NewLoggedInSessionAsync();
        await customer.RefreshCsrfAsync();

        var response = await PutBannersAsync(customer, Banner(id, titleEn: "Hijacked"));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await customer.Client.GetAsync("/api/v1/admin/banners")).StatusCode);
        Assert.Equal("Untouched", ById(await AdminBannersAsync(admin), id)!["title"]!["en"]!.GetValue<string>());
    }
}
