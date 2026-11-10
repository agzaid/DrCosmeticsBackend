using Microsoft.AspNetCore.WebUtilities;

namespace LumaBeauty.Api.Areas.Admin.Infrastructure;

/// <summary>
/// What the shared pager (<c>_Pager</c>) draws. Links keep every other query-string value of the current request, so
/// a filtered list stays filtered while paging.
/// </summary>
public sealed class PagerModel
{
    private readonly string _path;
    private readonly IReadOnlyList<KeyValuePair<string, string?>> _otherQuery;

    private PagerModel(
        string path, IReadOnlyList<KeyValuePair<string, string?>> otherQuery, int page, int pageSize, int total)
    {
        _path = path;
        _otherQuery = otherQuery;
        Page = page;
        PageSize = pageSize;
        Total = total;
    }

    public int Page { get; }

    public int PageSize { get; }

    public int Total { get; }

    public int TotalPages => Total == 0 ? 0 : (int)Math.Ceiling(Total / (double)PageSize);

    /// <summary>The 1-based number of the first row shown, 0 when the list is empty.</summary>
    public int From => Total == 0 ? 0 : (Page - 1) * PageSize + 1;

    public int To => Math.Min(Page * PageSize, Total);

    public static PagerModel For(HttpRequest request, int page, int pageSize, int total)
    {
        var otherQuery = request.Query
            .Where(pair => !pair.Key.Equals("page", StringComparison.OrdinalIgnoreCase))
            .SelectMany(pair => pair.Value.Select(value => new KeyValuePair<string, string?>(pair.Key, value)))
            .ToList();

        return new PagerModel(request.PathBase + request.Path, otherQuery, page, pageSize, total);
    }

    public string UrlFor(int page)
    {
        var url = _path;
        foreach (var (key, value) in _otherQuery)
        {
            url = QueryHelpers.AddQueryString(url, key, value ?? string.Empty);
        }

        return QueryHelpers.AddQueryString(url, "page", page.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }
}
