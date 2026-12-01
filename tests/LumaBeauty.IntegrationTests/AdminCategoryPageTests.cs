using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;
using LumaBeauty.Application.UseCases.Categories.Commands.CreateCategory;
using LumaBeauty.Application.UseCases.Categories.Commands.DeleteCategory;
using LumaBeauty.Application.UseCases.Categories.Commands.UpdateCategory;
using LumaBeauty.Application.UseCases.Categories.Queries.GetCategories;
using LumaBeauty.Infrastructure.Storage;
using LumaBeauty.IntegrationTests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using static LumaBeauty.IntegrationTests.AdminReferenceDataTestSupport;

namespace LumaBeauty.IntegrationTests;

/// <summary>
/// The category pages: what an administrator does there is read back through the public storefront API and the
/// database, the slug never changes, and a category that products are in cannot be deleted.
/// </summary>
public sealed class AdminCategoryPageTests : AdminAreaTestBase, IDisposable
{
    private readonly List<string> _storedPaths = new();

    public AdminCategoryPageTests(LumaBeautyApiFixture fixture) : base(fixture)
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

    private static object Form(
        string slug,
        string nameEn = "Body care",
        string nameAr = "العناية بالجسم",
        string descriptionEn = "Lotions and scrubs",
        string descriptionAr = "لوشن ومقشرات",
        string icon = "Flower",
        string image = "https://example.com/category.jpg") => new Dictionary<string, string>
        {
            ["Slug"] = slug,
            ["Name.En"] = nameEn,
            ["Name.Ar"] = nameAr,
            ["Description.En"] = descriptionEn,
            ["Description.Ar"] = descriptionAr,
            ["IconName"] = icon,
            ["ImageUrl"] = image
        };

    private static Task<HttpResponseMessage> PostAsync(
        AdminBrowser admin, string path, object form, string? tokenPage = null) =>
        admin.PostFormAsync(path, ((Dictionary<string, string>)form).AsEnumerable(), tokenPage ?? path);

    private static Task<HttpResponseMessage> CreateAsync(AdminBrowser admin, object form) =>
        PostAsync(admin, "/admin/categories/create", form);

    private static Task<HttpResponseMessage> EditAsync(AdminBrowser admin, string id, object form) =>
        PostAsync(admin, $"/admin/categories/edit/{id}", form);

    /// <summary>
    /// Creates a category and hands back both halves of its identity: the key the pages address it by, and the slug
    /// that was typed, which is what a storefront link carries.
    /// </summary>
    private async Task<(string Id, string Slug)> CreateCategoryAsync(AdminBrowser admin, string? slug = null)
    {
        slug ??= NewSlug();
        var response = await CreateAsync(admin, Form(slug));
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        return (await CategoryIdAsync(slug), slug);
    }

    private static string NewSlug() => "shelf-" + Token();

    private Task<string> CategoryIdAsync(string slug) =>
        ScalarAsync<string>("SELECT Id FROM Categories WHERE Slug = @slug", ("@slug", slug));

    private Task<int> CategoryCountAsync(string slug) =>
        ScalarAsync<int>("SELECT COUNT(*) FROM Categories WHERE Slug = @slug", ("@slug", slug));

    /// <summary>The categories the public storefront API returns right now, in the order it returns them.</summary>
    private async Task<List<JsonNode>> PublicCategoriesAsync()
    {
        var response = await NewSession().Client.GetAsync("/api/v1/categories");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await ApiSession.ReadJsonAsync(response))["categories"]!.AsArray().Select(category => category!).ToList();
    }

    private async Task<JsonNode?> PublicCategoryAsync(string slug) =>
        (await PublicCategoriesAsync()).SingleOrDefault(category => category["slug"]!.GetValue<string>() == slug);

    /// <summary>A published product in the category, created through the admin API the way the React console does.</summary>
    private async Task<string> AddProductAsync(string categoryId)
    {
        var admin = await NewAdminAsync();
        var response = await admin.SendAsync(
            HttpMethod.Post,
            "/api/v1/admin/products",
            ProductPayload(
                UniqueName("Category fixture"), "منتج للقسم", 100m, new[] { VariantPayload(null, UniqueSku(), 100m, 5) },
                await BrandKeyAsync("Luma Signature"), categoryId));
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"product create answered {(int)response.StatusCode}: {body}");
        return JsonNode.Parse(body)!["product"]!["id"]!.GetValue<string>();
    }

    private async Task<string[]> PublicProductIdsInAsync(string slug)
    {
        var response = await NewSession().Client.GetAsync($"/api/v1/products?category={slug}&pageSize=60");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await ApiSession.ReadJsonAsync(response))["products"]!.AsArray()
            .Select(product => product!["id"]!.GetValue<string>()).ToArray();
    }

    private string UploadRoot => Fixture.Services.GetRequiredService<FileStorageOptions>().ImagesPath;

    private void Remember(string mediaUrl) =>
        _storedPaths.Add(Path.Combine(UploadRoot, Path.GetFileName(mediaUrl)));

    [Fact]
    public async Task A_category_created_on_the_page_is_stored_listed_last_and_served_bilingually_by_the_storefront_api()
    {
        var admin = await NewAdminBrowserAsync();
        var slug = NewSlug();
        var lastBefore = (await PublicCategoriesAsync()).Last()["slug"]!.GetValue<string>();
        var sortBefore = await ScalarAsync<int>("SELECT MAX(SortOrder) FROM Categories");

        var response = await CreateAsync(admin, Form(
            "  " + slug.ToUpperInvariant() + " ", nameEn: "  Body   care ", descriptionEn: "Lotions, scrubs and oils"));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/admin/categories", AdminBrowser.RedirectTarget(response));
        var list = await admin.GetHtmlAsync("/admin/categories");
        Assert.Contains("Category Body care created.", list);

        // The row is listed under the key the pages address it by, which is minted and never typed.
        var id = await CategoryIdAsync(slug);
        Assert.Matches("^cat-[0-9a-f]{32}$", id);
        Assert.Contains($"data-category=\"{id}\"", list);
        Assert.Contains("العناية بالجسم", Decoded(list));
        Assert.Contains("src=\"https://example.com/category.jpg\"", list);

        // The slug is stored lower-case, the names tidy, the category after the last one.
        Assert.Equal(slug, await ScalarAsync<string>("SELECT Slug FROM Categories WHERE Id = @id", ("@id", id)));
        Assert.Equal("Body care", await ScalarAsync<string>("SELECT NameEn FROM Categories WHERE Id = @id", ("@id", id)));
        Assert.Equal("العناية بالجسم", await ScalarAsync<string>("SELECT NameAr FROM Categories WHERE Id = @id", ("@id", id)));
        Assert.Equal("Lotions, scrubs and oils", await ScalarAsync<string>("SELECT DescriptionEn FROM Categories WHERE Id = @id", ("@id", id)));
        Assert.Equal("لوشن ومقشرات", await ScalarAsync<string>("SELECT DescriptionAr FROM Categories WHERE Id = @id", ("@id", id)));
        Assert.Equal("Flower", await ScalarAsync<string>("SELECT IconName FROM Categories WHERE Id = @id", ("@id", id)));
        Assert.Equal(sortBefore + 1, await ScalarAsync<int>("SELECT SortOrder FROM Categories WHERE Id = @id", ("@id", id)));

        var categories = await PublicCategoriesAsync();
        Assert.Equal(new[] { lastBefore, slug }, categories.TakeLast(2).Select(category => category["slug"]!.GetValue<string>()));
        var published = categories.Last();
        Assert.Equal("Body care", published["name"]!["en"]!.GetValue<string>());
        Assert.Equal("العناية بالجسم", published["name"]!["ar"]!.GetValue<string>());
        Assert.Equal("Lotions, scrubs and oils", published["description"]!["en"]!.GetValue<string>());
        Assert.Equal("Flower", published["iconName"]!.GetValue<string>());
        Assert.Equal("https://example.com/category.jpg", published["imageUrl"]!.GetValue<string>());
    }

    [Fact]
    public async Task Editing_a_category_changes_its_texts_everywhere_but_never_its_slug_or_its_products()
    {
        var admin = await NewAdminBrowserAsync();
        var (id, slug) = await CreateCategoryAsync(admin);
        var productId = await AddProductAsync(id);
        var sortOrder = await ScalarAsync<int>("SELECT SortOrder FROM Categories WHERE Id = @id", ("@id", id));

        var page = await admin.GetHtmlAsync($"/admin/categories/edit/{id}");
        Assert.Equal("Body care", AdminBrowser.FieldValue(page, "Name.En"));
        Assert.Equal("لوشن ومقشرات", AdminBrowser.FieldValue(page, "Description.Ar"));
        Assert.Contains("readonly", Regex.Match(page, "<input[^>]*name=\"Slug\"[^>]*>").Value);

        // A form that names another slug still edits the category in the address.
        var saved = await EditAsync(admin, id, Form(
            "another-slug", nameEn: "Skin treats", nameAr: "علاجات البشرة", descriptionEn: "New words", descriptionAr: "كلمات جديدة",
            icon: "Droplets", image: "https://example.com/new.jpg"));

        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        Assert.Contains("Category Skin treats saved.", await admin.GetHtmlAsync("/admin/categories"));
        Assert.Equal(0, await CategoryCountAsync("another-slug"));
        var published = (await PublicCategoryAsync(slug))!;
        Assert.Equal("Skin treats", published["name"]!["en"]!.GetValue<string>());
        Assert.Equal("علاجات البشرة", published["name"]!["ar"]!.GetValue<string>());
        Assert.Equal("New words", published["description"]!["en"]!.GetValue<string>());
        Assert.Equal("كلمات جديدة", published["description"]!["ar"]!.GetValue<string>());
        Assert.Equal("Droplets", published["iconName"]!.GetValue<string>());
        Assert.Equal("https://example.com/new.jpg", published["imageUrl"]!.GetValue<string>());
        Assert.Equal(sortOrder, await ScalarAsync<int>("SELECT SortOrder FROM Categories WHERE Id = @id", ("@id", id)));

        // The product is still in the category.
        Assert.Equal(id, await ScalarAsync<string>("SELECT CategoryId FROM Products WHERE Id = @id", ("@id", productId)));
        Assert.Contains(productId, await PublicProductIdsInAsync(slug));
    }

    [Fact]
    public async Task A_slug_already_taken_ignoring_case_is_refused_beside_the_slug_field_and_nothing_is_written()
    {
        var admin = await NewAdminBrowserAsync();
        var (id, slug) = await CreateCategoryAsync(admin);
        var seededBefore = await ScalarAsync<string>("SELECT NameEn FROM Categories WHERE Slug = 'makeup'");

        var again = await CreateAsync(admin, Form("  " + slug.ToUpperInvariant(), nameEn: "Copy"));
        var seeded = await CreateAsync(admin, Form("MAKEUP", nameEn: "Hijack"));

        var againHtml = await again.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Contains("already exists.", MessageBeside(againHtml, "Slug"));
        Assert.Equal("Copy", AdminBrowser.FieldValue(againHtml, "Name.En"));
        Assert.Equal(1, await CategoryCountAsync(slug));
        Assert.Contains("already exists.", MessageBeside(await seeded.Content.ReadAsStringAsync(), "Slug"));
        Assert.Equal(seededBefore, await ScalarAsync<string>("SELECT NameEn FROM Categories WHERE Slug = 'makeup'"));
        Assert.Equal("Body care", await ScalarAsync<string>("SELECT NameEn FROM Categories WHERE Id = @id", ("@id", id)));
    }

    [Fact]
    public async Task Wrong_values_are_shown_beside_their_fields_and_nothing_is_created()
    {
        var admin = await NewAdminBrowserAsync();
        var before = await ScalarAsync<int>("SELECT COUNT(*) FROM Categories");

        var messy = await CreateAsync(admin, Form(
            "Body Care!", nameEn: " ", nameAr: new string('ع', 201), descriptionEn: new string('d', 501),
            descriptionAr: new string('و', 501), icon: "lucide icon", image: "ftp://example.com/x.png"));
        var html = await messy.Content.ReadAsStringAsync();
        var missing = await CreateAsync(admin, Form(" ", nameEn: "Only English", nameAr: "", icon: "", image: ""));
        var missingHtml = await missing.Content.ReadAsStringAsync();
        var reserved = await CreateAsync(admin, Form("all"));
        var tooLongSlug = await CreateAsync(admin, Form(new string('s', 65)));

        Assert.Equal(HttpStatusCode.OK, messy.StatusCode);
        Assert.Equal("Use lower-case letters and digits, with single dashes between words.", MessageBeside(html, "Slug"));
        Assert.Equal("Enter the English name.", MessageBeside(html, "Name.En"));
        Assert.Equal("The Arabic name is at most 200 characters.", MessageBeside(html, "Name.Ar"));
        Assert.Equal("The English description is at most 500 characters.", MessageBeside(html, "Description.En"));
        Assert.Equal("The Arabic description is at most 500 characters.", MessageBeside(html, "Description.Ar"));
        Assert.Contains("lucide-react icon name", MessageBeside(html, "IconName"));
        Assert.Equal("Use an uploaded image or a full http(s) address.", MessageBeside(html, "ImageUrl"));
        Assert.Equal("ftp://example.com/x.png", AdminBrowser.FieldValue(html, "ImageUrl"));

        Assert.Equal("Enter the category's address name (slug).", MessageBeside(missingHtml, "Slug"));
        Assert.Equal("Enter the icon name.", MessageBeside(missingHtml, "IconName"));
        Assert.Contains("reserved", MessageBeside(await reserved.Content.ReadAsStringAsync(), "Slug"));
        Assert.Equal("The slug is at most 64 characters.", MessageBeside(await tooLongSlug.Content.ReadAsStringAsync(), "Slug"));
        Assert.Equal(before, await ScalarAsync<int>("SELECT COUNT(*) FROM Categories"));
    }

    [Fact]
    public async Task Required_names_and_image_are_asked_for_beside_their_fields()
    {
        var admin = await NewAdminBrowserAsync();
        var slug = NewSlug();

        var response = await CreateAsync(admin, Form(slug, nameEn: "", nameAr: "  ", image: ""));
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Enter the English name.", MessageBeside(html, "Name.En"));
        Assert.Equal("Enter the Arabic name.", MessageBeside(html, "Name.Ar"));
        Assert.Equal("Upload an image or paste its address.", MessageBeside(html, "ImageUrl"));
        Assert.Equal(0, await CategoryCountAsync(slug));
    }

    [Fact]
    public async Task A_category_that_products_are_in_cannot_be_deleted_and_an_empty_one_can()
    {
        var admin = await NewAdminBrowserAsync();
        var (id, slug) = await CreateCategoryAsync(admin);
        var first = await AddProductAsync(id);

        var blocked = await admin.PostFormAsync($"/admin/categories/delete/{id}", new { }, tokenPage: "/admin/categories");

        Assert.Equal(HttpStatusCode.Redirect, blocked.StatusCode);
        Assert.Contains("Category \"Body care\" cannot be deleted: 1 product is in it.", Decoded(await admin.GetHtmlAsync("/admin/categories")));
        Assert.NotNull(await PublicCategoryAsync(slug));
        Assert.Contains(first, await PublicProductIdsInAsync(slug));

        // The count names every blocking product, and an archived product still blocks (it still has the category).
        var second = await AddProductAsync(id);
        var archive = await (await NewAdminAsync()).SendAsync(HttpMethod.Delete, $"/api/v1/admin/products/{second}");
        Assert.Equal(HttpStatusCode.OK, archive.StatusCode);
        await admin.PostFormAsync($"/admin/categories/delete/{id}", new { }, tokenPage: "/admin/categories");
        Assert.Contains("2 products are in it.", Decoded(await admin.GetHtmlAsync("/admin/categories")));
        Assert.Equal(1, await CategoryCountAsync(slug));

        // With no product left the category goes, from the page and from the storefront.
        await ExecuteSqlAsync("DELETE FROM Products WHERE CategoryId = @id", ("@id", id));
        var deleted = await admin.PostFormAsync($"/admin/categories/delete/{id}", new { }, tokenPage: "/admin/categories");

        Assert.Equal(HttpStatusCode.Redirect, deleted.StatusCode);
        var list = await admin.GetHtmlAsync("/admin/categories");
        Assert.Contains("Category Body care deleted.", list);
        Assert.DoesNotContain($"data-category=\"{id}\"", list);
        Assert.Equal(0, await CategoryCountAsync(slug));
        Assert.Null(await PublicCategoryAsync(slug));
        Assert.Contains("makeup", (await PublicCategoriesAsync()).Select(category => category["slug"]!.GetValue<string>()));
    }

    [Fact]
    public async Task An_image_uploaded_from_the_form_is_stored_saved_with_the_category_and_served()
    {
        var admin = await NewAdminBrowserAsync();
        var slug = NewSlug();

        // What the page does: the uploader stores the picture, then the form posts the address it was given.
        var image = await admin.UploadImageAsync(
            new FormFilePart("photo.png", "image/png", TinyPng), "/admin/categories/create");
        Remember(image);
        Assert.Matches(new Regex(@"^/media/[0-9a-f]{32}\.png$"), image);

        var response = await CreateAsync(admin, Form(slug, image: image));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var id = await CategoryIdAsync(slug);
        Assert.Equal(image, await ScalarAsync<string>("SELECT ImageUrl FROM Categories WHERE Id = @id", ("@id", id)));
        Assert.Equal(image, (await PublicCategoryAsync(slug))!["imageUrl"]!.GetValue<string>());
        Assert.Contains($"src=\"{image}\"", await admin.GetHtmlAsync("/admin/categories"));

        var served = await NewSession().Client.GetAsync(image);
        Assert.Equal(HttpStatusCode.OK, served.StatusCode);
        Assert.Equal(TinyPng, await served.Content.ReadAsByteArrayAsync());

        var edit = await admin.GetHtmlAsync($"/admin/categories/edit/{id}");
        Assert.Equal(image, AdminBrowser.FieldValue(edit, "ImageUrl"));
        Assert.Matches($"<img id=\"category-image-preview\"[^>]*src=\"{Regex.Escape(image)}\"", edit);
        Assert.DoesNotMatch("<img id=\"category-image-preview\"[^>]*\\shidden", edit);
    }

    [Fact]
    public async Task The_form_uploads_pictures_to_the_files_api_and_fills_the_image_address()
    {
        var admin = await NewAdminBrowserAsync();

        var html = await admin.GetHtmlAsync("/admin/categories/create");

        Assert.DoesNotContain("enctype=\"multipart/form-data\"", html);
        Assert.DoesNotContain("name=\"ImageFile\"", html);
        Assert.Matches("data-uploader-kind=\"images\"[^>]*data-uploader-target=\"#ImageUrl\"", html);
        Assert.Contains("data-uploader-preview=\"#category-image-preview\"", html);
    }

    [Fact]
    public async Task Only_a_post_changes_a_category_and_an_unknown_category_is_a_404_page()
    {
        var admin = await NewAdminBrowserAsync();
        var (id, slug) = await CreateCategoryAsync(admin);

        // A link, an image tag or a prefetch can issue a GET from any page: it must not be able to delete a category.
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/admin/categories/delete/{id}")).StatusCode);
        Assert.Equal(1, await CategoryCountAsync(slug));

        // A POST without the antiforgery token (a forged cross-site form) changes nothing either.
        var forged = await admin.Client.PostAsync(
            $"/admin/categories/delete/{id}", new FormUrlEncodedContent(Array.Empty<KeyValuePair<string, string>>()));
        Assert.Equal(HttpStatusCode.BadRequest, forged.StatusCode);
        Assert.Equal(1, await CategoryCountAsync(slug));

        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync("/admin/categories/edit/no-such-category")).StatusCode);
        var edit = await PostAsync(admin, "/admin/categories/edit/no-such-category", Form("ignored"), tokenPage: "/admin/categories/create");
        Assert.Equal(HttpStatusCode.NotFound, edit.StatusCode);
        var delete = await admin.PostFormAsync("/admin/categories/delete/no-such-category", new { }, tokenPage: "/admin/categories");
        Assert.Equal(HttpStatusCode.NotFound, delete.StatusCode);
    }

    [Fact]
    public async Task The_pages_are_free_of_inline_script_and_external_code()
    {
        var admin = await NewAdminBrowserAsync();
        var (id, _) = await CreateCategoryAsync(admin);

        foreach (var path in new[] { "/admin/categories", "/admin/categories/create", $"/admin/categories/edit/{id}" })
        {
            HtmlAssert.CspClean(await admin.GetHtmlAsync(path), path);
        }

        var invalid = await CreateAsync(admin, Form(string.Empty));
        HtmlAssert.CspClean(await invalid.Content.ReadAsStringAsync(), "/admin/categories/create (with errors)");
    }

    // ---- Behaviour the pages cannot show: the handlers on their own. ----

    private async Task<Result<T>> InScopeAsync<T>(Func<IServiceProvider, Task<Result<T>>> action)
    {
        using var scope = Fixture.Services.CreateScope();
        return await action(scope.ServiceProvider);
    }

    private static CategoryWriteDto Write(
        string? slug, string nameEn = "Handler category", string nameAr = "قسم", string icon = "Gem", string image = "/media/0123456789abcdef0123456789abcdef.png", bool active = true) =>
        new(slug, new LocalizedDto(nameEn, nameAr), new LocalizedDto(string.Empty, string.Empty), icon, image, active);

    private Task<Result<CategoryDto>> CreateByHandlerAsync(CategoryWriteDto input) =>
        InScopeAsync(services => services.GetRequiredService<IMediator>()
            .Send(new CreateCategoryCommand(input), CancellationToken.None));

    [Fact]
    public async Task The_handler_stores_the_slug_trimmed_and_lower_case_the_names_collapsed_and_leaves_descriptions_empty_when_none()
    {
        var token = Token();

        var created = await CreateByHandlerAsync(Write($"  Hand-{token.ToUpperInvariant()}\t", nameEn: "\r\n  Hair   and\tscalp  "));

        Assert.True(created.IsSuccess, created.Error?.Message);
        Assert.Equal($"hand-{token}", created.Value!.Slug);
        Assert.Matches("^cat-[0-9a-f]{32}$", created.Value.Id);
        Assert.Equal("Hair and scalp", created.Value.Name.En);
        Assert.Equal(string.Empty, created.Value.Description.En);
        Assert.Equal("Hair and scalp", await ScalarAsync<string>("SELECT NameEn FROM Categories WHERE Id = @id", ("@id", created.Value.Id)));
        Assert.Equal(string.Empty, await ScalarAsync<string>("SELECT DescriptionAr FROM Categories WHERE Id = @id", ("@id", created.Value.Id)));
    }

    [Fact]
    public async Task An_inactive_category_is_kept_but_left_out_of_the_storefront_list()
    {
        var token = Token();

        var created = await CreateByHandlerAsync(Write($"hid-{token}", active: false));

        Assert.True(created.IsSuccess, created.Error?.Message);
        Assert.False(created.Value!.Active);
        using var scope = Fixture.Services.CreateScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();
        var storefront = await mediator.Send(new GetCategoriesQuery(ActiveOnly: true), CancellationToken.None);
        var all = await mediator.Send(new GetCategoriesQuery(), CancellationToken.None);
        Assert.DoesNotContain(storefront, item => item.Slug == $"hid-{token}");
        Assert.Contains(all, item => item.Slug == $"hid-{token}" && !item.Active);
    }

    [Fact]
    public async Task Slugs_must_be_plain_words_and_the_word_all_is_reserved_for_the_storefront()
    {
        foreach (var slug in new[] { "has space", "under_score", "-leading", "trailing-", "double--dash", "accént", "all", " ALL ", "" })
        {
            var result = await CreateByHandlerAsync(Write(slug));
            Assert.False(result.IsSuccess, $"'{slug}' was accepted");
            Assert.Contains("slug", result.Error!.Fields!.Keys);
        }

        Assert.Equal(0, await CategoryCountAsync("all"));
    }

    [Fact]
    public async Task Creating_the_same_slug_at_the_same_moment_makes_one_category_and_refuses_the_others_on_the_slug()
    {
        var slug = "race-" + Token();

        var results = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => CreateByHandlerAsync(Write(slug))));

        Assert.Single(results, result => result.IsSuccess);
        foreach (var loser in results.Where(result => !result.IsSuccess))
        {
            Assert.Equal(ErrorCodes.ValidationFailed, loser.Error!.Code);
            Assert.Contains("slug", loser.Error.Fields!.Keys);
        }

        Assert.Equal(1, await CategoryCountAsync(slug));
    }

    [Fact]
    public async Task The_update_handler_never_changes_the_slug_whatever_the_input_says()
    {
        var created = await CreateByHandlerAsync(Write("upd-" + Token()));
        var id = created.Value!.Id;

        var updated = await InScopeAsync(services => services.GetRequiredService<IMediator>()
            .Send(new UpdateCategoryCommand(id, Write("different-slug", nameEn: "Renamed")), CancellationToken.None));

        Assert.True(updated.IsSuccess, updated.Error?.Message);
        Assert.Equal(id, updated.Value!.Id);
        Assert.Equal(created.Value.Slug, updated.Value.Slug);
        Assert.Equal("Renamed", await ScalarAsync<string>("SELECT NameEn FROM Categories WHERE Id = @id", ("@id", id)));
        Assert.Equal(0, await CategoryCountAsync("different-slug"));
    }

    [Fact]
    public async Task Deleting_a_category_reports_how_many_products_block_it_and_unknown_categories_are_not_found()
    {
        var created = await CreateByHandlerAsync(Write("del-" + Token()));
        var id = created.Value!.Id;
        await AddProductAsync(id);

        var blocked = await InScopeAsync(services => services.GetRequiredService<IMediator>()
            .Send(new DeleteCategoryCommand(id), CancellationToken.None));
        var missing = await InScopeAsync(services => services.GetRequiredService<IMediator>()
            .Send(new DeleteCategoryCommand("no-such-category"), CancellationToken.None));

        Assert.Equal(DeleteCategoryCommandHandler.InUseCode, blocked.Error!.Code);
        Assert.Contains("1 product is in it", blocked.Error.Message);
        Assert.Equal(ErrorCodes.NotFound, missing.Error!.Code);
        Assert.Equal(1, await CategoryCountAsync(created.Value.Slug));
    }
}
