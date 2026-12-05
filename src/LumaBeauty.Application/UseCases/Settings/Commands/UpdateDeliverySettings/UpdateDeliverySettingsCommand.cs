using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;
using LumaBeauty.Application.Settings;

namespace LumaBeauty.Application.UseCases.Settings.Commands.UpdateDeliverySettings;

/// <summary>A governorate fee as typed; the validator checks it before the handler trusts it.</summary>
public sealed record DeliveryZoneFeeInput(string? Governorate, decimal? Fee);

public sealed record UpdateDeliverySettingsCommand(
    decimal? DeliveryFee,
    decimal? FreeShippingThreshold,
    IReadOnlyList<DeliveryZoneFeeInput>? ZoneFees,
    string ActorId) : IRequest<Result<DeliverySettingsDto>>;

/// <summary>
/// Changes what every new quote and order pays for delivery. Orders already placed keep the fee they were
/// charged; a quote taken before the change is re-priced when the order is placed and refused if it moved.
/// </summary>
public sealed class UpdateDeliverySettingsCommandHandler
    : IRequestHandler<UpdateDeliverySettingsCommand, Result<DeliverySettingsDto>>
{
    private readonly IDeliverySettingsStore _settings;
    private readonly IClock _clock;

    public UpdateDeliverySettingsCommandHandler(IDeliverySettingsStore settings, IClock clock)
    {
        _settings = settings;
        _clock = clock;
    }

    public async Task<Result<DeliverySettingsDto>> Handle(
        UpdateDeliverySettingsCommand command,
        CancellationToken cancellationToken)
    {
        var actor = string.IsNullOrWhiteSpace(command.ActorId) ? "admin" : command.ActorId.Trim();
        var updated = await _settings.UpdateAsync(
            PricingService.Round2(command.DeliveryFee!.Value),
            PricingService.Round2(command.FreeShippingThreshold!.Value),
            (command.ZoneFees ?? [])
                .Select(zone => new DeliveryZoneFeeDto(zone.Governorate!.Trim(), PricingService.Round2(zone.Fee!.Value)))
                .OrderBy(zone => zone.Governorate, StringComparer.OrdinalIgnoreCase)
                .ToList(),
            actor,
            _clock.UtcNow,
            cancellationToken);

        return Result<DeliverySettingsDto>.Ok(updated);
    }
}
