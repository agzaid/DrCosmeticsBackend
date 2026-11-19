namespace LumaBeauty.Application.Common.Mediation;

/// <summary>
/// Sends a request to its one handler, through the behaviour pipeline. This is the only thing a
/// controller depends on.
/// </summary>
public interface IMediator
{
    Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken);
}
