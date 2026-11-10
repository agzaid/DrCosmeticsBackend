using LumaBeauty.Api.Areas.Admin.Infrastructure;
using LumaBeauty.Api.Areas.Admin.Models.Stock;
using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Common;
using Microsoft.AspNetCore.Mvc;

namespace LumaBeauty.Api.Areas.Admin.Controllers;

/// <summary>
/// Stock of every variant: the list, the guarded adjustment and the ledger of every change. Stock only ever changes
/// through <see cref="AdjustInventoryCommandHandler"/> (guarded UPDATE, transaction, ledger row); this controller just
/// asks it and shows what it says.
/// </summary>
[AdminNav("Inventory", "boxes", 130, Group = "Catalog")]
public sealed class StockController : AdminControllerBase
{
    private const int ListPageSize = 24;
    private const int LedgerPageSize = 30;

    private readonly GetStockListQueryHandler _list;
    private readonly GetStockVariantQueryHandler _variant;
    private readonly GetStockLedgerQueryHandler _ledger;
    private readonly AdjustInventoryCommandHandler _adjust;

    public StockController(
        GetStockListQueryHandler list,
        GetStockVariantQueryHandler variant,
        GetStockLedgerQueryHandler ledger,
        AdjustInventoryCommandHandler adjust)
    {
        _list = list;
        _variant = variant;
        _ledger = ledger;
        _adjust = adjust;
    }

    [HttpGet]
    public async Task<IActionResult> Index([FromQuery] StockListQuery query, CancellationToken cancellationToken)
    {
        var page = await _list.HandleAsync(query.ToRequest(ListPageSize), cancellationToken);
        return View(new StockIndexModel(page, query));
    }

    // The action is called "Adjust" on the address (/admin/stock/adjust/{id}); the method that shows the form is named
    // differently because a GET must never have a name that says it changes data.
    [HttpGet]
    [ActionName("Adjust")]
    public async Task<IActionResult> ShowAdjustment(
        string id, [FromQuery] StockListQuery query, CancellationToken cancellationToken)
    {
        var variant = await _variant.HandleAsync(id, cancellationToken);
        if (!variant.IsSuccess)
        {
            return NotFound();
        }

        var form = new StockAdjustForm { ExpectedVersion = variant.Value!.Version, List = query };
        return View("Adjust", new StockAdjustModel(variant.Value, form));
    }

    [HttpPost]
    public async Task<IActionResult> Adjust(string id, StockAdjustForm form, CancellationToken cancellationToken)
    {
        var loaded = await _variant.HandleAsync(id, cancellationToken);
        if (!loaded.IsSuccess)
        {
            return NotFound();
        }

        var variant = loaded.Value!;
        if (form.IsExact && string.IsNullOrWhiteSpace(form.ExpectedVersion))
        {
            ModelState.AddModelError(
                nameof(StockAdjustForm.ExpectedVersion), "The page did not say which stock it showed. Reload and try again.");
        }

        if (!ModelState.IsValid)
        {
            return View("Adjust", new StockAdjustModel(variant, form));
        }

        // The product comes from the variant, never from the form; a change by +/- N ignores the row version (the
        // guarded update only refuses to go below zero) while an exact count must name the version it was based on.
        var request = new InventoryAdjustRequest(
            variant.ProductId,
            variant.VariantId,
            form.IsExact ? null : form.Delta,
            form.IsExact ? form.NewStock : null,
            form.IsExact ? form.ExpectedVersion : null,
            StockReasons.Compose(form.ReasonPreset!, form.ReasonNote));

        var result = await _adjust.HandleAsync(request, ActorId, cancellationToken);
        if (result.IsSuccess)
        {
            await FlashChangeAsync(variant, cancellationToken);
            return RedirectToAction(nameof(Index), form.List.ToRouteValues());
        }

        var error = result.Error!;
        if (error.Code == ErrorCodes.NotFound)
        {
            return NotFound();
        }

        if (error.Code == ErrorCodes.InventoryConflict)
        {
            // Show the stock as it is now beside the refusal.
            var fresh = (await _variant.HandleAsync(id, cancellationToken)).Value ?? variant;
            ExplainConflict(form, fresh);
            if (!form.IsExact)
            {
                // The page now shows the current stock; a later exact count starts from its version.
                form.ExpectedVersion = fresh.Version;
                ModelState.Remove(nameof(StockAdjustForm.ExpectedVersion));
            }

            return View("Adjust", new StockAdjustModel(fresh, form));
        }

        ModelState.AddAppError(error);
        return View("Adjust", new StockAdjustModel(variant, form));
    }

    [HttpGet]
    public async Task<IActionResult> Ledger([FromQuery] StockLedgerQuery query, CancellationToken cancellationToken)
    {
        var page = await _ledger.HandleAsync(query.ToRequest(null, LedgerPageSize), cancellationToken);
        return View("Ledger", new StockLedgerModel(page, query, null));
    }

    [HttpGet]
    public async Task<IActionResult> History(
        string id, [FromQuery] StockLedgerQuery query, CancellationToken cancellationToken)
    {
        var variant = await _variant.HandleAsync(id, cancellationToken);
        if (!variant.IsSuccess)
        {
            return NotFound();
        }

        var page = await _ledger.HandleAsync(query.ToRequest(variant.Value!.VariantId, LedgerPageSize), cancellationToken);
        return View("Ledger", new StockLedgerModel(page, query, variant.Value));
    }

    /// <summary>"SKU: 12 -> 20", from the ledger row the adjustment has just written.</summary>
    private async Task FlashChangeAsync(StockVariantDto variant, CancellationToken cancellationToken)
    {
        var latest = (await _ledger.HandleAsync(
            new StockLedgerRequest(variant.VariantId, null, null, null, null, 1, 1), cancellationToken)).Items.FirstOrDefault();

        Flash(
            FlashLevel.Success,
            latest is null
                ? $"{variant.Sku}: stock updated."
                : $"{variant.Sku}: {latest.PreviousStock} -> {latest.NewStock}");
    }

    /// <summary>
    /// The handler reports one refusal, "the stock was modified", both for an exact count based on a stale version and
    /// for a change that would take the stock below zero. Told apart by what the stock is now.
    /// </summary>
    private void ExplainConflict(StockAdjustForm form, StockVariantDto now)
    {
        if (form.IsExact)
        {
            ModelState.AddModelError(
                nameof(StockAdjustForm.ExpectedVersion),
                $"The stock changed while you were working: it is now {now.Stock}. Nothing was saved. "
                + "Reload this page to see the current stock, then enter the count again.");
        }
        else if (now.Stock + form.Delta!.Value < 0)
        {
            ModelState.AddModelError(
                nameof(StockAdjustForm.Delta),
                $"Cannot remove {-form.Delta.Value}: only {now.Stock} in stock. Stock cannot go below zero.");
        }
        else
        {
            ModelState.AddModelError(
                string.Empty,
                $"The stock changed while you were working: it is now {now.Stock}. Nothing was saved. Check it and try again.");
        }
    }
}
