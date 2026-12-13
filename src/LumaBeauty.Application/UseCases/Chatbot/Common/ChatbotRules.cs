using System.Globalization;
using LumaBeauty.Application.Chatbot;
using LumaBeauty.Application.Common;
using LumaBeauty.Domain.Chat;

namespace LumaBeauty.Application.UseCases.Chatbot.Common;

public static class ChatErrors
{
    /// <summary>An error that, for a limit, also says how many seconds until it is worth trying again.</summary>
    public static AppError Of(string code, string message, int? retryAfterSeconds = null) =>
        retryAfterSeconds is { } seconds
            ? new AppError(code, message, Context: new Dictionary<string, object?> { ["retryAfterSeconds"] = seconds })
            : AppError.Of(code, message);

    /// <summary>
    /// A validation refusal in the shape the pipeline's own validators produce: the problem itself when there is exactly one,
    /// the language's "please correct the highlighted fields" when there are several.
    /// </summary>
    public static AppError Validation(IReadOnlyDictionary<string, string[]> fields, string summaryForSeveral) =>
        AppError.Validation(
            fields,
            fields.Count == 1 && fields.Values.First() is { Length: 1 } only ? only[0] : summaryForSeveral);
}

public static class ChatSessionMapping
{
    public static ChatSessionDto ToDto(ChatSession session) => new(
        Active: true,
        Answers: new ChatAnswersDto(
            session.SkinType?.ToCode(),
            session.Concern?.ToCode(),
            session.BudgetBand?.ToCode(),
            session.BudgetMaxEgp),
        Language: session.Language,
        ExpiresAtUtc: session.ExpiresAtUtc,
        NoticeVersion: session.NoticeVersion);

    /// <summary>A budget amount's text for a message: "10", "100,000".</summary>
    public static string Amount(decimal value) => value.ToString("#,##0.##", CultureInfo.InvariantCulture);
}

public static class ChatbotProblems
{
    /// <summary>Why a provider and model cannot be used yet, in the administrator's words, and on which form field.</summary>
    public static (string Field, string Message) Explain(ChatbotSelection selection) =>
        (FieldFor(selection.Problem), Describe(selection.Problem, selection.ProviderKey));

    /// <summary>The form field a problem is shown on: the provider picker, or the model box it is specific to.</summary>
    public static string FieldFor(ChatbotProblem problem) => problem switch
    {
        ChatbotProblem.ModelMissing or ChatbotProblem.PricesMissing => "model",
        _ => "provider"
    };

    /// <summary>The problem in the administrator's words. The message names the provider key, never an address or a key.</summary>
    public static string Describe(ChatbotProblem problem, string? providerKey) => problem switch
    {
        ChatbotProblem.None => "Ready.",
        ChatbotProblem.UnknownProvider => "That provider is not configured on the server.",
        ChatbotProblem.ApiKeyMissing =>
            $"No API key is configured for \"{providerKey}\". Set Chatbot:Providers:{providerKey}:ApiKey in the server's secrets, then try again.",
        ChatbotProblem.AddressInvalid =>
            $"The address configured for \"{providerKey}\" is not valid (it must be an absolute http or https address, without a user name).",
        ChatbotProblem.ModelMissing => "Enter the model to use; this provider has no default model configured.",
        ChatbotProblem.PricesMissing =>
            "A daily spending limit is configured, but no price is known for this model, so the limit could not be enforced. "
            + "Configure the model's price on the server, or set the spending limit to 0.",
        _ => "This provider and model cannot be used."
    };
}
