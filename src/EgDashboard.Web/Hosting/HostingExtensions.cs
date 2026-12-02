using System.Text.Json;
using EgDashboard.OctoMesh;
using EgDashboard.Web.Data;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging.Console;
using Microsoft.Extensions.Options;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace EgDashboard.Web.Hosting;

/// <summary>Logging, health checks and telemetry of the dashboard.</summary>
public static partial class HostingExtensions
{
    public const string ServiceName = "eg-ttm-dashboard";
    public const string ReadyTag = "ready";

    /// <summary>
    /// All logs go to stdout and nowhere else. <c>Logging:Format</c> = <c>json</c> (default, one JSON
    /// object per line for container log collectors) or <c>simple</c> (default in Development).
    /// </summary>
    public static WebApplicationBuilder AddStdoutLogging(this WebApplicationBuilder builder)
    {
        var format = builder.Configuration["Logging:Format"] ?? (builder.Environment.IsDevelopment() ? "simple" : "json");

        builder.Logging.ClearProviders();
        if (string.Equals(format, "simple", StringComparison.OrdinalIgnoreCase))
        {
            builder.Logging.AddSimpleConsole(o =>
            {
                o.SingleLine = true;
                o.UseUtcTimestamp = true;
                o.TimestampFormat = "yyyy-MM-dd'T'HH:mm:ss.fff'Z' ";
            });
        }
        else
        {
            builder.Logging.AddJsonConsole(o =>
            {
                o.UseUtcTimestamp = true;
                o.TimestampFormat = "yyyy-MM-dd'T'HH:mm:ss.fff'Z'";
                o.IncludeScopes = true;
            });
        }

        // Every level to stdout (the console logger could send errors to stderr).
        builder.Services.Configure<ConsoleLoggerOptions>(o => o.LogToStandardErrorThreshold = LogLevel.None);
        return builder;
    }

    /// <summary>
    /// Health checks: "cache" (tag ready) decides readiness; "octomesh" only reports the outcome of
    /// the last call and is not part of readiness, so an OctoMesh outage does not take the app down.
    /// </summary>
    public static IServiceCollection AddDashboardHealthChecks(this IServiceCollection services)
    {
        services.AddHealthChecks()
            .AddCheck<CacheHealthCheck>("cache", tags: [ReadyTag])
            .AddCheck<OctoMeshHealthCheck>("octomesh");
        services.AddHostedService<StartupConfigurationLogger>();
        return services;
    }

    /// <summary>
    /// OpenTelemetry metrics and traces. <c>/metrics</c> serves Prometheus text; OTLP export (e.g. to
    /// dash0) is switched on by setting <c>OTEL_EXPORTER_OTLP_ENDPOINT</c>.
    /// </summary>
    public static IServiceCollection AddDashboardTelemetry(this IServiceCollection services, IConfiguration configuration)
    {
        var otlp = !string.IsNullOrWhiteSpace(configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]);
        var telemetry = services.AddOpenTelemetry()
            .ConfigureResource(r => r.AddService(ServiceName))
            .WithMetrics(m =>
            {
                m.AddAspNetCoreInstrumentation()
                    .AddHttpClientInstrumentation()
                    .AddRuntimeInstrumentation()
                    .AddMeter(DashboardMetrics.MeterName)
                    .AddPrometheusExporter();
                if (otlp)
                {
                    m.AddOtlpExporter();
                }
            });

        if (otlp)
        {
            telemetry.WithTracing(t => t.AddAspNetCoreInstrumentation().AddHttpClientInstrumentation().AddOtlpExporter());
        }

        return services;
    }

    public static WebApplication MapOperationsEndpoints(this WebApplication app)
    {
        // Liveness: the process answers; no checks. Probes stay reachable without a login (AAA rule).
        app.MapHealthChecks("/healthz", new HealthCheckOptions { Predicate = _ => false, ResponseWriter = WriteJson })
            .AllowAnonymous();

        // Readiness: only what this instance needs to serve pages (the local cache).
        app.MapHealthChecks("/readyz", new HealthCheckOptions { Predicate = c => c.Tags.Contains(ReadyTag), ResponseWriter = WriteJson })
            .AllowAnonymous();

        // Everything, for people: includes the OctoMesh status of the last call. Like /metrics it
        // needs a login when the login is on (operational data is not public).
        app.MapHealthChecks("/health", new HealthCheckOptions { ResponseWriter = WriteJson });

        app.MapPrometheusScrapingEndpoint("/metrics");
        return app;
    }

    private static Task WriteJson(HttpContext context, HealthReport report)
    {
        context.Response.ContentType = "application/json; charset=utf-8";
        var body = new
        {
            status = report.Status.ToString(),
            durationMs = (long)report.TotalDuration.TotalMilliseconds,
            checks = report.Entries.ToDictionary(e => e.Key, e => new
            {
                status = e.Value.Status.ToString(),
                description = e.Value.Description,
            }),
        };
        return context.Response.WriteAsync(JsonSerializer.Serialize(body));
    }

}

/// <summary>Ready when the SQLite cache can be opened (or the cache is switched off).</summary>
public sealed class CacheHealthCheck(IDayCache cache) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) =>
        await cache.IsUsableAsync(cancellationToken).ConfigureAwait(false)
            ? HealthCheckResult.Healthy("Day cache usable")
            : HealthCheckResult.Unhealthy("Day cache file cannot be opened");
}

/// <summary>Reports the outcome of the last OctoMesh call; never calls OctoMesh itself.</summary>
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

/// <summary>
/// Logs the effective configuration once the host starts, i.e. after the options were validated
/// (never the client secret).
/// </summary>
public sealed partial class StartupConfigurationLogger(
    IOptions<OctoMeshOptions> octoMesh,
    IOptions<DashboardDataOptions> data,
    IDayCache cache,
    ILogger<StartupConfigurationLogger> logger) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        var octo = octoMesh.Value;
        var settings = data.Value;
        LogConfiguration(logger, octo.Tenant, octo.ClientId, octo.GraphQlUrl.ToString(), octo.TokenUrl.ToString(),
            settings.CacheEnabled, cache is SqliteDayCache sqlite ? sqlite.Path : "-",
            settings.CutOff.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture));
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    [LoggerMessage(Level = LogLevel.Information,
        Message = "Dashboard for tenant {Tenant} (client {ClientId}), GraphQL {GraphQlUrl}, token {TokenUrl}, cache enabled {CacheEnabled} at {CachePath}, cut-off {CutOff} Europe/Vienna")]
    private static partial void LogConfiguration(ILogger logger, string tenant, string clientId, string graphQlUrl, string tokenUrl, bool cacheEnabled, string cachePath, string cutOff);
}
