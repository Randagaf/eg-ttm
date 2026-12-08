using EgDashboard.Web.Data;
using EgDashboard.Web.Trading;
using EgTtm.Hosting;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace EgDashboard.Web.Hosting;

/// <summary>Health checks and start-up log of the dashboard (logs, probes and metrics: <see cref="ServiceHosting"/>).</summary>
public static partial class HostingExtensions
{
    public const string ServiceName = "eg-ttm-dashboard";

    /// <summary>
    /// The dashboard keeps no data of its own, so readiness has no checks: an outage of the data cache
    /// shows as a banner on the pages, not as an unready pod. "/health" reports the last data cache call.
    /// </summary>
    public static IServiceCollection AddDashboardHealthChecks(this IServiceCollection services)
    {
        services.AddHealthChecks().AddCheck<DataCacheHealthCheck>("data-cache");
        services.AddHostedService<StartupConfigurationLogger>();
        return services;
    }
}

public sealed class DataCacheHealthCheck(DataCacheCallStatus status) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) =>
        Task.FromResult(status.Last switch
        {
            null => HealthCheckResult.Healthy("No data cache call yet"),
            { Ok: true } last => HealthCheckResult.Healthy($"Last call succeeded at {last.At:O}"),
            { } last => HealthCheckResult.Degraded($"Last call failed at {last.At:O}: {last.Problem}"),
        });
}

/// <summary>Logs the effective configuration once the host has started (options validated), never a key.</summary>
public sealed partial class StartupConfigurationLogger(
    IOptions<DataCacheClientOptions> dataCache,
    IOptions<TraderApiOptions> trader,
    IOptions<DashboardAuthenticationOptions> login,
    ILogger<StartupConfigurationLogger> logger) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        LogConfiguration(logger, dataCache.Value.BaseUrl?.ToString() ?? "-", trader.Value.BaseUrl?.ToString() ?? "(none)",
            dataCache.Value.Tenant, login.Value.Enabled);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    [LoggerMessage(Level = LogLevel.Information,
        Message = "Dashboard for tenant {Tenant}: data cache {DataCacheUrl}, trader {TraderUrl}, login enabled {LoginEnabled}")]
    private static partial void LogConfiguration(ILogger logger, string dataCacheUrl, string traderUrl, string tenant, bool loginEnabled);
}
