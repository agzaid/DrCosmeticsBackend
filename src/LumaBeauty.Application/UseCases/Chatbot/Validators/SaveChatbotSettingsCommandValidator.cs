using FluentValidation;
using LumaBeauty.Application.UseCases.Chatbot.Commands.SaveChatbotSettings;

namespace LumaBeauty.Application.UseCases.Chatbot.Validators;

/// <summary>
/// What a provider key and a model name may look like. The model name goes into a request to the provider and nowhere else,
/// but it is administrator-typed text, so it is held to the characters model names are made of.
/// </summary>
public sealed class SaveChatbotSettingsCommandValidator : AbstractValidator<SaveChatbotSettingsCommand>
{
    public const int ProviderMaxLength = 40;
    public const int ModelMaxLength = 100;

    public SaveChatbotSettingsCommandValidator()
    {
        RuleFor(command => command.Input.Provider)
            .Must(provider => string.IsNullOrWhiteSpace(provider) || IsProviderKey(provider.Trim()))
                .WithMessage("The provider is not a valid key.")
            .OverridePropertyName("provider");

        RuleFor(command => command.Input.Model)
            .Must(model => string.IsNullOrWhiteSpace(model) || IsModelName(model.Trim()))
                .WithMessage(
                    $"The model may use letters, digits and . _ : / - only, up to {ModelMaxLength} characters, starting with a letter or digit.")
            .OverridePropertyName("model");
    }

    private static bool IsProviderKey(string value) =>
        value.Length <= ProviderMaxLength
        && char.IsAsciiLetterOrDigit(value[0])
        && value.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_');

    private static bool IsModelName(string value) =>
        value.Length <= ModelMaxLength
        && char.IsAsciiLetterOrDigit(value[0])
        && value.All(character => char.IsAsciiLetterOrDigit(character) || character is '.' or '_' or ':' or '/' or '-');
}
