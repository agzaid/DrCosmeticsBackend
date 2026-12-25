using LumaBeauty.Api.Areas.Admin.Models.Scraper;
using LumaBeauty.Api.Common;
using LumaBeauty.Api.Hosting;
using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;
using LumaBeauty.Application.UseCases.Competitors.Commands.ApplyAllCompetitorPrices;
using LumaBeauty.Application.UseCases.Competitors.Commands.ApplyCompetitorPrice;
using LumaBeauty.Application.UseCases.Competitors.Commands.SaveScraperSchedule;
using LumaBeauty.Application.UseCases.Competitors.Commands.ScrapeCompetitorPrice;
using LumaBeauty.Application.UseCases.Competitors.Commands.SetCompetitorLink;
using LumaBeauty.Application.UseCases.Competitors.Queries.GetCompetitorHistory;
using LumaBeauty.Application.UseCases.Competitors.Queries.GetCompetitorLinks;
using LumaBeauty.Application.UseCases.Competitors.Queries.GetCompetitorTargets;
using LumaBeauty.Application.UseCases.Competitors.Queries.GetScraperSchedule;
using LumaBeauty.Domain.Common;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace LumaBeauty.Api.Controllers;

/// <param name="Url">The other shop's product page; blank removes the link.</param>
public sealed record ScraperLinkRequest(string? Url);

/// <param name="Decrease">How much to take off the other shop's price, in EGP; absent means nothing.</param>
/// <param name="Increase">How much to add to the other shop's price, in EGP; absent means nothing.</param>
public sealed record ScraperApplyRequest(decimal? Decrease, decimal? Increase);

/// <param name="Enabled">Whether the server reads every linked page by itself each day.</param>
/// <param name="Time">The time of the shop's day it starts, 24-hour <c>HH:mm</c>.</param>
public sealed record ScraperScheduleRequest(bool? Enabled, string? Time);

/// <summary>
/// One variant as the administration client lists it: what the shop charges, the link to the other shop, the newest
/// reading of it, and the two judgements only the server can make (how the prices compare, and whether the reading may
/// be applied). The judgements come from <see cref="RowView"/>, so this answer and the page at /admin/scraper cannot
/// disagree.
/// </summary>
/// <param name="Gap">How much dearer (positive) or cheaper (negative) the other shop is, as a fraction of our price; null when the two cannot be compared.</param>
/// <param name="LastErrorKind">Which <see cref="PriceFetchStatus"/> the stored failure message describes; null when there is no failure or the text is not one this server words.</param>
public sealed record ScraperRowResponse(
    string VariantId,
    string ProductId,
    LocalizedText ProductName,
    string? ImageUrl,
    string Sku,
    LocalizedText? Shade,
    string? Size,
    bool VariantActive,
    decimal Price,
    string? Url,
    DateTime? LastCheckedAtUtc,
    string? LastError,
    string? LastErrorKind,
    CompetitorPriceDto? Latest,
    decimal? Gap,
    bool CanApply)
{
    /// <summary>The stored failure messages are worded by <see cref="CompetitorMessages"/>; this finds which one a text is.</summary>
    private static readonly IReadOnlyDictionary<string, string> FailureKinds = BuildFailureKinds();

    private static Dictionary<string, string> BuildFailureKinds()
    {
        var kinds = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var status in Enum.GetValues<PriceFetchStatus>())
        {
            // A status that shares its wording with another is ambiguous; the first keeps the text.
            if (status != PriceFetchStatus.Found)
            {
                kinds.TryAdd(CompetitorMessages.For(status), status.ToString());
            }
        }

        return kinds;
    }

    public static ScraperRowResponse From(CompetitorRowDto row, DateTime nowUtc)
    {
        var view = new RowView(row, nowUtc);
        return new ScraperRowResponse(
            row.VariantId,
            row.ProductId,
            LocalizedText.Create(row.ProductNameEn, row.ProductNameAr),
            row.ImageUrl,
            row.Sku,
            row.ShadeEn is null && row.ShadeAr is null ? null : LocalizedText.Create(row.ShadeEn, row.ShadeAr),
            row.Size,
            row.VariantActive,
            row.Price,
            row.Url,
            row.LastCheckedAtUtc,
            row.LastError,
            row.LastError is not null && FailureKinds.TryGetValue(row.LastError, out var kind) ? kind : null,
            row.Latest,
            view.Gap,
            view.CanApply);
    }
}

/// <summary>
/// The JSON surface of the price scraper, for the storefront's administration client. The same use cases back the
/// server-rendered page at /admin/scraper. What gets fetched, from where and how safely is the handlers' and the
/// scraping engine's business; this controller authorises, translates and answers. Reading a page and changing a price
/// are POSTs, so no GET does either.
/// </summary>
[Route("api/v1/admin/scraper")]
[Tags("Admin")]
[Authorize(Policy = AdminArea.Policy)]
public sealed class AdminScraperApiController : ApiControllerBase
{
    private const int DefaultPageSize = 24;

    private readonly IMediator _mediator;
    private readonly ICurrentUser _currentUser;
    private readonly IClock _clock;

    public AdminScraperApiController(IMediator mediator, ICurrentUser currentUser, IClock clock)
    {
        _mediator = mediator;
        _currentUser = currentUser;
        _clock = clock;
    }

    /// <param name="state"><c>all</c> (default), <c>linked</c>, <c>unlinked</c>, <c>cheaper</c>, <c>dearer</c> or <c>failed</c>.</param>
    /// <param name="sort"><c>product</c> (default), <c>gap</c> or <c>checked</c>.</param>
    [HttpGet("", Name = "GetScraperRows")]
    public async Task<IActionResult> GetRows(
        [FromQuery] string? search,
        [FromQuery] string? state,
        [FromQuery] string? sort,
        [FromQuery] int? page,
        [FromQuery] int? pageSize,
        CancellationToken cancellationToken)
    {
        var paged = await _mediator.Send(
            new GetCompetitorLinksQuery(search, state, sort, page ?? 1, pageSize ?? DefaultPageSize),
            cancellationToken);

        var now = _clock.UtcNow;
        return Ok(new
        {
            rows = paged.Items.Select(row => ScraperRowResponse.From(row, now)).ToList(),
            page = paged.Page,
            pageSize = paged.PageSize,
            total = paged.Total,
            totalPages = paged.Total == 0 ? 0 : (int)Math.Ceiling(paged.Total / (double)paged.PageSize)
        });
    }

    /// <summary>Every linked variant, for the client's "check all" loop (one check per request, so progress is visible).</summary>
    [HttpGet("targets", Name = "GetScraperTargets")]
    public async Task<IActionResult> GetTargets(CancellationToken cancellationToken)
    {
        var targets = await _mediator.Send(new GetCompetitorTargetsQuery(), cancellationToken);
        return Ok(new { targets });
    }

    /// <summary>
    /// The automatic price check: on or off, the time of the shop's day it starts, when it runs next and how its latest
    /// run went. The time is on the shop's clock (<c>timeZone</c> names it).
    /// </summary>
    [HttpGet("schedule", Name = "GetScraperSchedule")]
    public async Task<IActionResult> GetSchedule(CancellationToken cancellationToken) =>
        Ok(new { schedule = await _mediator.Send(new GetScraperScheduleQuery(), cancellationToken) });

    /// <summary>
    /// Switches the automatic price check on or off and sets the time it starts each day. The check only reads pages: no
    /// price changes by itself, and applying a reading stays an administrator's action.
    /// </summary>
    [HttpPut("schedule", Name = "SaveScraperSchedule")]
    public async Task<IActionResult> SaveSchedule(
        [FromBody] ScraperScheduleRequest request,
        CancellationToken cancellationToken)
    {
        var saved = await _mediator.Send(
            new SaveScraperScheduleCommand(request.Enabled, request.Time, _currentUser.Id ?? "admin"),
            cancellationToken);

        return saved.IsSuccess
            ? Ok(new { schedule = saved.Value })
            : ProblemFrom(saved.Error!);
    }

    [HttpGet("{variantId}/history", Name = "GetScraperHistory")]
    public async Task<IActionResult> GetHistory([FromRoute] string variantId, CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new GetCompetitorHistoryQuery(variantId), cancellationToken);
        return result.IsSuccess
            ? Ok(new { row = ScraperRowResponse.From(result.Value!.Row, _clock.UtcNow), readings = result.Value.Readings })
            : ProblemFrom(result.Error!);
    }

    /// <summary>Links the variant to a page of another shop, or moves the link; a blank address removes it.</summary>
    [HttpPut("{variantId}/link", Name = "SetScraperLink")]
    public Task<IActionResult> SetLink(
        [FromRoute] string variantId,
        [FromBody] ScraperLinkRequest request,
        CancellationToken cancellationToken) =>
        SaveLinkAsync(variantId, request.Url, cancellationToken);

    [HttpDelete("{variantId}/link", Name = "RemoveScraperLink")]
    public Task<IActionResult> RemoveLink([FromRoute] string variantId, CancellationToken cancellationToken) =>
        SaveLinkAsync(variantId, null, cancellationToken);

    /// <summary>
    /// Reads the price on the variant's linked page. A check that finds no price is an answer (<c>found: false</c>), not
    /// an error: the reason is stored on the link and comes back on the row.
    /// </summary>
    [HttpPost("{variantId}/check", Name = "CheckScraperPrice")]
    public async Task<IActionResult> Check([FromRoute] string variantId, CancellationToken cancellationToken)
    {
        var scraped = await _mediator.Send(new ScrapeCompetitorPriceCommand(variantId), cancellationToken);
        if (!scraped.IsSuccess)
        {
            return ProblemFrom(scraped.Error!);
        }

        var row = await ReadRowAsync(variantId, cancellationToken);
        return row.IsSuccess
            ? Ok(new
            {
                found = scraped.Value!.Found,
                message = scraped.Value.Message,
                checkedAtUtc = scraped.Value.CheckedAtUtc,
                row = row.Value
            })
            : ProblemFrom(row.Error!);
    }

    /// <summary>Sets the variant's price to the newest reading, less the reduction plus the increase.</summary>
    [HttpPost("{variantId}/apply", Name = "ApplyScraperPrice")]
    public async Task<IActionResult> Apply(
        [FromRoute] string variantId,
        [FromBody] ScraperApplyRequest request,
        CancellationToken cancellationToken)
    {
        var applied = await _mediator.Send(
            new ApplyCompetitorPriceCommand(
                variantId, request.Decrease ?? 0m, request.Increase ?? 0m, _currentUser.Id ?? "admin"),
            cancellationToken);
        if (!applied.IsSuccess)
        {
            return ProblemFrom(applied.Error!);
        }

        var row = await ReadRowAsync(variantId, cancellationToken);
        return row.IsSuccess
            ? Ok(new { applied = applied.Value, row = row.Value })
            : ProblemFrom(row.Error!);
    }

    /// <summary>Applies every fresh, not yet applied reading in EGP, with the optional reduction and increase.</summary>
    [HttpPost("apply-all", Name = "ApplyAllScraperPrices")]
    public async Task<IActionResult> ApplyAll([FromBody] ScraperApplyRequest request, CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(
            new ApplyAllCompetitorPricesCommand(
                request.Decrease ?? 0m, request.Increase ?? 0m, _currentUser.Id ?? "admin"),
            cancellationToken);

        return result.IsSuccess
            ? Ok(new { summary = result.Value })
            : ProblemFrom(result.Error!);
    }

    private async Task<IActionResult> SaveLinkAsync(string variantId, string? url, CancellationToken cancellationToken)
    {
        var saved = await _mediator.Send(new SetCompetitorLinkCommand(variantId, url), cancellationToken);
        if (!saved.IsSuccess)
        {
            return ProblemFrom(saved.Error!);
        }

        var row = await ReadRowAsync(variantId, cancellationToken);
        return row.IsSuccess
            ? Ok(new { row = row.Value, removed = saved.Value!.Removed })
            : ProblemFrom(row.Error!);
    }

    /// <summary>The variant as the list shows it now: every action answers with it, so the client updates in place.</summary>
    private async Task<Result<ScraperRowResponse>> ReadRowAsync(string variantId, CancellationToken cancellationToken)
    {
        var fresh = await _mediator.Send(new GetCompetitorHistoryQuery(variantId), cancellationToken);
        return fresh.IsSuccess
            ? Result<ScraperRowResponse>.Ok(ScraperRowResponse.From(fresh.Value!.Row, _clock.UtcNow))
            : Result<ScraperRowResponse>.Fail(fresh.Error!);
    }
}
