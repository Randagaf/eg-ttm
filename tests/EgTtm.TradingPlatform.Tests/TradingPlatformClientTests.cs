using System.Net;
using System.Text.Json;
using EgTtm.TradingPlatform;
using Microsoft.Extensions.DependencyInjection;

namespace EgTtm.TradingPlatform.Tests;

public sealed class TradingPlatformClientTests(FakeTradingPlatformFactory factory)
    : IClassFixture<FakeTradingPlatformFactory>
{
    private static readonly DateOnly DeliveryDay = new(2026, 11, 28);

    [Fact]
    public async Task Exchanges_market_position_and_settlement_data_with_the_simulated_platform()
    {
        var client = factory.Services.GetRequiredService<ITradingPlatformClient>();

        var identity = await client.GetIdentityAsync(TestContext.Current.CancellationToken);
        var energyCommunity = await client.GetEnergyCommunityAsync(
            identity.EnergyCommunity!.Id,
            TestContext.Current.CancellationToken);
        var updatedCommunity = await client.UpdateEnergyCommunityAsync(
            identity.EnergyCommunity.Id,
            new TradingEnergyCommunityUpdate { Name = "Updated community", Description = "Updated test profile" },
            TestContext.Current.CancellationToken);
        var markets = await client.ListMarketsAsync(
            TradingMarketStatus.OPEN,
            TestContext.Current.CancellationToken);
        var market = await client.GetMarketAsync(DeliveryDay, TestContext.Current.CancellationToken);
        var idempotencyKey = Guid.Parse("a5e6457e-21c1-4f3a-a865-bac012b2ce90");
        var position = await client.SubmitPositionAsync(
            new TradingPositionRequest
            {
                DeliveryDate = DeliveryDay,
                Type = TradingPositionType.OFFER,
                QuantityKwh = 123.456m,
                PriceExpectationEurPerKwh = 0.09m,
            },
            idempotencyKey,
            TestContext.Current.CancellationToken);
        var retriedPosition = await client.SubmitPositionAsync(
            new TradingPositionRequest
            {
                DeliveryDate = DeliveryDay,
                Type = TradingPositionType.OFFER,
                QuantityKwh = 123.456m,
                PriceExpectationEurPerKwh = 0.09m,
            },
            idempotencyKey,
            TestContext.Current.CancellationToken);
        await client.SubmitPositionAsync(
            new TradingPositionRequest
            {
                DeliveryDate = DeliveryDay,
                Type = TradingPositionType.DEMAND,
                QuantityKwh = 12.5m,
            },
            Guid.Parse("df397fe3-e02f-4e56-9b57-3d9a09b7765a"),
            TestContext.Current.CancellationToken);
        var intervalStart = new DateTimeOffset(2026, 11, 28, 12, 15, 0, TimeSpan.Zero);
        var filters = new TradingPositionFilters
        {
            DeliveryDate = DeliveryDay,
            IntervalStart = intervalStart,
            Type = TradingPositionType.OFFER,
            Status = TradingPositionStatus.OPEN,
        };
        var positions = await client.ListPositionsAsync(filters, TestContext.Current.CancellationToken);
        var retrievedPosition = await client.GetPositionAsync(position.Id, TestContext.Current.CancellationToken);
        var updatedPosition = await client.UpdatePositionAsync(
            position.Id,
            new TradingPositionUpdate { QuantityKwh = 100m },
            TestContext.Current.CancellationToken);
        var cancelledPosition = await client.CancelPositionAsync(
            position.Id,
            TestContext.Current.CancellationToken);
        var allocations = await client.ListAllocationsAsync(
            DeliveryDay,
            new TradingAllocationFilters { IntervalStart = intervalStart },
            TestContext.Current.CancellationToken);
        var trades = await client.ListTradesAsync(
            DeliveryDay,
            new TradingTradeFilters
            {
                Direction = TradingDirection.PLATFORM_BUYS,
                IntervalStart = intervalStart,
                PositionId = position.Id,
            },
            TestContext.Current.CancellationToken);

        Assert.Equal(TradingIdentityRole.ENERGY_COMMUNITY, identity.Role);
        Assert.Equal(TradingEnergyCommunityStatus.ACTIVE, identity.EnergyCommunity?.Status);
        Assert.Equal(FakeTradingPlatform.EnergyCommunityId, identity.EnergyCommunity?.Id.ToString());
        Assert.Equal("Test community", energyCommunity.Name);
        Assert.Equal("Updated community", updatedCommunity.Name);
        Assert.Single(markets);
        Assert.Equal(TradingMarketStatus.OPEN, market.Status);
        Assert.Equal(0.1m, market.Prices?.BuyPriceEurPerKwh);
        Assert.Equal(TradingPositionStatus.OPEN, position.Status);
        Assert.Equal(position.Id, retriedPosition.Id);
        Assert.Equal(123.456m, position.QuantityKwh);
        Assert.Single(positions);
        Assert.Equal(position.Id, retrievedPosition.Id);
        Assert.Equal(100m, updatedPosition.QuantityKwh);
        Assert.Null(updatedPosition.PriceExpectationEurPerKwh);
        Assert.Equal(TradingPositionStatus.CANCELLED, cancelledPosition.Status);
        Assert.Equal(120.125m, Assert.Single(allocations).AllocatedKwh);
        Assert.Equal(TradingDirection.PLATFORM_BUYS, Assert.Single(trades).Direction);
        Assert.Equal(12.01m, trades[0].AmountEur);

        var posts = factory.TradingPlatform.Requests("/positions", HttpMethod.Post).ToArray();
        Assert.Collection(posts, _ => { }, _ => { }, _ => { });
        var post = posts[0];
        foreach (var repeatedPost in posts.Take(2))
        {
            Assert.Equal(FakeTradingPlatform.ApiKey, Header(repeatedPost, "X-API-Key"));
            Assert.Equal(idempotencyKey.ToString("D"), Header(repeatedPost, "Idempotency-Key"));
            Assert.True(Guid.TryParse(Header(repeatedPost, "X-Request-Id"), out _));
        }

        using var requestBody = JsonDocument.Parse(post.Body!);
        var root = requestBody.RootElement;
        Assert.Equal(FakeTradingPlatform.DeliveryDate, root.GetProperty("deliveryDate").GetString());
        Assert.Equal("OFFER", root.GetProperty("type").GetString());
        Assert.Equal(123.456m, root.GetProperty("quantityKwh").GetDecimal());
        Assert.Equal(0.09m, root.GetProperty("priceExpectationEurPerKwh").GetDecimal());
        Assert.False(root.TryGetProperty("energyCommunityId", out _));
        Assert.Equal(post.Body, posts[1].Body);
        using var demandBody = JsonDocument.Parse(posts[2].Body!);
        Assert.Equal("DEMAND", demandBody.RootElement.GetProperty("type").GetString());
        Assert.Equal(12.5m, demandBody.RootElement.GetProperty("quantityKwh").GetDecimal());
        Assert.False(demandBody.RootElement.TryGetProperty("priceExpectationEurPerKwh", out _));
        Assert.Equal(
            "df397fe3-e02f-4e56-9b57-3d9a09b7765a",
            Header(posts[2], "Idempotency-Key"));

        Assert.Single(factory.TradingPlatform.Requests("/me", HttpMethod.Get));
        Assert.Single(
            factory.TradingPlatform.Requests(
                $"/energy-communities/{FakeTradingPlatform.EnergyCommunityId}",
                HttpMethod.Get));
        Assert.Single(
            factory.TradingPlatform.Requests(
                $"/energy-communities/{FakeTradingPlatform.EnergyCommunityId}",
                HttpMethod.Put));
        Assert.Single(factory.TradingPlatform.Requests("/markets", HttpMethod.Get));
        Assert.Single(factory.TradingPlatform.Requests($"/markets/{FakeTradingPlatform.DeliveryDate}", HttpMethod.Get));
        Assert.Single(factory.TradingPlatform.Requests($"/positions/{FakeTradingPlatform.PositionId}", HttpMethod.Get));
        Assert.Single(factory.TradingPlatform.Requests($"/positions/{FakeTradingPlatform.PositionId}", HttpMethod.Put));
        Assert.Single(factory.TradingPlatform.Requests($"/positions/{FakeTradingPlatform.PositionId}", HttpMethod.Delete));
        Assert.Single(factory.TradingPlatform.Requests($"/markets/{FakeTradingPlatform.DeliveryDate}/allocations", HttpMethod.Get));
        Assert.Single(factory.TradingPlatform.Requests($"/markets/{FakeTradingPlatform.DeliveryDate}/trades", HttpMethod.Get));

        var marketListRequest = Assert.Single(factory.TradingPlatform.Requests("/markets", HttpMethod.Get));
        Assert.Contains("status=OPEN", marketListRequest.Url, StringComparison.Ordinal);
        var listRequest = Assert.Single(factory.TradingPlatform.Requests("/positions", HttpMethod.Get));
        Assert.Contains("deliveryDate=2026-11-28", listRequest.Url, StringComparison.Ordinal);
        Assert.Contains("intervalStart=2026-11-28T12%3A15%3A00.0000000%2B00%3A00", listRequest.Url, StringComparison.Ordinal);
        Assert.Contains("type=OFFER", listRequest.Url, StringComparison.Ordinal);
        Assert.Contains("status=OPEN", listRequest.Url, StringComparison.Ordinal);
        Assert.DoesNotContain("energyCommunityId", listRequest.Url, StringComparison.Ordinal);
        var updateRequest = Assert.Single(
            factory.TradingPlatform.Requests($"/positions/{FakeTradingPlatform.PositionId}", HttpMethod.Put));
        using var updateBody = JsonDocument.Parse(updateRequest.Body!);
        Assert.Equal(100m, updateBody.RootElement.GetProperty("quantityKwh").GetDecimal());
        Assert.False(updateBody.RootElement.TryGetProperty("priceExpectationEurPerKwh", out _));
        var allocationRequest = Assert.Single(
            factory.TradingPlatform.Requests($"/markets/{FakeTradingPlatform.DeliveryDate}/allocations", HttpMethod.Get));
        Assert.Contains("intervalStart=2026-11-28T12%3A15%3A00.0000000%2B00%3A00", allocationRequest.Url, StringComparison.Ordinal);
        var tradesRequest = Assert.Single(
            factory.TradingPlatform.Requests($"/markets/{FakeTradingPlatform.DeliveryDate}/trades", HttpMethod.Get));
        Assert.Contains("direction=PLATFORM_BUYS", tradesRequest.Url, StringComparison.Ordinal);
        Assert.Contains($"positionId={position.Id:D}", tradesRequest.Url, StringComparison.Ordinal);
        var communityUpdateRequest = Assert.Single(
            factory.TradingPlatform.Requests(
                $"/energy-communities/{FakeTradingPlatform.EnergyCommunityId}",
                HttpMethod.Put));
        using var profileBody = JsonDocument.Parse(communityUpdateRequest.Body!);
        Assert.Equal("Updated community", profileBody.RootElement.GetProperty("name").GetString());
        Assert.Equal("Updated test profile", profileBody.RootElement.GetProperty("description").GetString());

        foreach (var request in factory.TradingPlatform.AllRequests)
        {
            Assert.Equal(FakeTradingPlatform.ApiKey, Header(request, "X-API-Key"));
            Assert.True(Guid.TryParse(Header(request, "X-Request-Id"), out _));
        }
    }

    [Fact]
    public async Task Preserves_structured_platform_errors()
    {
        var client = factory.Services.GetRequiredService<ITradingPlatformClient>();

        var exception = await Assert.ThrowsAsync<TradingPlatformException>(() =>
            client.GetMarketAsync(new DateOnly(2026, 11, 29), TestContext.Current.CancellationToken));

        Assert.Equal(HttpStatusCode.Conflict, exception.StatusCode);
        Assert.Equal("MARKET_CLOSED", exception.ErrorCode);
        Assert.Equal("request-closed-001", exception.RequestId);
        Assert.DoesNotContain(FakeTradingPlatform.ApiKey, exception.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("2026-11-30", 401, "UNAUTHORIZED")]
    [InlineData("2026-12-01", 403, "FORBIDDEN")]
    [InlineData("2026-12-02", 404, "MARKET_NOT_FOUND")]
    [InlineData("2026-12-03", 429, "RATE_LIMITED")]
    [InlineData("2026-12-04", 503, "INTERNAL_ERROR")]
    public async Task Surfaces_platform_http_errors_without_retrying(string date, int statusCode, string errorCode)
    {
        var client = factory.Services.GetRequiredService<ITradingPlatformClient>();

        var exception = await Assert.ThrowsAsync<TradingPlatformException>(() =>
            client.GetMarketAsync(DateOnly.Parse(date), TestContext.Current.CancellationToken));

        Assert.Equal(statusCode, (int)exception.StatusCode);
        Assert.Equal(errorCode, exception.ErrorCode);
        Assert.Single(factory.TradingPlatform.Requests($"/markets/{date}", HttpMethod.Get));
        if (errorCode == "RATE_LIMITED")
        {
            Assert.Equal("10", exception.RetryAfter);
        }
    }

    [Fact]
    public async Task Reports_that_allocations_are_not_available_before_settlement()
    {
        var client = factory.Services.GetRequiredService<ITradingPlatformClient>();

        var exception = await Assert.ThrowsAsync<TradingPlatformException>(() =>
            client.ListAllocationsAsync(
                new DateOnly(2026, 12, 6),
                cancellationToken: TestContext.Current.CancellationToken));

        Assert.Equal(HttpStatusCode.Conflict, exception.StatusCode);
        Assert.Equal("MARKET_NOT_SETTLED", exception.ErrorCode);
    }

    [Fact]
    public async Task Applies_the_configured_request_timeout()
    {
        // The fake answers this market after 3 s; a client with a 1 s timeout gives up.
        using var services = factory.Build(TimeSpan.FromSeconds(1));
        var client = services.GetRequiredService<ITradingPlatformClient>();

        await Assert.ThrowsAsync<TaskCanceledException>(() =>
            client.GetMarketAsync(new DateOnly(2026, 12, 7), TestContext.Current.CancellationToken));
    }

    private static string Header(WireMock.IRequestMessage request, string name) =>
        request.Headers!.First(header => string.Equals(header.Key, name, StringComparison.OrdinalIgnoreCase))
            .Value.Single();
}
