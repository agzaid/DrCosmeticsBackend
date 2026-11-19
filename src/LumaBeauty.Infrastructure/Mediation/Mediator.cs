using System.Collections.Concurrent;
using LumaBeauty.Application.Common.Mediation;
using Microsoft.Extensions.DependencyInjection;

namespace LumaBeauty.Infrastructure.Mediation;

/// <summary>
/// Resolves the handler for a request and runs it behind the registered behaviours.
/// <para>
/// The closed generic pair (request type, response type) is discovered once per request type and cached, so a
/// send costs one dictionary lookup, one service resolution and one virtual call — no reflection and no
/// <c>dynamic</c> on the hot path.
/// </para>
/// </summary>
public sealed class Mediator : IMediator
{
    private static readonly ConcurrentDictionary<Type, Invoker> Invokers = new();

    private readonly IServiceProvider _provider;

    public Mediator(IServiceProvider provider) => _provider = provider;

    public Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var invoker = (Invoker<TResponse>)Invokers.GetOrAdd(
            request.GetType(),
            static requestType => Create(requestType, typeof(TResponse)));

        return invoker.Invoke(_provider, request, cancellationToken);
    }

    private static Invoker Create(Type requestType, Type responseType) =>
        (Invoker)Activator.CreateInstance(
            typeof(TypedInvoker<,>).MakeGenericType(requestType, responseType))!;

    private abstract class Invoker;

    private abstract class Invoker<TResponse> : Invoker
    {
        public abstract Task<TResponse> Invoke(
            IServiceProvider provider, IRequest<TResponse> request, CancellationToken cancellationToken);
    }

    private sealed class TypedInvoker<TRequest, TResponse> : Invoker<TResponse>
        where TRequest : IRequest<TResponse>
    {
        public override Task<TResponse> Invoke(
            IServiceProvider provider, IRequest<TResponse> request, CancellationToken cancellationToken)
        {
            var typed = (TRequest)request;
            var handler = provider.GetRequiredService<IRequestHandler<TRequest, TResponse>>();

            RequestHandlerDelegate<TResponse> next = () => handler.Handle(typed, cancellationToken);

            // Registration order is outermost-first, so the chain is built back to front.
            var behaviors = provider.GetServices<IPipelineBehavior<TRequest, TResponse>>().ToArray();
            for (var index = behaviors.Length - 1; index >= 0; index--)
            {
                var behavior = behaviors[index];
                var pending = next;
                next = () => behavior.Handle(typed, pending, cancellationToken);
            }

            return next();
        }
    }
}
