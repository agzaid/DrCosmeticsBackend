using FluentValidation;
using LumaBeauty.Application.Chatbot.Engine;
using LumaBeauty.Application.Localization;
using LumaBeauty.Application.UseCases.Chatbot.Commands.RecordChatEvent;
using LumaBeauty.Domain.Chat;
using Microsoft.Extensions.Localization;

namespace LumaBeauty.Application.UseCases.Chatbot.Validators;

/// <summary>The shape of an event: one of the two kinds, and an id that looks like a product id. Whether the visitor was shown it is the handler's.</summary>
public sealed class RecordChatEventCommandValidator : AbstractValidator<RecordChatEventCommand>
{
    public RecordChatEventCommandValidator(IStringLocalizer<ApplicationMessages> text)
    {
        RuleFor(command => command.Request.Type)
            .Must(type => ChatCodes.TryParseEventType(type, out _)).WithMessage(_ => text[ChatMessages.InvalidEvent].Value)
            .OverridePropertyName("type");

        RuleFor(command => command.Request.ProductId)
            .Must(ChatHistoryBuilder.IsProductId).WithMessage(_ => text[ChatMessages.InvalidEvent].Value)
            .OverridePropertyName("productId");
    }
}
