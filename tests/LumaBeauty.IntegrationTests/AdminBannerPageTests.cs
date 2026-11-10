using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using LumaBeauty.IntegrationTests.Infrastructure;

namespace LumaBeauty.IntegrationTests;

/// <summary>
/// The banner pages. The test database belongs to this class alone, and every test starts by emptying the banner table,
/// so a test can say exactly what the whole list and its order must be. Results are read back the way the storefront
/// reads them (the public banners endpoint) and from the database.
/// </summary>
public sealed class AdminBannerPageTests : AdminAreaTestBase
{
    private const string Index = "/admin/banners";

    // A real 1x1 PNG.
    private static readonly byte[] TinyPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==");

    public AdminBannerPageTests(LumaBeautyApiFixture fixture) : base(fixture)
    {
    }

    private static string Unique(string prefix) => $"{prefix} {Guid.NewGuid():N}"[..(prefix.Length + 9)];

    private Task ClearBannersAsync() => ExecuteSqlAsync("DELETE FROM PromotionalBanners");

    private static List<KeyValuePair<string, string>> Form(
        string titleEn,
        string titleAr = "عنوان عربي",
        string subtitleEn = "A subtitle",
        string subtitleAr = "عنوان فرعي",
        string badgeEn = "NEW",
        string badgeAr = "جديد",
        string ctaEn = "Shop now",
        string ctaAr = "تسوقي الآن",
        string category = "",
        string imageUrl = "https://example.com/banner.jpg",
        string coupon = "",
        bool active = true) => new()
        {
            new("Title.En", titleEn),
            new("Title.Ar", titleAr),
            new("Subtitle.En", subtitleEn),
            new("Subtitle.Ar", subtitleAr),
            new("Badge.En", badgeEn),
            new("Badge.Ar", badgeAr),
            new("CtaText.En", ctaEn),
            new("CtaText.Ar", ctaAr),
            new("CtaCategory", category),
            new("ImageUrl", imageUrl),
            new("DiscountCode", coupon),
            new("Active", active ? "true" : "false")
        };

    private static Task<HttpResponseMessage> CreateAsync(
        AdminBrowser admin, List<KeyValuePair<string, string>> form, IEnumerable<FormFilePart>? files = null) =>
        admin.PostFormAsync("/admin/banners/create", form, files: files);

    private static Task<HttpResponseMessage> EditAsync(
        AdminBrowser admin, string id, List<KeyValuePair<string, string>> form, IEnumerable<FormFilePart>? files = null) =>
        admin.PostFormAsync($"/admin/banners/edit/{id}", form, tokenPage: $"/admin/banners/edit/{id}", files: files);

    /// <summary>Posts to a banner action. Any form page carries a token; the create page always exists.</summary>
    private static Task<HttpResponseMessage> ActAsync(AdminBrowser admin, string action, string id) =>
        admin.PostFormAsync($"/admin/banners/{action}/{id}", new { }, tokenPage: "/admin/banners/create");

    private async Task<string> AddAsync(AdminBrowser admin, string titleEn, string category = "", string coupon = "", bool active = true)
    {
        var response = await CreateAsync(admin, Form(titleEn, category: category, coupon: coupon, active: active));
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        return await IdOfAsync(titleEn);
    }

    private Task<string> IdOfAsync(string titleEn) =>
        ScalarAsync<string>("SELECT Id FROM PromotionalBanners WHERE TitleEn = @t", ("@t", titleEn));

    private Task<string> StoredIdsInOrderAsync() =>
        ScalarAsync<string>("SELECT ISNULL(STRING_AGG(Id, ',') WITHIN GROUP (ORDER BY SortOrder, Id), '') FROM PromotionalBanners");

    private Task<string> StoredOrdersAsync() =>
        ScalarAsync<string>(
            "SELECT ISNULL(STRING_AGG(CAST(SortOrder AS varchar(10)), ',') WITHIN GROUP (ORDER BY SortOrder, Id), '') FROM PromotionalBanners");

    private Task<int> BannerCountAsync() => ScalarAsync<int>("SELECT COUNT(*) FROM PromotionalBanners");

    private async Task<string> StoredIdsOfAsync(params string[] titles) =>
        string.Join(",", await Task.WhenAll(titles.Select(IdOfAsync)));

    private async Task<JsonNode[]> PublicBannersAsync()
    {
        var response = await NewSession().Client.GetAsync("/api/v1/banners");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await ApiSession.ReadJsonAsync(response))["banners"]!.AsArray().Select(banner => banner!).ToArray();
    }

    private async Task<string[]> PublicTitlesAsync() =>
        (await PublicBannersAsync()).Select(banner => banner["title"]!["en"]!.GetValue<string>()).ToArray();

    private async Task<string> SeedCategoryAsync()
    {
        var id = "cat-" + Guid.NewGuid().ToString("N")[..8];
        await ExecuteSqlAsync(
            """
            INSERT INTO Categories (Id, NameEn, NameAr, DescriptionEn, DescriptionAr, IconName, ImageUrl, SortOrder)
            VALUES (@id, @name, N'تصنيف', N'', N'', N'', N'', 1)
            """,
            ("@id", id), ("@name", "Category " + id));
        return id;
    }

    private async Task<string> NewCouponAsync()
    {
        var code = "BNR" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        return await CreateCouponAsync(await NewAdminAsync(), code, usageLimit: 0);
    }

    private static string ErrorBeside(string field, string html) =>
        Regex.Match(html, $"data-valmsg-for=\"{Regex.Escape(field)}\"[^>]*>\\s*([^<]*)").Groups[1].Value.Trim();

    private static string Decoded(string text) => WebUtility.HtmlDecode(text);

    [Fact]
    public async Task A_banner_created_on_the_page_goes_to_the_end_and_the_storefront_serves_it_with_every_field()
    {
        await ClearBannersAsync();
        var admin = await NewAdminBrowserAsync();
        var category = await SeedCategoryAsync();
        var code = await NewCouponAsync();
        var first = Unique("First");
        var second = Unique("Second");

        var firstResponse = await CreateAsync(admin, Form(first));
        Assert.Equal(HttpStatusCode.Redirect, firstResponse.StatusCode);
        Assert.Equal(Index, AdminBrowser.RedirectTarget(firstResponse));

        var response = await CreateAsync(
            admin,
            Form(
                second, titleAr: "الإشراقة الخالدة", subtitleEn: "Hydrating tints.", subtitleAr: "لمسات مرطبة",
                badgeEn: "NEW SEASON", badgeAr: "الموسم الجديد", ctaEn: "Explore", ctaAr: "اكتشفي",
                category: category, imageUrl: "/media/banners/summer.webp", coupon: code.ToLowerInvariant()));
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);

        var list = await admin.GetHtmlAsync(Index);
        Assert.Contains($"Banner &quot;{second}&quot; added at the end of the list.", list);
        Assert.Contains("الإشراقة الخالدة", Decoded(list));

        // The storefront reads what the page wrote, in the stored order (new banners go last).
        var publicBanners = await PublicBannersAsync();
        Assert.Equal(new[] { first, second }, publicBanners.Select(b => b["title"]!["en"]!.GetValue<string>()));
        var created = publicBanners[1];
        Assert.Equal("الإشراقة الخالدة", created["title"]!["ar"]!.GetValue<string>());
        Assert.Equal("Hydrating tints.", created["subtitle"]!["en"]!.GetValue<string>());
        Assert.Equal("لمسات مرطبة", created["subtitle"]!["ar"]!.GetValue<string>());
        Assert.Equal("NEW SEASON", created["badge"]!["en"]!.GetValue<string>());
        Assert.Equal("الموسم الجديد", created["badge"]!["ar"]!.GetValue<string>());
        Assert.Equal("Explore", created["ctaText"]!["en"]!.GetValue<string>());
        Assert.Equal("اكتشفي", created["ctaText"]!["ar"]!.GetValue<string>());
        Assert.Equal(category, created["ctaCategory"]!.GetValue<string>());
        Assert.Equal("/media/banners/summer.webp", created["imageUrl"]!.GetValue<string>());
        Assert.Equal(code, created["discountCode"]!.GetValue<string>());
        Assert.True(created["active"]!.GetValue<bool>());
        Assert.Equal("1,2", await StoredOrdersAsync());

        // The id is the server's: generated, in the style of the existing ones, and different for each banner.
        var ids = (await StoredIdsInOrderAsync()).Split(',');
        Assert.All(ids, id => Assert.Matches("^banner-[0-9a-f]{32}$", id));
        Assert.Equal(2, ids.Distinct().Count());
        Assert.Equal(ids[1], created["id"]!.GetValue<string>());
    }

    [Fact]
    public async Task Editing_changes_the_banner_in_place_and_keeps_its_id_and_its_position()
    {
        await ClearBannersAsync();
        var admin = await NewAdminBrowserAsync();
        var category = await SeedCategoryAsync();
        var code = await NewCouponAsync();
        var one = Unique("One");
        var target = Unique("Target");
        var three = Unique("Three");
        await AddAsync(admin, one);
        var id = await AddAsync(admin, target);
        await AddAsync(admin, three);

        var page = await admin.GetHtmlAsync($"/admin/banners/edit/{id}");
        Assert.Equal(target, AdminBrowser.FieldValue(page, "Title.En"));
        Assert.Equal("عنوان عربي", AdminBrowser.FieldValue(page, "Title.Ar"));
        Assert.Equal("https://example.com/banner.jpg", AdminBrowser.FieldValue(page, "ImageUrl"));

        var renamed = Unique("Renamed");
        var response = await EditAsync(
            admin, id,
            Form(renamed, titleAr: "اسم جديد", badgeEn: "HOT", badgeAr: "رائج", category: category,
                imageUrl: "https://example.com/other.jpg", coupon: code, active: false));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal(Index, AdminBrowser.RedirectTarget(response));
        Assert.Contains($"Banner &quot;{renamed}&quot; saved.", await admin.GetHtmlAsync(Index));

        // Same row, same place in the order, new content, and (being switched off) gone from the storefront.
        Assert.Equal(3, await BannerCountAsync());
        Assert.Equal(renamed, await ScalarAsync<string>("SELECT TitleEn FROM PromotionalBanners WHERE Id = @id", ("@id", id)));
        Assert.Equal("اسم جديد", await ScalarAsync<string>("SELECT TitleAr FROM PromotionalBanners WHERE Id = @id", ("@id", id)));
        Assert.Equal("HOT", await ScalarAsync<string>("SELECT BadgeEn FROM PromotionalBanners WHERE Id = @id", ("@id", id)));
        Assert.Equal(category, await ScalarAsync<string>("SELECT CtaCategory FROM PromotionalBanners WHERE Id = @id", ("@id", id)));
        Assert.Equal(code, await ScalarAsync<string>("SELECT DiscountCode FROM PromotionalBanners WHERE Id = @id", ("@id", id)));
        Assert.Equal(2, await ScalarAsync<int>("SELECT SortOrder FROM PromotionalBanners WHERE Id = @id", ("@id", id)));
        Assert.False(await ScalarAsync<bool>("SELECT Active FROM PromotionalBanners WHERE Id = @id", ("@id", id)));
        Assert.Equal(new[] { one, three }, await PublicTitlesAsync());

        // Switched back on from the form, it returns to its own place.
        await EditAsync(admin, id, Form(renamed, titleAr: "اسم جديد", active: true));
        Assert.Equal(new[] { one, renamed, three }, await PublicTitlesAsync());
        Assert.Null(await ScalarAsync<string?>("SELECT DiscountCode FROM PromotionalBanners WHERE Id = @id", ("@id", id)));
        Assert.Null(await ScalarAsync<string?>("SELECT CtaCategory FROM PromotionalBanners WHERE Id = @id", ("@id", id)));
    }

    [Fact]
    public async Task Wrong_values_are_shown_beside_their_fields_and_nothing_is_written()
    {
        await ClearBannersAsync();
        var admin = await NewAdminBrowserAsync();
        var untouched = Unique("Untouched");
        var id = await AddAsync(admin, untouched);

        var bad = Form(
            titleEn: "   ", titleAr: new string('ع', 201), subtitleEn: new string('s', 501), badgeAr: new string('b', 121),
            ctaEn: new string('c', 121), category: "no-such-category", imageUrl: "javascript:alert(1)");

        foreach (var response in new[]
                 {
                     await CreateAsync(admin, bad),
                     await EditAsync(admin, id, bad)
                 })
        {
            var html = await response.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("Enter the title in English", ErrorBeside("Title.En", html));
            Assert.Equal("The title in Arabic is at most 200 characters", ErrorBeside("Title.Ar", html));
            Assert.Equal("The subtitle in English is at most 500 characters", ErrorBeside("Subtitle.En", html));
            Assert.Equal("The badge in Arabic is at most 120 characters", ErrorBeside("Badge.Ar", html));
            Assert.Equal("The button text in English is at most 120 characters", ErrorBeside("CtaText.En", html));
            Assert.Equal("Choose one of the existing categories", ErrorBeside("CtaCategory", html));
            Assert.Equal("The image address must start with /media/ or https://", ErrorBeside("ImageUrl", html));

            // What was typed stays in the form.
            Assert.Equal("javascript:alert(1)", AdminBrowser.FieldValue(html, "ImageUrl"));
        }

        Assert.Equal(1, await BannerCountAsync());
        Assert.Equal(untouched, await ScalarAsync<string>("SELECT TitleEn FROM PromotionalBanners WHERE Id = @id", ("@id", id)));
        Assert.Equal("https://example.com/banner.jpg", await ScalarAsync<string>("SELECT ImageUrl FROM PromotionalBanners WHERE Id = @id", ("@id", id)));
    }

    [Fact]
    public async Task A_banner_needs_an_image_and_a_title_in_both_languages()
    {
        await ClearBannersAsync();
        var admin = await NewAdminBrowserAsync();

        var response = await CreateAsync(admin, Form(Unique("NoImage"), titleAr: "", imageUrl: ""));
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Enter the title in Arabic", ErrorBeside("Title.Ar", html));
        Assert.Equal("Add an image: upload a file or enter its address", ErrorBeside("ImageUrl", html));
        Assert.Equal(0, await BannerCountAsync());
    }

    [Fact]
    public async Task A_coupon_that_does_not_exist_is_refused_beside_the_coupon_field()
    {
        await ClearBannersAsync();
        var admin = await NewAdminBrowserAsync();
        var existing = Unique("Existing");
        var id = await AddAsync(admin, existing);
        var unknown = "NOSUCH" + Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();

        var created = await CreateAsync(admin, Form(Unique("Fresh"), coupon: unknown));
        var edited = await EditAsync(admin, id, Form(Unique("Changed"), coupon: unknown));

        foreach (var response in new[] { created, edited })
        {
            var html = await response.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("Discount code does not exist", ErrorBeside("DiscountCode", html));
            Assert.Contains($"value=\"{unknown}\"", html);
        }

        Assert.Equal(1, await BannerCountAsync());
        Assert.Equal(existing, await ScalarAsync<string>("SELECT TitleEn FROM PromotionalBanners WHERE Id = @id", ("@id", id)));
        Assert.Null(await ScalarAsync<string?>("SELECT DiscountCode FROM PromotionalBanners WHERE Id = @id", ("@id", id)));
    }

    [Fact]
    public async Task An_uploaded_picture_is_stored_and_served_and_a_refused_file_writes_nothing()
    {
        await ClearBannersAsync();
        var admin = await NewAdminBrowserAsync();
        var title = Unique("Upload");

        var created = await CreateAsync(
            admin,
            Form(title, imageUrl: "https://example.com/ignored.jpg"),
            new[] { new FormFilePart("ImageFile", "banner.png", "image/png", TinyPng) });

        Assert.Equal(HttpStatusCode.Redirect, created.StatusCode);
        var stored = await ScalarAsync<string>("SELECT ImageUrl FROM PromotionalBanners WHERE TitleEn = @t", ("@t", title));
        Assert.Matches("^/media/[0-9a-f]{32}\\.png$", stored);
        var served = await NewSession().Client.GetAsync(stored);
        Assert.Equal(HttpStatusCode.OK, served.StatusCode);
        Assert.Equal(TinyPng, await served.Content.ReadAsByteArrayAsync());
        Assert.Equal(stored, (await PublicBannersAsync()).Single()["imageUrl"]!.GetValue<string>());

        // Not a picture: PHP behind a .png name, and a real PNG declared as HTML.
        var id = await IdOfAsync(title);
        var refusals = new[]
        {
            new FormFilePart("ImageFile", "shell.png", "image/png", System.Text.Encoding.ASCII.GetBytes("<?php system($_GET['c']); ?>")),
            new FormFilePart("ImageFile", "page.png", "text/html", TinyPng)
        };
        foreach (var bad in refusals)
        {
            foreach (var response in new[]
                     {
                         await CreateAsync(admin, Form(Unique("Rejected")), new[] { bad }),
                         await EditAsync(admin, id, Form(Unique("Rejected")), new[] { bad })
                     })
            {
                var html = await response.Content.ReadAsStringAsync();
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                Assert.False(string.IsNullOrWhiteSpace(ErrorBeside("ImageFile", html)), "the refusal belongs beside the file field");
            }
        }

        Assert.Equal(1, await BannerCountAsync());
        Assert.Equal(title, await ScalarAsync<string>("SELECT TitleEn FROM PromotionalBanners WHERE Id = @id", ("@id", id)));
        Assert.Equal(stored, await ScalarAsync<string>("SELECT ImageUrl FROM PromotionalBanners WHERE Id = @id", ("@id", id)));
    }

    [Fact]
    public async Task A_picture_that_was_stored_before_another_field_failed_stays_in_the_form()
    {
        await ClearBannersAsync();
        var admin = await NewAdminBrowserAsync();

        var response = await CreateAsync(
            admin,
            Form(Unique("Late"), titleAr: "", imageUrl: ""),
            new[] { new FormFilePart("ImageFile", "banner.png", "image/png", TinyPng) });
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Enter the title in Arabic", ErrorBeside("Title.Ar", html));
        Assert.Matches("^/media/[0-9a-f]{32}\\.png$", AdminBrowser.FieldValue(html, "ImageUrl")!);
        Assert.Equal(string.Empty, ErrorBeside("ImageUrl", html));
        Assert.Equal(0, await BannerCountAsync());
    }

    [Fact]
    public async Task Deleting_removes_the_banner_from_the_storefront_and_closes_the_gap_in_the_order()
    {
        await ClearBannersAsync();
        var admin = await NewAdminBrowserAsync();
        var a = Unique("A");
        var b = Unique("B");
        var c = Unique("C");
        await AddAsync(admin, a);
        var middle = await AddAsync(admin, b);
        await AddAsync(admin, c);
        var survivors = await StoredIdsOfAsync(a, c);

        var index = await admin.GetHtmlAsync(Index);
        Assert.Matches($"<form[^>]*data-confirm=\"[^\"]*{b}[^\"]*\"[^>]*action=\"/admin/banners/delete/{middle}\"", index);

        var response = await ActAsync(admin, "delete", middle);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal(Index, AdminBrowser.RedirectTarget(response));
        Assert.Contains($"Banner &quot;{b}&quot; deleted.", await admin.GetHtmlAsync(Index));
        Assert.Equal(new[] { a, c }, await PublicTitlesAsync());
        Assert.Equal(0, await ScalarAsync<int>("SELECT COUNT(*) FROM PromotionalBanners WHERE Id = @id", ("@id", middle)));
        Assert.Equal(survivors, await StoredIdsInOrderAsync());
        Assert.Equal("1,2", await StoredOrdersAsync());

        // Deleting the last remaining ones leaves an empty list the page can still show.
        await ActAsync(admin, "delete", await IdOfAsync(a));
        await ActAsync(admin, "delete", await IdOfAsync(c));
        Assert.Empty(await PublicBannersAsync());
        Assert.Contains("data-empty=\"banners\"", await admin.GetHtmlAsync(Index));
    }

    [Fact]
    public async Task Moving_swaps_neighbours_and_the_order_stays_contiguous_in_the_database_and_on_the_storefront()
    {
        await ClearBannersAsync();
        var admin = await NewAdminBrowserAsync();
        var a = Unique("A");
        var b = Unique("B");
        var c = Unique("C");
        await AddAsync(admin, a);
        await AddAsync(admin, b);
        var idC = await AddAsync(admin, c);

        var up = await ActAsync(admin, "moveup", idC);

        Assert.Equal(HttpStatusCode.Redirect, up.StatusCode);
        Assert.Equal(Index, AdminBrowser.RedirectTarget(up));
        Assert.Contains($"Banner &quot;{c}&quot; moved up.", await admin.GetHtmlAsync(Index));
        Assert.Equal(new[] { a, c, b }, await PublicTitlesAsync());
        Assert.Equal(await StoredIdsOfAsync(a, c, b), await StoredIdsInOrderAsync());
        Assert.Equal("1,2,3", await StoredOrdersAsync());

        await ActAsync(admin, "movedown", await IdOfAsync(a));
        Assert.Equal(new[] { c, a, b }, await PublicTitlesAsync());
        Assert.Equal("1,2,3", await StoredOrdersAsync());

        // The list shows the same order, numbered.
        var list = await admin.GetHtmlAsync(Index);
        Assert.True(list.IndexOf($"data-title-en>{c}<", StringComparison.Ordinal) < list.IndexOf($"data-title-en>{a}<", StringComparison.Ordinal));
        Assert.True(list.IndexOf($"data-title-en>{a}<", StringComparison.Ordinal) < list.IndexOf($"data-title-en>{b}<", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Moving_the_first_up_or_the_last_down_changes_nothing_and_says_so()
    {
        await ClearBannersAsync();
        var admin = await NewAdminBrowserAsync();
        var a = Unique("A");
        var b = Unique("B");
        var idA = await AddAsync(admin, a);
        var idB = await AddAsync(admin, b);
        var before = await StoredIdsInOrderAsync();

        var first = await ActAsync(admin, "moveup", idA);
        Assert.Equal(HttpStatusCode.Redirect, first.StatusCode);
        Assert.Contains($"Banner &quot;{a}&quot; is already first; nothing changed.", await admin.GetHtmlAsync(Index));

        var last = await ActAsync(admin, "movedown", idB);
        Assert.Equal(HttpStatusCode.Redirect, last.StatusCode);
        Assert.Contains($"Banner &quot;{b}&quot; is already last; nothing changed.", await admin.GetHtmlAsync(Index));

        Assert.Equal(before, await StoredIdsInOrderAsync());
        Assert.Equal("1,2", await StoredOrdersAsync());
        Assert.Equal(new[] { a, b }, await PublicTitlesAsync());
    }

    [Fact]
    public async Task Switching_a_banner_off_hides_it_from_the_storefront_without_moving_it_and_on_brings_it_back()
    {
        await ClearBannersAsync();
        var admin = await NewAdminBrowserAsync();
        var a = Unique("A");
        var b = Unique("B");
        var c = Unique("C");
        await AddAsync(admin, a);
        var idB = await AddAsync(admin, b);
        await AddAsync(admin, c);

        var off = await ActAsync(admin, "deactivate", idB);

        Assert.Equal(HttpStatusCode.Redirect, off.StatusCode);
        Assert.Contains($"Banner &quot;{b}&quot; switched off.", await admin.GetHtmlAsync(Index));
        Assert.Equal(new[] { a, c }, await PublicTitlesAsync());
        Assert.False(await ScalarAsync<bool>("SELECT Active FROM PromotionalBanners WHERE Id = @id", ("@id", idB)));
        Assert.Equal("1,2,3", await StoredOrdersAsync());
        var list = await admin.GetHtmlAsync(Index);
        Assert.Matches($"data-banner=\"{idB}\"[^>]*data-active=\"false\"", list);
        Assert.Contains("2 of 3 shown on the storefront.", list);

        // An inactive banner is still listed, and still takes part in moving.
        await ActAsync(admin, "moveup", idB);
        Assert.Equal(await StoredIdsOfAsync(b, a, c), await StoredIdsInOrderAsync());

        await ActAsync(admin, "activate", idB);
        Assert.Equal(new[] { b, a, c }, await PublicTitlesAsync());
        Assert.True(await ScalarAsync<bool>("SELECT Active FROM PromotionalBanners WHERE Id = @id", ("@id", idB)));
    }

    [Fact]
    public async Task Gaps_left_by_other_writers_are_closed_by_the_next_change()
    {
        await ClearBannersAsync();
        var admin = await NewAdminBrowserAsync();
        foreach (var (id, order) in new[] { ("banner-gap-a", 10), ("banner-gap-b", 20), ("banner-gap-c", 50) })
        {
            await ExecuteSqlAsync(
                """
                INSERT INTO PromotionalBanners (Id, TitleEn, TitleAr, SubtitleEn, SubtitleAr, BadgeEn, BadgeAr, CtaTextEn, CtaTextAr, ImageUrl, Active, SortOrder)
                VALUES (@id, @id, N'عنوان', N'', N'', N'', N'', N'', N'', N'https://example.com/g.jpg', 1, @order)
                """,
                ("@id", id), ("@order", order));
        }

        var added = Unique("Added");
        await AddAsync(admin, added);

        Assert.Equal("banner-gap-a,banner-gap-b,banner-gap-c," + await IdOfAsync(added), await StoredIdsInOrderAsync());
        Assert.Equal("1,2,3,4", await StoredOrdersAsync());

        await ActAsync(admin, "delete", "banner-gap-a");
        Assert.Equal("1,2,3", await StoredOrdersAsync());
    }

    [Fact]
    public async Task The_list_shows_the_state_of_each_linked_coupon()
    {
        await ClearBannersAsync();
        var admin = await NewAdminBrowserAsync();
        var live = await NewCouponAsync();
        var expired = await NewCouponAsync();
        var off = await NewCouponAsync();
        var gone = await NewCouponAsync();
        await ExecuteSqlAsync("UPDATE DiscountCodes SET ExpiryDateUtc = DATEADD(day, -2, SYSUTCDATETIME()) WHERE Code = @c", ("@c", expired));
        await ExecuteSqlAsync("UPDATE DiscountCodes SET IsActive = 0 WHERE Code = @c", ("@c", off));

        var ids = new Dictionary<string, string>();
        foreach (var code in new[] { live, expired, off, gone })
        {
            ids[code] = await AddAsync(admin, Unique("Linked"), coupon: code);
        }

        var none = await AddAsync(admin, Unique("Plain"));
        await ExecuteSqlAsync("DELETE FROM DiscountCodes WHERE Code = @c", ("@c", gone));

        var list = await admin.GetHtmlAsync(Index);

        Assert.Matches($"data-banner=\"{ids[live]}\".*?data-coupon-state=\"Live\">Live<", list.ReplaceLineEndings(" "));
        Assert.Matches($"data-banner=\"{ids[expired]}\".*?data-coupon-state=\"Expired\">Expired<", list.ReplaceLineEndings(" "));
        Assert.Matches($"data-banner=\"{ids[off]}\".*?data-coupon-state=\"Inactive\">Switched off<", list.ReplaceLineEndings(" "));
        Assert.Matches($"data-banner=\"{ids[gone]}\".*?data-coupon-state=\"Missing\">Does not exist<", list.ReplaceLineEndings(" "));
        var plainRow = Regex.Match(list.ReplaceLineEndings(" "), $"data-banner=\"{none}\".*?</tr>").Value;
        Assert.DoesNotContain("data-coupon", plainRow);

        // Editing a banner whose coupon has gone cannot silently drop it, and cannot save it either.
        var edit = await admin.GetHtmlAsync($"/admin/banners/edit/{ids[gone]}");
        Assert.Contains($"{gone} (does not exist)", edit);
        var save = await EditAsync(admin, ids[gone], Form("Still linked", coupon: gone));
        Assert.Equal("Discount code does not exist", ErrorBeside("DiscountCode", await save.Content.ReadAsStringAsync()));
    }

    [Fact]
    public async Task The_form_offers_the_existing_categories_and_coupons()
    {
        await ClearBannersAsync();
        var admin = await NewAdminBrowserAsync();
        var category = await SeedCategoryAsync();
        var code = await NewCouponAsync();

        var html = await admin.GetHtmlAsync("/admin/banners/create");

        Assert.Contains($"<option value=\"{category}\">Category {category} ({category})</option>", Decoded(html));
        Assert.Contains($"<option value=\"{code}\">{code} (live)</option>", html);
        Assert.Contains("<option value=\"\">No coupon</option>", html);
        Assert.Contains("data-image-preview=\"#banner-preview\"", html);
    }

    [Fact]
    public async Task Only_a_post_changes_a_banner()
    {
        await ClearBannersAsync();
        var admin = await NewAdminBrowserAsync();
        var a = Unique("A");
        var b = Unique("B");
        var idA = await AddAsync(admin, a);
        await AddAsync(admin, b);
        var before = await StoredIdsInOrderAsync();

        // A link, an image tag or a prefetch can issue a GET from any page.
        foreach (var action in new[] { "delete", "moveup", "movedown", "activate", "deactivate" })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/admin/banners/{action}/{idA}")).StatusCode);
        }

        Assert.Equal(before, await StoredIdsInOrderAsync());
        Assert.True(await ScalarAsync<bool>("SELECT Active FROM PromotionalBanners WHERE Id = @id", ("@id", idA)));

        // And a post that does not carry the page's antiforgery token is refused.
        var forged = await admin.Client.PostAsync(
            $"/admin/banners/delete/{idA}", new FormUrlEncodedContent(new Dictionary<string, string>()));
        Assert.Equal(HttpStatusCode.BadRequest, forged.StatusCode);
        var forgedCreate = await admin.Client.PostAsync(
            "/admin/banners/create", new FormUrlEncodedContent(Form(Unique("Forged"))));
        Assert.Equal(HttpStatusCode.BadRequest, forgedCreate.StatusCode);
        Assert.Equal(2, await BannerCountAsync());
        Assert.Equal(before, await StoredIdsInOrderAsync());
    }

    [Fact]
    public async Task An_unknown_banner_is_a_404_page_for_every_action()
    {
        await ClearBannersAsync();
        var admin = await NewAdminBrowserAsync();
        var existing = Unique("Existing");
        await AddAsync(admin, existing);
        const string missing = "banner-no-such-banner";

        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/admin/banners/edit/{missing}")).StatusCode);
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await admin.PostFormAsync("/admin/banners/edit/banner-missing-too", Form(Unique("X")), tokenPage: "/admin/banners/create")).StatusCode);
        foreach (var action in new[] { "delete", "moveup", "movedown", "activate", "deactivate" })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await ActAsync(admin, action, missing)).StatusCode);
        }

        // A picture sent for a banner that does not exist is not stored.
        var before = Directory.Exists(Fixture.UploadRoot) ? Directory.GetFiles(Fixture.UploadRoot, "*", SearchOption.AllDirectories).Length : 0;
        var upload = await admin.PostFormAsync(
            $"/admin/banners/edit/{missing}", Form(Unique("X")), tokenPage: "/admin/banners/create",
            files: new[] { new FormFilePart("ImageFile", "banner.png", "image/png", TinyPng) });
        Assert.Equal(HttpStatusCode.NotFound, upload.StatusCode);
        var after = Directory.Exists(Fixture.UploadRoot) ? Directory.GetFiles(Fixture.UploadRoot, "*", SearchOption.AllDirectories).Length : 0;
        Assert.Equal(before, after);

        Assert.Equal(1, await BannerCountAsync());
        Assert.Equal(new[] { existing }, await PublicTitlesAsync());
    }

    [Fact]
    public async Task The_pages_are_free_of_inline_script_and_external_code()
    {
        await ClearBannersAsync();
        var admin = await NewAdminBrowserAsync();
        var code = await NewCouponAsync();
        var id = await AddAsync(admin, Unique("Csp"), coupon: code);

        foreach (var path in new[] { Index, "/admin/banners/create", $"/admin/banners/edit/{id}" })
        {
            HtmlAssert.CspClean(await admin.GetHtmlAsync(path), path);
        }

        // Also when a validation error re-renders the form.
        var invalid = await CreateAsync(admin, Form("", imageUrl: ""));
        HtmlAssert.CspClean(await invalid.Content.ReadAsStringAsync(), "invalid create");
    }
}
