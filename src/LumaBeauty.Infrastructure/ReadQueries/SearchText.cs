namespace LumaBeauty.Infrastructure.ReadQueries;

/// <summary>
/// Turns what somebody typed into a <c>LIKE</c> pattern. The wildcards have to be escaped or a search for
/// <c>price_list</c> quietly matches <c>priceXlist</c> too, and a lone <c>%</c> matches everything.
/// </summary>
internal static class SearchText
{
    /// <summary>A pattern that matches any row containing <paramref name="value"/>.</summary>
    internal static string Containing(string value) =>
        "%" + value.Replace("[", "[[]").Replace("%", "[%]").Replace("_", "[_]") + "%";
}
