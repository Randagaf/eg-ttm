using EgTtm.TradingPlatform;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace TradingPlatformSimulator.Tests;

/// <summary>Our trading client (src/EgTtm.TradingPlatform) through a whole market day against the simulator.</summary>
public sealed class TradingClientAgainstSimulatorTests : IDisposable
{
    private readonly SimulatorFactory _factory = new();
    private readonly ServiceProvider _services;

    public TradingClientAgainstSimulatorTests()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["TradingPlatform:Enabled"] = "true",
            ["TradingPlatform:BaseUrl"] = "http://localhost",
            ["TradingPlatform:ApiKey"] = SimulatorFactory.TtmKey,
        }).Build();
        var services = new ServiceCollection().AddLogging().AddTradingPlatform(configuration);
        services.AddHttpClient<ITradingPlatformClient, TradingPlatformClient>()
            .ConfigurePrimaryHttpMessageHandler(() => _factory.Server.CreateHandler());
        _services = services.BuildServiceProvider();
    }

    public void Dispose()
    {
        _services.Dispose();
        _factory.Dispose();
    }

    private ITradingPlatformClient Client => _services.GetRequiredService<ITradingPlatformClient>();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Offers_corrects_and_reads_the_settlement_of_a_market_day()
    {
        var day = new DateOnly(2026, 12, 3);
        var api = _factory.Api();
        await api.Send("POST", "/positions", SimulatorFactory.OtherKey, new { deliveryDate = "2026-12-03", type = "DEMAND", quantityKwh = 100 }, Guid.NewGuid().ToString("D"));

        var me = await Client.GetIdentityAsync(Ct);
        var open = await Client.ListMarketsAsync(TradingMarketStatus.OPEN, Ct);
        var market = await Client.GetMarketAsync(day, Ct);
        var key = Guid.NewGuid();
        var request = new TradingPositionRequest { DeliveryDate = day, Type = TradingPositionType.OFFER, QuantityKwh = 150.5m, PriceExpectationEurPerKwh = 0.09m };
        var submitted = await Client.SubmitPositionAsync(request, key, Ct);
        var retried = await Client.SubmitPositionAsync(request, key, Ct);              // same key: same answer, no second position
        var corrected = await Client.UpdatePositionAsync(submitted.Id, new TradingPositionUpdate { QuantityKwh = 120m }, Ct); // correction before close

        _factory.Clock.Advance(TimeSpan.FromHours(2));                                  // past closesAt
        var late = await Assert.ThrowsAsync<TradingPlatformException>(() =>
            Client.UpdatePositionAsync(submitted.Id, new TradingPositionUpdate { QuantityKwh = 130m }, Ct)); // correction after close
        await api.Send("POST", "/markets/2026-12-03/close", SimulatorFactory.AdminKey);

        var settled = await Client.GetMarketAsync(day, Ct);
        var position = await Client.GetPositionAsync(submitted.Id, Ct);
        var allocation = Assert.Single(await Client.ListAllocationsAsync(day, cancellationToken: Ct));
        var trade = Assert.Single(await Client.ListTradesAsync(day, new TradingTradeFilters { PositionId = submitted.Id }, Ct));

        Assert.Equal(TradingIdentityRole.ENERGY_COMMUNITY, me.Role);
        Assert.Equal("eg-ttm", me.EnergyCommunity!.CommunityCode);
        Assert.Contains(open, m => m.DeliveryDate == day);
        Assert.Equal(TradingMarketStatus.OPEN, market.Status);
        Assert.Equal(submitted.Id, retried.Id);
        Assert.Equal(120m, corrected.QuantityKwh);
        Assert.Null(corrected.PriceExpectationEurPerKwh);
        Assert.Equal("MARKET_CLOSED", late.ErrorCode);
        Assert.Equal(TradingMarketStatus.SETTLED, settled.Status);
        Assert.Equal(TradingPositionStatus.PROCESSED, position.Status);
        Assert.Equal(120m, position.QuantityKwh);                                        // the closed trade did not change
        Assert.Equal((120m, 100m, "PARTIALLY_ALLOCATED"), (allocation.RequestedKwh, allocation.AllocatedKwh, allocation.Reason));
        Assert.Equal((TradingDirection.PLATFORM_BUYS, 100m, 0.1m, 10m), (trade.Direction, trade.QuantityKwh, trade.PriceEurPerKwh, trade.AmountEur));
        api.AssertContractKept();
    }

    [Fact]
    public async Task A_rejected_position_shows_status_and_reason()
    {
        var day = new DateOnly(2026, 12, 3);
        var submitted = await Client.SubmitPositionAsync(
            new TradingPositionRequest { DeliveryDate = day, Type = TradingPositionType.DEMAND, QuantityKwh = 12.345m }, Guid.NewGuid(), Ct);
        var api = _factory.Api();
        await api.Send("PUT", $"/energy-communities/{SimulatorFactory.TtmId}/status", SimulatorFactory.AdminKey, new { status = "SUSPENDED" });
        await api.Send("POST", "/markets/2026-12-03/close", SimulatorFactory.AdminKey);
        await api.Send("PUT", $"/energy-communities/{SimulatorFactory.TtmId}/status", SimulatorFactory.AdminKey, new { status = "ACTIVE" });

        var position = await Client.GetPositionAsync(submitted.Id, Ct);

        Assert.Equal(TradingPositionStatus.REJECTED, position.Status);
        Assert.Equal("ENERGY_COMMUNITY_NOT_ACTIVE", position.RejectionReason);
        api.AssertContractKept();
    }
}
