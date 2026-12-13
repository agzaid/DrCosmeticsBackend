using FluentValidation;
using LumaBeauty.Application.Chatbot;
using LumaBeauty.Application.Localization;
using LumaBeauty.Application.UseCases.Chatbot.Commands.StartChatSession;
using LumaBeauty.Application.UseCases.Chatbot.Common;
using LumaBeauty.Domain.Chat;
using Microsoft.Extensions.Localization;

namespace LumaBeauty.Application.UseCases.Chatbot.Validators;

/// <summary>
/// The shape of the three answers and the consent. Every answer is optional (a skipped question is null) but one that is
/// given must be exactly one of the canonical codes; consent is not optional, and is consent to the notice in force. Field
/// names are the JSON body's.
/// </summary>
public sealed class StartChatSessionCommandValidator : AbstractValidator<StartChatSessionCommand>
{
    public StartChatSessionCommandValidator(IStringLocalizer<ApplicationMessages> text)
    {
        RuleFor(command => command.Request.Consent)
            .Equal(true).WithMessage(_ => text[ChatMessages.ConsentRequired].Value)
            .OverridePropertyName("consent");

        RuleFor(command => command.Request.NoticeVersion)
            .Must(version => string.Equals(version, ChatbotNotice.CurrentVersion, StringComparison.Ordinal))
                .WithMessage(_ => text[ChatMessages.NoticeOutdated].Value)
            .OverridePropertyName("noticeVersion");

        RuleFor(command => command.Request.Language)
            .Must(language => language is "en" or "ar").WithMessage(_ => text[ChatMessages.InvalidLanguage].Value)
            .OverridePropertyName("language");

        RuleFor(command => command.Request.SkinType)
            .Must(code => code is null || ChatCodes.TryParseSkinType(code, out _))
                .WithMessage(_ => text[ChatMessages.InvalidSkinType].Value)
            .OverridePropertyName("skinType");

        RuleFor(command => command.Request.Concern)
            .Must(code => code is null || ChatCodes.TryParseConcern(code, out _))
                .WithMessage(_ => text[ChatMessages.InvalidConcern].Value)
            .OverridePropertyName("concern");

        RuleFor(command => command.Request.Budget)
            .Must(budget => budget is null || !(budget.AmountEgp is not null && budget.Range is not null))
                .WithMessage(_ => text[ChatMessages.BudgetEither].Value)
            .OverridePropertyName("budget");

        When(command => command.Request.Budget?.AmountEgp is not null, () =>
            RuleFor(command => command.Request.Budget!.AmountEgp!.Value)
                .InclusiveBetween(ChatBudgetRanges.MinAmountEgp, ChatBudgetRanges.MaxAmountEgp)
                    .WithMessage(_ => text[
                        ChatMessages.BudgetAmount,
                        ChatSessionMapping.Amount(ChatBudgetRanges.MinAmountEgp),
                        ChatSessionMapping.Amount(ChatBudgetRanges.MaxAmountEgp)].Value)
                .OverridePropertyName("budget.amountEgp"));

        When(command => command.Request.Budget?.Range is not null, () =>
            RuleFor(command => command.Request.Budget!.Range)
                .Must(code => ChatCodes.TryParseBudgetBand(code, out _))
                    .WithMessage(_ => text[ChatMessages.InvalidBudgetRange].Value)
                .OverridePropertyName("budget.range"));
    }
}
