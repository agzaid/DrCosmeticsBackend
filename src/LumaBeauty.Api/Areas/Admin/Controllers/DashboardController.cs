using LumaBeauty.Api.Areas.Admin.Infrastructure;
using LumaBeauty.Application.Common.Mediation;
using LumaBeauty.Application.Orders;
using LumaBeauty.Application.UseCases.Dashboard.Queries.GetAdminMetrics;
using Microsoft.AspNetCore.Mvc;

namespace LumaBeauty.Api.Areas.Admin.Controllers;

[AdminNav("Dashboard", "speedometer2", 0)]
public sealed class DashboardController : AdminControllerBase
{
    private readonly IMediator _mediator;

    public DashboardController(IMediator mediator) => _mediator = mediator;

    [HttpGet]
    public async Task<IActionResult> Index(CancellationToken cancellationToken) =>
        View(await _mediator.Send(new GetAdminMetricsQuery(), cancellationToken));
}
