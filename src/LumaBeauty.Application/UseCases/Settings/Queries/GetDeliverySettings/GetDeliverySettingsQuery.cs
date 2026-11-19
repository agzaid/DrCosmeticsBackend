using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;
using LumaBeauty.Application.Settings;

namespace LumaBeauty.Application.UseCases.Settings.Queries.GetDeliverySettings;

public sealed record GetDeliverySettingsQuery : IRequest<Result<DeliverySettingsDto>>;

public sealed class GetDeliverySettingsQueryHandler
    : IRequestHandler<GetDeliverySettingsQuery, Result<DeliverySettingsDto>>
{
    private readonly IDeliverySettingsStore _settings;

    public GetDeliverySettingsQueryHandler(IDeliverySettingsStore settings) => _settings = settings;

    public async Task<Result<DeliverySettingsDto>> Handle(
        GetDeliverySettingsQuery query,
        CancellationToken cancellationToken) =>
        Result<DeliverySettingsDto>.Ok(await _settings.GetAsync(cancellationToken));
}
