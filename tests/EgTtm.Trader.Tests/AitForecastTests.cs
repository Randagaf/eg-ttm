using System.Net;
using EgTtm.Trader.Contracts;

namespace EgTtm.Trader.Tests;

/// <summary>
/// The trader with the AIT forecast (contract v1.0, roadmap WP-33, decision #44) against
/// <see cref="FakeAit"/> and the trading platform simulator: AIT's netKwh decides the position, the
/// job is idempotent per delivery day, a DONE result is kept, every other outcome is traceable and
/// leads to the defined fallback (simulated forecast) or, without fallback, to no position
/// (mandatory scenario "analytics outage"). Every request and answer follows the AIT contract.
/// </summary>
public sealed class AitForecastTests
{
    [Fact]
    public async Task Ait_net_decides_the_position_and_the_forecast_is_stored_with_model_and_quality()
    {
        using var world = new TraderWorld(TraderWorld.AitSettings());
        world.Ait.ConsumptionKwh = 400m;
        world.Ait.ProductionKwh = 500m;
        world.Ait.NetKwh = 80m; // contributed production − consumption, not 500 − 400

        await world.Run();

        var day = world.Day();
        Assert.Equal((TraderStatus.Submitted, "OFFER", 80m), (day.Status, day.PositionType, day.QuantityKwh));
        var f = day.Forecast!;
        Assert.Equal(("AIT", "baseline-dow-1.0.0", 80m), (f.Source, f.Version, f.NetKwh));
        Assert.Equal((500m, 400m), (f.ProductionKwh, f.ConsumptionKwh));
        Assert.Equal(TraderWorld.NextDay.AddDays(-2), f.BasedOn); // dataUntil
        Assert.Null(f.FallbackReason);
        Assert.Equal(world.Ait.Jobs.Keys.Single(), f.Ait!.RequestId);
        Assert.Equal((28.4m, 56, 40m, 120m, 0.8m, "open-meteo", false),
            (f.Ait.BacktestMaeNetKwh, f.Ait.BacktestDays, f.Ait.NetKwhLower, f.Ait.NetKwhUpper, f.Ait.UncertaintyLevel, f.Ait.WeatherSource, f.Ait.WeatherFallback));
        Assert.Single(await world.PositionsOnPlatform());
        Assert.Empty(world.Ait.Violations);
    }

    [Fact]
    public async Task A_negative_ait_net_is_one_demand_even_with_more_production_than_consumption()
    {
        using var world = new TraderWorld(TraderWorld.AitSettings());
        world.Ait.ConsumptionKwh = 200m;
        world.Ait.ProductionKwh = 300m;
        world.Ait.NetKwh = -20m;

        await world.Run();

        var day = world.Day();
        Assert.Equal(("DEMAND", 20m), (day.PositionType, day.QuantityKwh));
        Assert.Single(await world.PositionsOnPlatform());
        Assert.Empty(world.Ait.Violations);
    }

    [Fact]
    public async Task A_zero_ait_net_sends_nothing()
    {
        using var world = new TraderWorld(TraderWorld.AitSettings());
        world.Ait.NetKwh = 0.0004m;

        await world.Run();

        Assert.Equal(TraderStatus.ZeroPosition, world.Day().Status);
        Assert.Empty(await world.PositionsOnPlatform());
    }

    [Fact]
    public async Task A_pending_job_falls_back_and_the_next_run_corrects_the_position_with_the_same_request()
    {
        using var world = new TraderWorld(TraderWorld.AitSettings(fallback: "Simulated"));
        world.Forecast(production: 600m, consumption: 400m); // simulated: +200
        world.Ait.PendingPolls = 10_000;

        await world.Run();

        var first = world.Day();
        Assert.Equal(("SIMULATED", "OFFER", 200m), (first.Forecast!.Source, first.PositionType, first.QuantityKwh));
        Assert.Contains("still pending", first.Forecast.FallbackReason, StringComparison.Ordinal);

        world.Ait.Jobs.Values.Single().PendingPolls = 0;
        world.Advance(TimeSpan.FromMinutes(15));
        await world.Run();

        var second = world.Day();
        Assert.Equal(("AIT", "OFFER", 80m), (second.Forecast!.Source, second.PositionType, second.QuantityKwh));
        Assert.Single(world.Ait.Jobs); // the second POST found the same job (idempotent)
        Assert.Equal(2, world.Ait.Posts);
        var position = Assert.Single(await world.PositionsOnPlatform()); // corrected with PUT, not a second one
        Assert.Equal(80m, position["quantityKwh"]!.GetValue<decimal>());
        Assert.Empty(world.Ait.Violations);
    }

    [Fact]
    public async Task A_failed_job_is_traceable_and_the_next_run_starts_a_new_job()
    {
        using var world = new TraderWorld(TraderWorld.AitSettings());
        world.Ait.FailJobs = true;

        await world.Run();

        var failed = world.Day();
        Assert.Equal(TraderStatus.ForecastUnavailable, failed.Status);
        Assert.Contains("AIT forecast failed: Zu wenig Historie", failed.StatusReason, StringComparison.Ordinal);
        Assert.Empty(await world.PositionsOnPlatform());

        world.Ait.FailJobs = false;
        world.Advance(TimeSpan.FromMinutes(15));
        await world.Run();

        Assert.Equal(2, world.Ait.Jobs.Count);
        Assert.Equal((TraderStatus.Submitted, "AIT"), (world.Day().Status, world.Day().Forecast!.Source));
        Assert.Empty(world.Ait.Violations);
    }

    public static TheoryData<string, string> Outages => new()
    {
        { "down", "AIT forecast service not reachable" },
        { "503", "AIT forecast service answered HTTP 503" },
        { "wrong-key", "AIT refused our API key (HTTP 401)" },
        { "foreign-community", "AIT refused our API key (HTTP 403)" },
        { "unknown-community", "AIT does not know community eg-ttm yet" },
        { "out-of-range", "AIT cannot forecast 2026-12-03 (HTTP 422)" },
        { "net-above-production", "AIT forecast refused: netKwh 900" },
        { "data-too-recent", "AIT forecast refused: dataUntil 2026-12-02 is later than D−2" },
    };

    private static TraderWorld Outage(string kind, string fallback)
    {
        var settings = TraderWorld.AitSettings(fallback);
        if (kind == "wrong-key")
        {
            settings["Ait:ApiKey"] = "a-key-ait-does-not-know-0123";
        }
        else if (kind == "foreign-community")
        {
            settings["Ait:CommunityId"] = "eg-other";
        }

        var world = new TraderWorld(settings);
        switch (kind)
        {
            case "down": world.Ait.Down = true; break;
            case "503": world.Ait.Status = HttpStatusCode.ServiceUnavailable; break;
            case "unknown-community": world.Ait.KnowsCommunity = false; break;
            case "out-of-range": world.Ait.LastForecastableDay = TraderWorld.NextDay.AddDays(-1); break;
            case "net-above-production": world.Ait.NetKwh = 900m; break;
            case "data-too-recent": world.Ait.DataUntilDaysBefore = 1; break;
        }

        return world;
    }

    [Theory]
    [MemberData(nameof(Outages))]
    public async Task Without_fallback_an_ait_outage_is_a_traceable_status_and_no_position(string kind, string reason)
    {
        using var world = Outage(kind, fallback: "None");

        await world.Run();

        var day = world.Day();
        Assert.Equal(TraderStatus.ForecastUnavailable, day.Status);
        Assert.Contains(reason, day.StatusReason, StringComparison.Ordinal);
        Assert.Null(day.PositionType);
        Assert.Empty(await world.PositionsOnPlatform());
        Assert.Contains(day.History, h => h.Event == "forecast unavailable" && h.Detail.Contains(reason, StringComparison.Ordinal));
        Assert.Empty(world.Ait.Violations);
    }

    [Theory]
    [MemberData(nameof(Outages))]
    public async Task With_fallback_an_ait_outage_uses_the_simulated_forecast_and_says_why(string kind, string reason)
    {
        using var world = Outage(kind, fallback: "Simulated");
        world.Forecast(production: 300m, consumption: 500m);

        await world.Run();

        var day = world.Day();
        Assert.Equal((TraderStatus.Submitted, "DEMAND", 200m, "SIMULATED"), (day.Status, day.PositionType, day.QuantityKwh, day.Forecast!.Source));
        Assert.Contains(reason, day.Forecast.FallbackReason, StringComparison.Ordinal);
        Assert.Contains(world.TraderLogs.GetSnapshot(), r => r.Message.Contains("using the simulated forecast", StringComparison.Ordinal));
    }

    [Fact]
    public async Task When_ait_and_the_fallback_both_fail_the_day_names_both_reasons()
    {
        using var world = new TraderWorld(TraderWorld.AitSettings(fallback: "Simulated"));
        world.Ait.Down = true; // and no actuals for the simulated forecast

        await world.Run();

        var day = world.Day();
        Assert.Equal(TraderStatus.ForecastUnavailable, day.Status);
        Assert.Contains("AIT forecast service not reachable", day.StatusReason, StringComparison.Ordinal);
        Assert.Contains("Fallback: No actuals", day.StatusReason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_done_forecast_is_kept_and_not_asked_for_again()
    {
        using var world = new TraderWorld(TraderWorld.AitSettings());
        await world.Run();
        var calls = world.Ait.Calls.Count;

        world.Ait.Down = true;
        world.Advance(TimeSpan.FromMinutes(15));
        await world.Run();

        Assert.Equal(calls, world.Ait.Calls.Count);
        Assert.Equal(("AIT", TraderStatus.Submitted), (world.Day().Forecast!.Source, world.Day().Status));
    }

    [Fact]
    public async Task The_api_key_is_sent_as_bearer_and_never_logged()
    {
        using var world = new TraderWorld(TraderWorld.AitSettings());
        await world.Run();

        Assert.All(world.Ait.Authorizations, a => Assert.Equal($"Bearer {FakeAit.ApiKey}", a));
        Assert.All(world.TraderLogs.GetSnapshot(), r => Assert.DoesNotContain(FakeAit.ApiKey, r.Message, StringComparison.Ordinal));
        Assert.Contains(world.TraderLogs.GetSnapshot(), r => r.Message.Contains("AIT forecast job", StringComparison.Ordinal) && r.Message.Contains("done", StringComparison.Ordinal));
    }

    [Fact]
    public void The_contract_check_catches_requests_and_answers_that_break_the_ait_contract()
    {
        var contract = EgTtm.TradingContract.OpenApiContract.Load(EgTtm.TradingContract.OpenApiContract.RepositoryFile("Infos/openapi-v1.0.yaml"));
        var bearer = new Dictionary<string, string> { ["Authorization"] = "Bearer x" };
        const string Id = "4b8e2f9a-1c3d-4e5f-8a7b-9c0d1e2f3a4b";

        Assert.Empty(contract.CheckRequest("POST", "/v1/forecasts", bearer, $$"""{"requestId":"{{Id}}","communityId":"eg-ttm","deliveryDay":"2026-12-03"}"""));
        Assert.NotEmpty(contract.CheckRequest("POST", "/v1/forecasts", bearer, $$"""{"requestId":"{{Id}}","communityId":"eg-ttm","deliveryDay":"2026-12-03","netKwh":1}"""));
        Assert.NotEmpty(contract.CheckRequest("POST", "/v1/forecasts", new Dictionary<string, string>(), $$"""{"requestId":"{{Id}}","communityId":"eg-ttm","deliveryDay":"2026-12-03"}"""));
        Assert.Empty(contract.CheckResponse("GET", $"/v1/forecasts/{Id}", 401, new Dictionary<string, string>(),
            """{"type":"https://ait.fh-salzburg.ac.at/problems/unauthorized","title":"Nicht authentifiziert","status":401}"""));
        Assert.NotEmpty(contract.CheckResponse("GET", $"/v1/forecasts/{Id}", 401, new Dictionary<string, string>(), """{"status":"401"}"""));
        Assert.NotEmpty(contract.CheckResponse("POST", "/v1/forecasts", 202, new Dictionary<string, string>(),
            $$"""{"requestId":"{{Id}}","status":"PENDING","statusUrl":"/v1/forecasts/{{Id}}"}""")); // Location header missing
        Assert.NotEmpty(contract.CheckResponse("GET", $"/v1/forecasts/{Id}", 503, new Dictionary<string, string>(), null));
    }

    [Theory]
    [InlineData("Ait:ApiKey", "")]
    [InlineData("Ait:BaseUrl", "http://ait.example.org")] // no TLS off loopback
    [InlineData("Ait:BaseUrl", "")]
    [InlineData("Ait:Fallback", "Yesterday")]
    [InlineData("Trader:Forecast", "Oracle")]
    public void Unsafe_or_incomplete_ait_settings_stop_the_start(string key, string value)
    {
        var settings = TraderWorld.AitSettings();
        settings[key] = value;
        using var world = new TraderWorld(settings);

        Assert.ThrowsAny<Exception>(() => world.Trader);
    }

    [Fact]
    public void Without_ait_the_ait_settings_are_not_needed()
    {
        using var world = new TraderWorld(new Dictionary<string, string?> { ["Ait:ApiKey"] = "", ["Ait:BaseUrl"] = "" });

        Assert.NotNull(world.Trader);
    }
}
