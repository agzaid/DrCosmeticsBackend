using LumaBeauty.Api.Areas.Admin.Infrastructure;
using LumaBeauty.Api.Areas.Admin.Models.Reports;
using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Common;
using Microsoft.AspNetCore.Mvc;

namespace LumaBeauty.Api.Areas.Admin.Controllers;

/// <summary>
/// Read-only business reports: sales over time, best-selling products, coupon use and stock. Every page takes its
/// parameters from the query string (so a report is a link that can be shared or bookmarked) and every report can be
/// downloaded as CSV from <c>/admin/reports/export/{report}</c> with the same query string. Nothing here changes data,
/// so every action is a GET.
/// </summary>
[AdminNav("Reports", "graph-up", 400, Group = "Insights")]
public sealed class ReportsController : AdminControllerBase
{
    private readonly GetSalesReportQueryHandler _sales;
    private readonly GetProductSalesReportQueryHandler _products;
    private readonly GetCouponReportQueryHandler _coupons;
    private readonly GetStockReportQueryHandler _stock;
    private readonly GetReportFilterOptionsQueryHandler _filters;
    private readonly ExportReportQueryHandler _export;
    private readonly IClock _clock;

    public ReportsController(
        GetSalesReportQueryHandler sales,
        GetProductSalesReportQueryHandler products,
        GetCouponReportQueryHandler coupons,
        GetStockReportQueryHandler stock,
        GetReportFilterOptionsQueryHandler filters,
        ExportReportQueryHandler export,
        IClock clock)
    {
        _sales = sales;
        _products = products;
        _coupons = coupons;
        _stock = stock;
        _filters = filters;
        _export = export;
        _clock = clock;
    }

    [HttpGet]
    public async Task<IActionResult> Index(string? from, string? to, string? group, CancellationToken cancellationToken)
    {
        var result = await _sales.HandleAsync(new SalesReportRequest(Period(from, to), group), cancellationToken);
        if (!result.IsSuccess)
        {
            ModelState.AddAppError(result.Error!);
        }

        var report = result.Value;
        var grouping = report?.GroupBy ?? ReportGroupings.Day;
        return View(new SalesPage(
            BuildRangeBar(from, to, report?.Range, ("group", grouping)),
            grouping,
            report,
            report is null ? null : BarChartModel.For(report.Periods, report.GroupBy)));
    }

    [HttpGet]
    public async Task<IActionResult> Products(
        string? from, string? to, string? category, string? brand, string? sort, CancellationToken cancellationToken)
    {
        var result = await _products.HandleAsync(
            new ProductSalesReportRequest(Period(from, to), category, brand, sort, ReportLimits.ProductRows), cancellationToken);
        if (!result.IsSuccess)
        {
            ModelState.AddAppError(result.Error!);
        }

        var report = result.Value;
        var sortBy = report?.SortBy ?? (sort == ReportSorts.Units ? ReportSorts.Units : ReportSorts.Value);
        return View(new ProductsPage(
            BuildRangeBar(from, to, report?.Range, ("category", category), ("brand", brand), ("sort", sortBy)),
            sortBy,
            category,
            brand,
            report,
            await _filters.HandleAsync(cancellationToken)));
    }

    [HttpGet]
    public async Task<IActionResult> Coupons(string? from, string? to, CancellationToken cancellationToken)
    {
        var result = await _coupons.HandleAsync(new CouponReportRequest(Period(from, to)), cancellationToken);
        if (!result.IsSuccess)
        {
            ModelState.AddAppError(result.Error!);
        }

        return View(new CouponsPage(BuildRangeBar(from, to, result.Value?.Range), result.Value));
    }

    [HttpGet]
    public async Task<IActionResult> Stock(string? category, string? brand, CancellationToken cancellationToken)
    {
        var result = await _stock.HandleAsync(new StockReportRequest(category, brand), cancellationToken);
        if (!result.IsSuccess)
        {
            ModelState.AddAppError(result.Error!);
        }

        return View(new StockPage(category, brand, result.Value, await _filters.HandleAsync(cancellationToken)));
    }

    /// <summary>
    /// The CSV of a report. Reading is all it does, so it is a GET and its parameters are the page's own, which is
    /// what lets each page link here with the query string it was opened with. A request the page would refuse
    /// (a bad range, an unknown category) goes back to the page, which says why.
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> Export(
        [FromRoute(Name = "id")] string report,
        string? from,
        string? to,
        string? group,
        string? category,
        string? brand,
        string? sort,
        CancellationToken cancellationToken)
    {
        var result = await _export.HandleAsync(
            new ReportExportRequest(report, Period(from, to), group, category, brand, sort), cancellationToken);

        if (result.IsSuccess)
        {
            var file = result.Value!;
            return File(file.Content, file.ContentType, file.FileName);
        }

        if (result.Error!.Code == ErrorCodes.NotFound)
        {
            return NotFound();
        }

        var page = report.Trim().ToLowerInvariant() switch
        {
            ReportKinds.Products => nameof(Products),
            ReportKinds.Coupons => nameof(Coupons),
            ReportKinds.Stock => nameof(Stock),
            _ => nameof(Index)
        };

        return Redirect(Url.Action(page, "Reports", new { area = "Admin" }) + Request.QueryString);
    }

    /// <summary>
    /// The range as typed. A request with a <c>from</c> or <c>to</c> field came from the range form, so an empty field
    /// is a mistake the handler explains; a first visit has neither and gets the default range.
    /// </summary>
    private ReportPeriodInput Period(string? from, string? to) => new(
        from,
        to,
        Request.Query.ContainsKey("from") || Request.Query.ContainsKey("to"),
        AdminFormat.StoreTimeZone);

    /// <summary>
    /// The date fields and quick-range links of a report page. The fields keep what was typed when the range was
    /// refused, and show the range actually used otherwise.
    /// </summary>
    private RangeBar BuildRangeBar(
        string? from, string? to, ReportRangeDto? range, params (string Name, string? Value)[] keep)
    {
        var fromText = range is null ? from ?? string.Empty : ReportRoute.Iso(range.From);
        var toText = range is null ? to ?? string.Empty : ReportRoute.Iso(range.To);

        var presets = ReportPresets.For(AdminFormat.ToStoreDate(_clock.UtcNow))
            .Select(preset =>
            {
                var presetFrom = ReportRoute.Iso(preset.From);
                var presetTo = ReportRoute.Iso(preset.To);
                var route = ReportRoute.Of(keep.Concat(new[] { ("from", (string?)presetFrom), ("to", (string?)presetTo) }).ToArray());
                return new PresetLink(preset.Label, route, presetFrom == fromText && presetTo == toText);
            })
            .ToList();

        return new RangeBar(fromText, toText, presets);
    }
}
