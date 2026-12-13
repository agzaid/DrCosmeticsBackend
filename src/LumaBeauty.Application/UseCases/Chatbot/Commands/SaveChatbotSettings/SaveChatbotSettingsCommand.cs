using LumaBeauty.Application.Chatbot;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;
using LumaBeauty.Application.UseCases.Chatbot.Common;
using LumaBeauty.Domain.Chat;

namespace LumaBeauty.Application.UseCases.Chatbot.Commands.SaveChatbotSettings;

public sealed record SaveChatbotSettingsCommand(ChatbotSettingsWriteDto Input, string ActorId)
    : IRequest<Result<ChatbotSettingsDto>>;

/// <summary>
/// The administrator's switch and choice of provider and model. The provider is one the deployment configured (its address
/// and key are never editable here, so a change made on this page cannot send the key anywhere), and the assistant cannot
/// be switched on while the choice is unusable: a missing key, a missing model, or a spending limit that could not be
/// enforced because the model has no price.
/// </summary>
public sealed class SaveChatbotSettingsCommandHandler
    : IRequestHandler<SaveChatbotSettingsCommand, Result<ChatbotSettingsDto>>
{
    private readonly IChatbotSettingsRepository _settings;
    private readonly IChatbotRuntime _runtime;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IClock _clock;

    public SaveChatbotSettingsCommandHandler(
        IChatbotSettingsRepository settings, IChatbotRuntime runtime, IUnitOfWork unitOfWork, IClock clock)
    {
        _settings = settings;
        _runtime = runtime;
        _unitOfWork = unitOfWork;
        _clock = clock;
    }

    public async Task<Result<ChatbotSettingsDto>> Handle(
        SaveChatbotSettingsCommand command, CancellationToken cancellationToken)
    {
        var input = command.Input;
        var provider = (input.Provider ?? string.Empty).Trim().ToLowerInvariant();
        var model = (input.Model ?? string.Empty).Trim();

        var configured = _runtime.DescribeProviders();
        if (provider.Length > 0 && !configured.Any(known => string.Equals(known.Key, provider, StringComparison.OrdinalIgnoreCase)))
        {
            return Refuse("provider", "Choose one of the providers configured on the server.");
        }

        var selection = _runtime.Evaluate(provider, model);
        if (input.Enabled && !selection.Ready)
        {
            var (field, message) = ChatbotProblems.Explain(selection);
            return Refuse(field, message);
        }

        var settings = await _settings.GetAsync(cancellationToken);
        if (settings is null)
        {
            settings = new ChatbotSettings();
            await _settings.AddAsync(settings, cancellationToken);
        }

        settings.Enabled = input.Enabled;
        settings.Provider = provider;
        settings.Model = model;
        settings.UpdatedAtUtc = _clock.UtcNow;
        settings.UpdatedBy = command.ActorId;

        await _unitOfWork.SaveChangesAsync(cancellationToken);

        // The change applies from the next request, not when the memory of the old one runs out.
        _runtime.Invalidate();

        var effective = _runtime.Evaluate(settings.Provider, settings.Model);
        return Result<ChatbotSettingsDto>.Ok(new ChatbotSettingsDto(
            settings.Enabled,
            settings.Provider,
            settings.Model,
            effective.ProviderKey,
            effective.Model,
            effective.Problem,
            settings.UpdatedAtUtc,
            settings.UpdatedBy));
    }

    private static Result<ChatbotSettingsDto> Refuse(string field, string message) =>
        Result<ChatbotSettingsDto>.Fail(AppError.Validation(
            new Dictionary<string, string[]> { [field] = [message] }, message));
}
