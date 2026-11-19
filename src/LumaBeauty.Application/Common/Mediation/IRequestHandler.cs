namespace LumaBeauty.Application.Common.Mediation;

/// <summary>The single implementation of one use case.</summary>
public interface IRequestHandler<in TRequest, TResponse>
    where TRequest : IRequest<TResponse>
{
    Task<TResponse> Handle(TRequest request, CancellationToken cancellationToken);
}
