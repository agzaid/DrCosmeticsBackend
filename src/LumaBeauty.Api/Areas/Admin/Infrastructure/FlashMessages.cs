using System.Text.Json;
using Microsoft.AspNetCore.Mvc.ViewFeatures;

namespace LumaBeauty.Api.Areas.Admin.Infrastructure;

public enum FlashLevel
{
    Success,
    Info,
    Warning,
    Error
}

public sealed record FlashMessage(FlashLevel Level, string Text)
{
    /// <summary>The Bootstrap alert colour for the level.</summary>
    public string CssClass => Level switch
    {
        FlashLevel.Success => "success",
        FlashLevel.Warning => "warning",
        FlashLevel.Error => "danger",
        _ => "info"
    };

    /// <summary>The Bootstrap Icons class for the level.</summary>
    public string Icon => Level switch
    {
        FlashLevel.Success => "bi-check-circle-fill",
        FlashLevel.Warning => "bi-exclamation-triangle-fill",
        FlashLevel.Error => "bi-x-circle-fill",
        _ => "bi-info-circle-fill"
    };
}

/// <summary>
/// One-shot notices that survive a redirect (post, redirect, get). They ride in TempData, which is encrypted with the
/// application's data-protection keys, and are shown once by the layout.
/// </summary>
public static class FlashMessages
{
    private const string Key = "admin.flash";

    public static void Add(ITempDataDictionary tempData, FlashLevel level, string text)
    {
        var pending = Read(tempData);
        pending.Add(new FlashMessage(level, text));
        tempData[Key] = JsonSerializer.Serialize(pending);
    }

    /// <summary>Returns the pending notices. Reading marks them as shown, so they are gone after this request.</summary>
    public static IReadOnlyList<FlashMessage> Take(ITempDataDictionary tempData) => Read(tempData);

    private static List<FlashMessage> Read(ITempDataDictionary tempData) =>
        tempData.TryGetValue(Key, out var stored) && stored is string json
            ? JsonSerializer.Deserialize<List<FlashMessage>>(json) ?? new List<FlashMessage>()
            : new List<FlashMessage>();
}
