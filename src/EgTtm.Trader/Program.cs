using System.Text.Json;
using EgTtm.Hosting;
using EgTtm.Trader;
using EgTtm.TradingPlatform;
using Microsoft.Extensions.Options;

// The trader service (docu/architecture.md "Target design: three services"): forecast → E_net →
// at most one position per delivery day on the trading platform → results. Sees community totals only.
var builder = WebApplication.CreateBuilder(args);

// Logs only to stdout: JSON lines (simple lines in Development).
builder.AddStdoutLogging();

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

// Forecast: simulated (decision #29), or AIT with the simulated forecast as fallback (decision #44).
builder.Services.AddOptions<AitForecastOptions>().Bind(builder.Configuration.GetSection(AitForecastOptions.SectionName)).ValidateOnStart();
builder.Services.AddSingleton<IValidateOptions<AitForecastOptions>, AitForecastOptionsValidation>();
builder.Services.AddHttpClient<AitForecastClient>((provider, http) =>
{
    var options = provider.GetRequiredService<IOptions<AitForecastOptions>>().Value;
    if (options.BaseUrl is { } url)
    {
        http.BaseAddress = url.AbsoluteUri.EndsWith('/') ? url : new Uri(url.AbsoluteUri + "/");
    }

    http.Timeout = options.RequestTimeout;
});
builder.Services.AddSingleton<SimulatedForecastSource>();
builder.Services.AddSingleton<AitForecastSource>();
builder.Services.AddSingleton<FallbackForecastSource>();
builder.Services.AddSingleton<IForecastSource>(provider =>
    provider.GetRequiredService<IOptions<TraderOptions>>().Value.Forecast == TraderOptions.ForecastAit
        ? provider.GetRequiredService<FallbackForecastSource>()
        : provider.GetRequiredService<SimulatedForecastSource>());
builder.Services.AddSingleton<TraderStore>();
builder.Services.AddSingleton<TraderService>();
builder.Services.AddHostedService<TraderScheduler>();
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase);

builder.Services.AddHealthChecks()
    .AddCheck<TraderStoreHealthCheck>("store", tags: [ServiceHosting.ReadyTag])
    .AddCheck<TradingPlatformHealthCheck>("trading-platform");
builder.Services.AddServiceTelemetry(builder.Configuration, "eg-ttm-trader");

var app = builder.Build();

app.MapOperationsEndpoints();
app.MapTraderApi();
return await app.RunServiceAsync("trader");
