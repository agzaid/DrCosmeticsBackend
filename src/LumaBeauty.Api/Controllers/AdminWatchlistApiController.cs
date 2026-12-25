using LumaBeauty.Api.Common;
using LumaBeauty.Api.Hosting;
using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;
using LumaBeauty.Application.UseCases.Customers.Commands.AddCodWatchEntry;
using LumaBeauty.Application.UseCases.Customers.Commands.MarkAllCodWatchAlertsRead;
using LumaBeauty.Application.UseCases.Customers.Commands.MarkCodWatchAlertRead;
using LumaBeauty.Application.UseCases.Customers.Commands.RemoveCodWatchEntry;
using LumaBeauty.Application.UseCases.Customers.Queries.ListCodWatchAlerts;
using LumaBeauty.Application.UseCases.Customers.Queries.ListCodWatchEntries;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace LumaBeauty.Api.Controllers;

/// <summary>
/// The COD watchlist for the storefront's administration console: accounts and phone numbers flagged for fake,
/// refused or undelivered cash-on-delivery orders, and the unread alerts raised when a new order matches one.
/// </summary>
[Route("api/v1/admin/watchlist")]
[Tags("Admin")]
[Authorize(Policy = AdminArea.Policy)]
public sealed class AdminWatchlistApiController : ApiControllerBase
{
    private readonly IMediator _mediator;
    private readonly ICurrentUser _currentUser;

    public AdminWatchlistApiController(IMediator mediator, ICurrentUser currentUser)
    {
        _mediator = mediator;
        _currentUser = currentUser;
    }

    [HttpGet("", Name = "GetCodWatchEntries")]
    public async Task<IActionResult> GetEntries(
        [FromQuery] string? search,
        [FromQuery] int? page,
        [FromQuery] int? pageSize,
        CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(
            new ListCodWatchEntriesQuery(search, page ?? 1, pageSize ?? 10), cancellationToken);

        return Ok(new
        {
            entries = result.Entries,
            page = result.Page,
            pageSize = result.PageSize,
            total = result.Total,
            totalPages = result.Total == 0 ? 0 : (int)Math.Ceiling(result.Total / (double)result.PageSize)
        });
    }

    [HttpGet("alerts", Name = "GetCodWatchAlerts")]
    public async Task<IActionResult> GetAlerts(
        [FromQuery] bool unreadOnly,
        [FromQuery] int? limit,
        CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new ListCodWatchAlertsQuery(unreadOnly, limit ?? 20), cancellationToken);
        return Ok(new { alerts = result.Alerts, unread = result.Unread });
    }

    [HttpPost("", Name = "AddCodWatchEntry")]
    public async Task<IActionResult> Add([FromBody] CodWatchEntryWrite request, CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(
            new AddCodWatchEntryCommand(request, _currentUser.Id ?? "admin"), cancellationToken);
        return result.IsSuccess ? Ok(new { entry = result.Value }) : ProblemFrom(result.Error!);
    }

    [HttpDelete("{id}", Name = "RemoveCodWatchEntry")]
    public async Task<IActionResult> Remove([FromRoute] string id, CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new RemoveCodWatchEntryCommand(id), cancellationToken);
        return result.IsSuccess ? NoContent() : ProblemFrom(result.Error!);
    }

    [HttpPost("alerts/{id:long}/read", Name = "MarkCodWatchAlertRead")]
    public async Task<IActionResult> MarkAlertRead([FromRoute] long id, CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(
            new MarkCodWatchAlertReadCommand(id, _currentUser.Id ?? "admin"), cancellationToken);
        return result.IsSuccess ? Ok(new { alert = result.Value }) : ProblemFrom(result.Error!);
    }

    [HttpPost("alerts/read-all", Name = "MarkAllCodWatchAlertsRead")]
    public async Task<IActionResult> MarkAllAlertsRead(CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(
            new MarkAllCodWatchAlertsReadCommand(_currentUser.Id ?? "admin"), cancellationToken);
        return result.IsSuccess ? Ok(new { marked = result.Value }) : ProblemFrom(result.Error!);
    }
}
