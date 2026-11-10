using LumaBeauty.Api.Areas.Admin.Infrastructure;
using LumaBeauty.Api.Areas.Admin.Models.Products;
using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Catalog;
using LumaBeauty.Application.Common;
using LumaBeauty.Domain.Catalog;
using Microsoft.AspNetCore.Mvc;

namespace LumaBeauty.Api.Areas.Admin.Controllers;

/// <summary>
/// The product catalogue: list, create, edit (with variants and images), archive and restore. Stock is not edited here:
/// a new variant opens with the stock typed on the form, an existing one keeps what the shelf holds and is changed
/// through the Stock pages.
/// </summary>
[AdminNav("Products", "box-seam", 100, Group = "Catalog")]
public sealed class ProductsController : AdminControllerBase
{
    private const int PageSize = 24;

    private static readonly string[] Sorts = { "newest", "featured", "priceAsc", "priceDesc", "bestSellers" };

    private readonly GetAdminProductsQueryHandler _list;
    private readonly GetProductDetailsQueryHandler _details;
    private readonly CreateProductCommandHandler _create;
    private readonly UpdateProductCommandHandler _update;
    private readonly ArchiveProductCommandHandler _archive;
    private readonly RestoreProductCommandHandler _restore;
    private readonly UploadImageCommandHandler _upload;
    private readonly GetReferenceDataQueryHandler _reference;

    public ProductsController(
        GetAdminProductsQueryHandler list,
        GetProductDetailsQueryHandler details,
        CreateProductCommandHandler create,
        UpdateProductCommandHandler update,
        ArchiveProductCommandHandler archive,
        RestoreProductCommandHandler restore,
        UploadImageCommandHandler upload,
        GetReferenceDataQueryHandler reference)
    {
        _list = list;
        _details = details;
        _create = create;
        _update = update;
        _archive = archive;
        _restore = restore;
        _upload = upload;
        _reference = reference;
    }

    [HttpGet]
    public async Task<IActionResult> Index(
        string? search, string? status, string? category, string? brand, string? sort, int page = 1,
        CancellationToken cancellationToken = default)
    {
        var filter = new ProductFilter(
            string.IsNullOrWhiteSpace(search) ? null : search.Trim(),
            status is "published" or "archived" ? status : "all",
            string.IsNullOrWhiteSpace(category) ? null : category,
            string.IsNullOrWhiteSpace(brand) ? null : brand,
            sort is not null && Sorts.Contains(sort) ? sort : "newest");
        page = Paging.ClampPage(page);

        var result = await _list.HandleAsync(
            new ProductSearchRequest
            {
                Search = filter.Search,
                Status = filter.Status,
                Category = filter.Category,
                Brand = filter.Brand,
                Sort = filter.Sort,
                Page = page,
                PageSize = PageSize
            },
            cancellationToken);

        var categories = await _reference.GetCategoriesAsync(cancellationToken);
        var brands = await _reference.GetBrandsAsync(cancellationToken);
        var categoryNames = categories.ToDictionary(item => item.Id, item => item.Name.En);

        var found = result.Value!;
        var rows = found.Products
            .Select(product => new ProductRow(product, categoryNames.GetValueOrDefault(product.Category, product.Category)))
            .ToList();

        return View(new ProductIndexModel(rows, filter, page, PageSize, found.Total, brands, categories));
    }

    [HttpGet]
    public async Task<IActionResult> Create(CancellationToken cancellationToken)
    {
        var form = new ProductForm();
        form.Variants.Add(new VariantForm { Stock = 0 });
        return await CreatePageAsync(form, cancellationToken);
    }

    [HttpPost]
    public async Task<IActionResult> Create(
        ProductForm form, List<IFormFile>? uploads, CancellationToken cancellationToken)
    {
        // A page cannot name an identity for a variant that does not exist yet.
        foreach (var variant in form.Variants)
        {
            variant.Id = null;
        }

        if (ModelState.IsValid && await StoreUploadsAsync(form, uploads, cancellationToken))
        {
            var write = ToWriteDto(form, rating: 0m, reviewsCount: 0, existing: null);
            var result = await _create.HandleAsync(write, cancellationToken);
            if (result.IsSuccess)
            {
                Flash(FlashLevel.Success, $"Product \"{result.Value!.Name.En}\" created.");
                return RedirectToAction(nameof(Index));
            }

            AddErrors(result.Error!, form);
        }

        return await CreatePageAsync(form, cancellationToken);
    }

    [HttpGet]
    public async Task<IActionResult> Edit(string id, CancellationToken cancellationToken)
    {
        var details = await _details.HandleAsync(id, includeArchived: true, cancellationToken);
        return details.IsSuccess
            ? await EditPageAsync(details.Value!, ProductForm.From(details.Value!), cancellationToken)
            : NotFound();
    }

    [HttpPost]
    public async Task<IActionResult> Edit(
        string id, ProductForm form, List<IFormFile>? uploads, CancellationToken cancellationToken)
    {
        var details = await _details.HandleAsync(id, includeArchived: true, cancellationToken);
        if (!details.IsSuccess)
        {
            return NotFound();
        }

        var stored = details.Value!;

        if (ModelState.IsValid && await StoreUploadsAsync(form, uploads, cancellationToken))
        {
            var write = ToWriteDto(form, stored.Rating, stored.ReviewsCount, stored);
            var result = await _update.HandleAsync(id, write, cancellationToken);
            if (result.IsSuccess)
            {
                Flash(FlashLevel.Success, $"Product \"{result.Value!.Name.En}\" saved.");
                return RedirectToAction(nameof(Index));
            }

            if (result.Error!.Code == ErrorCodes.NotFound)
            {
                return NotFound();
            }

            AddErrors(result.Error, form);
        }

        return await EditPageAsync(stored, form, cancellationToken);
    }

    [HttpPost]
    public async Task<IActionResult> Archive(string id, CancellationToken cancellationToken)
    {
        var result = await _archive.HandleAsync(id, cancellationToken);
        return AfterStatusChange(result, "archived", "It no longer appears in the store.");
    }

    [HttpPost]
    public async Task<IActionResult> Restore(string id, CancellationToken cancellationToken)
    {
        var result = await _restore.HandleAsync(id, cancellationToken);
        return AfterStatusChange(result, "restored", "It appears in the store again.");
    }

    private IActionResult AfterStatusChange(Result<ProductDto> result, string verb, string consequence)
    {
        if (result.IsSuccess)
        {
            Flash(FlashLevel.Success, $"Product \"{result.Value!.Name.En}\" {verb}. {consequence}");
        }
        else if (result.Error!.Code == ErrorCodes.NotFound)
        {
            return NotFound();
        }
        else
        {
            Flash(FlashLevel.Error, result.Error.Message);
        }

        return RedirectToAction(nameof(Index));
    }

    /// <summary>
    /// Saves the chosen files through the upload handler and appends their addresses to the image list. They are kept on
    /// the form even when the product itself is then refused, so nothing has to be uploaded twice.
    /// </summary>
    private async Task<bool> StoreUploadsAsync(
        ProductForm form, List<IFormFile>? uploads, CancellationToken cancellationToken)
    {
        var ok = true;
        foreach (var file in uploads?.Where(file => file.Length > 0) ?? Enumerable.Empty<IFormFile>())
        {
            await using var stream = file.OpenReadStream();
            var stored = await _upload.HandleAsync(stream, file.ContentType, cancellationToken);
            if (stored.IsSuccess)
            {
                form.Images.Add(stored.Value!.Url);
            }
            else
            {
                ok = false;
                ModelState.AddModelError("Uploads", $"{Path.GetFileName(file.FileName)}: {stored.Error!.Message}");
            }
        }

        return ok;
    }

    /// <summary>
    /// Builds what the handlers take. Stock, rating and review count are the server's: an existing variant keeps the stock
    /// on the shelf right now, whatever the page posted, and the product keeps its stored rating.
    /// </summary>
    private static ProductWriteDto ToWriteDto(ProductForm form, decimal rating, int reviewsCount, ProductDto? existing)
    {
        var variants = form.Variants
            .Select(variant =>
            {
                var current = variant.IsExisting
                    ? existing?.Variants.FirstOrDefault(item => item.Id == variant.Id)
                    : null;
                return variant.ToWriteDto(current?.Stock ?? variant.Stock ?? 0);
            })
            .ToList();

        return new ProductWriteDto(
            form.Name?.ToDto(),
            form.Brand,
            form.Category,
            form.SubCategory,
            form.Description?.ToDto(),
            form.Ingredients?.ToDto(),
            form.HowToUse?.ToDto(),
            form.Price ?? 0m,
            form.OriginalPrice,
            rating,
            reviewsCount,
            form.ImageUrls(),
            form.SkinType,
            string.IsNullOrWhiteSpace(form.Finish) ? null : form.Finish,
            string.IsNullOrWhiteSpace(form.Coverage) ? null : form.Coverage,
            string.IsNullOrWhiteSpace(form.ShadeFamily) ? null : form.ShadeFamily,
            form.IsFeatured,
            form.IsNewArrival,
            form.IsBestSeller,
            form.Status,
            variants);
    }

    /// <summary>
    /// Shows a handler's failure on the form. A SKU already used by another product comes back from the handler as one
    /// message about the SKU (not about a row); it is put beside the row that holds that SKU.
    /// </summary>
    private void AddErrors(AppError error, ProductForm form)
    {
        if (error.Code == ErrorCodes.SkuAlreadyExists)
        {
            var placed = false;
            for (var i = 0; i < form.Variants.Count; i++)
            {
                var sku = ProductVariant.NormalizeSku(form.Variants[i].Sku);
                if (sku.Length > 0 && error.Message.Contains($"'{sku}'", StringComparison.Ordinal))
                {
                    ModelState.AddModelError($"Variants[{i}].Sku", error.Message);
                    placed = true;
                }
            }

            if (placed)
            {
                return;
            }
        }

        ModelState.AddAppError(error);
    }

    private async Task<IActionResult> CreatePageAsync(ProductForm form, CancellationToken cancellationToken) =>
        View("Create", await EditorAsync(form, existing: null, cancellationToken));

    private async Task<IActionResult> EditPageAsync(
        ProductDto stored, ProductForm form, CancellationToken cancellationToken)
    {
        // Shelf stock is shown from the store, never from what a page posted.
        foreach (var variant in form.Variants.Where(variant => variant.IsExisting))
        {
            variant.CurrentStock = stored.Variants.FirstOrDefault(item => item.Id == variant.Id)?.Stock;
        }

        return View("Edit", await EditorAsync(form, stored, cancellationToken));
    }

    private async Task<ProductEditorModel> EditorAsync(
        ProductForm form, ProductDto? existing, CancellationToken cancellationToken) =>
        new(
            form,
            await _reference.GetBrandsAsync(cancellationToken),
            await _reference.GetCategoriesAsync(cancellationToken),
            existing);
}
