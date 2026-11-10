namespace LumaBeauty.Application.Common;

/// <summary>
/// Limits on the page number a list may be asked for. A page number comes from an address and is anybody's guess;
/// <c>(page - 1) * pageSize</c> is the offset sent to the database, and an absurd page must not overflow it.
/// </summary>
public static class Paging
{
    /// <summary>The highest page any list answers for. Asking for more is asking for this page (which is empty).</summary>
    public const int MaxPage = 100_000;

    public static int ClampPage(int page) => Math.Clamp(page, 1, MaxPage);
}
