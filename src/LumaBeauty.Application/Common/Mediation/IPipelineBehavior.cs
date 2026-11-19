namespace LumaBeauty.Application.Common.Mediation;

/// <summary>Continues the pipeline: either the next behaviour or the handler itself.</summary>
public delegate Task<TResponse> RequestHandlerDelegate<TResponse>();

/// <summary>
/// Wraps every use case. Behaviours run outermost-first in registration order; each one decides
/// whether to call <paramref name="next"/>.
/// </summary>
public interface IPipelineBehavior<in TRequest, TResponse>
    where TRequest : IRequest<TResponse>
{
    Task<TResponse> Handle(
        TRequest request,
        RequestHandlerDelegate<TResponse> next,
        CancellationToken cancellationToken);
}
