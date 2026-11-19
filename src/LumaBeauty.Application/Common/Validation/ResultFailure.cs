using System.Reflection;

namespace LumaBeauty.Application.Common.Validation;

/// <summary>
/// Builds a failed <see cref="Result"/> of the response type a use case declares, so a behaviour can refuse a
/// request without knowing which concrete result it answers with. The factory is resolved once per closed
/// response type by the static constructor and then costs one delegate call.
/// </summary>
/// <remarks>
/// <see langword="null"/> when the response type is neither <see cref="Result"/> nor <c>Result&lt;T&gt;</c> —
/// such a use case cannot report a validation failure as a value and must not have a validator.
/// </remarks>
internal static class ResultFailure<TResponse>
{
    public static readonly Func<AppError, TResponse>? Create = Build();

    private static Func<AppError, TResponse>? Build()
    {
        var type = typeof(TResponse);

        if (type == typeof(Result))
        {
            return static error => (TResponse)(object)Result.Fail(error);
        }

        if (!type.IsGenericType || type.GetGenericTypeDefinition() != typeof(Result<>))
        {
            return null;
        }

        // DeclaredOnly matters: Result<T>.Fail hides Result.Fail with the same signature, and without it
        // reflection sees both and throws AmbiguousMatchException the first time a request is refused.
        var fail = type.GetMethod(
            nameof(Result.Fail),
            BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly,
            binder: null,
            types: [typeof(AppError)],
            modifiers: null);

        return fail?.CreateDelegate<Func<AppError, TResponse>>();
    }
}
