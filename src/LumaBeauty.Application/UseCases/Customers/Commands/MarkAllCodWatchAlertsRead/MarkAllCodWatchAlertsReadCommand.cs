using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;

namespace LumaBeauty.Application.UseCases.Customers.Commands.MarkAllCodWatchAlertsRead;

public sealed record MarkAllCodWatchAlertsReadCommand(string ActorId) : IRequest<Result<int>>;

public sealed class MarkAllCodWatchAlertsReadCommandHandler
    : IRequestHandler<MarkAllCodWatchAlertsReadCommand, Result<int>>
{
    private readonly ICodWatchlistRepository _watchlist;
    private readonly IClock _clock;

    public MarkAllCodWatchAlertsReadCommandHandler(ICodWatchlistRepository watchlist, IClock clock)
    {
        _watchlist = watchlist;
        _clock = clock;
    }

    public async Task<Result<int>> Handle(
        MarkAllCodWatchAlertsReadCommand command, CancellationToken cancellationToken)
    {
        var actorId = string.IsNullOrWhiteSpace(command.ActorId) ? "admin" : command.ActorId.Trim();
        var marked = await _watchlist.MarkAllAlertsReadAsync(actorId, _clock.UtcNow, cancellationToken);
        return Result<int>.Ok(marked);
    }
}
