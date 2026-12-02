using EgDashboard.Core;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace EgTtm.DataCache.Data;

public static class DataCacheServiceCollectionExtensions
{
    /// <summary>
    /// Key of the clock used for the app's date logic (frozen days, caches). By default it is the
    /// global <see cref="TimeProvider"/>; tests replace only this one, so HTTP retries and timeouts
    /// keep running on real time.
    /// </summary>
    public const string ClockKey = "data-cache-clock";

    /// <summary>Read-through layer: SQLite day cache, short-term cache, status, metrics and <see cref="EnergyDataService"/>.</summary>
    public static IServiceCollection AddDataCache(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<DataOptions>()
            .Bind(configuration.GetSection(DataOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddKeyedSingleton<TimeProvider>(ClockKey, (sp, _) => sp.GetRequiredService<TimeProvider>());
        services.AddMetrics();

        // Calendar with the configured cut-off; registered before AddOctoMesh's default.
        services.Replace(ServiceDescriptor.Singleton(sp =>
            CommunityCalendar.Vienna(sp.GetRequiredService<IOptions<DataOptions>>().Value.CutOff)));

        services.TryAddSingleton<IDayCache, SqliteDayCache>();
        services.TryAddSingleton<ShortTermCache>();
        services.TryAddSingleton<OctoMeshStatus>();
        services.TryAddSingleton<DataCacheMetrics>();

        // Scoped: it uses the transient OctoMesh client (typed HttpClient).
        services.TryAddScoped<EnergyDataService>();
        return services;
    }
}
