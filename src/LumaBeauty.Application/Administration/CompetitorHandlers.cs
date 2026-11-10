using LumaBeauty.Application.Common;
using LumaBeauty.Domain.Catalog;
using LumaBeauty.Domain.Competitors;

namespace LumaBeauty.Application.Administration;

internal static class CompetitorErrors
{
    public static AppError VariantNotFound() => AppError.Of(ErrorCodes.NotFound, "Variant not found");

    public static AppError NoLink() =>
        AppError.Of(ErrorCodes.NotFound, "This variant is not linked to a page of another shop yet.");

    public static AppError Changed() =>
        AppError.Of(
            ErrorCodes.ConcurrencyConflict,
            "The price was changed by someone else a moment ago. Reload the page and try again.");

    public static AppError? CheckReduction(decimal decrease) =>
        decrease is < 0 or > CompetitorPriceRules.MaxPrice
            ? AppError.Validation(
                new Dictionary<string, string[]>
                {
                    ["decrease"] = new[] { $"The reduction must be between 0 and {CompetitorPriceRules.MaxPrice:N0}." }
                })
            : null;
}

/// <summary>
/// Applying a reading to a variant, shared by "apply" and "apply all" so both obey the same rules: the reading must be
/// in the store's currency and recent, the resulting price must be a real price, and the variant (and the product's
/// "from" price, when it was following the variants) changes in one save guarded by the rows' versions.
/// </summary>
internal static class CompetitorPricing
{
    public sealed record Outcome(CompetitorAppliedDto? Applied, AppError? Refusal);

    public static async Task<Outcome> ApplyAsync(
        ICompetitorRepository links,
        IUnitOfWork unitOfWork,
        string variantId,
        decimal decrease,
        string actorId,
        DateTime nowUtc,
        bool limitChange,
        CancellationToken cancellationToken)
    {
        var link = await links.GetLinkForUpdateAsync(variantId, cancellationToken);
        if (link is null)
        {
            return Refused(CompetitorErrors.NoLink());
        }

        var reading = link.LastPrice;
        if (reading is null)
        {
            return Refused(ErrorCodes.PriceNotApplicable, "There is no price from the other shop yet. Check the page first.");
        }

        var why = CompetitorPriceRules.WhyNotApplicable(reading.Currency, reading.ReadAtUtc, nowUtc);
        if (why is not null)
        {
            return Refused(ErrorCodes.PriceNotApplicable, why);
        }

        var target = CompetitorPriceRules.Target(reading.Price, decrease);
        if (target <= 0 || target > CompetitorPriceRules.MaxPrice)
        {
            return Refused(
                ErrorCodes.PriceNotApplicable,
                $"The price would be {target:0.00} {CompetitorPriceRules.StoreCurrency}. Reduce by less.");
        }

        var variant = await links.GetVariantForPriceChangeAsync(variantId, cancellationToken);
        if (variant is null)
        {
            return Refused(CompetitorErrors.VariantNotFound());
        }

        var previous = variant.Price;
        if (limitChange
            && previous > 0
            && Math.Abs(target - previous) / previous > CompetitorPriceRules.MaxBulkChange)
        {
            return Refused(
                ErrorCodes.PriceNotApplicable,
                $"It would move the price by more than {CompetitorPriceRules.MaxBulkChange:P0} "
                + $"({previous:0.00} to {target:0.00} {CompetitorPriceRules.StoreCurrency}). Apply it by hand if it is right.");
        }

        if (target != previous)
        {
            Change(variant, target, nowUtc);
        }

        reading.AppliedPrice = target;
        reading.AppliedAtUtc = nowUtc;
        reading.AppliedBy = actorId;

        try
        {
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch (ConcurrencyConflictException)
        {
            links.ForgetLoaded();
            return Refused(CompetitorErrors.Changed());
        }

        return new Outcome(new CompetitorAppliedDto(variant.Id, variant.Sku, previous, target), null);
    }

    /// <summary>
    /// Sets the variant's price. The product's "from" price (what listings show) follows when it was following: it
    /// equalled the cheapest active variant before the change. A "from" price an administrator set on purpose, to
    /// something else, is left alone.
    /// </summary>
    private static void Change(ProductVariant variant, decimal target, DateTime nowUtc)
    {
        var product = variant.Product
            ?? throw new InvalidOperationException("The variant was loaded without its product.");

        var fromBefore = FromPrice(product);

        variant.Price = target;
        variant.UpdatedAtUtc = nowUtc;

        if (product.Price == fromBefore)
        {
            product.Price = FromPrice(product);
        }

        product.UpdatedAtUtc = nowUtc;
    }

    private static decimal FromPrice(Product product) =>
        product.Variants.Where(variant => variant.IsActive).Select(variant => (decimal?)variant.Price).Min()
        ?? product.Price;

    private static Outcome Refused(string code, string message) => Refused(AppError.Of(code, message));

    private static Outcome Refused(AppError error) => new(null, error);
}

public sealed class GetCompetitorLinksQueryHandler
{
    public const int MaxPageSize = 100;

    private readonly ICompetitorReadQueries _reads;

    public GetCompetitorLinksQueryHandler(ICompetitorReadQueries reads) => _reads = reads;

    public Task<PagedCompetitorsDto> HandleAsync(
        CompetitorListRequest request, CancellationToken cancellationToken = default) =>
        _reads.SearchAsync(
            request with
            {
                Search = string.IsNullOrWhiteSpace(request.Search) ? null : request.Search.Trim(),
                Page = Paging.ClampPage(request.Page),
                PageSize = Math.Clamp(request.PageSize, 1, MaxPageSize)
            },
            cancellationToken);
}

/// <summary>Every linked variant, for the page's "check all" loop (one check per request, so progress is visible).</summary>
public sealed class GetCompetitorTargetsQueryHandler
{
    private readonly ICompetitorReadQueries _reads;

    public GetCompetitorTargetsQueryHandler(ICompetitorReadQueries reads) => _reads = reads;

    public Task<IReadOnlyList<CompetitorTargetDto>> HandleAsync(CancellationToken cancellationToken = default) =>
        _reads.GetTargetsAsync(CompetitorPriceRules.MaxTargets, cancellationToken);
}

/// <summary>
/// Links a variant to a competitor's product page, moves the link to another address, or removes it (a blank address).
/// A new address starts afresh: what was read from the old one says nothing about it.
/// </summary>
public sealed class SetCompetitorLinkCommandHandler
{
    private readonly ICompetitorRepository _links;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IClock _clock;

    public SetCompetitorLinkCommandHandler(ICompetitorRepository links, IUnitOfWork unitOfWork, IClock clock)
    {
        _links = links;
        _unitOfWork = unitOfWork;
        _clock = clock;
    }

    public async Task<Result<CompetitorLinkSavedDto>> HandleAsync(
        string variantId, string? url, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(variantId) || !await _links.VariantExistsAsync(variantId, cancellationToken))
        {
            return Result<CompetitorLinkSavedDto>.Fail(CompetitorErrors.VariantNotFound());
        }

        var existing = await _links.GetLinkForUpdateAsync(variantId, cancellationToken);

        if (string.IsNullOrWhiteSpace(url))
        {
            if (existing is not null)
            {
                _links.RemoveLink(existing);
                await _unitOfWork.SaveChangesAsync(cancellationToken);
            }

            return new CompetitorLinkSavedDto(variantId, null, existing is not null);
        }

        if (!CompetitorUrl.TryParse(url, out var uri, out var problem))
        {
            return Result<CompetitorLinkSavedDto>.Fail(
                AppError.Validation(new Dictionary<string, string[]> { ["url"] = new[] { problem } }));
        }

        var address = uri!.AbsoluteUri;
        var now = _clock.UtcNow;

        if (existing is null)
        {
            await _links.AddLinkAsync(
                new CompetitorLink { VariantId = variantId, Url = address, CreatedAtUtc = now, UpdatedAtUtc = now },
                cancellationToken);
        }
        else if (!string.Equals(existing.Url, address, StringComparison.Ordinal))
        {
            existing.Url = address;
            existing.UpdatedAtUtc = now;
            existing.LastCheckedAtUtc = null;
            existing.LastError = null;
            existing.LastPrice = null;
            existing.LastPriceId = null;
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return new CompetitorLinkSavedDto(variantId, address, false);
    }
}

/// <summary>
/// Reads the price on a variant's linked page and records how it went. A check that finds no price is a result, not a
/// failure of the request: the reason is stored on the link so the list can show it.
/// </summary>
public sealed class ScrapeCompetitorPriceCommandHandler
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

    public async Task<Result<CompetitorScrapeDto>> HandleAsync(
        string variantId, CancellationToken cancellationToken = default)
    {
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

/// <summary>
/// Sets a variant's price to what the other shop showed, less an optional reduction. The reading must be in the
/// store's currency and recent; the change is traced on the reading (what was set, when, by whom).
/// </summary>
public sealed class ApplyCompetitorPriceCommandHandler
{
    private readonly ICompetitorRepository _links;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IClock _clock;

    public ApplyCompetitorPriceCommandHandler(ICompetitorRepository links, IUnitOfWork unitOfWork, IClock clock)
    {
        _links = links;
        _unitOfWork = unitOfWork;
        _clock = clock;
    }

    public async Task<Result<CompetitorAppliedDto>> HandleAsync(
        string variantId, decimal decrease, string actorId, CancellationToken cancellationToken = default)
    {
        if (CompetitorErrors.CheckReduction(decrease) is { } invalid)
        {
            return Result<CompetitorAppliedDto>.Fail(invalid);
        }

        if (string.IsNullOrWhiteSpace(variantId))
        {
            return Result<CompetitorAppliedDto>.Fail(CompetitorErrors.VariantNotFound());
        }

        var outcome = await CompetitorPricing.ApplyAsync(
            _links, _unitOfWork, variantId, decrease, actorId, _clock.UtcNow, limitChange: false, cancellationToken);

        return outcome.Applied is { } applied
            ? Result<CompetitorAppliedDto>.Ok(applied)
            : Result<CompetitorAppliedDto>.Fail(outcome.Refusal!);
    }
}

/// <summary>
/// Applies every fresh, not yet applied reading in the store's currency, one variant at a time. A variant whose
/// price would move by more than half, or that cannot be applied for another reason, is skipped with the reason and
/// the rest carry on; one refusal never undoes the others.
/// </summary>
public sealed class ApplyAllCompetitorPricesCommandHandler
{
    private readonly ICompetitorReadQueries _reads;
    private readonly ICompetitorRepository _links;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IClock _clock;

    public ApplyAllCompetitorPricesCommandHandler(
        ICompetitorReadQueries reads, ICompetitorRepository links, IUnitOfWork unitOfWork, IClock clock)
    {
        _reads = reads;
        _links = links;
        _unitOfWork = unitOfWork;
        _clock = clock;
    }

    public async Task<Result<CompetitorBulkApplyDto>> HandleAsync(
        decimal decrease, string actorId, CancellationToken cancellationToken = default)
    {
        if (CompetitorErrors.CheckReduction(decrease) is { } invalid)
        {
            return Result<CompetitorBulkApplyDto>.Fail(invalid);
        }

        var now = _clock.UtcNow;
        var candidates = await _reads.GetBulkApplyCandidatesAsync(now - CompetitorPriceRules.MaxReadingAge, cancellationToken);

        var applied = 0;
        var unchanged = 0;
        var skipped = new List<CompetitorSkippedDto>();

        foreach (var candidate in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var outcome = await CompetitorPricing.ApplyAsync(
                _links, _unitOfWork, candidate.VariantId, decrease, actorId, now, limitChange: true, cancellationToken);

            // Each variant starts from what the database holds now, whatever happened to the one before.
            _links.ForgetLoaded();

            if (outcome.Applied is { } done)
            {
                if (done.NewPrice == done.PreviousPrice)
                {
                    unchanged++;
                }
                else
                {
                    applied++;
                }
            }
            else
            {
                skipped.Add(new CompetitorSkippedDto(candidate.VariantId, candidate.Label, outcome.Refusal!.Message));
            }
        }

        return new CompetitorBulkApplyDto(applied, unchanged, skipped);
    }
}

public sealed class GetCompetitorHistoryQueryHandler
{
    private readonly ICompetitorReadQueries _reads;

    public GetCompetitorHistoryQueryHandler(ICompetitorReadQueries reads) => _reads = reads;

    public async Task<Result<CompetitorHistoryDto>> HandleAsync(
        string variantId, CancellationToken cancellationToken = default)
    {
        var history = string.IsNullOrWhiteSpace(variantId)
            ? null
            : await _reads.GetHistoryAsync(variantId, CompetitorPriceRules.HistorySize, cancellationToken);

        return history is null
            ? Result<CompetitorHistoryDto>.Fail(CompetitorErrors.VariantNotFound())
            : Result<CompetitorHistoryDto>.Ok(history);
    }
}
