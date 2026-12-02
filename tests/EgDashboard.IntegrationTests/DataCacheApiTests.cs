using System.Net;
using System.Net.Http.Json;
using EgTtm.DataCache.Contracts;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;

namespace EgDashboard.IntegrationTests;

/// <summary>
/// The data cache's internal API v1 in the real app against the fake OctoMesh. Covers the caller
/// matrix (aggregates for trader and dashboard, per-meter data only for the dashboard) and the
/// mandatory security test: foreign or unknown access is rejected and logged.
/// </summary>
public sealed class DataCacheApiTests : IDisposable
{
    private const string DashboardKey = "dashboard-key-0123456789abcdef";
    private const string TraderKey = "trader-key-0123456789abcdefgh";

    private readonly ApiFactory _app = new();

    public void Dispose() => _app.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<HttpResponseMessage> Get(string path, string? key, string? requestId = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (key is not null)
        {
            request.Headers.Add(DataCacheApi.ApiKeyHeader, key);
        }

        if (requestId is not null)
        {
            request.Headers.Add(DataCacheApi.RequestIdHeader, requestId);
        }

        return await _app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false }).SendAsync(request, Ct);
    }

    [Theory]
    [InlineData(TraderKey)]
    [InlineData(DashboardKey)]
    public async Task Community_totals_are_served_to_trader_and_dashboard(string key)
    {
        var response = await Get($"{DataCacheApi.DailyBalances}?from=2026-11-02&to=2026-11-02", key);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var range = await response.Content.ReadFromJsonAsync<DayRangeDto<DailyBalanceDto>>(Ct);
        var day = Assert.Single(range!.Days);
        Assert.Equal("Europe/Vienna", range.TimeZone);
        Assert.Equal(497.873857m, day.Data!.ConsumptionKwh);
        Assert.Equal(450.396546m, day.Data.ProductionKwh);
        Assert.True(day.Data.Frozen);
        Assert.Equal("Live", day.Source!.Origin);
    }

    [Fact]
    public async Task The_day_profile_has_every_quarter_hour()
    {
        var response = await Get($"{DataCacheApi.DayProfile}?date=2026-11-02", TraderKey);

        var profile = await response.Content.ReadFromJsonAsync<DayProfileDto>(Ct);
        Assert.Equal(96, profile!.Slots.Count);
    }

    [Fact]
    public async Task Per_meter_data_is_only_for_the_dashboard_and_a_trader_attempt_is_logged()
    {
        var dashboard = await Get(DataCacheApi.MeteringPoints, DashboardKey);
        var trader = await Get(DataCacheApi.MeteringPoints, TraderKey, requestId: "trader-req-1");
        var traderValues = await Get(DataCacheApi.MeteringPointValues.Replace("{rtId}", "x") + "?date=2026-11-02", TraderKey);
        var traderQuality = await Get($"{DataCacheApi.Quality}?from=2026-11-02&to=2026-11-02", TraderKey);

        Assert.Equal(HttpStatusCode.OK, dashboard.StatusCode);
        Assert.NotEmpty((await dashboard.Content.ReadFromJsonAsync<List<MeteringPointDto>>(Ct))!);
        Assert.Equal(HttpStatusCode.Forbidden, trader.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, traderValues.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, traderQuality.StatusCode);
        var error = await trader.Content.ReadFromJsonAsync<ApiErrorDto>(Ct);
        Assert.Equal((DataCacheApi.Errors.Forbidden, "trader-req-1"), (error!.Code, error.RequestId));
        var log = Assert.Single(_app.Logs.GetSnapshot(), r => r.Category == "EgDashboard.Web.Api.Access" && r.Message.Contains("trader-req-1", StringComparison.Ordinal));
        Assert.Equal(LogLevel.Warning, log.Level);
        Assert.Contains("caller trader", log.Message, StringComparison.Ordinal);
        Assert.Contains("/api/v1/metering-points", log.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("not-a-known-key-0123456789")]
    public async Task Missing_or_unknown_keys_get_401_and_are_logged_without_the_key(string? key)
    {
        var response = await Get($"{DataCacheApi.DailyBalances}?from=2026-11-02&to=2026-11-02", key);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(DataCacheApi.Errors.Unauthorized, (await response.Content.ReadFromJsonAsync<ApiErrorDto>(Ct))!.Code);
        Assert.Contains(_app.Logs.GetSnapshot(), r => r.Category == "EgDashboard.Web.Api.Access" && r.Message.Contains("401", StringComparison.Ordinal));
        Assert.All(_app.Logs.GetSnapshot(), r => Assert.DoesNotContain("not-a-known-key", r.Message, StringComparison.Ordinal));
        Assert.Equal(0, _app.OctoMesh.Requests("DaySums"));
    }

    [Theory]
    [InlineData("/community/daily-balances?from=02.11.2026&to=2026-11-02")]
    [InlineData("/community/daily-balances?from=2026-11-02")]
    [InlineData("/community/daily-balances?from=2026-01-01&to=2026-11-02")] // more than MaxRangeDays
    [InlineData("/community/daily-balances?from=2026-11-03&to=2026-11-02")]
    [InlineData("/community/day-profile?date=yesterday")]
    public async Task Invalid_parameters_get_400(string pathAndQuery)
    {
        var response = await Get("/api/v1" + pathAndQuery, DashboardKey);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(DataCacheApi.Errors.ValidationFailed, (await response.Content.ReadFromJsonAsync<ApiErrorDto>(Ct))!.Code);
    }

    [Fact]
    public async Task An_unknown_metering_point_gets_404()
    {
        var response = await Get(DataCacheApi.MeteringPointValues.Replace("{rtId}", "nope") + "?date=2026-11-02", DashboardKey);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task The_request_id_is_passed_through()
    {
        var response = await Get($"{DataCacheApi.DayProfile}?date=2026-11-02", TraderKey, requestId: "abc-123");

        Assert.Equal("abc-123", response.Headers.GetValues(DataCacheApi.RequestIdHeader).Single());
    }

    [Fact]
    public async Task An_octomesh_outage_is_502_with_a_request_id()
    {
        _app.OctoMesh.FailTokens();

        var response = await Get($"{DataCacheApi.DayProfile}?date=2026-11-02", TraderKey);

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.Equal(DataCacheApi.Errors.UpstreamError, (await response.Content.ReadFromJsonAsync<ApiErrorDto>(Ct))!.Code);
    }

    private sealed class ApiFactory : FakeOctoMeshFactory
    {
        public FakeLogCollector Logs { get; } = new();

        protected override IDictionary<string, string?> Settings
        {
            get
            {
                var settings = base.Settings;
                settings["InternalApi:Callers:dashboard"] = DashboardKey;
                settings["InternalApi:Callers:trader"] = TraderKey;
                return settings;
            }
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureLogging(l => l.AddProvider(new FakeLoggerProvider(Logs)));
        }
    }
}

/// <summary>With the OIDC login on, the internal API still uses its keys and never redirects to a login.</summary>
public sealed class DataCacheApiWithLoginTests(LoginEnabledFactory factory) : IClassFixture<LoginEnabledFactory>
{
    [Fact]
    public async Task The_api_is_not_behind_the_user_login()
    {
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        var response = await client.GetAsync($"{DataCacheApi.DailyBalances}?from=2026-11-02&to=2026-11-02", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode); // its own 401, not a redirect to OctoMesh Identity
    }
}

public sealed class InternalApiOptionsTests
{
    [Theory]
    [InlineData("trader", "short")]                          // key too short
    [InlineData("billing", "a-key-that-is-long-enough-123")]  // unknown caller
    public void Weak_or_unknown_caller_configuration_stops_the_start(string caller, string key)
    {
        using var app = new DashboardFactory().WithWebHostBuilder(b =>
            b.ConfigureAppConfiguration((_, c) => c.AddInMemoryCollection(new Dictionary<string, string?> { [$"InternalApi:Callers:{caller}"] = key })));

        Assert.ThrowsAny<Exception>(() => app.CreateClient());
    }
}
