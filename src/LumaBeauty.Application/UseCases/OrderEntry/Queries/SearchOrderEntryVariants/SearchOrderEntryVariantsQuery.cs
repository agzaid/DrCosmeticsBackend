using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Common.Mediation;

namespace LumaBeauty.Application.UseCases.OrderEntry.Queries.SearchOrderEntryVariants;

public sealed record SearchOrderEntryVariantsQuery(string? Term)
    : IRequest<IReadOnlyList<OrderEntryVariantDto>>;

/// <summary>The type-ahead behind the item picker of the order entry page.</summary>
public sealed class SearchOrderEntryVariantsQueryHandler
    : IRequestHandler<SearchOrderEntryVariantsQuery, IReadOnlyList<OrderEntryVariantDto>>
{
    public const int MinTermLength = 2;
    public const int MaxTermLength = 100;
    public const int MaxResults = 12;

    private readonly IOrderEntryReadQueries _reads;

    public SearchOrderEntryVariantsQueryHandler(IOrderEntryReadQueries reads)
    {
        _reads = reads;
    }

    /// <summary>A term too short to mean anything finds nothing instead of listing the catalogue.</summary>
    public async Task<IReadOnlyList<OrderEntryVariantDto>> Handle(
        SearchOrderEntryVariantsQuery query,
        CancellationToken cancellationToken)
    {
        var term = query.Term;
        var text = term?.Trim();
        if (string.IsNullOrEmpty(text) || text.Length < MinTermLength)
        {
            return Array.Empty<OrderEntryVariantDto>();
        }

        if (text.Length > MaxTermLength)
        {
            text = text[..MaxTermLength];
        }

        return await _reads.SearchVariantsAsync(text, MaxResults, cancellationToken);
    }
}
