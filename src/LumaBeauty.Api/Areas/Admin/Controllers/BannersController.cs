using LumaBeauty.Api.Areas.Admin.Infrastructure;
using LumaBeauty.Api.Areas.Admin.Models.Banners;
using LumaBeauty.Api.Areas.Admin.Models.Coupons;
using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Catalog;
using LumaBeauty.Application.Common;
using Microsoft.AspNetCore.Mvc;

namespace LumaBeauty.Api.Areas.Admin.Controllers;

/// <summary>
/// The promotional banners of the storefront's home page: their order, content, picture, target category and linked
/// coupon. Every change goes through a handler that keeps the order contiguous (1..N), so what this list shows is what
/// the public banners endpoint serves, in the same order.
/// </summary>
[AdminNav("Banners", "images", 210, Group = "Marketing")]
public sealed class BannersController : AdminControllerBase
{
    private readonly GetReferenceDataQueryHandler _reference;
    private readonly GetDiscountsQueryHandler _coupons;
    private readonly GetBannerQueryHandler _details;
    private readonly CreateBannerCommandHandler _create;
    private readonly UpdateBannerCommandHandler _update;
    private readonly DeleteBannerCommandHandler _delete;
    private readonly MoveBannerCommandHandler _move;
    private readonly SetBannerActiveCommandHandler _setActive;
    private readonly UploadImageCommandHandler _upload;
    private readonly IClock _clock;

    public BannersController(
        GetReferenceDataQueryHandler reference,
        GetDiscountsQueryHandler coupons,
        GetBannerQueryHandler details,
        CreateBannerCommandHandler create,
        UpdateBannerCommandHandler update,
        DeleteBannerCommandHandler delete,
        MoveBannerCommandHandler move,
        SetBannerActiveCommandHandler setActive,
        UploadImageCommandHandler upload,
        IClock clock)
    {
        _reference = reference;
        _coupons = coupons;
        _details = details;
        _create = create;
        _update = update;
        _delete = delete;
        _move = move;
        _setActive = setActive;
        _upload = upload;
        _clock = clock;
    }

    [HttpGet]
    public async Task<IActionResult> Index(CancellationToken cancellationToken)
    {
        var banners = await _reference.GetBannersAsync(activeOnly: false, cancellationToken);
        var categories = (await _reference.GetCategoriesAsync(cancellationToken))
            .ToDictionary(category => category.Id, StringComparer.Ordinal);
        var now = _clock.UtcNow;
        var coupons = (await _coupons.HandleAsync(cancellationToken))
            .ToDictionary(coupon => coupon.Code, StringComparer.OrdinalIgnoreCase);

        var rows = banners
            .Select((banner, index) => new BannerRow(
                banner,
                index + 1,
                banner.CtaCategory is null
                    ? null
                    : categories.TryGetValue(banner.CtaCategory, out var category) ? category.Name.En : banner.CtaCategory,
                banner.DiscountCode is not null && coupons.TryGetValue(banner.DiscountCode, out var coupon)
                    ? new CouponRow(coupon, CouponRow.StateOf(coupon, now))
                    : null))
            .ToList();

        return View(new BannerIndexModel(rows, banners.Count(banner => banner.Active)));
    }

    [HttpGet]
    public async Task<IActionResult> Create(CancellationToken cancellationToken) =>
        View("Form", await PageAsync(new BannerFormModel(), id: null, cancellationToken));

    [HttpPost]
    public async Task<IActionResult> Create(BannerFormModel form, CancellationToken cancellationToken)
    {
        if (ModelState.IsValid && await UploadPictureAsync(form, cancellationToken))
        {
            var result = await _create.HandleAsync(form.ToWriteDto(), cancellationToken);
            if (result.IsSuccess)
            {
                Flash(FlashLevel.Success, $"Banner \"{result.Value!.Title.En}\" added at the end of the list.");
                return RedirectToAction(nameof(Index));
            }

            ModelState.AddAppError(result.Error!);
        }

        return View("Form", await PageAsync(form, id: null, cancellationToken));
    }

    [HttpGet]
    public async Task<IActionResult> Edit(string id, CancellationToken cancellationToken)
    {
        var banner = await _details.HandleAsync(id, cancellationToken);
        return banner.IsSuccess
            ? View("Form", await PageAsync(BannerFormModel.From(banner.Value!), id, cancellationToken))
            : NotFound();
    }

    [HttpPost]
    public async Task<IActionResult> Edit(string id, BannerFormModel form, CancellationToken cancellationToken)
    {
        // Checked before anything is uploaded: a picture sent for a banner that does not exist is not stored.
        if (!(await _details.HandleAsync(id, cancellationToken)).IsSuccess)
        {
            return NotFound();
        }

        if (ModelState.IsValid && await UploadPictureAsync(form, cancellationToken))
        {
            var result = await _update.HandleAsync(id, form.ToWriteDto(), cancellationToken);
            if (result.IsSuccess)
            {
                Flash(FlashLevel.Success, $"Banner \"{result.Value!.Title.En}\" saved.");
                return RedirectToAction(nameof(Index));
            }

            if (result.Error!.Code == ErrorCodes.NotFound)
            {
                return NotFound();
            }

            ModelState.AddAppError(result.Error);
        }

        return View("Form", await PageAsync(form, id, cancellationToken));
    }

    [HttpPost]
    public Task<IActionResult> MoveUp(string id, CancellationToken cancellationToken) =>
        MoveAsync(id, BannerMoveDirection.Up, cancellationToken);

    [HttpPost]
    public Task<IActionResult> MoveDown(string id, CancellationToken cancellationToken) =>
        MoveAsync(id, BannerMoveDirection.Down, cancellationToken);

    [HttpPost]
    public Task<IActionResult> Activate(string id, CancellationToken cancellationToken) =>
        SwitchAsync(id, active: true, cancellationToken);

    [HttpPost]
    public Task<IActionResult> Deactivate(string id, CancellationToken cancellationToken) =>
        SwitchAsync(id, active: false, cancellationToken);

    [HttpPost]
    public async Task<IActionResult> Delete(string id, CancellationToken cancellationToken)
    {
        var result = await _delete.HandleAsync(id, cancellationToken);
        if (result.IsSuccess)
        {
            Flash(FlashLevel.Success, $"Banner \"{result.Value!.Title.En}\" deleted.");
            return RedirectToAction(nameof(Index));
        }

        return Failed(result.Error!);
    }

    private async Task<IActionResult> MoveAsync(
        string id, BannerMoveDirection direction, CancellationToken cancellationToken)
    {
        var result = await _move.HandleAsync(id, direction, cancellationToken);
        if (!result.IsSuccess)
        {
            return Failed(result.Error!);
        }

        var title = result.Value!.Banner.Title.En;
        if (result.Value.Moved)
        {
            Flash(FlashLevel.Success, $"Banner \"{title}\" moved {(direction == BannerMoveDirection.Up ? "up" : "down")}.");
        }
        else
        {
            Flash(
                FlashLevel.Info,
                $"Banner \"{title}\" is already {(direction == BannerMoveDirection.Up ? "first" : "last")}; nothing changed.");
        }

        return RedirectToAction(nameof(Index));
    }

    private async Task<IActionResult> SwitchAsync(string id, bool active, CancellationToken cancellationToken)
    {
        var result = await _setActive.HandleAsync(id, active, cancellationToken);
        if (!result.IsSuccess)
        {
            return Failed(result.Error!);
        }

        Flash(FlashLevel.Success, $"Banner \"{result.Value!.Title.En}\" switched {(active ? "on" : "off")}.");
        return RedirectToAction(nameof(Index));
    }

    private IActionResult Failed(AppError error)
    {
        if (error.Code == ErrorCodes.NotFound)
        {
            return NotFound();
        }

        Flash(FlashLevel.Error, error.Message);
        return RedirectToAction(nameof(Index));
    }

    /// <summary>
    /// A chosen picture is stored first and its address becomes the form's image, so the page shows it again if
    /// another field is wrong. A refused picture is reported beside the file field.
    /// </summary>
    private async Task<bool> UploadPictureAsync(BannerFormModel form, CancellationToken cancellationToken)
    {
        if (form.ImageFile is not { Length: > 0 } file)
        {
            return true;
        }

        await using var content = file.OpenReadStream();
        var uploaded = await _upload.HandleAsync(content, file.ContentType, cancellationToken);
        if (!uploaded.IsSuccess)
        {
            ModelState.AddModelError(nameof(BannerFormModel.ImageFile), uploaded.Error!.Message);
            return false;
        }

        form.ImageUrl = uploaded.Value!.Url;
        ModelState.Remove(nameof(BannerFormModel.ImageUrl));
        return true;
    }

    private async Task<BannerPageModel> PageAsync(BannerFormModel form, string? id, CancellationToken cancellationToken) =>
        BannerPageModel.Build(
            form,
            id,
            await _reference.GetCategoriesAsync(cancellationToken),
            await _coupons.HandleAsync(cancellationToken),
            _clock.UtcNow);
}
