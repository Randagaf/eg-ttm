using System.Net;
using System.Net.Http.Json;
using Bunit;
using EgDashboard.Web.Data;
using EgTtm.DataCache.Testing;
using EgDashboard.Web.Components.Pages;
using EgDashboard.Web.Trading;
using EgTtm.Trader.Contracts;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace EgDashboard.Web.Tests;

/// <summary>Trader answers for the page: what the trader stores per delivery day.</summary>
internal sealed class FakeTraderClient : ITraderClient
{
    public bool Configured { get; set; } = true;

    public List<DeliveryDayDto> Days { get; } = [];

    public string? Failure { get; set; }

    public Task<IReadOnlyList<DeliveryDayDto>> GetDeliveryDaysAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken) =>
        Failure is { } message
            ? throw new TraderUnavailableException(message)
            : Task.FromResult<IReadOnlyList<DeliveryDayDto>>(Days.Where(d => d.DeliveryDate >= from && d.DeliveryDate <= to).ToList());

    public static DeliveryDayDto Day(DateOnly day, string status, string? reason = null, SettlementDto? settlement = null, ErrorDto? error = null,
        string? type = "OFFER", decimal? quantity = 100m, string? platformStatus = "OPEN", string? rejection = null) =>
        new(day, status, reason,
            new ForecastDto("SIMULATED", "same-weekday-last-week-1", 500m, 400m, day.AddDays(-7), DateTimeOffset.UnixEpoch),
            type is null ? 0m : 100m, type, type is null ? null : quantity,
            type is null ? null : new PlatformPositionDto(Guid.NewGuid(), Guid.NewGuid(), platformStatus, rejection, quantity, type),
            new MarketStateDto("OPEN", new DateTimeOffset(day.AddDays(-1), new TimeOnly(11, 0), TimeSpan.Zero), null, null, null),
            settlement, error, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch,
            [new HistoryEntryDto(new DateTimeOffset(2026, 11, 14, 9, 0, 0, TimeSpan.Zero), "submitted", "position abc")]);
}

public sealed class TradingPageTests : BunitContext
{
    private readonly ServiceHarness _h = new();
    private readonly FakeTraderClient _trader = new();

    public TradingPageTests()
    {
        Services.AddSingleton<IDashboardData>(new LocalDashboardData(_h, _h.Service()));
        Services.AddSingleton<ITraderClient>(_trader);
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        _h.Dispose();
    }

    private IRenderedComponent<TradingPage> Page(string url = "/trading")
    {
        Services.GetRequiredService<NavigationManager>().NavigateTo(url);
        return Render<TradingPage>();
    }

    [Fact]
    public void Without_a_trader_the_page_says_so()
    {
        _trader.Configured = false;

        var cut = Page();

        cut.WaitForAssertion(() => Assert.Contains("No trader connected", cut.Markup));
        Assert.Empty(cut.FindAll("table"));
    }

    [Fact]
    public void Shows_the_ait_forecast_with_model_quality_and_uncertainty()
    {
        var day = new DateOnly(2026, 11, 16);
        var ait = new ForecastDto("AIT", "baseline-dow-1.0.0", 500m, 400m, day.AddDays(-2), DateTimeOffset.UnixEpoch, 80m,
            new AitForecastInfoDto(Guid.NewGuid(), 28.4m, 56, 40m, 120m, 0.8m, "open-meteo", false));
        _trader.Days.Add(FakeTraderClient.Day(day, TraderStatus.Submitted) with { Forecast = ait });

        var cut = Page();

        cut.WaitForAssertion(() => Assert.Contains("80.000 kWh net (AIT)", cut.Markup));
        Assert.Contains("AIT baseline-dow-1.0.0, data until 2026-11-14", cut.Markup);
        Assert.Contains("backtest MAE 28.4 kWh over 56 days, net 40 to 120 kWh (80.0 %)", cut.Markup);
        Assert.DoesNotContain("Simulated forecast", cut.Markup);
    }

    [Fact]
    public void A_fallback_to_the_simulated_forecast_is_shown_with_the_reason()
    {
        var day = new DateOnly(2026, 11, 16);
        var simulated = new ForecastDto("SIMULATED", "same-weekday-last-week-1", 500m, 400m, day.AddDays(-7), DateTimeOffset.UnixEpoch,
            FallbackReason: "AIT forecast service not reachable: timeout.");
        _trader.Days.Add(FakeTraderClient.Day(day, TraderStatus.Submitted) with { Forecast = simulated });

        var cut = Page();

        cut.WaitForAssertion(() => Assert.Contains("AIT forecast missing", cut.Markup));
        Assert.Contains("AIT forecast service not reachable: timeout.", cut.Markup);
        Assert.Contains("instead of AIT", cut.Markup);
    }

    [Fact]
    public void Shows_position_result_price_and_the_simulated_forecast()
    {
        // "Today" in the harness is 15.11.2026, the next delivery day 16.11.
        _trader.Days.Add(FakeTraderClient.Day(new DateOnly(2026, 11, 16), TraderStatus.Submitted));
        _trader.Days.Add(FakeTraderClient.Day(new DateOnly(2026, 11, 14), TraderStatus.Settled,
            settlement: new SettlementDto(100m, 60m, 40m, "PARTIALLY_ALLOCATED", 6m,
                [new TradeDto(Guid.NewGuid(), "PLATFORM_BUYS", false, 60m, 0.1m, 6m)]), platformStatus: "PROCESSED"));

        var cut = Page();

        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll("tbody tr:not(.history-row)").Count));
        Assert.Contains("Simulated forecast", cut.Markup);
        var settled = cut.FindAll("tbody tr:not(.history-row)")[1].TextContent;
        Assert.Contains("Settled", settled);
        Assert.Contains("60.000 of 100.000 kWh", settled);
        Assert.Contains("40.000 kWh unsold", settled);
        Assert.Contains("sold 60.000 kWh × 0.10000 EUR/kWh = 6.00 EUR", settled);
        Assert.Contains("Submitted", cut.Find(".tiles").TextContent); // next delivery day
        Assert.Contains("60.0 kWh", cut.Find(".tiles").TextContent);   // sold to the platform
        Assert.Contains("History (1 steps)", cut.Markup);
    }

    [Fact]
    public void Shows_rejection_reason_zero_position_and_errors_with_request_id()
    {
        _trader.Days.Add(FakeTraderClient.Day(new DateOnly(2026, 11, 13), TraderStatus.Rejected, "ENERGY_COMMUNITY_NOT_ACTIVE",
            platformStatus: "REJECTED", rejection: "ENERGY_COMMUNITY_NOT_ACTIVE"));
        _trader.Days.Add(FakeTraderClient.Day(new DateOnly(2026, 11, 12), TraderStatus.ZeroPosition, type: null));
        _trader.Days.Add(FakeTraderClient.Day(new DateOnly(2026, 11, 11), TraderStatus.PendingSubmission,
            error: new ErrorDto("INTERNAL_ERROR", "Internal error.", "req-42", DateTimeOffset.UnixEpoch)));

        var cut = Page();

        cut.WaitForAssertion(() => Assert.Equal(3, cut.FindAll("tbody tr:not(.history-row)").Count));
        var rows = cut.FindAll("tbody tr:not(.history-row)");
        Assert.Contains("Rejected", rows[0].TextContent);
        Assert.Contains("ENERGY_COMMUNITY_NOT_ACTIVE", rows[0].TextContent);
        Assert.Contains("No trade message", rows[1].TextContent);
        Assert.Contains("INTERNAL_ERROR: Internal error. (request req-42)", rows[2].TextContent);
        Assert.Contains("Sending (retry)", rows[2].TextContent);
        Assert.Contains("1", cut.FindAll(".tile")[4].TextContent); // needs attention: the rejected day
    }

    [Fact]
    public void A_trader_outage_shows_a_readable_banner()
    {
        _trader.Failure = "The trader is not reachable (request r-1).";

        var cut = Page();

        cut.WaitForAssertion(() => Assert.Contains("The trader is not reachable (request r-1).", cut.Find(".banner").TextContent));
    }
}

public sealed class TraderClientTests
{
    private static CancellationToken Ct => Xunit.TestContext.Current.CancellationToken;

    private sealed class Stub(HttpStatusCode status, object? body = null) : HttpMessageHandler
    {
        public HttpRequestMessage? Request { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Request = request;
            return Task.FromResult(new HttpResponseMessage(status) { Content = JsonContent.Create(body ?? new { }) });
        }
    }

    private static TraderClient Client(Stub stub, TraderApiOptions? options = null) =>
        new(new HttpClient(stub) { BaseAddress = new Uri("http://trader.test") },
            Options.Create(options ?? new TraderApiOptions { BaseUrl = new Uri("http://trader.test"), ApiKey = "dashboard-key-0123456789abcdef" }),
            NullLogger<TraderClient>.Instance);

    [Fact]
    public async Task Reads_the_delivery_days_with_the_dashboard_key()
    {
        var stub = new Stub(HttpStatusCode.OK, new[] { FakeTraderClient.Day(new DateOnly(2026, 12, 3), TraderStatus.Submitted) });

        var days = await Client(stub).GetDeliveryDaysAsync(new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 3), Ct);

        Assert.Single(days);
        Assert.Equal("/api/v1/positions?from=2026-12-01&to=2026-12-03", stub.Request!.RequestUri!.PathAndQuery);
        Assert.Equal("dashboard-key-0123456789abcdef", stub.Request.Headers.GetValues(TraderApi.ApiKeyHeader).Single());
    }

    [Fact]
    public async Task A_refusal_becomes_a_readable_error_without_the_key()
    {
        var ex = await Assert.ThrowsAsync<TraderUnavailableException>(() =>
            Client(new Stub(HttpStatusCode.Unauthorized)).GetDeliveryDaysAsync(new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 3), Ct));

        Assert.Contains("HTTP 401", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("dashboard-key", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_base_url_needs_a_long_enough_key()
    {
        var weak = new TraderApiOptions { BaseUrl = new Uri("http://trader.test"), ApiKey = "short" };
        var off = new TraderApiOptions();

        Assert.NotEmpty(weak.Validate(new System.ComponentModel.DataAnnotations.ValidationContext(weak)));
        Assert.Empty(off.Validate(new System.ComponentModel.DataAnnotations.ValidationContext(off)));
        Assert.False(off.Configured);
    }
}
