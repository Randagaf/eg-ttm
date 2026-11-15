using EgDashboard.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Options;

namespace EgDashboard.OctoMesh;

public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Registers the OctoMesh token provider and GraphQL client, bound to the <c>OctoMesh</c> section.
    /// The options are validated at start-up, so a missing secret stops the app with a clear message.
    /// </summary>
    public static IServiceCollection AddOctoMesh(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<OctoMeshOptions>()
            .Bind(configuration.GetSection(OctoMeshOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.TryAddSingleton(TimeProvider.System);

        // One token provider for the whole app: it caches the token. It takes a fresh HttpClient
        // from the factory for each token request.
        services.AddHttpClient(AccessTokenProvider.HttpClientName)
            .AddStandardResilienceHandler()
            .Configure(ConfigureResilience);
        services.TryAddSingleton<IAccessTokenProvider, AccessTokenProvider>();

        services.AddHttpClient<IGraphQlClient, GraphQlClient>()
            .AddStandardResilienceHandler()
            .Configure(ConfigureResilience);

        // Community days in Europe/Vienna with the default 06:00 cut-off, unless the host registered its own.
        services.TryAddSingleton(_ => CommunityCalendar.Vienna());
        services.TryAddTransient<IEnergyDataSource, OctoMeshEnergyDataSource>();

        return services;
    }

    private static void ConfigureResilience(HttpStandardResilienceOptions resilience, IServiceProvider services)
    {
        var options = services.GetRequiredService<IOptions<OctoMeshOptions>>().Value;
        resilience.AttemptTimeout.Timeout = options.AttemptTimeout;
        resilience.TotalRequestTimeout.Timeout = options.TotalTimeout;
        resilience.Retry.MaxRetryAttempts = options.RetryAttempts;
        resilience.Retry.Delay = options.RetryDelay;
        resilience.CircuitBreaker.SamplingDuration = options.AttemptTimeout * 2;
    }
}
