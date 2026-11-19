using FluentValidation;
using FluentValidation.Results;
using LumaBeauty.Application.Common.Mediation;
using LumaBeauty.Application.Localization;
using Microsoft.Extensions.Localization;

namespace LumaBeauty.Application.Common.Validation;

/// <summary>
/// Runs every validator registered for a request before its handler. A request that fails is refused as a
/// <em>value</em> — <c>Result.Fail(AppError.Validation(...))</c> — never as an exception, because the field
/// messages have to reach a Razor form's ModelState and the storefront's problem-details <c>errors</c> object.
/// A request with no validator costs one empty-array check.
/// <para>
/// The refusal's own message (problem-details <c>detail</c>) is the problem itself when there is exactly one, and a
/// summary in the language of the request when there are several — a "detail" is meant to be specific to the
/// occurrence, and a client that shows only it should not have to say "see the fields" about a single field.
/// </para>
/// </summary>
public sealed class ValidationBehavior<TRequest, TResponse> : IPipelineBehavior<TRequest, TResponse>
    where TRequest : IRequest<TResponse>
{
    private readonly IValidator<TRequest>[] _validators;
    private readonly IStringLocalizer<ApplicationMessages> _text;

    public ValidationBehavior(IEnumerable<IValidator<TRequest>> validators, IStringLocalizer<ApplicationMessages> text)
    {
        _validators = validators.ToArray();
        _text = text;
    }

    public async Task<TResponse> Handle(
        TRequest request,
        RequestHandlerDelegate<TResponse> next,
        CancellationToken cancellationToken)
    {
        if (_validators.Length == 0)
        {
            return await next();
        }

        List<ValidationFailure>? failures = null;
        foreach (var validator in _validators)
        {
            var result = await validator.ValidateAsync(request, cancellationToken);
            if (result.IsValid)
            {
                continue;
            }

            failures ??= [];
            failures.AddRange(result.Errors);
        }

        if (failures is null)
        {
            return await next();
        }

        var fields = failures
            .GroupBy(failure => ToCamelCase(failure.PropertyName))
            .ToDictionary(
                group => group.Key,
                group => group.Select(failure => failure.ErrorMessage).Distinct().ToArray());

        var fail = ResultFailure<TResponse>.Create
            ?? throw new InvalidOperationException(
                $"{typeof(TRequest).Name} has a validator, but its answer {typeof(TResponse).Name} is neither "
                + "Result nor Result<T>, so the failure has nowhere to go. Either drop the validator or make the "
                + "use case answer with a Result.");

        var summary = fields.Count == 1 && fields.Values.First() is { Length: 1 } only
            ? only[0]
            : _text[ValidationMessages.CorrectTheFields].Value;

        return fail(AppError.Validation(fields, summary));
    }

    /// <summary>
    /// Field names reach the browser as the JSON property names the storefront and the admin forms use.
    /// A nested path keeps its dots: "Lines[0].Quantity" becomes "lines[0].quantity".
    /// </summary>
    private static string ToCamelCase(string propertyName)
    {
        if (string.IsNullOrEmpty(propertyName))
        {
            return propertyName;
        }

        return string.Join('.', propertyName.Split('.').Select(LowerFirst));

        static string LowerFirst(string segment) =>
            segment.Length == 0 || char.IsLower(segment[0])
                ? segment
                : char.ToLowerInvariant(segment[0]) + segment[1..];
    }
}
