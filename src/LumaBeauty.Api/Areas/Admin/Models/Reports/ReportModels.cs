using System.Globalization;
using LumaBeauty.Application.Administration;

namespace LumaBeauty.Api.Areas.Admin.Models.Reports;

/// <summary>A quick-range link: where it points and whether it is the range being shown.</summary>
public sealed record PresetLink(string Label, IDictionary<string, string> Route, bool Active);

/// <summary>What every report page that takes a date range shows around its figures.</summary>
public sealed record RangeBar(string From, string To, IReadOnlyList<PresetLink> Presets);

/// <summary>The query-string values of a report, in the shape link generation takes (empty values left out).</summary>
public static class ReportRoute
{
    public static IDictionary<string, string> Of(params (string Name, string? Value)[] values) =>
        values
            .Where(value => !string.IsNullOrWhiteSpace(value.Value))
            .ToDictionary(value => value.Name, value => value.Value!, StringComparer.Ordinal);

    public static string Iso(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}

public sealed record SalesPage(RangeBar Range, string Group, SalesReportDto? Report, BarChartModel? Chart)
{
    public IDictionary<string, string> ExportRoute =>
        ReportRoute.Of(("id", "sales"), ("from", Range.From), ("to", Range.To), ("group", Group));
}

public sealed record ProductsPage(
    RangeBar Range,
    string Sort,
    string? CategoryId,
    string? BrandId,
    ProductSalesReportDto? Report,
    ReportFilterOptions Filters)
{
    public IDictionary<string, string> ExportRoute =>
        ReportRoute.Of(("id", "products"), ("from", Range.From), ("to", Range.To), ("category", CategoryId), ("brand", BrandId), ("sort", Sort));
}

public sealed record CouponsPage(RangeBar Range, CouponReportDto? Report)
{
    public IDictionary<string, string> ExportRoute => ReportRoute.Of(("id", "coupons"), ("from", Range.From), ("to", Range.To));
}

public sealed record StockPage(string? CategoryId, string? BrandId, StockReportDto? Report, ReportFilterOptions Filters)
{
    public IDictionary<string, string> ExportRoute => ReportRoute.Of(("id", "stock"), ("category", CategoryId), ("brand", BrandId));
}

/// <summary>One bar of the sales chart, already in SVG coordinates (strings, so the view never formats a number).</summary>
public sealed record ChartBar(
    string Tooltip, string SlotX, string SlotWidth, string X, string Y, string Width, string Height, string? Label, string LabelX);

public sealed record ChartTick(string Label, string Y);

/// <summary>
/// An inline-SVG bar chart of order value per period, drawn on the server so it needs no script and no library. The
/// geometry is plain arithmetic on the period figures; every piece of text that reaches the markup is a number or a
/// formatted date, and the view encodes it anyway.
/// </summary>
public sealed class BarChartModel
{
    private const double Width = 900;
    private const double Height = 300;
    private const double Left = 64;
    private const double Right = 12;
    private const double Top = 12;
    private const double Bottom = 34;
    private const double MaxBarWidth = 56;
    private const double LabelSlot = 64;

    private BarChartModel(
        string title, IReadOnlyList<ChartBar> bars, IReadOnlyList<ChartTick> ticks)
    {
        Title = title;
        Bars = bars;
        Ticks = ticks;
    }

    public string ViewBox => $"0 0 {F(Width)} {F(Height)}";

    public string Title { get; }

    public IReadOnlyList<ChartBar> Bars { get; }

    public IReadOnlyList<ChartTick> Ticks { get; }

    public string PlotTop => F(Top);

    public string PlotHeight => F(Height - Top - Bottom);

    /// <summary>The baseline: the y of the bottom of the plot.</summary>
    public string AxisY => F(Height - Bottom);

    public string LabelY => F(Height - Bottom + 18);

    public string PlotLeft => F(Left);

    public string PlotRight => F(Width - Right);

    public string TickX => F(Left - 8);

    public static BarChartModel For(IReadOnlyList<SalesPeriodDto> periods, string grouping)
    {
        var plotWidth = Width - Left - Right;
        var plotHeight = Height - Top - Bottom;
        var maxValue = periods.Count == 0 ? 0m : periods.Max(period => period.Figures.OrderValue);
        var scaleMax = NiceCeiling(maxValue);

        var slot = plotWidth / Math.Max(periods.Count, 1);
        var barWidth = Math.Clamp(slot * 0.7, 1, MaxBarWidth);
        var labelEvery = Math.Max(1, (int)Math.Ceiling(LabelSlot / slot));

        var bars = new List<ChartBar>(periods.Count);
        for (var index = 0; index < periods.Count; index++)
        {
            var period = periods[index];
            var slotX = Left + slot * index;
            var x = slotX + (slot - barWidth) / 2;
            var height = (double)(period.Figures.OrderValue / scaleMax) * plotHeight;
            var tooltip = string.Create(
                CultureInfo.InvariantCulture,
                $"{period.Label}: {period.Figures.OrderValue:N2} EGP from {period.Figures.Orders} order(s)");

            bars.Add(new ChartBar(
                tooltip,
                F(slotX),
                F(slot),
                F(x),
                F(Top + plotHeight - height),
                F(barWidth),
                F(height),
                index % labelEvery == 0 ? period.ShortLabel : null,
                F(slotX + slot / 2)));
        }

        var ticks = new List<ChartTick>();
        const int divisions = 4;
        for (var step = 0; step <= divisions; step++)
        {
            var value = scaleMax * step / divisions;
            ticks.Add(new ChartTick(
                value.ToString(scaleMax >= 10m ? "N0" : "0.##", CultureInfo.InvariantCulture),
                F(Top + plotHeight - plotHeight * step / divisions)));
        }

        return new BarChartModel($"Order value per {grouping}, in EGP", bars, ticks);
    }

    /// <summary>The smallest "round" number (1, 2, 4, 5 or 8 times a power of ten) that is at least the value.</summary>
    private static decimal NiceCeiling(decimal value)
    {
        if (value <= 0m)
        {
            return 1m;
        }

        var magnitude = (decimal)Math.Pow(10, Math.Floor(Math.Log10((double)value)));
        foreach (var factor in new[] { 1m, 2m, 4m, 5m, 8m, 10m })
        {
            if (value <= factor * magnitude)
            {
                return factor * magnitude;
            }
        }

        return 10m * magnitude;
    }

    private static string F(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);
}
