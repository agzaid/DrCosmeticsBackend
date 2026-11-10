using LumaBeauty.Api.Areas.Admin.Infrastructure;
using LumaBeauty.Api.Areas.Admin.Models.Categories;
using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Common;
using Microsoft.AspNetCore.Mvc;

namespace LumaBeauty.Api.Areas.Admin.Controllers;

/// <summary>
/// Product categories: the list with how many products each holds, the create and edit form (slug, English and Arabic
/// names and descriptions, icon, image), and delete, which only works for a category no product is in. The storefront's
/// category list (and its navigation) reads the same rows, so a change here shows there at once.
/// </summary>
[AdminNav("Categories", "tags", 120, Group = "Catalog")]
public sealed class CategoriesController : AdminControllerBase
{
    private readonly GetCategoriesAdminQueryHandler _list;
    private readonly GetCategoryAdminQueryHandler _details;
    private readonly CreateCategoryCommandHandler _create;
    private readonly UpdateCategoryCommandHandler _update;
    private readonly DeleteCategoryCommandHandler _delete;
    private readonly UploadImageCommandHandler _upload;

    public CategoriesController(
        GetCategoriesAdminQueryHandler list,
        GetCategoryAdminQueryHandler details,
        CreateCategoryCommandHandler create,
        UpdateCategoryCommandHandler update,
        DeleteCategoryCommandHandler delete,
        UploadImageCommandHandler upload)
    {
        _list = list;
        _details = details;
        _create = create;
        _update = update;
        _delete = delete;
        _upload = upload;
    }

    [HttpGet]
    public async Task<IActionResult> Index(CancellationToken cancellationToken) =>
        View(new CategoryIndexModel(await _list.HandleAsync(cancellationToken)));

    [HttpGet]
    public IActionResult Create() => View(new CategoryFormModel());

    [HttpPost]
    public async Task<IActionResult> Create(CategoryFormModel form, CancellationToken cancellationToken)
    {
        if (ModelState.IsValid && await StoreImageAsync(form, cancellationToken))
        {
            var result = await _create.HandleAsync(form.ToWriteDto(), cancellationToken);
            if (result.IsSuccess)
            {
                Flash(FlashLevel.Success, $"Category {result.Value!.Name.En} created.");
                return RedirectToAction(nameof(Index));
            }

            ModelState.AddAppError(result.Error!);
        }

        return View(form);
    }

    [HttpGet]
    public async Task<IActionResult> Edit(string id, CancellationToken cancellationToken) =>
        await EditPageAsync(id, form: null, cancellationToken);

    [HttpPost]
    public async Task<IActionResult> Edit([FromRoute] string id, CategoryFormModel form, CancellationToken cancellationToken)
    {
        // The slug is the category's identity and comes from the address. Whatever the form says about it is ignored.
        form.Slug = id;
        ModelState.Remove(nameof(CategoryFormModel.Slug));

        if (ModelState.IsValid && await StoreImageAsync(form, cancellationToken))
        {
            var result = await _update.HandleAsync(id, form.ToWriteDto(), cancellationToken);
            if (result.IsSuccess)
            {
                Flash(FlashLevel.Success, $"Category {result.Value!.Name.En} saved.");
                return RedirectToAction(nameof(Index));
            }

            if (result.Error!.Code == ErrorCodes.NotFound)
            {
                return NotFound();
            }

            ModelState.AddAppError(result.Error);
        }

        return await EditPageAsync(id, form, cancellationToken);
    }

    [HttpPost]
    public async Task<IActionResult> Delete(string id, CancellationToken cancellationToken)
    {
        var result = await _delete.HandleAsync(id, cancellationToken);
        if (result.IsSuccess)
        {
            Flash(FlashLevel.Success, $"Category {result.Value!.Name.En} deleted.");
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
    /// Uploads the chosen image file and makes its address the form's image address, so the form shows (and a retry
    /// keeps) the stored image rather than uploading it again. False, with the reason on the file field, when it was refused.
    /// </summary>
    private async Task<bool> StoreImageAsync(CategoryFormModel form, CancellationToken cancellationToken)
    {
        if (form.ImageFile is null)
        {
            return true;
        }

        await using var content = form.ImageFile.OpenReadStream();
        var uploaded = await _upload.HandleAsync(content, form.ImageFile.ContentType, cancellationToken);
        if (!uploaded.IsSuccess)
        {
            ModelState.AddModelError(nameof(CategoryFormModel.ImageFile), uploaded.Error!.Message);
            return false;
        }

        form.ImageUrl = uploaded.Value!.Url;
        form.ImageFile = null;
        ModelState.Remove(nameof(CategoryFormModel.ImageUrl));
        return true;
    }

    private async Task<IActionResult> EditPageAsync(string id, CategoryFormModel? form, CancellationToken cancellationToken)
    {
        var details = await _details.HandleAsync(id, cancellationToken);
        if (!details.IsSuccess)
        {
            return NotFound();
        }

        var category = details.Value!;
        if (form is not null)
        {
            form.Slug = category.Id;
        }

        return View("Edit", new CategoryEditModel(form ?? CategoryFormModel.From(category), category));
    }
}
