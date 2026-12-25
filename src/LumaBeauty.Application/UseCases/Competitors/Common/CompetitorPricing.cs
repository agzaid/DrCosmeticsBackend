using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Common;
using LumaBeauty.Domain.Catalog;

namespace LumaBeauty.Application.UseCases.Competitors.Common;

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
        decimal increase,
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

        var target = CompetitorPriceRules.Target(reading.Price, decrease, increase);
        if (target <= 0 || target > CompetitorPriceRules.MaxPrice)
        {
            return Refused(
                ErrorCodes.PriceNotApplicable,
                $"The adjusted price would be {target:0.00} {CompetitorPriceRules.StoreCurrency}. Use a smaller reduction or increase.");
        }

        var variant = await links.GetVariantForPriceChangeAsync(variantId, cancellationToken);
        if (variant is null)
        {
            return Refused(CompetitorErrors.VariantNotFound());
        }

        var previous = variant.Product?.Price ?? variant.Price;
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
    /// Sets the product's price. A product has one price: every variant follows it, so the storefront, the cart and the
    /// scraper tab all show the new price at once.
    /// </summary>
    private static void Change(ProductVariant variant, decimal target, DateTime nowUtc)
    {
        var product = variant.Product
            ?? throw new InvalidOperationException("The variant was loaded without its product.");

        product.Price = target;
        product.UpdatedAtUtc = nowUtc;

        foreach (var sibling in product.Variants.Append(variant).Distinct())
        {
            sibling.Price = target;
            sibling.UpdatedAtUtc = nowUtc;
        }
    }

    private static Outcome Refused(string code, string message) => Refused(AppError.Of(code, message));

    private static Outcome Refused(AppError error) => new(null, error);
}
