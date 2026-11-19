using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;

namespace LumaBeauty.Application.UseCases.Reports.Queries.GetCouponReport;

public sealed record GetCouponReportQuery(ReportPeriodInput Period) : IRequest<Result<CouponReportDto>>;

/// <summary>Coupons redeemed over a date range: how often, what they cost and what the orders using them were worth.</summary>
public sealed class GetCouponReportQueryHandler
    : IRequestHandler<GetCouponReportQuery, Result<CouponReportDto>>
{
    private readonly IReportReadQueries _reads;
    private readonly IClock _clock;

    public GetCouponReportQueryHandler(IReportReadQueries reads, IClock clock)
    {
        _reads = reads;
        _clock = clock;
    }

    public async Task<Result<CouponReportDto>> Handle(
        GetCouponReportQuery query,
        CancellationToken cancellationToken)
    {
        var window = ReportRanges.Resolve(query.Period, _clock.UtcNow);
        if (!window.IsSuccess)
        {
            return Result<CouponReportDto>.Fail(window.Error!);
        }

        var range = window.Value!;
        var usage = await _reads.GetCouponUsageAsync(range.StartUtc, range.EndUtcExclusive, cancellationToken);
        var coupons = (await _reads.GetCouponsAsync(usage.Select(row => row.Code).ToList(), cancellationToken))
            .ToDictionary(coupon => coupon.Code, StringComparer.Ordinal);

        var now = _clock.UtcNow;
        var rows = new List<CouponReportRowDto>();
        foreach (var row in usage)
        {
            if (!coupons.TryGetValue(row.Code, out var coupon))
            {
                continue;
            }

            rows.Add(new CouponReportRowDto(
                row.Code,
                coupon.Type,
                coupon.Value,
                row.Redemptions,
                row.CancelledRedemptions,
                row.DiscountGiven,
                row.OrdersCounted,
                row.OrdersCounted == 0 ? 0m : Math.Round(row.OrderValue / row.OrdersCounted, 2, MidpointRounding.AwayFromZero),
                StateOf(coupon, now),
                coupon.ExpiryDate,
                coupon.UsageLimit,
                coupon.CurrentUsage));
        }

        return Result<CouponReportDto>.Ok(new CouponReportDto(
            range.Range,
            rows.OrderByDescending(row => row.Redemptions).ThenBy(row => row.Code, StringComparer.Ordinal).ToList(),
            rows.Sum(row => row.Redemptions),
            rows.Sum(row => row.DiscountGiven)));
    }

    private static ReportCouponState StateOf(DiscountDto coupon, DateTime nowUtc) =>
        !coupon.Active ? ReportCouponState.SwitchedOff
        : coupon.ExpiryDate <= nowUtc ? ReportCouponState.Expired
        : coupon.UsageLimit > 0 && coupon.CurrentUsage >= coupon.UsageLimit ? ReportCouponState.UsedUp
        : ReportCouponState.Live;
}
