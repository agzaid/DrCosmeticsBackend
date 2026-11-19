using System.Net;
using System.Text.Json.Nodes;
using LumaBeauty.Domain.Catalog;
using LumaBeauty.Domain.Common;
using LumaBeauty.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LumaBeauty.IntegrationTests;

public sealed class CatalogIntegrationTests : CatalogTestBase
{
    private const int BulkCount = 61;

    public CatalogIntegrationTests(LumaBeautyApiFixture fixture) : base(fixture)
    {
    }

    private async Task EnsureBulkProductsAsync()
    {
        using var scope = Fixture.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        if (await dbContext.Products.AnyAsync(product => product.Id == "test-prod-000"))
        {
            return;
        }

        var now = DateTime.UtcNow;
        var brandId = await dbContext.Brands.Where(brand => brand.Slug == "luma-signature").Select(brand => brand.Id).SingleAsync();
        var categoryId = await dbContext.Categories.Where(category => category.Slug == "makeup").Select(category => category.Id).SingleAsync();

        for (var index = 0; index < BulkCount; index++)
        {
            var id = $"test-prod-{index:D3}";
            var name = index == BulkCount - 1 ? "Zebra Exclusive Item" : $"Bulk Test Product {index:D2}";

            // Indices 40..44 deliberately share one price so sorting must fall back to the Id tie-break.
            var price = index is >= 40 and <= 44 ? 140m : 100m + index;

            var product = new Product
            {
                Id = id,
                Name = LocalizedText.Create(name, $"منتج اختباري {index}"),
                BrandId = brandId,
                CategoryId = categoryId,
                Description = LocalizedText.Create("Bulk fixture product", "منتج اختباري"),
                Ingredients = LocalizedText.Create("Test", "اختبار"),
                HowToUse = LocalizedText.Create("Test", "اختبار"),
                Price = price,
                Rating = 4m,
                ReviewsCount = 0,
                Status = ProductStatus.Published,
                CreatedAtUtc = now.AddMinutes(-index),
                UpdatedAtUtc = now
            };

            product.Variants.Add(new ProductVariant
            {
                Id = $"test-var-{index:D3}",
                ProductId = id,
                Sku = $"TEST-SKU-{index:D3}",
                Price = price,
                Stock = 10,
                IsActive = true,
                CreatedAtUtc = product.CreatedAtUtc,
                UpdatedAtUtc = now
            });

            dbContext.Products.Add(product);
        }

        await dbContext.SaveChangesAsync();
    }

    [Fact]
    public async Task Paging_covers_the_complete_catalog()
    {
        await EnsureBulkProductsAsync();
        var session = NewSession();

        var first = await session.Client.GetAsync("/api/v1/products?page=1&pageSize=24");
        var firstBody = await ApiSession.ReadJsonAsync(first);

        var total = firstBody["total"]!.GetValue<int>();
        Assert.Equal(22 + BulkCount, total);
        Assert.Equal(4, firstBody["totalPages"]!.GetValue<int>());
        Assert.Equal(24, firstBody["products"]!.AsArray().Count);

        var last = await session.Client.GetAsync("/api/v1/products?page=4&pageSize=24");
        var lastBody = await ApiSession.ReadJsonAsync(last);
        Assert.Equal(total - 72, lastBody["products"]!.AsArray().Count);
    }

    [Fact]
    public async Task Search_finds_a_product_that_is_not_on_the_first_page()
    {
        await EnsureBulkProductsAsync();
        var session = NewSession();

        // Precondition: without the search term the product is not reachable from page 1 of the default listing.
        Assert.True(
            await PageOfAsync(session, "/api/v1/products?sort=featured", "test-prod-060", 24) > 1,
            "the fixture product must sit beyond page 1 of the unfiltered listing");

        foreach (var term in new[] { "Zebra", "zebra", "ZEBRA exclusive" })
        {
            var body = await GetJsonOkAsync(session, $"/api/v1/products?search={Uri.EscapeDataString(term)}&pageSize=24");

            Assert.Equal(1, body["total"]!.GetValue<int>());
            Assert.Equal(new[] { "test-prod-060" }, IdsOf(body));
        }
    }

    [Fact]
    public async Task Sorting_is_stable_across_pages()
    {
        await EnsureBulkProductsAsync();
        var session = NewSession();
        const string path = "/api/v1/products?sort=priceAsc";

        // Pages of 60 (2 pages), 24 (4 pages) and 3 (28 pages, so page boundaries cut through the price-tie group).
        var reference = await AllProductsAsync(session, path, 60);
        var referenceIds = IdsOf(reference);

        Assert.Equal(22 + BulkCount, referenceIds.Length);
        Assert.Equal(referenceIds.Length, referenceIds.Distinct(StringComparer.Ordinal).Count());

        // Ascending by the cheapest active variant across all pages, not just within a page.
        var prices = reference.Select(SortPriceOf).ToList();
        Assert.Equal(prices.OrderBy(price => price), prices);
        Assert.True(prices[0] < prices[^1]);

        // Equal prices fall back to Id ASC (test-prod-040 .. 044 all cost 140).
        var tied = IdsOf(reference.Where(product =>
            SortPriceOf(product) == 140m && product["id"]!.GetValue<string>().StartsWith("test-prod-", StringComparison.Ordinal)));
        Assert.Equal(Enumerable.Range(40, 5).Select(i => $"test-prod-{i:D3}"), tied);

        foreach (var pageSize in new[] { 24, 3 })
        {
            Assert.Equal(referenceIds, IdsOf(await AllProductsAsync(session, path, pageSize)));
        }

        // The same request twice returns the identical page, and it is the matching slice of the full order.
        var first = await GetJsonOkAsync(session, path + "&page=2&pageSize=24");
        var again = await GetJsonOkAsync(session, path + "&page=2&pageSize=24");
        Assert.Equal(IdsOf(first), IdsOf(again));
        Assert.Equal(referenceIds.Skip(24).Take(24), IdsOf(first));
    }

    [Fact]
    public async Task Invalid_page_size_is_rejected()
    {
        var session = NewSession();

        var response = await session.Client.GetAsync("/api/v1/products?pageSize=100");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await ApiSession.ReadJsonAsync(response);
        Assert.Equal("InvalidPaging", body["errorCode"]!.GetValue<string>());
    }

    [Fact]
    public async Task Archived_products_are_hidden_publicly_but_visible_to_admin()
    {
        await EnsureBulkProductsAsync();
        var (admin, created) = await CreateProductViaAdminAsync(
            null,
            "Archive Candidate",
            "منتج للأرشفة",
            new[] { VariantPayload("ARCHIVE-TEST-1") });
        var productId = created["id"]!.GetValue<string>();
        var session = NewSession();

        // While published it is in the public list and search, and it is counted in the total.
        var publicTotal = (await GetJsonOkAsync(session, "/api/v1/products?pageSize=1"))["total"]!.GetValue<int>();
        Assert.Equal(22 + BulkCount + 1, publicTotal);
        Assert.Contains(productId, IdsOf(await GetJsonOkAsync(session, "/api/v1/products?search=Archive%20Candidate")));

        await admin.RefreshCsrfAsync();
        var archive = await admin.SendAsync(HttpMethod.Delete, $"/api/v1/admin/products/{productId}");
        Assert.Equal(HttpStatusCode.OK, archive.StatusCode);

        // Public: by id 404, absent from search, absent from every page of the list, total back to the original.
        var publicRead = await session.Client.GetAsync($"/api/v1/products/{productId}");
        Assert.Equal(HttpStatusCode.NotFound, publicRead.StatusCode);
        Assert.Equal(0, (await GetJsonOkAsync(session, "/api/v1/products?search=Archive%20Candidate"))["total"]!.GetValue<int>());
        Assert.DoesNotContain(productId, IdsOf(await AllProductsAsync(session, "/api/v1/products?sort=newest", 24)));
        Assert.Equal(22 + BulkCount, (await GetJsonOkAsync(session, "/api/v1/products?pageSize=1"))["total"]!.GetValue<int>());

        // Admin: by id 200 with status archived, and present in the admin list (default, all and archived views).
        var adminRead = await admin.Client.GetAsync($"/api/v1/admin/products/{productId}");
        Assert.Equal(HttpStatusCode.OK, adminRead.StatusCode);
        var adminBody = await ApiSession.ReadJsonAsync(adminRead);
        Assert.Equal("archived", adminBody["product"]!["status"]!.GetValue<string>());

        foreach (var view in new[] { string.Empty, "&status=all", "&status=archived" })
        {
            var adminList = await GetJsonOkAsync(admin, "/api/v1/admin/products?search=Archive%20Candidate" + view);
            Assert.Equal(new[] { productId }, IdsOf(adminList));
            Assert.Equal("archived", adminList["products"]![0]!["status"]!.GetValue<string>());
        }

        Assert.Empty(IdsOf(await GetJsonOkAsync(admin, "/api/v1/admin/products?search=Archive%20Candidate&status=published")));
        Assert.Equal(22 + BulkCount + 1, (await GetJsonOkAsync(admin, "/api/v1/admin/products?pageSize=1"))["total"]!.GetValue<int>());
    }
}
