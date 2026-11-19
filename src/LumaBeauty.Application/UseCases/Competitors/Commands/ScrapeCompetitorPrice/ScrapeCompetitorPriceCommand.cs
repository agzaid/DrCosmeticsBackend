using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;
using LumaBeauty.Application.UseCases.Competitors.Common;
using LumaBeauty.Domain.Competitors;

namespace LumaBeauty.Application.UseCases.Competitors.Commands.ScrapeCompetitorPrice;

public sealed record ScrapeCompetitorPriceCommand(string VariantId) : IRequest<Result<CompetitorScrapeDto>>;

/// <summary>
/// Reads the price on a variant's linked page and records how it went. A check that finds no price is a result, not a
/// failure of the request: the reason is stored on the link so the list can show it.
/// </summary>
public sealed class ScrapeCompetitorPriceCommandHandler
    : IRequestHandler<ScrapeCompetitorPriceCommand, Result<CompetitorScrapeDto>>
{
    private readonly ICompetitorRepository _links;
    private readonly IPriceFetcher _fetcher;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IClock _clock;

    public ScrapeCompetitorPriceCommandHandler(
        ICompetitorRepository links, IPriceFetcher fetcher, IUnitOfWork unitOfWork, IClock clock)
    {
        _links = links;
        _fetcher = fetcher;
        _unitOfWork = unitOfWork;
        _clock = clock;
    }

    public async Task<Result<CompetitorScrapeDto>> Handle(
        ScrapeCompetitorPriceCommand command,
        CancellationToken cancellationToken)
    {
        var variantId = command.VariantId;
        var link = string.IsNullOrWhiteSpace(variantId)
            ? null
            : await _links.GetLinkForUpdateAsync(variantId, cancellationToken);

        if (link is null)
        {
            return Result<CompetitorScrapeDto>.Fail(CompetitorErrors.NoLink());
        }

        var yourPrice = await _links.GetVariantPriceAsync(variantId, cancellationToken);
        if (yourPrice is null)
        {
            return Result<CompetitorScrapeDto>.Fail(CompetitorErrors.VariantNotFound());
        }

        var address = link.Url;
        var fetched = CompetitorUrl.TryParse(address, out var uri, out _)
            ? await _fetcher.FetchAsync(uri!, cancellationToken)
            : PriceFetchResult.Failed(PriceFetchStatus.Failed);

        // The link can be moved or removed while the page is being read; the reading would then belong to an address
        // the variant no longer has.
        var current = await _links.GetLinkUrlAsync(variantId, cancellationToken);
        if (!string.Equals(current, address, StringComparison.Ordinal))
        {
            return Result<CompetitorScrapeDto>.Fail(
                AppError.Of(
                    ErrorCodes.ConcurrencyConflict,
                    "The link was changed while its page was being checked. Check it again."));
        }

        var now = _clock.UtcNow;
        link.LastCheckedAtUtc = now;

        var status = fetched.Status;
        CompetitorPrice? stored = null;

        if (status == PriceFetchStatus.Found && fetched.Reading is { } reading)
        {
            if (reading.Price > 0 && reading.Price <= CompetitorPriceRules.MaxPrice)
            {
                stored = new CompetitorPrice
                {
                    VariantId = variantId,
                    Url = address,
                    Price = PricingService.Round2(reading.Price),
                    Currency = NormalizeCurrency(reading.Currency),
                    Strategy = Cap(reading.Strategy, 20) ?? "unknown",
                    Engine = Cap(reading.Engine, 20) ?? "unknown",
                    PageTitle = Cap(reading.Title, CompetitorPriceRules.MaxTitleLength),
                    ReadAtUtc = now
                };
            }
            else
            {
                status = PriceFetchStatus.NoPrice;
            }
        }
        else if (status == PriceFetchStatus.Found)
        {
            status = PriceFetchStatus.Failed;
        }

        string message;
        if (stored is not null)
        {
            await _links.AddPriceAsync(stored, cancellationToken);
            link.LastPrice = stored;
            link.LastError = null;
            message = stored.Currency is null
                ? $"Read {stored.Price:0.00} (the page does not say which currency)."
                : $"Read {stored.Price:0.00} {stored.Currency}.";
        }
        else
        {
            message = CompetitorMessages.For(status);
            link.LastError = message;
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return new CompetitorScrapeDto(
            variantId,
            stored is not null,
            message,
            yourPrice.Value,
            stored is null ? null : ToDto(stored),
            now);
    }

    private static string? NormalizeCurrency(string? currency) =>
        currency is { Length: 3 } && currency.All(char.IsAsciiLetter) ? currency.ToUpperInvariant() : null;

    private static string? Cap(string? text, int max)
    {
        var trimmed = text?.Trim();
        return string.IsNullOrEmpty(trimmed) ? null : trimmed.Length <= max ? trimmed : trimmed[..max];
    }

    private static CompetitorPriceDto ToDto(CompetitorPrice price) => new(
        price.Id,
        price.Price,
        price.Currency,
        price.Strategy,
        price.Engine,
        price.PageTitle,
        price.ReadAtUtc,
        price.AppliedPrice,
        price.AppliedAtUtc);
}
