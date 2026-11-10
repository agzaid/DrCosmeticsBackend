using LumaBeauty.Api.Hosting;
using Microsoft.AspNetCore.Mvc;

namespace LumaBeauty.Api.Areas.Admin.Infrastructure;

public static class AdminAssetUrls
{
    /// <summary>
    /// The URL of a file in the area's asset folder (<c>AdminAssets</c>), for example
    /// <c>Url.AdminAsset("js/pages/products.js")</c>. It honours the application's path base.
    /// </summary>
    public static string AdminAsset(this IUrlHelper url, string path) =>
        url.Content($"~{AdminArea.AssetsRequestPath}/{path}");
}
