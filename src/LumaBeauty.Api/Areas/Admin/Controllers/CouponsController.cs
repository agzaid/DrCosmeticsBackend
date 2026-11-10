using LumaBeauty.Api.Areas.Admin.Infrastructure;
using LumaBeauty.Api.Areas.Admin.Models.Coupons;
using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Common;
using Microsoft.AspNetCore.Mvc;

namespace LumaBeauty.Api.Areas.Admin.Controllers;

/// <summary>
/// Store coupons. This is the reference module: it shows the pattern every other module follows (read it before
/// writing a new one). A list with a filter, a create form, an edit form, post-redirect-get after every change, handler
/// failures shown on the form they came from, and every state change a POST.
/// </summary>
[AdminNav("Coupons", "ticket-perforated", 200, Group = "Marketing")]
public sealed class CouponsController : AdminControllerBase
{
    private const int RecentRedemptions = 20;

    private readonly GetDiscountsQueryHandler _list;
    private readonly GetDiscountDetailsQueryHandler _details;
    private readonly CreateDiscountCommandHandler _create;
    private readonly UpdateDiscountCommandHandler _update;
    private readonly SetDiscountActiveCommandHandler _setActive;
    private readonly IClock _clock;

    public CouponsController(
        GetDiscountsQueryHandler list,
        GetDiscountDetailsQueryHandler details,
        CreateDiscountCommandHandler create,
        UpdateDiscountCommandHandler update,
        SetDiscountActiveCommandHandler setActive,
        IClock clock)
    {
        _list = list;
        _details = details;
        _create = create;
        _update = update;
        _setActive = setActive;
        _clock = clock;
    }

    [HttpGet]
    public async Task<IActionResult> Index(string? status, CancellationToken cancellationToken)
    {
        var now = _clock.UtcNow;
        var rows = (await _list.HandleAsync(cancellationToken))
            .Select(coupon => new CouponRow(coupon, CouponRow.StateOf(coupon, now)))
            .ToList();

        var filter = status is "live" or "off" or "ended" ? status : "all";
        var counts = new Dictionary<string, int>
        {
            ["all"] = rows.Count,
            ["live"] = rows.Count(row => row.State == CouponState.Live),
            ["off"] = rows.Count(row => row.State == CouponState.Inactive),
            ["ended"] = rows.Count(row => row.State is CouponState.Expired or CouponState.UsedUp)
        };

        var shown = filter switch
        {
            "live" => rows.Where(row => row.State == CouponState.Live),
            "off" => rows.Where(row => row.State == CouponState.Inactive),
            "ended" => rows.Where(row => row.State is CouponState.Expired or CouponState.UsedUp),
            _ => rows
        };

        return View(new CouponIndexModel(shown.ToList(), filter, counts));
    }

    [HttpGet]
    public IActionResult Create() => View(new CouponFormModel());

    [HttpPost]
    public async Task<IActionResult> Create(CouponFormModel form, CancellationToken cancellationToken)
    {
        if (ModelState.IsValid)
        {
            var result = await _create.HandleAsync(form.ToWriteDto(), cancellationToken);
            if (result.IsSuccess)
            {
                Flash(FlashLevel.Success, $"Coupon {result.Value!.Code} created.");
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
    public async Task<IActionResult> Edit(string id, CouponFormModel form, CancellationToken cancellationToken)
    {
        // The code is the coupon's identity and comes from the address. Whatever the form says about it is ignored.
        form.Code = id;
        ModelState.Remove(nameof(CouponFormModel.Code));

        if (ModelState.IsValid)
        {
            var result = await _update.HandleAsync(id, form.ToWriteDto(), cancellationToken);
            if (result.IsSuccess)
            {
                Flash(FlashLevel.Success, $"Coupon {result.Value!.Code} saved.");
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
    public Task<IActionResult> Activate(string id, CancellationToken cancellationToken) =>
        SwitchAsync(id, active: true, cancellationToken);

    [HttpPost]
    public Task<IActionResult> Deactivate(string id, CancellationToken cancellationToken) =>
        SwitchAsync(id, active: false, cancellationToken);

    private async Task<IActionResult> SwitchAsync(string id, bool active, CancellationToken cancellationToken)
    {
        var result = await _setActive.HandleAsync(id, active, cancellationToken);
        if (result.IsSuccess)
        {
            Flash(FlashLevel.Success, $"Coupon {result.Value!.Code} switched {(active ? "on" : "off")}.");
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

    /// <summary>The edit page: the form (as posted when it is being shown again) beside the coupon's usage.</summary>
    private async Task<IActionResult> EditPageAsync(string id, CouponFormModel? form, CancellationToken cancellationToken)
    {
        var details = await _details.HandleAsync(id, RecentRedemptions, cancellationToken);
        if (!details.IsSuccess)
        {
            return NotFound();
        }

        var coupon = details.Value!.Discount;
        return View("Edit", new CouponEditModel(form ?? CouponFormModel.From(coupon), coupon, details.Value.Redemptions));
    }
}
