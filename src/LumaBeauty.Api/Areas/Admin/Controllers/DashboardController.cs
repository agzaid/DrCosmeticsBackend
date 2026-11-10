using LumaBeauty.Api.Areas.Admin.Infrastructure;
using LumaBeauty.Application.Orders;
using Microsoft.AspNetCore.Mvc;

namespace LumaBeauty.Api.Areas.Admin.Controllers;

[AdminNav("Dashboard", "speedometer2", 0)]
public sealed class DashboardController : AdminControllerBase
{
    private readonly GetAdminMetricsQueryHandler _metrics;

    public DashboardController(GetAdminMetricsQueryHandler metrics) => _metrics = metrics;

    [HttpGet]
    public async Task<IActionResult> Index(CancellationToken cancellationToken) =>
        View(await _metrics.HandleAsync(cancellationToken));
}
