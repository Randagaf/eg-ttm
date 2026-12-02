using System.Net;
using System.Text.Json;
using EgDashboard.OctoMesh;
using EgTtm.DataCache.Data;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Console;
using Microsoft.Extensions.Options;

namespace EgDashboard.IntegrationTests;

public sealed class OperationsEndpointTests : IDisposable
{
    private readonly DataCacheFactory _app = new();

    public void Dispose() => _app.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<(HttpStatusCode Status, JsonElement Body)> GetJson(HttpClient client, string path)
    {
        var response = await client.GetAsync(path, Ct);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        return (response.StatusCode, json.RootElement.Clone());
    }

    [Fact]
    public async Task Liveness_answers_without_running_checks()
    {
        var (status, body) = await GetJson(_app.CreateClient(), "/healthz");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("Healthy", body.GetProperty("status").GetString());
        Assert.Empty(body.GetProperty("checks").EnumerateObject());
    }

    [Fact]
    public async Task Readiness_checks_only_the_cache_and_ignores_octomesh()
    {
        // OctoMesh points to a closed port in DataCacheFactory: a failing call must not affect readiness.
        using (var scope = _app.Services.CreateScope())
        {
            var service = scope.ServiceProvider.GetRequiredService<EnergyDataService>();
            await Assert.ThrowsAsync<OctoMeshException>(() => service.GetDailyBalanceAsync(new DateOnly(2026, 11, 15), Ct));
        }

        var (status, body) = await GetJson(_app.CreateClient(), "/readyz");

        Assert.Equal(HttpStatusCode.OK, status);
        var check = Assert.Single(body.GetProperty("checks").EnumerateObject());
        Assert.Equal("cache", check.Name);
    }

    [Fact]
    public async Task Readiness_fails_when_the_cache_file_cannot_be_used()
    {
        Directory.CreateDirectory(_app.TempRoot);
        var blocker = Path.Combine(_app.TempRoot, "not-a-directory");
        await File.WriteAllTextAsync(blocker, "x", Ct);
        using var broken = _app.WithWebHostBuilder(b => b.ConfigureAppConfiguration((_, c) =>
            c.AddInMemoryCollection(new Dictionary<string, string?> { ["Data:CachePath"] = Path.Combine(blocker, "cache.db") })));

        var (status, body) = await GetJson(broken.CreateClient(), "/readyz");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, status);
        Assert.Equal("Unhealthy", body.GetProperty("checks").GetProperty("cache").GetProperty("status").GetString());
    }

    [Fact]
    public async Task Detailed_health_reports_an_octomesh_failure_as_degraded()
    {
        var client = _app.CreateClient();
        var (_, before) = await GetJson(client, "/health");
        Assert.Equal("Healthy", before.GetProperty("checks").GetProperty("octomesh").GetProperty("status").GetString());

        using (var scope = _app.Services.CreateScope())
        {
            var service = scope.ServiceProvider.GetRequiredService<EnergyDataService>();
            await Assert.ThrowsAsync<OctoMeshException>(() => service.GetMeteringPointsAsync(Ct));
        }

        var (status, after) = await GetJson(client, "/health");
        Assert.Equal(HttpStatusCode.OK, status); // Degraded still answers 200
        var octomesh = after.GetProperty("checks").GetProperty("octomesh");
        Assert.Equal("Degraded", octomesh.GetProperty("status").GetString());
        Assert.Contains("Unreachable", octomesh.GetProperty("description").GetString());
        Assert.Equal("Degraded", after.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Metrics_endpoint_serves_prometheus_text_with_data_cache_counters()
    {
        using (var scope = _app.Services.CreateScope())
        {
            var service = scope.ServiceProvider.GetRequiredService<EnergyDataService>();
            await Assert.ThrowsAsync<OctoMeshException>(() => service.GetMeteringPointsAsync(Ct));
        }

        var response = await _app.CreateClient().GetAsync("/metrics", Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("eg_ttm_data_cache_octomesh_calls", text);
        Assert.Contains("outcome=\"error\"", text);
        Assert.Contains("service_name=\"eg-ttm-data-cache\"", text);
    }

    [Fact]
    public void Only_the_console_logger_is_registered_and_it_writes_json_to_stdout()
    {
        var providers = _app.Services.GetServices<ILoggerProvider>().ToList();
        var console = _app.Services.GetRequiredService<IOptionsMonitor<ConsoleLoggerOptions>>().CurrentValue;

        Assert.All(providers, p => Assert.IsType<ConsoleLoggerProvider>(p));
        Assert.Equal(ConsoleFormatterNames.Json, console.FormatterName);
        Assert.Equal(LogLevel.None, console.LogToStandardErrorThreshold);
    }
}
