namespace LumaBeauty.Application.Common.Mediation;

/// <summary>Marker for a use-case request. Never implemented directly — use <see cref="IRequest{TResponse}"/>.</summary>
public interface IRequest;

/// <summary>A use case that answers with <typeparamref name="TResponse"/>.</summary>
public interface IRequest<out TResponse> : IRequest;
