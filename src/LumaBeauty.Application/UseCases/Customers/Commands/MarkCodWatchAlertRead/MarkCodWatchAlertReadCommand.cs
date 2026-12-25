using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;

namespace LumaBeauty.Application.UseCases.Customers.Commands.MarkCodWatchAlertRead;

public sealed record MarkCodWatchAlertReadCommand(long AlertId, string ActorId)
    : IRequest<Result<CodWatchAlertDto>>;

public sealed class MarkCodWatchAlertReadCommandHandler
    : IRequestHandler<MarkCodWatchAlertReadCommand, Result<CodWatchAlertDto>>
{
    private readonly ICodWatchlistRepository _watchlist;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IClock _clock;

    public MarkCodWatchAlertReadCommandHandler(
        ICodWatchlistRepository watchlist, IUnitOfWork unitOfWork, IClock clock)
    {
        _watchlist = watchlist;
        _unitOfWork = unitOfWork;
        _clock = clock;
    }

    public async Task<Result<CodWatchAlertDto>> Handle(
        MarkCodWatchAlertReadCommand command, CancellationToken cancellationToken)
    {
        var alert = await _watchlist.GetAlertAsync(command.AlertId, cancellationToken);
        if (alert is null)
        {
            return Result<CodWatchAlertDto>.Fail(AppError.Of(ErrorCodes.NotFound, "Alert not found."));
        }

        if (alert.ReadAtUtc is null)
        {
            alert.ReadAtUtc = _clock.UtcNow;
            alert.ReadBy = string.IsNullOrWhiteSpace(command.ActorId) ? "admin" : command.ActorId.Trim();
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }

        return Result<CodWatchAlertDto>.Ok(CodWatchlistMapping.ToDto(alert));
    }
}
