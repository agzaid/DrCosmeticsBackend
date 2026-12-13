using LumaBeauty.Application.Chatbot;

namespace LumaBeauty.Application.Chatbot.Engine;

public enum ChatProductSort
{
    Relevance,
    PriceAscending,
    PriceDescending,
    Rating,
    BestSelling
}

/// <summary>
/// Orders the candidates the database returned. The database has already applied every hard rule (published, purchasable,
/// department, price range, skin type), so what is left is judgement: how well a product's own text answers the words the
/// customer used, and how well its skin-type tags fit. It is a pure function so it can be tested without a database.
/// </summary>
public static class ChatProductRanker
{
    public static IReadOnlyList<ChatProductFact> Rank(
        IEnumerable<ChatProductFact> products,
        IReadOnlyList<string> keywords,
        string? skinType,
        ChatProductSort sort)
    {
        var scored = products
            .Select(product => (Product: product, Score: Score(product, keywords, skinType)))
            .ToList();

        var ordered = sort switch
        {
            ChatProductSort.PriceAscending => scored
                .OrderBy(entry => entry.Product.Price)
                .ThenByDescending(entry => entry.Score),
            ChatProductSort.PriceDescending => scored
                .OrderByDescending(entry => entry.Product.Price)
                .ThenByDescending(entry => entry.Score),
            ChatProductSort.Rating => scored
                .OrderByDescending(entry => entry.Product.Rating)
                .ThenByDescending(entry => entry.Product.ReviewsCount)
                .ThenByDescending(entry => entry.Score),
            ChatProductSort.BestSelling => scored
                .OrderByDescending(entry => entry.Product.IsBestSeller)
                .ThenByDescending(entry => entry.Product.Rating)
                .ThenByDescending(entry => entry.Score),
            _ => scored
                .OrderByDescending(entry => entry.Score)
                .ThenByDescending(entry => entry.Product.Rating)
                .ThenByDescending(entry => entry.Product.ReviewsCount)
        };

        // The id is the last tie-break, so the same question always lists the same products in the same order.
        return ordered
            .ThenBy(entry => entry.Product.Id, StringComparer.Ordinal)
            .Select(entry => entry.Product)
            .ToList();
    }

    public static double Score(ChatProductFact product, IReadOnlyList<string> keywords, string? skinType)
    {
        double score = 0;

        foreach (var keyword in keywords)
        {
            if (keyword.Length == 0)
            {
                continue;
            }

            if (Contains(product.NameEn, keyword) || Contains(product.NameAr, keyword))
            {
                score += 4;
            }

            if (Contains(product.Brand, keyword) || Contains(product.SubCategory, keyword))
            {
                score += 3;
            }

            if (Contains(product.DescriptionEn, keyword) || Contains(product.DescriptionAr, keyword))
            {
                score += 2;
            }

            if (Contains(product.IngredientsEn, keyword) || Contains(product.IngredientsAr, keyword))
            {
                score += 1;
            }
        }

        if (!string.IsNullOrEmpty(skinType))
        {
            if (product.SkinTypes.Contains(skinType, StringComparer.OrdinalIgnoreCase))
            {
                score += 3;
            }
            else if (product.SkinTypes.Contains("all", StringComparer.OrdinalIgnoreCase))
            {
                score += 1;
            }
        }

        // A tie-breaker among equals: what other customers rate highly, and what sells.
        score += (double)product.Rating / 5d;
        if (product.IsBestSeller)
        {
            score += 0.5;
        }

        return score;
    }

    private static bool Contains(string? text, string keyword) =>
        !string.IsNullOrEmpty(text) && text.Contains(keyword, StringComparison.OrdinalIgnoreCase);
}
