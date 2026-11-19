using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Common.Mediation;

namespace LumaBeauty.Application.UseCases.Reports.Queries.GetReportFilterOptions;

public sealed record GetReportFilterOptionsQuery : IRequest<ReportFilterOptions>;

/// <summary>The categories and brands the report filters offer.</summary>
public sealed class GetReportFilterOptionsQueryHandler
    : IRequestHandler<GetReportFilterOptionsQuery, ReportFilterOptions>
{
    private readonly IReportReadQueries _reads;

    public GetReportFilterOptionsQueryHandler(IReportReadQueries reads)
    {
        _reads = reads;
    }

    public Task<ReportFilterOptions> Handle(
        GetReportFilterOptionsQuery query,
        CancellationToken cancellationToken)
        => _reads.GetFilterOptionsAsync(cancellationToken);
}
