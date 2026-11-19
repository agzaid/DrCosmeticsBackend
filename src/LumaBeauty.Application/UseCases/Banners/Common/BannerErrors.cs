using LumaBeauty.Application.Common;

namespace LumaBeauty.Application.UseCases.Banners.Common;

internal static class BannerErrors
{
    public static AppError NotFound() => AppError.Of(ErrorCodes.NotFound, "Banner not found");
}
