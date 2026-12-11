using EgDashboard.OctoMesh;
using EgTtm.DataCache;
using EgTtm.DataCache.Api;
using EgTtm.DataCache.Data;
using EgTtm.Hosting;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

// The data cache service (docu/architecture.md "Target design: three services"): the only reader of
// OctoMesh. Frozen, complete days are kept in SQLite; the dashboard and the trader read through the
// internal API v1 (/api/v1) with their own keys.
var builder = WebApplication.CreateBuilder(args);
builder.AddStdoutLogging();

// OctoMesh client for tenant/client from appsettings.json. The client secret comes from user-secrets
// (Development) or the environment variable OctoMesh__ClientSecret; without it the service does not start.
builder.Services.AddOctoMesh(builder.Configuration);

// Read-through layer (section "Data") and the internal API (section "InternalApi").
builder.Services.AddDataCache(builder.Configuration);
builder.Services.AddDataCacheApi(builder.Configuration);

// Readiness: only the local cache. OctoMesh is reported in /health but never takes the service out.
builder.Services.AddHealthChecks()
    .AddCheck<CacheHealthCheck>("cache", tags: [ServiceHosting.ReadyTag])
    .AddCheck<OctoMeshHealthCheck>("octomesh");
builder.Services.AddHostedService<StartupConfigurationLogger>();
builder.Services.AddServiceTelemetry(builder.Configuration, "eg-ttm-data-cache", DataCacheMetrics.MeterName);

var app = builder.Build();
app.MapOperationsEndpoints();
app.MapDataCacheApi();
return await app.RunServiceAsync("data cache");

namespace EgTtm.DataCache
{
    public sealed class CacheHealthCheck(IDayCache cache) : IHealthCheck
    {
        public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) =>
            await cache.IsUsableAsync(cancellationToken).ConfigureAwait(false)
                ? HealthCheckResult.Healthy("Day cache usable")
                : HealthCheckResult.Unhealthy("Day cache file cannot be opened");
    }

    public sealed class OctoMeshHealthCheck(OctoMeshStatus status) : IHealthCheck
    {
        public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) =>
            Task.FromResult(status.Reachable switch
            {
                null => HealthCheckResult.Healthy("No OctoMesh call yet"),
                true => HealthCheckResult.Healthy($"Last call {status.LastSuccess?.Operation} succeeded at {status.LastSuccess?.At:O}"),
                false => HealthCheckResult.Degraded($"Last call {status.LastFailure?.Operation} failed at {status.LastFailure?.At:O}: {status.LastFailure?.ErrorKind}"),
            });
    }

    /// <summary>Logs the effective configuration once the host has started (options validated), never the secret.</summary>
    public sealed partial class StartupConfigurationLogger(
        IOptions<OctoMeshOptions> octoMesh,
        IOptions<DataOptions> data,
        IOptions<InternalApiOptions> api,
        IOptions<OctoMeshTokenOptions> tokens,
        IDayCache cache,
        ILogger<StartupConfigurationLogger> logger) : IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken)
        {
            var octo = octoMesh.Value;
            var settings = data.Value;
            LogConfiguration(logger, octo.Tenant, octo.ClientId, octo.GraphQlUrl.ToString(), octo.TokenUrl.ToString(),
                settings.CacheEnabled, cache is SqliteDayCache sqlite ? sqlite.Path : "-",
                settings.CutOff.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture),
                string.Join(", ", api.Value.Callers.Keys.Order()),
                string.Join(", ", tokens.Value.ActiveClients.OrderBy(c => c.Key, StringComparer.Ordinal).Select(c => $"{c.Key}={c.Value}")),
                tokens.Value.Enabled ? tokens.Value.Issuer : "-");
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        [LoggerMessage(Level = LogLevel.Information,
            Message = "Data cache for tenant {Tenant} (client {ClientId}), GraphQL {GraphQlUrl}, token {TokenUrl}, cache enabled {CacheEnabled} at {CachePath}, cut-off {CutOff} Europe/Vienna, API callers [{Callers}], token callers [{TokenCallers}] from issuer {TokenIssuer}")]
        private static partial void LogConfiguration(ILogger logger, string tenant, string clientId, string graphQlUrl, string tokenUrl, bool cacheEnabled, string cachePath, string cutOff, string callers, string tokenCallers, string tokenIssuer);
    }
}
