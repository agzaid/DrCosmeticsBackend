using System.Net;
using System.Text.Json.Nodes;
using LumaBeauty.Domain.Catalog;

namespace LumaBeauty.IntegrationTests;

/// <summary>
/// A-01 / C-6: the storefront boot data (categories, brands, banners) and the archived-product rule across every
/// public list, search and filter versus the admin list.
/// </summary>
public sealed class CatalogReferenceDataTests : CatalogTestBase
{
    private const string List = "/api/v1/products?";

    public CatalogReferenceDataTests(LumaBeautyApiFixture fixture) : base(fixture)
    {
    }

    [Fact]
    public async Task Categories_are_returned_in_display_order_with_bilingual_names()
    {
        var body = await GetJsonOkAsync(NewSession(), "/api/v1/categories");

        var categories = body["categories"]!.AsArray();

        // The slug is the storefront's handle on a category; the id beside it is a minted key no link carries.
        Assert.Equal(
            new[] { "makeup", "skincare", "haircare", "fragrance", "tools" },
            categories.Select(c => c!["slug"]!.GetValue<string>()));
        Assert.All(categories, c => Assert.StartsWith("cat-", c!["id"]!.GetValue<string>()));

        var makeup = categories[0]!;
        Assert.Equal("Makeup", makeup["name"]!["en"]!.GetValue<string>());
        Assert.Equal("مكياج", makeup["name"]!["ar"]!.GetValue<string>());
        Assert.Equal("Sparkles", makeup["iconName"]!.GetValue<string>());
    }

    [Fact]
    public async Task Brands_are_listed_by_name_and_the_slug_resolves_to_the_display_name()
    {
        var body = await GetJsonOkAsync(NewSession(), "/api/v1/brands");

        var brands = body["brands"]!.AsArray().Select(b => b!).ToList();
        var names = brands.Select(b => b["name"]!.GetValue<string>()).ToList();

        Assert.Equal(7, brands.Count);
        Assert.Equal(names.OrderBy(n => n, StringComparer.OrdinalIgnoreCase), names);
        Assert.Equal(names.Count, names.Distinct(StringComparer.OrdinalIgnoreCase).Count());

        var signature = brands.Single(b => b["slug"]!.GetValue<string>() == "luma-signature");
        Assert.Equal("Luma Signature", signature["name"]!.GetValue<string>());
        Assert.All(brands, b => Assert.StartsWith("brand-", b["id"]!.GetValue<string>()));
    }

    private static object BannerPayload(JsonNode existing, int order, bool active) => new
    {
        id = existing["id"]!.GetValue<string>(),
        title = existing["title"],
        subtitle = existing["subtitle"],
        badge = existing["badge"],
        ctaText = existing["ctaText"],
        ctaCategory = existing["ctaCategory"]?.GetValue<string>(),
        imageUrl = existing["imageUrl"]!.GetValue<string>(),
        discountCode = existing["discountCode"]?.GetValue<string>(),
        active,
        order
    };

    private static string[] BannerIds(JsonNode body) =>
        body["banners"]!.AsArray().Select(b => b!["id"]!.GetValue<string>()).ToArray();

    [Fact]
    public async Task Public_banners_follow_order_and_hide_deactivated_banners_while_admin_still_lists_them()
    {
        var (admin, _) = await NewLoggedInSessionAsync(admin: true);

        var current = (await GetJsonOkAsync(admin, "/api/v1/admin/banners"))["banners"]!.AsArray();
        var banner1 = current.Single(b => b!["id"]!.GetValue<string>() == "banner-1")!;
        var banner2 = current.Single(b => b!["id"]!.GetValue<string>() == "banner-2")!;

        // Order values are deliberately the reverse of the seeded order (banner-1 was 1, banner-2 was 2).
        await admin.RefreshCsrfAsync();
        var reorder = await admin.SendAsync(
            HttpMethod.Put,
            "/api/v1/admin/banners",
            new { banners = new[] { BannerPayload(banner1, order: 9, active: true), BannerPayload(banner2, order: 3, active: true) } });
        Assert.Equal(HttpStatusCode.OK, reorder.StatusCode);

        var publicBody = await GetJsonOkAsync(NewSession(), "/api/v1/banners");
        Assert.Equal(new[] { "banner-2", "banner-1" }, BannerIds(publicBody));
        Assert.Equal(new[] { 3, 9 }, publicBody["banners"]!.AsArray().Select(b => b!["order"]!.GetValue<int>()));

        // Deactivate banner-2: gone from the storefront, still editable in the admin list.
        var deactivate = await admin.SendAsync(
            HttpMethod.Put,
            "/api/v1/admin/banners",
            new { banners = new[] { BannerPayload(banner1, order: 9, active: true), BannerPayload(banner2, order: 3, active: false) } });
        Assert.Equal(HttpStatusCode.OK, deactivate.StatusCode);

        var afterPublic = await GetJsonOkAsync(NewSession(), "/api/v1/banners");
        Assert.Equal(new[] { "banner-1" }, BannerIds(afterPublic));
        Assert.All(afterPublic["banners"]!.AsArray(), b => Assert.True(b!["active"]!.GetValue<bool>()));

        var adminBanners = (await GetJsonOkAsync(admin, "/api/v1/admin/banners"))["banners"]!.AsArray();
        var ids = adminBanners.Select(b => b!["id"]!.GetValue<string>()).ToList();
        Assert.True(ids.IndexOf("banner-2") >= 0 && ids.IndexOf("banner-2") < ids.IndexOf("banner-1"));
        Assert.False(adminBanners.Single(b => b!["id"]!.GetValue<string>() == "banner-2")!["active"]!.GetValue<bool>());
    }

    [Fact]
    public async Task Newly_added_banners_are_stored_bilingually_ordered_and_hidden_when_inactive()
    {
        var (admin, _) = await NewLoggedInSessionAsync(admin: true);
        var suffix = Guid.NewGuid().ToString("N")[..8];

        var current = (await GetJsonOkAsync(admin, "/api/v1/admin/banners"))["banners"]!.AsArray();
        var banner1 = current.Single(b => b!["id"]!.GetValue<string>() == "banner-1")!;
        var banner2 = current.Single(b => b!["id"]!.GetValue<string>() == "banner-2")!;

        var emptyText = new { en = string.Empty, ar = string.Empty };
        object New(string id, string titleEn, string titleAr, int order, bool active) => new
        {
            id,
            title = new { en = titleEn, ar = titleAr },
            subtitle = emptyText,
            badge = emptyText,
            ctaText = emptyText,
            ctaCategory = (string?)null,
            imageUrl = "https://example.com/banner.jpg",
            discountCode = (string?)null,
            active,
            order
        };

        // Order values are deliberately not the insertion order, and one banner is inactive.
        var payload = new object[]
        {
            BannerPayload(banner1, order: 50, active: true),
            BannerPayload(banner2, order: 30, active: true),
            New($"banner-a-{suffix}", "Eid sale", "عروض العيد", order: 40, active: true),
            New($"banner-b-{suffix}", "Hidden promo", "عرض مخفي", order: 10, active: false)
        };

        await admin.RefreshCsrfAsync();
        var save = await admin.SendAsync(HttpMethod.Put, "/api/v1/admin/banners", new { banners = payload });
        Assert.Equal(HttpStatusCode.OK, save.StatusCode);

        var publicBanners = (await GetJsonOkAsync(NewSession(), "/api/v1/banners"))["banners"]!.AsArray();
        Assert.Equal(
            new[] { "banner-2", $"banner-a-{suffix}", "banner-1" },
            publicBanners.Select(b => b!["id"]!.GetValue<string>()));
        Assert.All(publicBanners, b => Assert.True(b!["active"]!.GetValue<bool>()));
        Assert.Equal(new[] { 30, 40, 50 }, publicBanners.Select(b => b!["order"]!.GetValue<int>()));

        var eid = publicBanners.Single(b => b!["id"]!.GetValue<string>() == $"banner-a-{suffix}")!;
        Assert.Equal("Eid sale", eid["title"]!["en"]!.GetValue<string>());
        Assert.Equal("عروض العيد", eid["title"]!["ar"]!.GetValue<string>());

        var adminBanners = (await GetJsonOkAsync(admin, "/api/v1/admin/banners"))["banners"]!.AsArray();
        Assert.Equal(
            new[] { $"banner-b-{suffix}", "banner-2", $"banner-a-{suffix}", "banner-1" },
            adminBanners.Select(b => b!["id"]!.GetValue<string>()));
        Assert.False(adminBanners[0]!["active"]!.GetValue<bool>());
    }

    [Fact]
    public async Task Archived_products_never_appear_in_any_public_list_search_or_filter()
    {
        var token = "Archivetoken" + Guid.NewGuid().ToString("N")[..8];
        var publishedId = "ref-live-" + token.ToLowerInvariant();
        var archivedId = "ref-gone-" + token.ToLowerInvariant();

        await AddProductsAsync(new[]
        {
            new ProductSpec
            {
                Id = publishedId, NameEn = $"{token} live", CategorySlug = "tools", BrandSlug = "silk-artisans",
                SubCategory = token, Price = 120m
            },
            new ProductSpec
            {
                Id = archivedId, NameEn = $"{token} gone", CategorySlug = "tools", BrandSlug = "silk-artisans",
                SubCategory = token, Price = 120m, Status = ProductStatus.Archived,
                IsFeatured = true, IsBestSeller = true, CreatedAtUtc = new DateTime(2099, 1, 1, 0, 0, 0, DateTimeKind.Utc)
            }
        });
        var session = NewSession();

        // Every ordering, every page size: the archived row is never on any page, and totals add up without it.
        foreach (var sort in new[] { "featured", "priceAsc", "priceDesc", "newest", "bestSellers" })
        {
            var all = IdsOf(await AllProductsAsync(session, List + $"sort={sort}", 7));
            Assert.Contains(publishedId, all);
            Assert.DoesNotContain(archivedId, all);
            Assert.Equal(await ScalarAsync<int>("SELECT COUNT(*) FROM Products WHERE Status = 'Published'"), all.Length);
        }

        // Search (name and subcategory), category, brand, id lookup and stock filter.
        foreach (var query in new[]
        {
            $"search={token}", "search=gone", "category=tools", "brand=silk-artisans", $"ids={archivedId}", "inStock=true"
        })
        {
            var ids = IdsOf(await AllProductsAsync(session, List + query, 60));
            Assert.DoesNotContain(archivedId, ids);
        }

        var searched = await GetJsonOkAsync(session, List + $"search={token}");
        Assert.Equal(new[] { publishedId }, IdsOf(searched));
        Assert.Equal(1, searched["total"]!.GetValue<int>());

        var detail = await session.Client.GetAsync($"/api/v1/products/{archivedId}");
        Assert.Equal(HttpStatusCode.NotFound, detail.StatusCode);
        Assert.Equal("NotFound", (await ApiSession.ReadJsonAsync(detail))["errorCode"]!.GetValue<string>());

        // The admin list still carries it, flagged as archived, and can filter by status.
        var (admin, _) = await NewLoggedInSessionAsync(admin: true);
        var adminSearch = await GetJsonOkAsync(admin, $"/api/v1/admin/products?search={token}");
        Assert.Equal(
            new[] { archivedId, publishedId }.OrderBy(id => id, StringComparer.Ordinal),
            IdsOf(adminSearch).OrderBy(id => id, StringComparer.Ordinal));
        Assert.Equal(
            "archived",
            adminSearch["products"]!.AsArray().Single(p => p!["id"]!.GetValue<string>() == archivedId)!["status"]!.GetValue<string>());

        Assert.Equal(new[] { archivedId }, IdsOf(await GetJsonOkAsync(admin, $"/api/v1/admin/products?search={token}&status=archived")));
        Assert.Equal(new[] { publishedId }, IdsOf(await GetJsonOkAsync(admin, $"/api/v1/admin/products?search={token}&status=published")));
    }

    [Fact]
    public async Task Archiving_through_the_admin_api_removes_the_product_from_public_lists_but_not_the_admin_list()
    {
        var token = "Archflow" + Guid.NewGuid().ToString("N")[..8];
        var (admin, created) = await CreateProductViaAdminAsync(
            null,
            $"{token} lipstick",
            "أحمر شفاه للأرشفة",
            new[] { VariantPayload("REF-" + token.ToUpperInvariant(), 210m, 4) });
        var id = created["id"]!.GetValue<string>();
        var session = NewSession();

        Assert.Equal(new[] { id }, IdsOf(await GetJsonOkAsync(session, List + $"search={token}")));
        Assert.Equal(HttpStatusCode.OK, (await session.Client.GetAsync($"/api/v1/products/{id}")).StatusCode);

        await admin.RefreshCsrfAsync();
        var archive = await admin.SendAsync(HttpMethod.Delete, $"/api/v1/admin/products/{id}");
        Assert.Equal(HttpStatusCode.OK, archive.StatusCode);
        Assert.Equal("archived", (await ApiSession.ReadJsonAsync(archive))["product"]!["status"]!.GetValue<string>());

        var publicSearch = await GetJsonOkAsync(session, List + $"search={token}");
        Assert.Equal(0, publicSearch["total"]!.GetValue<int>());
        Assert.Empty(IdsOf(publicSearch));
        Assert.DoesNotContain(id, IdsOf(await AllProductsAsync(session, List + "sort=newest", 60)));
        Assert.Equal(HttpStatusCode.NotFound, (await session.Client.GetAsync($"/api/v1/products/{id}")).StatusCode);

        var adminList = await GetJsonOkAsync(admin, $"/api/v1/admin/products?search={token}");
        Assert.Equal(new[] { id }, IdsOf(adminList));
        var row = adminList["products"]![0]!;
        Assert.Equal("archived", row["status"]!.GetValue<string>());
        Assert.Equal(1, row["variants"]!.AsArray().Count);
        Assert.Equal(4, row["variants"]![0]!["stock"]!.GetValue<int>());
    }

    [Fact]
    public async Task Public_list_never_accepts_a_status_override()
    {
        var archivedId = "ref-status-" + Guid.NewGuid().ToString("N")[..8];
        await AddProductsAsync(new[]
        {
            new ProductSpec { Id = archivedId, NameEn = "Status override probe", Status = ProductStatus.Archived }
        });

        var ids = IdsOf(await AllProductsAsync(NewSession(), List + "status=all", 60));

        Assert.DoesNotContain(archivedId, ids);
        var archivedOnly = await GetJsonOkAsync(NewSession(), List + "status=archived");
        Assert.DoesNotContain(archivedId, IdsOf(archivedOnly));
    }
}
