using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Common;
using LumaBeauty.Infrastructure.Storage;
using LumaBeauty.IntegrationTests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using static LumaBeauty.IntegrationTests.AdminReferenceDataTestSupport;

namespace LumaBeauty.IntegrationTests;

/// <summary>
/// The brand pages: what an administrator does there is read back through the public storefront API and the database,
/// and a brand that products use cannot be deleted.
/// </summary>
public sealed class AdminBrandPageTests : AdminAreaTestBase, IDisposable
{
    private readonly List<string> _storedPaths = new();

    public AdminBrandPageTests(LumaBeautyApiFixture fixture) : base(fixture)
    {
    }

    /// <summary>Uploaded files live in the (shared) upload root; remove what each test stored.</summary>
    public void Dispose()
    {
        foreach (var path in _storedPaths)
        {
            File.Delete(path);
        }
    }

    private static string Token() => Guid.NewGuid().ToString("N")[..10];

    private static object Form(string name, string origin = "France", string logoUrl = "") =>
        new { Name = name, Origin = origin, LogoUrl = logoUrl };

    private static Task<HttpResponseMessage> CreateAsync(AdminBrowser admin, object form, IEnumerable<FormFilePart>? files = null) =>
        admin.PostFormAsync("/admin/brands/create", form, files: files);

    private async Task<string> CreateBrandAsync(AdminBrowser admin, string name, string origin = "France")
    {
        var response = await CreateAsync(admin, Form(name, origin));
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        return await BrandIdAsync(name);
    }

    private Task<string> BrandIdAsync(string name) =>
        ScalarAsync<string>("SELECT Id FROM Brands WHERE Name = @name", ("@name", name));

    private Task<int> BrandCountAsync(string name) =>
        ScalarAsync<int>("SELECT COUNT(*) FROM Brands WHERE LOWER(Name) = LOWER(@name)", ("@name", name));

    /// <summary>The brands the public storefront API returns right now.</summary>
    private async Task<List<JsonNode>> PublicBrandsAsync()
    {
        var response = await NewSession().Client.GetAsync("/api/v1/brands");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await ApiSession.ReadJsonAsync(response))["brands"]!.AsArray().Select(brand => brand!).ToList();
    }

    private async Task<JsonNode?> PublicBrandAsync(string id) =>
        (await PublicBrandsAsync()).SingleOrDefault(brand => brand["id"]!.GetValue<string>() == id);

    /// <summary>A published product of the brand, created through the admin API the way the React console does.</summary>
    private async Task<string> AddProductAsync(string brandId)
    {
        var admin = await NewAdminAsync();
        var response = await admin.SendAsync(
            HttpMethod.Post,
            "/api/v1/admin/products",
            ProductPayload(
                UniqueName("Brand fixture"), "منتج للعلامة", 100m, new[] { VariantPayload(null, UniqueSku(), 100m, 5) },
                brand: brandId));
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"product create answered {(int)response.StatusCode}: {body}");
        return JsonNode.Parse(body)!["product"]!["id"]!.GetValue<string>();
    }

    private async Task<JsonNode> PublicProductAsync(string productId)
    {
        var response = await NewSession().Client.GetAsync($"/api/v1/products/{productId}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await ApiSession.ReadJsonAsync(response))["product"]!;
    }

    private string UploadRoot => Fixture.Services.GetRequiredService<ImageStorageOptions>().RootPath;

    private void Remember(string mediaUrl) =>
        _storedPaths.Add(Path.Combine(UploadRoot, Path.GetFileName(mediaUrl)));

    [Fact]
    public async Task A_brand_created_on_the_page_is_listed_stored_tidily_and_served_by_the_storefront_api()
    {
        var admin = await NewAdminBrowserAsync();
        var token = Token();
        var typed = $"  Maison   {token}  ";
        var name = $"Maison {token}";

        var response = await CreateAsync(admin, Form(typed, "  France  /  Egypt ", "https://example.com/logo.png"));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/admin/brands", AdminBrowser.RedirectTarget(response));
        var list = await admin.GetHtmlAsync("/admin/brands");
        Assert.Contains($"Brand {name} created.", list);

        // Name and origin are trimmed and their inner white space collapsed; the id is a slug of the name.
        var id = await BrandIdAsync(name);
        Assert.Equal($"maison-{token}", id);
        Assert.Equal("France / Egypt", await ScalarAsync<string>("SELECT Origin FROM Brands WHERE Id = @id", ("@id", id)));
        Assert.Equal("https://example.com/logo.png", await ScalarAsync<string>("SELECT LogoUrl FROM Brands WHERE Id = @id", ("@id", id)));
        Assert.Contains($"data-brand=\"{id}\"", list);
        Assert.Contains("src=\"https://example.com/logo.png\"", list);

        // The storefront reads the same row: the new brand is there, in name order, with what was typed.
        var publicBrands = await PublicBrandsAsync();
        var published = publicBrands.Single(brand => brand["id"]!.GetValue<string>() == id);
        Assert.Equal(name, published["name"]!.GetValue<string>());
        Assert.Equal("France / Egypt", published["origin"]!.GetValue<string>());
        Assert.Equal("https://example.com/logo.png", published["logoUrl"]!.GetValue<string>());
        var names = publicBrands.Select(brand => brand["name"]!.GetValue<string>()).ToList();
        Assert.Equal(names.OrderBy(value => value, StringComparer.OrdinalIgnoreCase), names);
    }

    [Fact]
    public async Task Editing_a_brand_renames_it_everywhere_while_its_id_and_its_products_stay()
    {
        var admin = await NewAdminBrowserAsync();
        var token = Token();
        var id = await CreateBrandAsync(admin, $"Old name {token}");
        var productId = await AddProductAsync(id);
        Assert.Equal($"Old name {token}", (await PublicProductAsync(productId))["brand"]!.GetValue<string>());

        var page = await admin.GetHtmlAsync($"/admin/brands/edit/{id}");
        Assert.Equal($"Old name {token}", AdminBrowser.FieldValue(page, "Name"));
        Assert.Equal("France", AdminBrowser.FieldValue(page, "Origin"));

        var saved = await admin.PostFormAsync(
            $"/admin/brands/edit/{id}",
            Form($"New name {token}", "Japan", "https://example.com/new-logo.png"),
            tokenPage: $"/admin/brands/edit/{id}");

        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        Assert.Contains($"Brand New name {token} saved.", await admin.GetHtmlAsync("/admin/brands"));
        var published = (await PublicBrandAsync(id))!;
        Assert.Equal($"New name {token}", published["name"]!.GetValue<string>());
        Assert.Equal("Japan", published["origin"]!.GetValue<string>());
        Assert.Equal("https://example.com/new-logo.png", published["logoUrl"]!.GetValue<string>());
        Assert.Equal(0, await BrandCountAsync($"Old name {token}"));

        // The product still belongs to the same brand, which now carries the new name.
        Assert.Equal(id, await ScalarAsync<string>("SELECT BrandId FROM Products WHERE Id = @id", ("@id", productId)));
        Assert.Equal($"New name {token}", (await PublicProductAsync(productId))["brand"]!.GetValue<string>());

        // Emptying the logo field removes the logo.
        var cleared = await admin.PostFormAsync(
            $"/admin/brands/edit/{id}", Form($"New name {token}", "Japan"), tokenPage: $"/admin/brands/edit/{id}");
        Assert.Equal(HttpStatusCode.Redirect, cleared.StatusCode);
        Assert.Null(await ScalarAsync<string?>("SELECT LogoUrl FROM Brands WHERE Id = @id", ("@id", id)));
        Assert.Null((await PublicBrandAsync(id))!["logoUrl"]);
    }

    [Fact]
    public async Task A_brand_name_already_taken_ignoring_case_and_spacing_is_refused_on_the_name_field()
    {
        var admin = await NewAdminBrowserAsync();
        var token = Token();
        var name = $"Unique Brand {token}";
        var id = await CreateBrandAsync(admin, name);

        var response = await CreateAsync(admin, Form($"  UNIQUE   brand {token.ToUpperInvariant()} "));
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("already exists.", MessageBeside(html, "Name"));
        Assert.Equal(1, await BrandCountAsync(name));

        // On edit another brand's name is refused too, and the brand keeps its own name; only its own name is free to retype.
        var other = await CreateBrandAsync(admin, $"Other Brand {token}");
        var clash = await admin.PostFormAsync(
            $"/admin/brands/edit/{other}", Form(name.ToLowerInvariant()), tokenPage: $"/admin/brands/edit/{other}");
        Assert.Equal(HttpStatusCode.OK, clash.StatusCode);
        Assert.Contains("already exists.", MessageBeside(await clash.Content.ReadAsStringAsync(), "Name"));
        Assert.Equal($"Other Brand {token}", await ScalarAsync<string>("SELECT Name FROM Brands WHERE Id = @id", ("@id", other)));

        var recased = await admin.PostFormAsync(
            $"/admin/brands/edit/{other}", Form($"OTHER BRAND {token}"), tokenPage: $"/admin/brands/edit/{other}");
        Assert.Equal(HttpStatusCode.Redirect, recased.StatusCode);
        Assert.Equal($"OTHER BRAND {token}", await ScalarAsync<string>("SELECT Name FROM Brands WHERE Id = @id", ("@id", other)));
        Assert.NotEqual(id, other);
    }

    [Fact]
    public async Task Wrong_values_are_shown_beside_their_fields_and_nothing_is_created()
    {
        var admin = await NewAdminBrowserAsync();
        var before = await ScalarAsync<int>("SELECT COUNT(*) FROM Brands");

        var empty = await CreateAsync(admin, Form("   ", origin: new string('x', 121)));
        var badLogo = await CreateAsync(admin, Form("Valid name", logoUrl: "javascript:alert(1)"));
        var badLogoHtml = await badLogo.Content.ReadAsStringAsync();
        var emptyHtml = await empty.Content.ReadAsStringAsync();
        var tooLong = await CreateAsync(admin, Form(new string('n', 201)));
        var tooLongHtml = await tooLong.Content.ReadAsStringAsync();
        var reserved = await CreateAsync(admin, Form("All"));
        var reservedHtml = await reserved.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, empty.StatusCode);
        Assert.Equal("Enter the brand name.", MessageBeside(emptyHtml, "Name"));
        Assert.Equal("The origin is at most 120 characters.", MessageBeside(emptyHtml, "Origin"));
        Assert.Equal("Use an uploaded image or a full http(s) address.", MessageBeside(badLogoHtml, "LogoUrl"));
        Assert.Equal("javascript:alert(1)", AdminBrowser.FieldValue(badLogoHtml, "LogoUrl"));
        Assert.Equal("A brand name is at most 200 characters.", MessageBeside(tooLongHtml, "Name"));
        Assert.Contains("reserved", MessageBeside(reservedHtml, "Name"));
        Assert.Equal(before, await ScalarAsync<int>("SELECT COUNT(*) FROM Brands"));
    }

    [Fact]
    public async Task A_brand_that_products_use_cannot_be_deleted_and_an_unused_one_can()
    {
        var admin = await NewAdminBrowserAsync();
        var token = Token();
        var name = $"Delete me {token}";
        var id = await CreateBrandAsync(admin, name);
        var first = await AddProductAsync(id);

        var blocked = await admin.PostFormAsync($"/admin/brands/delete/{id}", new { }, tokenPage: "/admin/brands");

        Assert.Equal(HttpStatusCode.Redirect, blocked.StatusCode);
        var page = Decoded(await admin.GetHtmlAsync("/admin/brands"));
        Assert.Contains($"Brand \"{name}\" cannot be deleted: 1 product uses it.", page);
        Assert.NotNull(await PublicBrandAsync(id));
        Assert.Equal(id, await ScalarAsync<string>("SELECT BrandId FROM Products WHERE Id = @id", ("@id", first)));

        // The count names every blocking product, and an archived product still blocks (it still has the brand).
        var second = await AddProductAsync(id);
        var archive = await (await NewAdminAsync()).SendAsync(HttpMethod.Delete, $"/api/v1/admin/products/{second}");
        Assert.Equal(HttpStatusCode.OK, archive.StatusCode);
        await admin.PostFormAsync($"/admin/brands/delete/{id}", new { }, tokenPage: "/admin/brands");
        Assert.Contains("2 products use it.", Decoded(await admin.GetHtmlAsync("/admin/brands")));
        Assert.Equal(1, await BrandCountAsync(name));

        // With no product left the brand goes, from the page and from the storefront.
        await ExecuteSqlAsync("DELETE FROM Products WHERE BrandId = @id", ("@id", id));
        var deleted = await admin.PostFormAsync($"/admin/brands/delete/{id}", new { }, tokenPage: "/admin/brands");

        Assert.Equal(HttpStatusCode.Redirect, deleted.StatusCode);
        var list = await admin.GetHtmlAsync("/admin/brands");
        Assert.Contains($"Brand {name} deleted.", list);
        Assert.DoesNotContain($"data-brand=\"{id}\"", list);
        Assert.Equal(0, await BrandCountAsync(name));
        Assert.Null(await PublicBrandAsync(id));
    }

    [Fact]
    public async Task A_logo_uploaded_with_the_form_is_stored_served_and_replaces_a_pasted_address()
    {
        var admin = await NewAdminBrowserAsync();
        var token = Token();
        var name = $"Logo brand {token}";

        var response = await CreateAsync(
            admin,
            Form(name, logoUrl: "https://example.com/ignored.png"),
            files: new[] { new FormFilePart("LogoFile", "my logo.png", "image/png", TinyPng) });

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var id = await BrandIdAsync(name);
        var logo = await ScalarAsync<string>("SELECT LogoUrl FROM Brands WHERE Id = @id", ("@id", id));
        Remember(logo);
        Assert.Matches(new Regex(@"^/media/[0-9a-f]{32}\.png$"), logo);
        Assert.Equal(logo, (await PublicBrandAsync(id))!["logoUrl"]!.GetValue<string>());
        Assert.Contains($"src=\"{logo}\"", await admin.GetHtmlAsync("/admin/brands"));

        var served = await NewSession().Client.GetAsync(logo);
        Assert.Equal(HttpStatusCode.OK, served.StatusCode);
        Assert.Equal(TinyPng, await served.Content.ReadAsByteArrayAsync());

        // The edit page shows the stored logo in the preview, and editing with a new file swaps it.
        var edit = await admin.GetHtmlAsync($"/admin/brands/edit/{id}");
        Assert.Equal(logo, AdminBrowser.FieldValue(edit, "LogoUrl"));
        Assert.Matches($"<img id=\"logo-preview\"[^>]*src=\"{Regex.Escape(logo)}\"", edit);
        Assert.DoesNotMatch("<img id=\"logo-preview\"[^>]*\\shidden", edit);

        var replaced = await admin.PostFormAsync(
            $"/admin/brands/edit/{id}",
            Form(name, logoUrl: logo),
            tokenPage: $"/admin/brands/edit/{id}",
            files: new[] { new FormFilePart("LogoFile", "second.png", "image/png", TinyPng) });
        Assert.Equal(HttpStatusCode.Redirect, replaced.StatusCode);
        var swapped = await ScalarAsync<string>("SELECT LogoUrl FROM Brands WHERE Id = @id", ("@id", id));
        Remember(swapped);
        Assert.NotEqual(logo, swapped);
        Assert.Matches(new Regex(@"^/media/[0-9a-f]{32}\.png$"), swapped);
    }

    [Theory]
    [InlineData("shell.png", "image/png", "<?php echo 1; ?>")]
    [InlineData("page.jpg", "image/jpeg", "<html><script>alert(1)</script></html>")]
    [InlineData("logo.svg", "image/svg+xml", "<svg xmlns=\"http://www.w3.org/2000/svg\"/>")]
    public async Task A_file_that_is_not_an_image_is_refused_beside_the_file_field_and_no_brand_is_created(
        string fileName, string contentType, string content)
    {
        var admin = await NewAdminBrowserAsync();
        var name = $"Bad logo {Token()}";

        var response = await CreateAsync(
            admin,
            Form(name),
            files: new[] { new FormFilePart("LogoFile", fileName, contentType, System.Text.Encoding.UTF8.GetBytes(content)) });
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Upload a JPEG, PNG or WebP image", MessageBeside(html, "LogoFile"));
        Assert.Equal(name, AdminBrowser.FieldValue(html, "Name"));
        Assert.Equal(0, await BrandCountAsync(name));
    }

    [Fact]
    public async Task A_logo_over_the_size_limit_is_refused_and_the_brand_keeps_its_old_logo()
    {
        var admin = await NewAdminBrowserAsync();
        var name = $"Big logo {Token()}";
        var id = await CreateBrandAsync(admin, name);
        var huge = new byte[5 * 1024 * 1024 + 1];
        TinyPng.CopyTo(huge, 0);

        var response = await admin.PostFormAsync(
            $"/admin/brands/edit/{id}",
            Form(name, logoUrl: "https://example.com/keep.png"),
            tokenPage: $"/admin/brands/edit/{id}",
            files: new[] { new FormFilePart("LogoFile", "huge.png", "image/png", huge) });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("The image must be 5 MB or smaller.", MessageBeside(await response.Content.ReadAsStringAsync(), "LogoFile"));
        Assert.Null(await ScalarAsync<string?>("SELECT LogoUrl FROM Brands WHERE Id = @id", ("@id", id)));
    }

    [Fact]
    public async Task Only_a_post_changes_a_brand_and_an_unknown_brand_is_a_404_page()
    {
        var admin = await NewAdminBrowserAsync();
        var name = $"Safe brand {Token()}";
        var id = await CreateBrandAsync(admin, name);

        // A link, an image tag or a prefetch can issue a GET from any page: it must not be able to delete a brand.
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/admin/brands/delete/{id}")).StatusCode);
        Assert.Equal(1, await BrandCountAsync(name));

        // A POST without the antiforgery token (a forged cross-site form) changes nothing either.
        var forged = await admin.Client.PostAsync($"/admin/brands/delete/{id}", new FormUrlEncodedContent(Array.Empty<KeyValuePair<string, string>>()));
        Assert.Equal(HttpStatusCode.BadRequest, forged.StatusCode);
        Assert.Equal(1, await BrandCountAsync(name));

        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync("/admin/brands/edit/no-such-brand")).StatusCode);
        var edit = await admin.PostFormAsync("/admin/brands/edit/no-such-brand", Form("Ghost"), tokenPage: "/admin/brands/create");
        Assert.Equal(HttpStatusCode.NotFound, edit.StatusCode);
        var delete = await admin.PostFormAsync("/admin/brands/delete/no-such-brand", new { }, tokenPage: "/admin/brands");
        Assert.Equal(HttpStatusCode.NotFound, delete.StatusCode);
        Assert.Equal(0, await BrandCountAsync("Ghost"));
    }

    [Fact]
    public async Task The_pages_are_free_of_inline_script_and_external_code()
    {
        var admin = await NewAdminBrowserAsync();
        var id = await CreateBrandAsync(admin, $"Csp brand {Token()}");

        foreach (var path in new[] { "/admin/brands", "/admin/brands/create", $"/admin/brands/edit/{id}" })
        {
            HtmlAssert.CspClean(await admin.GetHtmlAsync(path), path);
        }

        var invalid = await CreateAsync(admin, Form(string.Empty));
        HtmlAssert.CspClean(await invalid.Content.ReadAsStringAsync(), "/admin/brands/create (with errors)");
    }

    // ---- Behaviour the pages cannot show: the handlers on their own. ----

    private async Task<Result<T>> InScopeAsync<T>(Func<IServiceProvider, Task<Result<T>>> action)
    {
        using var scope = Fixture.Services.CreateScope();
        return await action(scope.ServiceProvider);
    }

    private Task<Result<BrandDto>> CreateByHandlerAsync(string? name, string? origin = null, string? logo = null) =>
        InScopeAsync(services => services.GetRequiredService<CreateBrandCommandHandler>()
            .HandleAsync(new BrandWriteDto(name, origin, logo)));

    [Fact]
    public async Task The_handler_stores_names_trimmed_and_collapsed_and_makes_collision_free_ascii_ids()
    {
        var token = Token();

        var first = await CreateByHandlerAsync($"\t Crème   Éclat {token}\r\n");
        var clash = await CreateByHandlerAsync($"Creme-Eclat-{token}");
        var third = await CreateByHandlerAsync($"CREME ECLAT {token}!");
        var arabic = await CreateByHandlerAsync(ArabicOnlyName());

        Assert.Equal($"Crème Éclat {token}", first.Value!.Name);
        Assert.Equal($"creme-eclat-{token}", first.Value.Id);
        Assert.Equal($"creme-eclat-{token}-2", clash.Value!.Id);
        Assert.Equal($"creme-eclat-{token}-3", third.Value!.Id);
        Assert.Matches(@"^brand(-\d+)?$", arabic.Value!.Id);
        Assert.Equal(
            new[] { first.Value.Id, clash.Value.Id, third.Value.Id },
            (await PublicBrandsAsync()).Select(brand => brand["id"]!.GetValue<string>())
            .Where(value => value.Contains(token)).OrderBy(value => value, StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public async Task The_word_all_is_never_a_brand_name_or_id_because_the_storefront_reads_it_as_every_brand()
    {
        var refused = await CreateByHandlerAsync(" ALL ");
        var punctuated = await CreateByHandlerAsync("All!");

        Assert.False(refused.IsSuccess);
        Assert.Contains("name", refused.Error!.Fields!.Keys);
        Assert.Matches(@"^all-\d+$", punctuated.Value!.Id);
    }

    [Fact]
    public async Task Creating_the_same_name_at_the_same_moment_makes_one_brand_and_refuses_the_others_on_the_name()
    {
        var name = $"Racing brand {Token()}";

        var results = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => CreateByHandlerAsync(name)));

        Assert.Single(results, result => result.IsSuccess);
        foreach (var loser in results.Where(result => !result.IsSuccess))
        {
            Assert.Equal(ErrorCodes.ValidationFailed, loser.Error!.Code);
            Assert.Contains("name", loser.Error.Fields!.Keys);
        }

        Assert.Equal(1, await BrandCountAsync(name));
    }

    [Fact]
    public async Task The_handler_refuses_logo_addresses_that_are_not_images_on_this_site_or_on_the_web()
    {
        foreach (var logo in new[] { "javascript:alert(1)", "data:image/png;base64,AAAA", "//evil.example/x.png", "ftp://example.com/x.png", "logo.png", "https://exa mple.com/x.png" })
        {
            var result = await CreateByHandlerAsync($"Bad address {Token()}", logo: logo);
            Assert.False(result.IsSuccess, logo);
            Assert.Contains("logourl", result.Error!.Fields!.Keys.Select(key => key.ToLowerInvariant()));
        }

        var fine = await CreateByHandlerAsync($"Good address {Token()}", logo: " /media/0123456789abcdef0123456789abcdef.png ");
        Assert.Equal("/media/0123456789abcdef0123456789abcdef.png", fine.Value!.LogoUrl);
    }

    [Fact]
    public async Task Deleting_a_brand_reports_how_many_products_block_it_and_unknown_brands_are_not_found()
    {
        var created = await CreateByHandlerAsync($"Handler delete {Token()}");
        var id = created.Value!.Id;
        await AddProductAsync(id);

        var blocked = await InScopeAsync(services => services.GetRequiredService<DeleteBrandCommandHandler>().HandleAsync(id));
        var missing = await InScopeAsync(services => services.GetRequiredService<DeleteBrandCommandHandler>().HandleAsync("no-such-brand"));

        Assert.Equal(DeleteBrandCommandHandler.InUseCode, blocked.Error!.Code);
        Assert.Contains("1 product uses it", blocked.Error.Message);
        Assert.Equal(ErrorCodes.NotFound, missing.Error!.Code);
        Assert.Equal(1, await ScalarAsync<int>("SELECT COUNT(*) FROM Brands WHERE Id = @id", ("@id", id)));
    }
}
