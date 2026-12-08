using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;

namespace EgTtm.TradingPlatform.Tests;

/// <summary>
/// The client against <see cref="FakeTradingPlatform"/>. Every test ends by checking every request the
/// client sent and every answer of the fake against the contract (<c>Infos/HandelsplatformAPI.yaml</c>).
/// </summary>
public sealed class TradingPlatformClientTests(FakeTradingPlatformFactory factory)
    : IClassFixture<FakeTradingPlatformFactory>
{
    private static readonly DateOnly OpenDay = DateOnly.Parse(FakeTradingPlatform.DeliveryDate);
    private static readonly DateOnly SettledDay = DateOnly.Parse(FakeTradingPlatform.SettledDeliveryDate);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private ITradingPlatformClient Client => factory.Services.GetRequiredService<ITradingPlatformClient>();

    [Fact]
    public async Task Reads_identity_and_changes_the_own_profile()
    {
        var identity = await Client.GetIdentityAsync(Ct);
        var community = await Client.GetEnergyCommunityAsync(identity.EnergyCommunity!.Id, Ct);
        var updated = await Client.UpdateEnergyCommunityAsync(
            identity.EnergyCommunity.Id,
            new TradingEnergyCommunityUpdate { Name = "Updated community", Description = "Updated test profile" },
            Ct);

        Assert.Equal(TradingIdentityRole.ENERGY_COMMUNITY, identity.Role);
        Assert.Equal(TradingEnergyCommunityStatus.ACTIVE, identity.EnergyCommunity.Status);
        Assert.Equal(FakeTradingPlatform.EnergyCommunityId, identity.EnergyCommunity.Id.ToString());
        Assert.Equal("Test community", community.Name);
        Assert.Equal("Updated community", updated.Name);
        var put = Assert.Single(factory.TradingPlatform.Requests($"/energy-communities/{FakeTradingPlatform.EnergyCommunityId}", HttpMethod.Put));
        using var body = JsonDocument.Parse(put.Body!);
        Assert.Equal("Updated test profile", body.RootElement.GetProperty("description").GetString());
        AssertContractKept();
    }

    [Fact]
    public async Task Runs_the_position_lifecycle_on_an_open_day()
    {
        var markets = await Client.ListMarketsAsync(TradingMarketStatus.OPEN, Ct);
        var market = await Client.GetMarketAsync(OpenDay, Ct);
        var idempotencyKey = Guid.Parse("a5e6457e-21c1-4f3a-a865-bac012b2ce90");
        var offer = new TradingPositionRequest
        {
            DeliveryDate = OpenDay,
            Type = TradingPositionType.OFFER,
            QuantityKwh = 123.456m,
            PriceExpectationEurPerKwh = 0.09m,
        };
        var position = await Client.SubmitPositionAsync(offer, idempotencyKey, Ct);
        var retried = await Client.SubmitPositionAsync(offer, idempotencyKey, Ct);
        var demand = await Client.SubmitPositionAsync(
            new TradingPositionRequest { DeliveryDate = OpenDay, Type = TradingPositionType.DEMAND, QuantityKwh = 12.5m },
            Guid.Parse("df397fe3-e02f-4e56-9b57-3d9a09b7765a"),
            Ct);
        var positions = await Client.ListPositionsAsync(
            new TradingPositionFilters { DeliveryDate = OpenDay, Type = TradingPositionType.OFFER, Status = TradingPositionStatus.OPEN },
            Ct);
        var read = await Client.GetPositionAsync(position.Id, Ct);
        var updated = await Client.UpdatePositionAsync(position.Id, new TradingPositionUpdate { QuantityKwh = 100m }, Ct);
        var cancelled = await Client.CancelPositionAsync(position.Id, Ct);

        Assert.Single(markets);
        Assert.Equal(TradingMarketStatus.OPEN, market.Status);
        Assert.Equal(0.1m, market.Prices?.BuyPriceEurPerKwh);
        Assert.Equal(TradingPositionStatus.OPEN, position.Status);
        Assert.Equal(123.456m, position.QuantityKwh);
        Assert.Equal(position.Id, retried.Id);
        Assert.Equal(TradingPositionType.DEMAND, demand.Type);
        Assert.Null(demand.PriceExpectationEurPerKwh);
        Assert.Equal(position.Id, Assert.Single(positions).Id);
        Assert.Equal(position.Id, read.Id);
        Assert.Equal(100m, updated.QuantityKwh);
        Assert.Null(updated.PriceExpectationEurPerKwh);
        Assert.Equal(TradingPositionStatus.CANCELLED, cancelled.Status);

        var posts = factory.TradingPlatform.Requests("/positions", HttpMethod.Post)
            .Where(p => p.Body!.Contains(FakeTradingPlatform.DeliveryDate, StringComparison.Ordinal)).ToArray();
        Assert.Equal(3, posts.Length);
        Assert.All(posts.Take(2), p => Assert.Equal(idempotencyKey.ToString("D"), Header(p, "Idempotency-Key")));
        Assert.Equal(posts[0].Body, posts[1].Body);
        using var offerBody = JsonDocument.Parse(posts[0].Body!);
        Assert.Equal(123.456m, offerBody.RootElement.GetProperty("quantityKwh").GetDecimal());
        Assert.Equal(0.09m, offerBody.RootElement.GetProperty("priceExpectationEurPerKwh").GetDecimal());
        Assert.False(offerBody.RootElement.TryGetProperty("energyCommunityId", out _));
        Assert.False(offerBody.RootElement.TryGetProperty("intervalStart", out _));
        using var demandBody = JsonDocument.Parse(posts[2].Body!);
        Assert.False(demandBody.RootElement.TryGetProperty("priceExpectationEurPerKwh", out _));

        var list = Assert.Single(factory.TradingPlatform.Requests("/positions", HttpMethod.Get), r => r.RawQuery!.Contains("deliveryDate=2026-11-28", StringComparison.Ordinal));
        Assert.Contains("type=OFFER", list.RawQuery, StringComparison.Ordinal);
        Assert.Contains("status=OPEN", list.RawQuery, StringComparison.Ordinal);
        Assert.DoesNotContain("energyCommunityId", list.RawQuery, StringComparison.Ordinal);
        using var updateBody = JsonDocument.Parse(Assert.Single(factory.TradingPlatform.Requests($"/positions/{FakeTradingPlatform.PositionId}", HttpMethod.Put)).Body!);
        Assert.False(updateBody.RootElement.TryGetProperty("priceExpectationEurPerKwh", out _));
        AssertContractKept();
    }

    [Fact]
    public async Task Reads_allocation_and_trades_of_a_settled_day()
    {
        var market = await Client.GetMarketAsync(SettledDay, Ct);
        var positionId = Guid.Parse(FakeTradingPlatform.SettledPositionId);
        var allocations = await Client.ListAllocationsAsync(SettledDay, cancellationToken: Ct);
        var trades = await Client.ListTradesAsync(
            SettledDay,
            new TradingTradeFilters { Direction = TradingDirection.PLATFORM_BUYS, PositionId = positionId },
            Ct);

        Assert.Equal(TradingMarketStatus.SETTLED, market.Status);
        var allocation = Assert.Single(allocations);
        Assert.Equal(123.456m, allocation.RequestedKwh);
        Assert.Equal(120.125m, allocation.AllocatedKwh);
        var trade = Assert.Single(trades);
        Assert.Equal(TradingDirection.PLATFORM_BUYS, trade.Direction);
        Assert.Equal(12.01m, trade.AmountEur);
        var request = Assert.Single(factory.TradingPlatform.Requests($"/markets/{FakeTradingPlatform.SettledDeliveryDate}/trades", HttpMethod.Get));
        Assert.Contains("direction=PLATFORM_BUYS", request.RawQuery, StringComparison.Ordinal);
        Assert.Contains($"positionId={positionId:D}", request.RawQuery, StringComparison.Ordinal);
        AssertContractKept();
    }

    [Fact]
    public async Task Sends_interval_start_in_utc_with_z_for_quarter_hour_markets()
    {
        var day = DateOnly.Parse(FakeTradingPlatform.QuarterHourDeliveryDate);
        var slot = new DateTimeOffset(2026, 11, 21, 11, 15, 0, TimeSpan.FromHours(1)); // 10:15 UTC

        await Client.ListPositionsAsync(new TradingPositionFilters { DeliveryDate = day, IntervalStart = slot }, Ct);

        var request = Assert.Single(factory.TradingPlatform.Requests("/positions", HttpMethod.Get), r => r.RawQuery!.Contains("2026-11-21", StringComparison.Ordinal));
        Assert.Contains("intervalStart=2026-11-21T10%3A15%3A00Z", request.RawQuery, StringComparison.Ordinal);
        AssertContractKept();
    }

    [Fact]
    public async Task Reports_market_closed_when_submitting_after_closes_at()
    {
        var exception = await Assert.ThrowsAsync<TradingPlatformException>(() => Client.SubmitPositionAsync(
            new TradingPositionRequest { DeliveryDate = new DateOnly(2026, 11, 29), Type = TradingPositionType.OFFER, QuantityKwh = 10m },
            Guid.NewGuid(),
            Ct));

        Assert.Equal(HttpStatusCode.Conflict, exception.StatusCode);
        Assert.Equal("MARKET_CLOSED", exception.ErrorCode);
        Assert.True(Guid.TryParse(exception.RequestId, out _), $"the request ID the client sent comes back, got '{exception.RequestId}'");
        Assert.DoesNotContain(FakeTradingPlatform.ApiKey, exception.ToString(), StringComparison.Ordinal);
        AssertContractKept();
    }

    [Theory]
    [InlineData("2026-11-30", 401, "UNAUTHORIZED")]
    [InlineData("2026-12-01", 403, "ENERGY_COMMUNITY_NOT_ACTIVE")]
    [InlineData("2026-12-02", 404, "MARKET_NOT_FOUND")]
    [InlineData("2026-12-03", 429, "RATE_LIMITED")]
    [InlineData("2026-12-04", 500, "INTERNAL_ERROR")]
    public async Task Surfaces_platform_http_errors_without_retrying(string date, int statusCode, string errorCode)
    {
        var exception = await Assert.ThrowsAsync<TradingPlatformException>(() => Client.GetMarketAsync(DateOnly.Parse(date), Ct));

        Assert.Equal(statusCode, (int)exception.StatusCode);
        Assert.Equal(errorCode, exception.ErrorCode);
        Assert.Single(factory.TradingPlatform.Requests($"/markets/{date}", HttpMethod.Get));
        if (errorCode == "RATE_LIMITED")
        {
            Assert.Equal("10", exception.RetryAfter);
        }

        AssertContractKept();
    }

    [Fact]
    public async Task A_wrong_api_key_is_rejected_with_401()
    {
        using var services = factory.Build(TimeSpan.FromSeconds(10), apiKey: "wrong-key");
        var client = services.GetRequiredService<ITradingPlatformClient>();

        var exception = await Assert.ThrowsAsync<TradingPlatformException>(() => client.GetIdentityAsync(Ct));

        Assert.Equal(HttpStatusCode.Unauthorized, exception.StatusCode);
        Assert.Equal("UNAUTHORIZED", exception.ErrorCode);
        Assert.DoesNotContain("wrong-key", exception.ToString(), StringComparison.Ordinal);
        AssertContractKept();
    }

    [Fact]
    public async Task Reports_that_allocations_are_not_available_before_settlement()
    {
        var exception = await Assert.ThrowsAsync<TradingPlatformException>(() =>
            Client.ListAllocationsAsync(new DateOnly(2026, 12, 6), cancellationToken: Ct));

        Assert.Equal(HttpStatusCode.Conflict, exception.StatusCode);
        Assert.Equal("MARKET_NOT_SETTLED", exception.ErrorCode);
        AssertContractKept();
    }

    [Fact]
    public async Task Applies_the_configured_request_timeout()
    {
        // The fake answers this market after 3 s; a client with a 1 s timeout gives up.
        using var services = factory.Build(TimeSpan.FromSeconds(1));
        var client = services.GetRequiredService<ITradingPlatformClient>();

        await Assert.ThrowsAsync<TaskCanceledException>(() => client.GetMarketAsync(new DateOnly(2026, 12, 7), Ct));
    }

    [Theory]
    [InlineData(1.2345, null, TradingPositionType.OFFER)]    // more than 3 decimals
    [InlineData(0, null, TradingPositionType.OFFER)]         // not greater than 0
    [InlineData(1000000.001, null, TradingPositionType.OFFER)]
    [InlineData(10, 0.1, TradingPositionType.DEMAND)]        // price expectation only for offers
    [InlineData(10, 0.123456, TradingPositionType.OFFER)]    // more than 5 decimals
    [InlineData(10, 100.5, TradingPositionType.OFFER)]       // price above 100 EUR/kWh
    public async Task Positions_the_contract_forbids_are_not_sent(double quantity, double? price, TradingPositionType type)
    {
        var before = factory.TradingPlatform.Requests("/positions", HttpMethod.Post).Count();

        await Assert.ThrowsAnyAsync<ArgumentException>(() => Client.SubmitPositionAsync(
            new TradingPositionRequest
            {
                DeliveryDate = OpenDay,
                Type = type,
                QuantityKwh = (decimal)quantity,
                PriceExpectationEurPerKwh = (decimal?)price,
            },
            Guid.NewGuid(),
            Ct));

        Assert.Equal(before, factory.TradingPlatform.Requests("/positions", HttpMethod.Post).Count());
    }

    [Fact]
    public async Task An_interval_start_off_the_quarter_hour_is_not_sent()
    {
        await Assert.ThrowsAnyAsync<ArgumentException>(() => Client.ListPositionsAsync(
            new TradingPositionFilters { IntervalStart = new DateTimeOffset(2026, 11, 21, 10, 10, 0, TimeSpan.Zero) },
            Ct));
        await Assert.ThrowsAnyAsync<ArgumentException>(() => Client.UpdateEnergyCommunityAsync(
            Guid.Parse(FakeTradingPlatform.EnergyCommunityId), new TradingEnergyCommunityUpdate { Name = "  " }, Ct));
    }

    // 429 is not documented for GET /markets/{deliveryDate} although the contract's check order allows
    // it everywhere (open question in docu/data-contract.md); everything else must conform exactly.
    private void AssertContractKept()
    {
        var violations = factory.TradingPlatform.ContractViolations(
            (request, status) => status == 429 && request.Path.StartsWith("/markets/", StringComparison.Ordinal));
        Assert.True(violations.Count == 0, string.Join(Environment.NewLine, violations));
    }

    private static string Header(WireMock.IRequestMessage request, string name) =>
        request.Headers!.First(header => string.Equals(header.Key, name, StringComparison.OrdinalIgnoreCase)).Value.Single();
}
