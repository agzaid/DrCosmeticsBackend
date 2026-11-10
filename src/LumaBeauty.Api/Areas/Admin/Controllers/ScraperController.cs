using LumaBeauty.Api.Areas.Admin.Infrastructure;
using LumaBeauty.Api.Areas.Admin.Models.Scraper;
using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Common;
using Microsoft.AspNetCore.Mvc;

namespace LumaBeauty.Api.Areas.Admin.Controllers;

/// <summary>
/// The price scraper: each variant can be linked to the product page of another shop; the server reads the price that
/// page shows, the list compares it with ours, and an administrator can apply it (less a reduction) to the variant.
/// Reading a page and changing a price are POSTs behind the antiforgery token; nothing here is a GET that does either.
/// What gets fetched, from where and how safely, is the handlers' and the scraping engine's business.
/// </summary>
[AdminNav("Price scraper", "radar", 140, Group = "Catalog")]
public sealed class ScraperController : AdminControllerBase
{
    private const int ListPageSize = 24;
    private const int SkippedShown = 5;

    private readonly GetCompetitorLinksQueryHandler _list;
    private readonly GetCompetitorTargetsQueryHandler _targets;
    private readonly GetCompetitorHistoryQueryHandler _history;
    private readonly SetCompetitorLinkCommandHandler _setLink;
    private readonly ScrapeCompetitorPriceCommandHandler _scrape;
    private readonly ApplyCompetitorPriceCommandHandler _apply;
    private readonly ApplyAllCompetitorPricesCommandHandler _applyAll;
    private readonly IClock _clock;

    public ScraperController(
        GetCompetitorLinksQueryHandler list,
        GetCompetitorTargetsQueryHandler targets,
        GetCompetitorHistoryQueryHandler history,
        SetCompetitorLinkCommandHandler setLink,
        ScrapeCompetitorPriceCommandHandler scrape,
        ApplyCompetitorPriceCommandHandler apply,
        ApplyAllCompetitorPricesCommandHandler applyAll,
        IClock clock)
    {
        _list = list;
        _targets = targets;
        _history = history;
        _setLink = setLink;
        _scrape = scrape;
        _apply = apply;
        _applyAll = applyAll;
        _clock = clock;
    }

    /// <summary>True for a request made by the page's script (it asks for JSON; a form post asks for a redirect).</summary>
    private bool FromScript => Request.Headers["X-Requested-With"] == "XMLHttpRequest";

    [HttpGet]
    public async Task<IActionResult> Index([FromQuery] ScraperListQuery query, CancellationToken cancellationToken)
    {
        var page = await _list.HandleAsync(query.ToRequest(ListPageSize), cancellationToken);
        var now = _clock.UtcNow;
        return View(new ScraperIndexModel(page, query, page.Items.Select(row => new RowView(row, now)).ToList()));
    }

    /// <summary>Every linked variant, for the page's "check all" loop.</summary>
    [HttpGet]
    public async Task<IActionResult> Targets(CancellationToken cancellationToken)
    {
        var targets = await _targets.HandleAsync(cancellationToken);
        return Json(targets.Select(target => new ScrapeTarget(target.VariantId, target.Label)).ToList());
    }

    [HttpGet]
    public async Task<IActionResult> History(string id, [FromQuery] ScraperListQuery query, CancellationToken cancellationToken)
    {
        var result = await _history.HandleAsync(id, cancellationToken);
        if (!result.IsSuccess)
        {
            return NotFound();
        }

        return View(new ScraperHistoryModel(new RowView(result.Value!.Row, _clock.UtcNow), result.Value.Readings, query));
    }

    [HttpPost]
    public async Task<IActionResult> SaveLink(string id, LinkForm form, CancellationToken cancellationToken)
    {
        var result = await _setLink.HandleAsync(id, form.Url, cancellationToken);

        if (result.IsSuccess)
        {
            Flash(
                FlashLevel.Success,
                result.Value!.Removed
                    ? "The link was removed."
                    : result.Value.Url is null
                        ? "There was no link to remove."
                        : "The link was saved. Check the price to read it.");
        }
        else if (result.Error!.Code == ErrorCodes.NotFound)
        {
            return NotFound();
        }
        else
        {
            // The first message of the failing field (the address), not a dictionary dump.
            var message = result.Error.Fields?.Values.SelectMany(messages => messages).FirstOrDefault()
                ?? result.Error.Message;
            Flash(FlashLevel.Error, message);
        }

        return BackToList(form);
    }

    [HttpPost]
    public async Task<IActionResult> RemoveLink(string id, ReturnForm form, CancellationToken cancellationToken)
    {
        var result = await _setLink.HandleAsync(id, null, cancellationToken);

        if (!result.IsSuccess)
        {
            return result.Error!.Code == ErrorCodes.NotFound ? NotFound() : BackToList(form, FlashLevel.Error, result.Error.Message);
        }

        return BackToList(form, FlashLevel.Success, "The link was removed.");
    }

    /// <summary>
    /// Reads the price on the variant's linked page. A form post answers with a notice and a redirect; the page's
    /// script (which sends <c>X-Requested-With</c>) gets JSON and updates the row in place.
    /// </summary>
    [HttpPost]
    public async Task<IActionResult> Scrape(string id, ReturnForm form, CancellationToken cancellationToken)
    {
        var result = await _scrape.HandleAsync(id, cancellationToken);

        if (!result.IsSuccess)
        {
            var error = result.Error!;
            if (FromScript)
            {
                return Problem(
                    detail: error.Message,
                    statusCode: error.Code switch
                    {
                        ErrorCodes.NotFound => StatusCodes.Status404NotFound,
                        ErrorCodes.ConcurrencyConflict => StatusCodes.Status409Conflict,
                        _ => StatusCodes.Status400BadRequest
                    });
            }

            return error.Code == ErrorCodes.NotFound
                ? NotFound()
                : BackToList(form, FlashLevel.Error, error.Message);
        }

        var scraped = result.Value!;
        var fresh = await _history.HandleAsync(id, cancellationToken);
        if (!fresh.IsSuccess)
        {
            return NotFound();
        }

        var view = new RowView(fresh.Value!.Row, _clock.UtcNow);

        if (FromScript)
        {
            return Json(view.ToResponse(scraped));
        }

        return BackToList(
            form,
            scraped.Found ? FlashLevel.Success : FlashLevel.Warning,
            $"{view.Row.Sku}: {scraped.Message}");
    }

    [HttpPost]
    public async Task<IActionResult> Apply(string id, ApplyForm form, CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
        {
            return BackToList(form, FlashLevel.Error, "Enter the reduction as a number of pounds, for example 5 or 2.50.");
        }

        var result = await _apply.HandleAsync(id, form.Decrease ?? 0m, ActorId, cancellationToken);

        if (result.IsSuccess)
        {
            var applied = result.Value!;
            return BackToList(
                form,
                FlashLevel.Success,
                applied.NewPrice == applied.PreviousPrice
                    ? $"{applied.Sku} already costs {AdminFormat.Money(applied.NewPrice)}."
                    : $"{applied.Sku} now costs {AdminFormat.Money(applied.NewPrice)} (it was {AdminFormat.Money(applied.PreviousPrice)}).");
        }

        var error = result.Error!;
        if (error.Code == ErrorCodes.NotFound)
        {
            return NotFound();
        }

        var message = error.Fields?.Values.SelectMany(messages => messages).FirstOrDefault() ?? error.Message;
        return BackToList(form, FlashLevel.Error, message);
    }

    [HttpPost]
    public async Task<IActionResult> ApplyAll(ApplyForm form, CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
        {
            return BackToList(form, FlashLevel.Error, "Enter the reduction as a number of pounds, for example 5 or 2.50.");
        }

        var result = await _applyAll.HandleAsync(form.Decrease ?? 0m, ActorId, cancellationToken);

        if (!result.IsSuccess)
        {
            var message = result.Error!.Fields?.Values.SelectMany(messages => messages).FirstOrDefault() ?? result.Error.Message;
            return BackToList(form, FlashLevel.Error, message);
        }

        var summary = result.Value!;

        if (summary.Applied + summary.Unchanged + summary.Skipped.Count == 0)
        {
            Flash(
                FlashLevel.Info,
                "Nothing to apply: no variant has a recent price in EGP that has not been applied yet. Check the pages first.");
            return BackToList(form);
        }

        if (summary.Applied + summary.Unchanged > 0)
        {
            Flash(
                FlashLevel.Success,
                $"{Count(summary.Applied, "price")} applied"
                + (summary.Unchanged > 0 ? $"; {Count(summary.Unchanged, "variant")} already had that price." : "."));
        }

        if (summary.Skipped.Count > 0)
        {
            var shown = string.Join(
                "; ",
                summary.Skipped.Take(SkippedShown).Select(skipped => $"{skipped.Sku}: {skipped.Reason}"));
            var more = summary.Skipped.Count > SkippedShown ? $" And {summary.Skipped.Count - SkippedShown} more." : string.Empty;
            Flash(FlashLevel.Warning, $"{Count(summary.Skipped.Count, "variant")} left alone. {shown}{more}");
        }

        return BackToList(form);
    }

    private IActionResult BackToList(ReturnForm form, FlashLevel? level = null, string? text = null)
    {
        if (level is { } known && text is not null)
        {
            Flash(known, text);
        }

        return RedirectToAction(nameof(Index), ScraperListQuery.FromReturn(form.Return).ToRouteValues());
    }

    private static string Count(int number, string noun) => number == 1 ? $"1 {noun}" : $"{number} {noun}s";
}
