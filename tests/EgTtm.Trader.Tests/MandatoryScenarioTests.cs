using System.Net;
using System.Net.Http.Json;
using EgTtm.Trader.Contracts;
using Microsoft.Extensions.Logging;

namespace EgTtm.Trader.Tests;

/// <summary>
/// The mandatory test scenarios of the assignment (slide 13) that concern the trader, end to end
/// against the trading platform simulator: forecast surplus, forecast deficit, zero position,
/// analytics outage, correction before close, correction after close, trade rejection; plus the
/// settlement and the retry of a lost answer with the same idempotency key.
/// </summary>
public sealed class MandatoryScenarioTests : IDisposable
{
    private readonly TraderWorld _world = new();

    public void Dispose() => _world.Dispose();

    [Fact]
    public async Task Forecast_surplus_reports_exactly_one_offer()
    {
        _world.Forecast(production: 500m, consumption: 400m);

        await _world.Run();
        await _world.Run(); // a second run sends nothing new

        var position = Assert.Single(await _world.PositionsOnPlatform());
        Assert.Equal(("OFFER", 100m, "OPEN"), (position["type"]!.GetValue<string>(), position["quantityKwh"]!.GetValue<decimal>(), position["status"]!.GetValue<string>()));
        var day = _world.Day();
        Assert.Equal((TraderStatus.Submitted, "OFFER", 100m), (day.Status, day.PositionType, day.QuantityKwh));
        Assert.Equal("SIMULATED", day.Forecast!.Source);
        Assert.Equal(TraderWorld.ForecastBase, day.Forecast.BasedOn);
        Assert.Single(_world.SentIdempotencyKeys);
    }

    [Fact]
    public async Task Forecast_deficit_reports_exactly_one_demand()
    {
        _world.Forecast(production: 450.396546m, consumption: 497.873857m);

        await _world.Run();

        var position = Assert.Single(await _world.PositionsOnPlatform());
        Assert.Equal(("DEMAND", 47.477m), (position["type"]!.GetValue<string>(), position["quantityKwh"]!.GetValue<decimal>()));
        Assert.Equal(-47.477311m, _world.Day().NetKwh);
    }

    [Fact]
    public async Task Zero_position_sends_nothing_and_keeps_the_status()
    {
        _world.Forecast(production: 400.0004m, consumption: 400m);

        await _world.Run();

        Assert.Empty(await _world.PositionsOnPlatform());
        Assert.Empty(_world.SentIdempotencyKeys);
        var day = _world.Day();
        Assert.Equal(TraderStatus.ZeroPosition, day.Status);
        Assert.Contains(day.History, h => h.Event == "zero");
    }

    [Theory]
    [InlineData(true)]   // the data cache API is down
    [InlineData(false)]  // the data cache has no actuals for the day
    public async Task Analytics_outage_gives_a_traceable_status_and_no_position(bool apiDown)
    {
        if (apiDown)
        {
            _world.DataCacheFailure = HttpStatusCode.BadGateway;
        }

        await _world.Run();

        Assert.Empty(await _world.PositionsOnPlatform());
        var day = _world.Day();
        Assert.Equal(TraderStatus.ForecastUnavailable, day.Status);
        Assert.False(string.IsNullOrEmpty(day.StatusReason));
        Assert.Contains(day.History, h => h.Event == "forecast unavailable");
    }

    [Fact]
    public async Task Correction_before_close_updates_the_one_position()
    {
        _world.Forecast(500m, 400m);
        await _world.Run();

        _world.Forecast(450m, 400m);
        await _world.Run();

        var position = Assert.Single(await _world.PositionsOnPlatform());
        Assert.Equal(50m, position["quantityKwh"]!.GetValue<decimal>());
        Assert.Contains(_world.Day().History, h => h.Event == "updated");
    }

    [Fact]
    public async Task A_change_from_offer_to_demand_cancels_and_submits_again()
    {
        _world.Forecast(500m, 400m);
        await _world.Run();

        _world.Forecast(300m, 400m);
        await _world.Run();

        var open = Assert.Single(await _world.PositionsOnPlatform(status: "OPEN"));
        Assert.Equal(("DEMAND", 100m), (open["type"]!.GetValue<string>(), open["quantityKwh"]!.GetValue<decimal>()));
        Assert.Single(await _world.PositionsOnPlatform(status: "CANCELLED"));
    }

    [Fact]
    public async Task A_forecast_that_drops_to_zero_cancels_the_position()
    {
        _world.Forecast(500m, 400m);
        await _world.Run();

        _world.Forecast(400m, 400m);
        await _world.Run();

        Assert.Empty(await _world.PositionsOnPlatform(status: "OPEN"));
        Assert.Equal(TraderStatus.ZeroPosition, _world.Day().Status);
    }

    [Fact]
    public async Task Correction_after_close_leaves_the_trade_unchanged()
    {
        _world.Forecast(500m, 400m);
        await _world.Run();
        _world.Advance(TimeSpan.FromHours(2)); // past closesAt (11:00 UTC)

        _world.Forecast(450m, 400m);
        await _world.Run();

        var position = Assert.Single(await _world.PositionsOnPlatform());
        Assert.Equal(100m, position["quantityKwh"]!.GetValue<decimal>());
        Assert.Contains(_world.Day().History, h => h.Event == "market closed");
        Assert.Single(_world.SentIdempotencyKeys);
    }

    [Fact]
    public async Task Trade_rejection_stores_status_and_reason()
    {
        _world.Forecast(500m, 400m);
        await _world.Run();
        await _world.Platform("PUT", $"/energy-communities/{TraderWorld.TtmId}/status", TraderWorld.AdminKey, new { status = "SUSPENDED" });
        _world.Advance(TimeSpan.FromHours(2));
        await _world.Platform("POST", "/markets/2026-12-03/close", TraderWorld.AdminKey);
        await _world.Platform("PUT", $"/energy-communities/{TraderWorld.TtmId}/status", TraderWorld.AdminKey, new { status = "ACTIVE" });

        await _world.Run();

        var day = _world.Day();
        Assert.Equal(TraderStatus.Rejected, day.Status);
        Assert.Equal("ENERGY_COMMUNITY_NOT_ACTIVE", day.StatusReason);
        Assert.Equal("REJECTED", day.Platform!.Status);
    }

    [Fact]
    public async Task After_settlement_allocation_and_trades_are_stored()
    {
        _world.Forecast(500m, 400m);
        await _world.Run();
        await _world.Platform("POST", "/positions", TraderWorld.OtherKey, new { deliveryDate = "2026-12-03", type = "DEMAND", quantityKwh = 60 });
        _world.Advance(TimeSpan.FromHours(2));
        await _world.Platform("POST", "/markets/2026-12-03/close", TraderWorld.AdminKey);

        await _world.Trader.RunAsync(null, plan: false, TestContext.Current.CancellationToken); // results only

        var day = _world.Day();
        Assert.Equal(TraderStatus.Settled, day.Status);
        Assert.Equal((100m, 60m, 40m, "PARTIALLY_ALLOCATED"), (day.Settlement!.RequestedKwh, day.Settlement.AllocatedKwh, day.Settlement.NotAllocatedKwh, day.Settlement.Reason));
        var trade = Assert.Single(day.Settlement.Trades);
        Assert.Equal(("PLATFORM_BUYS", 60m, 0.1m, 6m), (trade.Direction, trade.QuantityKwh, trade.PriceEurPerKwh, trade.AmountEur));
        Assert.Equal("SETTLED", day.Market!.Status);
    }

    [Fact]
    public async Task A_lost_answer_is_retried_with_the_same_key_and_books_only_once()
    {
        _world.Forecast(500m, 400m);
        _world.LoseNextSubmissionAnswers = 1;

        await _world.Run();
        var pending = _world.Day();
        await _world.Run();

        Assert.Equal(TraderStatus.PendingSubmission, pending.Status);
        Assert.Equal("UNREACHABLE", pending.LastError!.Code);
        Assert.Equal(2, _world.SentIdempotencyKeys.Count);
        Assert.Equal(_world.SentIdempotencyKeys[0], _world.SentIdempotencyKeys[1]);
        Assert.Single(await _world.PositionsOnPlatform());
        Assert.Equal(TraderStatus.Submitted, _world.Day().Status);
    }

    [Fact]
    public async Task Without_a_market_nothing_is_sent()
    {
        _world.Forecast(500m, 400m);

        await _world.Run(new DateOnly(2027, 1, 10));

        Assert.Equal(TraderStatus.NoMarket, _world.Day(new DateOnly(2027, 1, 10)).Status);
        Assert.Empty(_world.SentIdempotencyKeys);
    }

    [Fact]
    public async Task After_closes_at_without_a_position_the_day_is_too_late()
    {
        _world.Forecast(500m, 400m);
        _world.Advance(TimeSpan.FromHours(2));

        await _world.Run();

        Assert.Equal(TraderStatus.TooLate, _world.Day().Status);
        Assert.Empty(_world.SentIdempotencyKeys);
    }
}

public sealed class TraderApiTests : IDisposable
{
    private readonly TraderWorld _world = new();

    public void Dispose() => _world.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<HttpResponseMessage> Send(HttpMethod method, string path, string? key)
    {
        using var request = new HttpRequestMessage(method, path);
        if (key is not null)
        {
            request.Headers.Add(TraderApi.ApiKeyHeader, key);
        }

        return await _world.TraderApi().SendAsync(request, Ct);
    }

    [Fact]
    public async Task The_operator_starts_a_run_and_the_dashboard_reads_the_result()
    {
        _world.Forecast(500m, 400m);

        var run = await Send(HttpMethod.Post, $"{TraderApi.Runs}?deliveryDate=2026-12-03", TraderWorld.OperatorKey);
        var list = await Send(HttpMethod.Get, $"{TraderApi.Positions}?from=2026-12-01&to=2026-12-05", TraderWorld.DashboardKey);
        var one = await Send(HttpMethod.Get, TraderApi.Position.Replace("{deliveryDate}", "2026-12-03"), TraderWorld.DashboardKey);

        Assert.Equal(HttpStatusCode.OK, run.StatusCode);
        var days = await list.Content.ReadFromJsonAsync<List<DeliveryDayDto>>(Ct);
        Assert.Equal(TraderStatus.Submitted, Assert.Single(days!).Status);
        Assert.Equal("OFFER", (await one.Content.ReadFromJsonAsync<DeliveryDayDto>(Ct))!.PositionType);
    }

    [Fact]
    public async Task Callers_are_checked_and_refusals_logged()
    {
        var anonymous = await Send(HttpMethod.Get, $"{TraderApi.Positions}?from=2026-12-01&to=2026-12-05", null);
        var dashboardRun = await Send(HttpMethod.Post, TraderApi.Runs, TraderWorld.DashboardKey);
        var missing = await Send(HttpMethod.Get, TraderApi.Position.Replace("{deliveryDate}", "2026-12-09"), TraderWorld.DashboardKey);
        var invalid = await Send(HttpMethod.Get, $"{TraderApi.Positions}?from=morgen&to=2026-12-05", TraderWorld.DashboardKey);

        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, dashboardRun.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Equal(2, _world.TraderLogs.GetSnapshot().Count(r => r.Category == "EgTtm.Trader.Access"));
        Assert.Empty(_world.SentIdempotencyKeys); // the refused run did nothing
    }
}

/// <summary>
/// The trader deployed without a trading platform (cloud-lab until an IMC host and key exist):
/// a defined, traceable state instead of failing runs.
/// </summary>
public sealed class NoTradingPlatformTests : IDisposable
{
    private readonly TraderWorld _world = new(new Dictionary<string, string?>
    {
        ["TradingPlatform:Enabled"] = "false",
        ["Trader:SchedulerEnabled"] = "true",
    });

    public void Dispose() => _world.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Runs_are_refused_with_409_and_nothing_is_sent()
    {
        _world.Forecast(500m, 400m);
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{TraderApi.Runs}?deliveryDate=2026-12-03");
        request.Headers.Add(TraderApi.ApiKeyHeader, TraderWorld.OperatorKey);

        var response = await _world.TraderApi().SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(TraderApi.Errors.PlatformNotConfigured, (await response.Content.ReadFromJsonAsync<ApiErrorDto>(Ct))!.Code);
        Assert.Null(_world.Trader.Describe(TraderWorld.NextDay));
        Assert.Empty(_world.SentIdempotencyKeys);
    }

    [Fact]
    public async Task The_scheduler_says_so_once_and_health_shows_it_while_the_trader_stays_ready()
    {
        using var client = _world.TraderApi();

        var ready = await client.GetAsync("/readyz", Ct);
        var health = await client.GetStringAsync("/health", Ct);

        Assert.Equal(HttpStatusCode.OK, ready.StatusCode);
        Assert.Contains("trading-platform", health, StringComparison.Ordinal);
        Assert.Contains("Degraded", health, StringComparison.Ordinal);
        var warning = Assert.Single(_world.TraderLogs.GetSnapshot(), r => r.Level == LogLevel.Warning && r.Category == "EgTtm.Trader.TraderScheduler");
        Assert.Contains("PLATFORM_NOT_CONFIGURED", warning.Message, StringComparison.Ordinal);
        Assert.Contains(_world.TraderLogs.GetSnapshot(), r => r.Message.Contains("trading platform (none)", StringComparison.Ordinal));
    }
}
