using System.Text.Json;
using EgTtm.Trader;
using EgTtm.TradingPlatform;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging.Console;
using Microsoft.Extensions.Options;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

// The trader service (docu/architecture.md "Target design: three services"): forecast → E_net →
// at most one position per delivery day on the trading platform → results. Sees community totals only.
var builder = WebApplication.CreateBuilder(args);

// Logs only to stdout: JSON lines (simple lines in Development).
builder.Logging.ClearProviders();
if (string.Equals(builder.Configuration["Logging:Format"] ?? (builder.Environment.IsDevelopment() ? "simple" : "json"), "simple", StringComparison.OrdinalIgnoreCase))
{
    builder.Logging.AddSimpleConsole(o => { o.SingleLine = true; o.UseUtcTimestamp = true; o.TimestampFormat = "yyyy-MM-dd'T'HH:mm:ss.fff'Z' "; });
}
else
{
    builder.Logging.AddJsonConsole(o => { o.UseUtcTimestamp = true; o.TimestampFormat = "yyyy-MM-dd'T'HH:mm:ss.fff'Z'"; o.IncludeScopes = true; });
}

builder.Services.Configure<ConsoleLoggerOptions>(o => o.LogToStandardErrorThreshold = LogLevel.None);

builder.Services.AddOptions<TraderOptions>().Bind(builder.Configuration.GetSection(TraderOptions.SectionName)).ValidateDataAnnotations().ValidateOnStart();
builder.Services.AddOptions<DataCacheOptions>().Bind(builder.Configuration.GetSection(DataCacheOptions.SectionName)).ValidateDataAnnotations().ValidateOnStart();
builder.Services.AddKeyedSingleton(TraderClock.Key, TimeProvider.System);

// Trading platform client (contract draft 0.3.1): base URL and API key from configuration/Secret.
builder.Services.AddTradingPlatform(builder.Configuration);

// Data cache API v1 with the trader's own key (community totals only).
builder.Services.AddHttpClient<DataCacheClient>((provider, http) =>
{
    var options = provider.GetRequiredService<IOptions<DataCacheOptions>>().Value;
    http.BaseAddress = options.BaseUrl;
    http.Timeout = options.RequestTimeout;
});

builder.Services.AddSingleton<IForecastSource, SimulatedForecastSource>();
builder.Services.AddSingleton<TraderStore>();
builder.Services.AddSingleton<TraderService>();
builder.Services.AddHostedService<TraderScheduler>();
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase);

builder.Services.AddHealthChecks().AddCheck<TraderStoreHealthCheck>("store", tags: ["ready"]);
var otlp = !string.IsNullOrWhiteSpace(builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]);
var telemetry = builder.Services.AddOpenTelemetry()
    .ConfigureResource(r => r.AddService("eg-ttm-trader"))
    .WithMetrics(m =>
    {
        m.AddAspNetCoreInstrumentation().AddHttpClientInstrumentation().AddRuntimeInstrumentation().AddPrometheusExporter();
        if (otlp)
        {
            m.AddOtlpExporter();
        }
    });
if (otlp)
{
    telemetry.WithTracing(t => t.AddAspNetCoreInstrumentation().AddHttpClientInstrumentation().AddOtlpExporter());
}

var app = builder.Build();

app.MapHealthChecks("/healthz", new HealthCheckOptions { Predicate = _ => false });
app.MapHealthChecks("/readyz", new HealthCheckOptions { Predicate = c => c.Tags.Contains("ready") });
app.MapPrometheusScrapingEndpoint("/metrics");
app.MapTraderApi();

try
{
    await app.RunAsync();
    return 0;
}
catch (Exception ex) when (ValidationFailures(ex) is { Count: > 0 } failures)
{
    app.Logger.LogCritical("Invalid configuration, the trader does not start: {Failures}", string.Join("; ", failures));
    await app.DisposeAsync();
    return 1;
}

static List<string> ValidationFailures(Exception ex) => ex switch
{
    OptionsValidationException validation => [.. validation.Failures],
    AggregateException aggregate => [.. aggregate.Flatten().InnerExceptions.OfType<OptionsValidationException>().SelectMany(v => v.Failures).Distinct()],
    _ => [],
};
