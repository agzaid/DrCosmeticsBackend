using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;

namespace LumaBeauty.Application.UseCases.Customers.Commands.RemoveCodWatchEntry;

public sealed record RemoveCodWatchEntryCommand(string Id) : IRequest<Result>;

/// <summary>Removes a watch entry. Alerts already raised from it stay, as the record of orders that came in.</summary>
public sealed class RemoveCodWatchEntryCommandHandler : IRequestHandler<RemoveCodWatchEntryCommand, Result>
{
    private readonly ICodWatchlistRepository _watchlist;
    private readonly IUnitOfWork _unitOfWork;

    public RemoveCodWatchEntryCommandHandler(ICodWatchlistRepository watchlist, IUnitOfWork unitOfWork)
    {
        _watchlist = watchlist;
        _unitOfWork = unitOfWork;
    }

    public async Task<Result> Handle(RemoveCodWatchEntryCommand command, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(command.Id))
        {
            return Result.Fail(AppError.Of(ErrorCodes.NotFound, "Watchlist entry not found."));
        }

        var entry = await _watchlist.GetEntryAsync(command.Id, cancellationToken);
        if (entry is null)
        {
            return Result.Fail(AppError.Of(ErrorCodes.NotFound, "Watchlist entry not found."));
        }

        _watchlist.RemoveEntry(entry);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Ok();
    }
}
