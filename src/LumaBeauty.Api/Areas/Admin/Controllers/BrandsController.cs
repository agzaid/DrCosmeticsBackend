using LumaBeauty.Api.Areas.Admin.Infrastructure;
using LumaBeauty.Api.Areas.Admin.Models.Brands;
using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Common;
using Microsoft.AspNetCore.Mvc;

namespace LumaBeauty.Api.Areas.Admin.Controllers;

/// <summary>
/// Product brands: the list with how many products each carries, the create and edit form (name, origin, logo), and
/// delete, which only works for a brand no product uses. The storefront's brand list reads the same rows, so a change
/// here shows there at once.
/// </summary>
[AdminNav("Brands", "award", 110, Group = "Catalog")]
public sealed class BrandsController : AdminControllerBase
{
    private readonly GetBrandsAdminQueryHandler _list;
    private readonly GetBrandAdminQueryHandler _details;
    private readonly CreateBrandCommandHandler _create;
    private readonly UpdateBrandCommandHandler _update;
    private readonly DeleteBrandCommandHandler _delete;
    private readonly UploadImageCommandHandler _upload;

    public BrandsController(
        GetBrandsAdminQueryHandler list,
        GetBrandAdminQueryHandler details,
        CreateBrandCommandHandler create,
        UpdateBrandCommandHandler update,
        DeleteBrandCommandHandler delete,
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
        View(new BrandIndexModel(await _list.HandleAsync(cancellationToken)));

    [HttpGet]
    public IActionResult Create() => View(new BrandFormModel());

    [HttpPost]
    public async Task<IActionResult> Create(BrandFormModel form, CancellationToken cancellationToken)
    {
        if (ModelState.IsValid && await StoreLogoAsync(form, cancellationToken))
        {
            var result = await _create.HandleAsync(form.ToWriteDto(), cancellationToken);
            if (result.IsSuccess)
            {
                Flash(FlashLevel.Success, $"Brand {result.Value!.Name} created.");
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
    public async Task<IActionResult> Edit(string id, BrandFormModel form, CancellationToken cancellationToken)
    {
        if (ModelState.IsValid && await StoreLogoAsync(form, cancellationToken))
        {
            var result = await _update.HandleAsync(id, form.ToWriteDto(), cancellationToken);
            if (result.IsSuccess)
            {
                Flash(FlashLevel.Success, $"Brand {result.Value!.Name} saved.");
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
            Flash(FlashLevel.Success, $"Brand {result.Value!.Name} deleted.");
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
    /// Uploads the chosen logo file and makes its address the form's logo address, so the form shows (and a retry
    /// keeps) the stored image rather than uploading it again. False, with the reason on the file field, when it was refused.
    /// </summary>
    private async Task<bool> StoreLogoAsync(BrandFormModel form, CancellationToken cancellationToken)
    {
        if (form.LogoFile is null)
        {
            return true;
        }

        await using var content = form.LogoFile.OpenReadStream();
        var uploaded = await _upload.HandleAsync(content, form.LogoFile.ContentType, cancellationToken);
        if (!uploaded.IsSuccess)
        {
            ModelState.AddModelError(nameof(BrandFormModel.LogoFile), uploaded.Error!.Message);
            return false;
        }

        form.LogoUrl = uploaded.Value!.Url;
        form.LogoFile = null;
        ModelState.Remove(nameof(BrandFormModel.LogoUrl));
        return true;
    }

    private async Task<IActionResult> EditPageAsync(string id, BrandFormModel? form, CancellationToken cancellationToken)
    {
        var details = await _details.HandleAsync(id, cancellationToken);
        if (!details.IsSuccess)
        {
            return NotFound();
        }

        return View("Edit", new BrandEditModel(form ?? BrandFormModel.From(details.Value!), details.Value!));
    }
}
