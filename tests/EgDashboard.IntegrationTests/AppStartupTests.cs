using System.Net;
using System.Net.Http.Json;
using EgDashboard.OctoMesh;
using EgTtm.DataCache.Contracts;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Options;

namespace EgDashboard.IntegrationTests;

public class DataCacheStartupTests(DataCacheFactory factory) : IClassFixture<DataCacheFactory>
{
    [Fact]
    public void OctoMesh_settings_come_from_configuration()
    {
        var options = factory.Services.GetRequiredService<IOptions<OctoMeshOptions>>().Value;

        Assert.Equal("eg-ttm", options.Tenant);
        Assert.Equal("eg-ttm-api", options.ClientId);
        Assert.Equal(DataCacheFactory.FakeSecret, options.ClientSecret);
        Assert.Equal("ec0000000000000000000a01", options.QuarterHourArchiveId);
    }

    [Fact]
    public void The_data_cache_does_not_start_without_client_secret_and_says_why()
    {
        var logs = new FakeLogCollector();
        using var noSecret = new DataCacheFactory().WithWebHostBuilder(b =>
        {
            b.ConfigureAppConfiguration((_, c) => c.AddInMemoryCollection(new Dictionary<string, string?> { ["OctoMesh:ClientSecret"] = "" }));
            b.ConfigureLogging(l => l.AddProvider(new FakeLoggerProvider(logs)));
        });

        Assert.ThrowsAny<Exception>(() => noSecret.CreateClient());

        var critical = Assert.Single(logs.GetSnapshot(), r => r.Level == LogLevel.Critical);
        Assert.Contains("Invalid configuration", critical.Message);
        Assert.Contains("ClientSecret", critical.Message);
    }
}

public class DashboardStartupTests(DashboardFactory factory) : IClassFixture<DashboardFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_status_page_shows_the_data_cache_state_without_the_secret()
    {
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/status", Ct);
        var html = await response.Content.ReadAsStringAsync(Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("eg-ttm-api", html);
        Assert.DoesNotContain(DataCacheFactory.FakeSecret, html);
        Assert.DoesNotContain(DataCacheFactory.DashboardKey, html);
    }

    [Fact]
    public void The_dashboard_has_no_octomesh_client_of_its_own()
    {
        Assert.Null(factory.Services.GetService<IGraphQlClient>());
        Assert.Null(factory.Services.GetService<IAccessTokenProvider>());
    }

    [Fact]
    public async Task The_dashboard_probes_do_not_depend_on_the_data_cache()
    {
        using var client = factory.CreateClient();

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/healthz", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/readyz", Ct)).StatusCode);
        Assert.Contains("data-cache", await client.GetStringAsync("/health", Ct));
    }

    [Fact]
    public void The_dashboard_does_not_start_without_the_data_cache_key()
    {
        var logs = new FakeLogCollector();
        using var noKey = new DashboardFactory().WithWebHostBuilder(b =>
        {
            b.ConfigureAppConfiguration((_, c) => c.AddInMemoryCollection(new Dictionary<string, string?> { ["DataCache:ApiKey"] = "" }));
            b.ConfigureLogging(l => l.AddProvider(new FakeLoggerProvider(logs)));
        });

        Assert.ThrowsAny<Exception>(() => noKey.CreateClient());

        Assert.Contains("DataCache:ApiKey", Assert.Single(logs.GetSnapshot(), r => r.Level == LogLevel.Critical).Message);
    }
}

/// <summary>The data cache API endpoints for the dashboard's status page.</summary>
public sealed class DataCacheStatusApiTests : IDisposable
{
    private readonly FakeOctoMeshFactory _app = new();

    public void Dispose() => _app.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private HttpRequestMessage Request(HttpMethod method, string path, string key)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.Add(DataCacheApi.ApiKeyHeader, key);
        return request;
    }

    [Fact]
    public async Task Status_and_cache_clearing_are_for_the_dashboard_only()
    {
        using var client = _app.CreateClient();
        using var day = Request(HttpMethod.Get, $"{DataCacheApi.DailyBalances}?from=2026-11-02&to=2026-11-02", DataCacheFactory.DashboardKey);
        (await client.SendAsync(day, Ct)).EnsureSuccessStatusCode(); // fills the cache with a frozen day

        using var status = Request(HttpMethod.Get, DataCacheApi.Status, DataCacheFactory.DashboardKey);
        var dto = await (await client.SendAsync(status, Ct)).Content.ReadFromJsonAsync<DataCacheStatusDto>(Ct);
        using var traderStatus = Request(HttpMethod.Get, DataCacheApi.Status, DataCacheFactory.TraderKey);
        using var traderClear = Request(HttpMethod.Post, DataCacheApi.ClearCache, DataCacheFactory.TraderKey);
        using var clear = Request(HttpMethod.Post, DataCacheApi.ClearCache, DataCacheFactory.DashboardKey);

        Assert.Equal((true, "eg-ttm", 1), (dto!.OctoMeshReachable, dto.Tenant, dto.Cache.Entries));
        Assert.Equal("06:00", dto.CutOff);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(traderStatus, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(traderClear, Ct)).StatusCode);
        Assert.Equal(1, (await (await client.SendAsync(clear, Ct)).Content.ReadFromJsonAsync<CacheClearedDto>(Ct))!.Removed);
    }
}
