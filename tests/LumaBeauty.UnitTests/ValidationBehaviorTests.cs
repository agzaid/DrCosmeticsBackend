using FluentValidation;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;
using LumaBeauty.Application.Common.Validation;

namespace LumaBeauty.UnitTests;

/// <summary>
/// The rule the whole validation design rests on: a request that fails its validators is refused as a
/// <em>value</em>. Throwing would turn every field error on the administration pages into a 500 and take the
/// <c>errors</c> object out of the storefront's problem details.
/// </summary>
public sealed class ValidationBehaviorTests
{
    private sealed record Probe(string? Name, string? Email = "a@b.c") : IRequest<Result<string>>;

    private sealed class ProbeValidator : AbstractValidator<Probe>
    {
        public ProbeValidator()
        {
            RuleFor(probe => probe.Name)
                .NotEmpty().WithMessage("A name is required.")
                .OverridePropertyName("name");
            RuleFor(probe => probe.Email)
                .NotEmpty().WithMessage("An email is required.")
                .OverridePropertyName("email");
        }
    }

    private static ValidationBehavior<Probe, Result<string>> WithValidator() =>
        new([new ProbeValidator()], TestLocalization.Application);

    [Fact]
    public async Task A_refused_request_answers_with_field_errors_and_never_throws()
    {
        var answer = await WithValidator().Handle(
            new Probe(null),
            () => throw new InvalidOperationException("The handler must not run for a refused request."),
            CancellationToken.None);

        Assert.False(answer.IsSuccess);
        Assert.Equal(ErrorCodes.ValidationFailed, answer.Error!.Code);
        Assert.Equal(["A name is required."], answer.Error.Fields!["name"]);
    }

    [Fact]
    public async Task An_accepted_request_reaches_its_handler()
    {
        var answer = await WithValidator().Handle(
            new Probe("Luma"),
            () => Task.FromResult(Result<string>.Ok("ran")),
            CancellationToken.None);

        Assert.True(answer.IsSuccess);
        Assert.Equal("ran", answer.Value);
    }

    [Fact]
    public async Task A_refusal_with_one_problem_says_that_problem_as_its_summary()
    {
        var answer = await WithValidator().Handle(
            new Probe(null), () => throw new InvalidOperationException("not reached"), CancellationToken.None);

        Assert.Equal("A name is required.", answer.Error!.Message);
    }

    [Fact]
    public async Task A_refusal_with_several_problems_gets_a_summary_in_the_language_of_the_request()
    {
        var several = new Probe(null, Email: null);

        var english = await WithValidator().Handle(
            several, () => throw new InvalidOperationException("not reached"), CancellationToken.None);

        using var _ = TestLocalization.In("ar");
        var arabic = await WithValidator().Handle(
            several, () => throw new InvalidOperationException("not reached"), CancellationToken.None);

        Assert.Equal("Please correct the highlighted fields", english.Error!.Message);
        Assert.Equal("يرجى تصحيح الحقول المحددة", arabic.Error!.Message);
        Assert.Equal(["A name is required."], arabic.Error.Fields!["name"]);
        Assert.Equal(["An email is required."], arabic.Error.Fields["email"]);
    }
}
