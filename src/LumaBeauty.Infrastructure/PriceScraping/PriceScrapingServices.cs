using LumaBeauty.Application.Administration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace LumaBeauty.Infrastructure.PriceScraping;

public static class PriceScrapingServices
{
    /// <summary>
    /// The price scraper's engine. The page sources are registered in the order they are tried: the plain request,
    /// then the real browser. The address policy has no switch: the scraper only ever connects to public addresses.
    /// The automatic daily check (<see cref="ScrapeScheduleService"/>) runs inside the host, as the retention purge does.
    /// </summary>
    public static IServiceCollection AddPriceScraping(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton(ScraperOptions.Load(configuration));
        services.AddSingleton<IAddressPolicy, PublicAddressPolicy>();

        services.AddSingleton<HttpPageSource>();
        services.AddSingleton<IPageSource>(provider => provider.GetRequiredService<HttpPageSource>());

        services.AddSingleton<BrowserPageSource>();
        services.AddSingleton<IPageSource>(provider => provider.GetRequiredService<BrowserPageSource>());

        services.AddSingleton<IPriceFetcher, PriceFetcher>();

        services.AddSingleton<ScheduledScrapeRunner>();
        services.AddHostedService<ScrapeScheduleService>();
        return services;
    }
}
