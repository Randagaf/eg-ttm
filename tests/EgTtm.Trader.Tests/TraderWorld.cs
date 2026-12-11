using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using EgTtm.DataCache.Contracts;
using EgTtm.Trader.Contracts;
using EgTtm.TradingPlatform;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Time.Testing;

namespace EgTtm.Trader.Tests;

/// <summary>
/// The trader and the trading platform simulator in memory, wired to each other, with a stub of the
/// data cache API and one clock for both. "Now" is 02.12.2026 10:00 UTC (11:00 Vienna): the next
/// delivery day is 03.12., whose market closes at 02.12. 11:00 UTC; the simulated forecast for it
/// uses the actuals of 26.11.
/// </summary>
public sealed class TraderWorld : IDisposable
{
    public const string AdminKey = "world-admin-key";
    public const string TtmKey = "world-eg-ttm-key";
    public const string OtherKey = "world-eg-other-key";
    public const string DashboardKey = "world-dashboard-key-0123456789";
    public const string OperatorKey = "world-operator-key-0123456789";
    public static readonly Guid TtmId = Guid.Parse("3f6c1c8e-5b1f-4c37-a8b1-1c6d9b9d2a10");
    public static readonly DateOnly NextDay = new(2026, 12, 3);
    public static readonly DateOnly ForecastBase = new(2026, 11, 26);

    private readonly SimulatorApp _simulator;
    private readonly TraderApp _trader;

    /// <param name="traderSettings">Settings that replace the trader's defaults below (e.g. no trading platform).</param>
    public TraderWorld(IReadOnlyDictionary<string, string?>? traderSettings = null)
    {
        _simulator = new SimulatorApp(Clock);
        Ait = new FakeAit(this);
        _trader = new TraderApp(this, traderSettings);
        // The simulator creates its markets when it starts: start it at "now", before a test moves the clock.
        _simulator.Services.GetRequiredService<TradingPlatformSimulator.Platform>();
    }

    public FakeTimeProvider Clock { get; } = new(new DateTimeOffset(2026, 12, 2, 10, 0, 0, TimeSpan.Zero));

    public FakeLogCollector TraderLogs { get; } = new();

    /// <summary>The AIT forecast service the trader talks to with <see cref="AitSettings"/>.</summary>
    public FakeAit Ait { get; }

    /// <summary>Trader settings for the AIT forecast with the given fallback (fast polling).</summary>
    public static Dictionary<string, string?> AitSettings(string fallback = "None") => new()
    {
        ["Trader:Forecast"] = "Ait",
        ["Ait:BaseUrl"] = FakeAit.BaseUrl,
        ["Ait:ApiKey"] = FakeAit.ApiKey,
        ["Ait:PollInterval"] = "00:00:00.010",
        ["Ait:PollTimeout"] = "00:00:00.150",
        ["Ait:Fallback"] = fallback,
    };

    /// <summary>Actuals the data cache stub answers per day (production, consumption); missing day = error.</summary>
    public Dictionary<DateOnly, (decimal Production, decimal Consumption)> Actuals { get; } = [];

    /// <summary>When set, the data cache API answers with this HTTP status.</summary>
    public HttpStatusCode? DataCacheFailure { get; set; }

    /// <summary>Lose the answer of the next n position submissions (the platform got them, we did not hear back).</summary>
    public int LoseNextSubmissionAnswers { get; set; }

    public List<string> SentIdempotencyKeys { get; } = [];

    public TraderService Trader => _trader.Services.GetRequiredService<TraderService>();

    public void Forecast(decimal production, decimal consumption) => Actuals[ForecastBase] = (production, consumption);

    public void Advance(TimeSpan by) => Clock.Advance(by);

    public Task<RunResultDto> Run(DateOnly? day = null) => Trader.RunAsync(day ?? NextDay, plan: true, TestContext.Current.CancellationToken);

    public DeliveryDayDto Day(DateOnly? day = null) => Trader.Describe(day ?? NextDay)!;

    /// <summary>Raw call to the simulator (admin or a community).</summary>
    public async Task<JsonNode?> Platform(string method, string path, string key, object? body = null)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        request.Headers.Add("X-API-Key", key);
        if (method == "POST" && path == "/positions")
        {
            request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("D"));
        }

        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        using var response = await _simulator.CreateClient().SendAsync(request, TestContext.Current.CancellationToken);
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        return text.Length == 0 ? null : JsonNode.Parse(text);
    }

    /// <summary>Our positions on the platform for a delivery day (as the admin sees them).</summary>
    public async Task<List<JsonNode>> PositionsOnPlatform(DateOnly? day = null, string? status = null) =>
        (await Platform("GET", $"/positions?deliveryDate={(day ?? NextDay):yyyy-MM-dd}&energyCommunityId={TtmId}{(status is null ? "" : "&status=" + status)}", AdminKey))!
            .AsArray().Select(n => n!).ToList();

    public HttpClient TraderApi() => _trader.CreateClient();

    public void Dispose()
    {
        _trader.Dispose();
        _simulator.Dispose();
    }

    private sealed class SimulatorApp(FakeTimeProvider clock) : WebApplicationFactory<TradingPlatformSimulator.Platform>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Testing");
            builder.ConfigureAppConfiguration((_, c) => c.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Simulator:Admin:Email"] = "admin@world.test",
                ["Simulator:Admin:ApiKey"] = AdminKey,
                ["Simulator:Communities:0:Id"] = TtmId.ToString(),
                ["Simulator:Communities:0:Email"] = "eg-ttm@world.test",
                ["Simulator:Communities:0:CommunityCode"] = "eg-ttm",
                ["Simulator:Communities:0:Name"] = "EG TTM",
                ["Simulator:Communities:0:Status"] = "ACTIVE",
                ["Simulator:Communities:0:ApiKey"] = TtmKey,
                ["Simulator:Communities:1:Id"] = "5a2d9e71-8c4b-4f1e-9b3a-7e6f2c1d0b21",
                ["Simulator:Communities:1:Email"] = "eg-other@world.test",
                ["Simulator:Communities:1:CommunityCode"] = "eg-other",
                ["Simulator:Communities:1:Name"] = "Other",
                ["Simulator:Communities:1:Status"] = "ACTIVE",
                ["Simulator:Communities:1:ApiKey"] = OtherKey,
            }));
            builder.ConfigureTestServices(s => s.AddKeyedSingleton<TimeProvider>(TradingPlatformSimulator.Platform.ClockKey, clock));
        }

        public HttpMessageHandler Handler() => Server.CreateHandler();
    }

    private sealed class TraderApp(TraderWorld world, IReadOnlyDictionary<string, string?>? overrides) : WebApplicationFactory<TraderService>
    {
        private readonly string _store = Path.Combine(Path.GetTempPath(), "eg-ttm-trader-tests", Guid.NewGuid().ToString("N"), "trader.db");

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Testing");
            builder.ConfigureAppConfiguration((_, c) => c.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Trader:StorePath"] = _store,
                ["Trader:SchedulerEnabled"] = "false",
                ["Trader:Callers:dashboard"] = DashboardKey,
                ["Trader:Callers:operator"] = OperatorKey,
                ["DataCache:BaseUrl"] = "http://data-cache.test",
                ["DataCache:ApiKey"] = "trader-key-for-the-data-cache-0123",
                ["TradingPlatform:Enabled"] = "true",
                ["TradingPlatform:BaseUrl"] = "http://localhost",
                ["TradingPlatform:ApiKey"] = TtmKey,
            }).AddInMemoryCollection(overrides ?? new Dictionary<string, string?>()));
            builder.ConfigureLogging(l => l.AddProvider(new FakeLoggerProvider(world.TraderLogs)));
            builder.ConfigureTestServices(services =>
            {
                services.AddKeyedSingleton<TimeProvider>(TraderClock.Key, world.Clock);
                services.AddHttpClient<ITradingPlatformClient, TradingPlatformClient>()
                    .ConfigurePrimaryHttpMessageHandler(() => new LosingHandler(world) { InnerHandler = world._simulator.Handler() });
                services.AddHttpClient<DataCacheClient>().ConfigurePrimaryHttpMessageHandler(() => new DataCacheStub(world));
                services.AddHttpClient<AitForecastClient>().ConfigurePrimaryHttpMessageHandler(world.Ait.Handler);
            });
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        }
    }

    /// <summary>Forwards to the simulator; can drop the answer of a position submission after the platform processed it.</summary>
    private sealed class LosingHandler(TraderWorld world) : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var submission = request.Method == HttpMethod.Post && request.RequestUri!.AbsolutePath == "/positions";
            if (submission && request.Headers.TryGetValues("Idempotency-Key", out var keys))
            {
                world.SentIdempotencyKeys.Add(keys.Single());
            }

            var response = await base.SendAsync(request, cancellationToken);
            if (submission && world.LoseNextSubmissionAnswers > 0)
            {
                world.LoseNextSubmissionAnswers--;
                response.Dispose();
                throw new HttpRequestException("connection reset (simulated)");
            }

            return response;
        }
    }

    /// <summary>The data cache API v1 for the trader: daily balances from <see cref="Actuals"/>.</summary>
    private sealed class DataCacheStub(TraderWorld world) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (world.DataCacheFailure is { } status)
            {
                return Task.FromResult(new HttpResponseMessage(status) { Content = JsonContent.Create(new EgTtm.DataCache.Contracts.ApiErrorDto("UPSTREAM_ERROR", "OctoMesh: Unavailable.", "stub")) });
            }

            Assert.Equal("trader-key-for-the-data-cache-0123", request.Headers.GetValues(DataCacheApi.ApiKeyHeader).Single());
            var query = System.Web.HttpUtility.ParseQueryString(request.RequestUri!.Query);
            var day = DateOnly.Parse(query["from"]!, System.Globalization.CultureInfo.InvariantCulture);
            var result = world.Actuals.TryGetValue(day, out var a)
                ? new DayResultDto<DailyBalanceDto>(day, Balance(day, a.Production, a.Consumption), new SourceDto("Cache", world.Clock.GetUtcNow()), null)
                : new DayResultDto<DailyBalanceDto>(day, null, null, "OctoMesh: Unavailable.");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new DayRangeDto<DailyBalanceDto>(day, day, "Europe/Vienna", [result])),
            });
        }

        private static DailyBalanceDto Balance(DateOnly day, decimal production, decimal consumption) =>
            new(day, 96, true, true, consumption, production, 0m, production, production, consumption, production - consumption, null, null,
                new AllocationCheckDto(true, true, 0m, 0m), []);
    }
}
