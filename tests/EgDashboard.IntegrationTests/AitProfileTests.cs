using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using EgTtm.DataCache.Contracts;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;

namespace EgDashboard.IntegrationTests;

/// <summary>
/// The AIT route <c>/ait/v1/community/profile</c> (decision #45): with a token of <c>eg-ttm-ait</c>
/// AIT reads the community's 15-minute values per register; community totals only, every quarter hour
/// of every Vienna day, a period limit, one access log line per read (T40), and our own service keys
/// get 403 there.
/// </summary>
public sealed class AitProfileTests : IDisposable
{
    private readonly AitFactory _app = new();

    public void Dispose() => _app.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Profile(string from, string to) => $"{DataCacheApi.AitProfile}?from={from}&to={to}";

    private async Task<HttpResponseMessage> Get(string path, string? token = null, string? key = null, string? requestId = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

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

    private IReadOnlyList<FakeLogRecord> AccessLogs => _app.Logs.GetSnapshot().Where(r => r.Category == "EgTtm.DataCache.Access").ToList();

    [Fact]
    public async Task AIT_reads_the_community_quarter_hours_of_a_day_with_its_token()
    {
        var response = await Get(Profile("2026-11-02", "2026-11-02"), _app.OctoMesh.AccessToken(), requestId: "ait-read-1");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var profile = (await response.Content.ReadFromJsonAsync<AitProfileDto>(Ct))!;
        Assert.Equal(("eg-ttm", "Europe/Vienna", "kWh", 15), (profile.CommunityId, profile.TimeZone, profile.Unit, profile.IntervalMinutes));
        Assert.Equal(["1-1:1.9.0 G.01", "1-1:2.9.0 G.01", "1-1:2.9.0 G.03", "1-1:2.9.0 G.01T", "1-1:2.9.0 P.01T"], profile.Registers);

        var day = Assert.Single(profile.Days);
        Assert.Equal((new DateOnly(2026, 11, 2), true, 96, null), (day.Day, day.Final, day.Slots, day.Error));
        Assert.Equal(96, day.Intervals!.Count);
        Assert.Equal(new DateTimeOffset(2026, 11, 2, 0, 0, 0, TimeSpan.FromHours(1)), day.Intervals[0].Start);
        Assert.Equal(TimeSpan.FromHours(1), day.Intervals[0].Start.Offset);

        // the fake answers one quarter hour, 11:00 UTC = 12:00 Vienna
        var noon = Assert.Single(day.Intervals, i => i.Kwh.Values.Any(v => v is not null));
        Assert.Equal(new DateTimeOffset(2026, 11, 2, 12, 0, 0, TimeSpan.FromHours(1)), noon.Start);
        Assert.Equal(noon.Start.AddMinutes(15), noon.End);
        Assert.Equal(5.1m, noon.Kwh["1-1:1.9.0 G.01"]);
        Assert.Equal(18.973916m, noon.Kwh["1-1:2.9.0 G.01"]);
        Assert.Equal(5.1m, noon.Kwh["1-1:2.9.0 G.03"]);
        Assert.Null(noon.Kwh["1-1:2.9.0 G.01T"]);
        Assert.All(day.Intervals, i => Assert.Equal(profile.Registers, i.Kwh.Keys));
        Assert.Equal(1, day.ValueCounts!["1-1:1.9.0 G.01"]);
        Assert.Equal(0, day.ValueCounts["1-1:2.9.0 P.01T"]);

        var log = Assert.Single(AccessLogs, r => r.Message.Contains("ait-read-1", StringComparison.Ordinal));
        Assert.Equal(LogLevel.Information, log.Level);
        Assert.Contains("AIT read /ait/v1/community/profile 2026-11-02..2026-11-02", log.Message, StringComparison.Ordinal);
        Assert.Contains("caller ait", log.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("2026-10-25", 100, 2, 1)] // end of summer time
    [InlineData("2027-03-28", 92, 1, 2)]  // start of summer time
    public async Task Days_with_a_clock_change_have_all_their_quarter_hours_with_the_right_offset(string date, int slots, int firstOffset, int lastOffset)
    {
        var response = await Get(Profile(date, date), _app.OctoMesh.AccessToken());

        var day = Assert.Single((await response.Content.ReadFromJsonAsync<AitProfileDto>(Ct))!.Days);
        Assert.Equal(slots, day.Slots);
        Assert.Equal(slots, day.Intervals!.Count);
        Assert.Equal(TimeSpan.FromHours(firstOffset), day.Intervals[0].Start.Offset);
        Assert.Equal(TimeSpan.FromHours(lastOffset), day.Intervals[^1].End.Offset);
        Assert.Equal(TimeSpan.Zero, day.Intervals[^1].End.TimeOfDay);
    }

    [Fact]
    public async Task A_period_returns_every_day_in_order()
    {
        var response = await Get(Profile("2026-11-01", "2026-11-03"), _app.OctoMesh.AccessToken());

        var profile = (await response.Content.ReadFromJsonAsync<AitProfileDto>(Ct))!;
        Assert.Equal([new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 2), new DateOnly(2026, 11, 3)], profile.Days.Select(d => d.Day));
        Assert.Equal(3, _app.OctoMesh.Requests("DayProfile"));
    }

    [Theory]
    [InlineData("2026-10-02", "2026-11-02")] // 32 days
    [InlineData("2026-11-03", "2026-11-02")]
    [InlineData("02.11.2026", "2026-11-02")]
    [InlineData("2026-11-02", "")]
    public async Task Invalid_periods_get_400_without_reading_OctoMesh(string from, string to)
    {
        var response = await Get(Profile(from, to), _app.OctoMesh.AccessToken());

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(DataCacheApi.Errors.ValidationFailed, (await response.Content.ReadFromJsonAsync<ApiErrorDto>(Ct))!.Code);
        Assert.Equal(0, _app.OctoMesh.Requests("DayProfile"));
    }

    [Fact]
    public async Task The_largest_period_is_allowed()
    {
        var response = await Get(Profile("2026-10-03", "2026-11-02"), _app.OctoMesh.AccessToken());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(DataCacheApi.AitMaxProfileDays, (await response.Content.ReadFromJsonAsync<AitProfileDto>(Ct))!.Days.Count);
    }

    [Theory]
    [InlineData(DataCacheFactory.TraderKey, "trader")]
    [InlineData(DataCacheFactory.DashboardKey, "dashboard")]
    public async Task Our_own_services_may_not_use_the_AIT_route(string key, string caller)
    {
        var response = await Get(Profile("2026-11-02", "2026-11-02"), key: key, requestId: $"own-{caller}");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var log = Assert.Single(AccessLogs, r => r.Message.Contains($"own-{caller}", StringComparison.Ordinal));
        Assert.Contains($"caller {caller}", log.Message, StringComparison.Ordinal);
        Assert.Equal(0, _app.OctoMesh.Requests("DayProfile"));
    }

    [Fact]
    public async Task Without_a_token_the_route_is_401()
    {
        var response = await Get(Profile("2026-11-02", "2026-11-02"));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task No_per_meter_data_is_read_or_returned()
    {
        var response = await Get(Profile("2026-11-02", "2026-11-02"), _app.OctoMesh.AccessToken());
        var body = await response.Content.ReadAsStringAsync(Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(0, _app.OctoMesh.Requests("Consumers"));
        Assert.Equal(0, _app.OctoMesh.Requests("MeterValues"));
        Assert.DoesNotContain("AT00", body, StringComparison.Ordinal);
        Assert.DoesNotContain("rtId", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_day_OctoMesh_cannot_deliver_is_marked_without_internal_details()
    {
        var token = _app.OctoMesh.AccessToken();
        _app.OctoMesh.FailTokens();

        var response = await Get(Profile("2026-11-02", "2026-11-02"), token);
        var body = await response.Content.ReadAsStringAsync(Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var day = Assert.Single((await response.Content.ReadFromJsonAsync<AitProfileDto>(Ct))!.Days);
        Assert.Equal(("The data of this day cannot be read right now.", 96), (day.Error, day.Slots));
        Assert.Null(day.Intervals);
        Assert.Null(day.ValueCounts);
        Assert.DoesNotContain("503", body, StringComparison.Ordinal);
        Assert.DoesNotContain("connect", body, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class AitFactory : FakeOctoMeshFactory
    {
        public FakeLogCollector Logs { get; } = new();

        protected override IDictionary<string, string?> Settings
        {
            get
            {
                var settings = base.Settings;
                settings["InternalApi:Tokens:Issuer"] = OctoMesh.Issuer;
                settings["InternalApi:Tokens:Tenant"] = "eg-ttm";
                settings["InternalApi:Tokens:Clients:ait"] = "eg-ttm-ait";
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
