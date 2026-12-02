using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using WireMock.Server;

namespace EgTtm.TradingPlatform.Tests;

public sealed class FakeTradingPlatform : IDisposable
{
    public const string ApiKey = "integration-test-api-key";
    public const string DeliveryDate = "2026-11-28";
    public const string PositionId = "6b1a8f3e-2d94-4a77-9c1e-0f5e8a7b1234";
    public const string EnergyCommunityId = "3f6c1c8e-5b1f-4c37-a8b1-1c6d9b9d2a10";

    public FakeTradingPlatform()
    {
        Server = WireMockServer.Start();
        AnswerIdentity();
        AnswerEnergyCommunity();
        AnswerEnergyCommunityUpdate();
        AnswerMarkets();
        AnswerMarket();
        AnswerPosition();
        AnswerPositions();
        AnswerPositionById();
        AnswerPositionUpdate();
        AnswerPositionCancellation();
        AnswerAllocations();
        AnswerTrades();
        AnswerMarketError("2026-11-29", 409, "MARKET_CLOSED", "request-closed-001");
        AnswerMarketError("2026-11-30", 401, "UNAUTHORIZED", "request-unauthorized-001");
        AnswerMarketError("2026-12-01", 403, "FORBIDDEN", "request-forbidden-001");
        AnswerMarketError("2026-12-02", 404, "MARKET_NOT_FOUND", "request-not-found-001");
        AnswerMarketError("2026-12-03", 429, "RATE_LIMITED", "request-rate-limited-001", "10");
        AnswerMarketError("2026-12-04", 503, "INTERNAL_ERROR", "request-unavailable-001");
        AnswerNotSettled();
        AnswerDelayedMarket();
    }

    public WireMockServer Server { get; }

    // 127.0.0.1 instead of "localhost": on Windows the IPv6 attempt first costs about a second.
    public string Url => Server.Urls[0].Replace("localhost", "127.0.0.1", StringComparison.Ordinal);

    public IEnumerable<WireMock.IRequestMessage> AllRequests =>
        Server.LogEntries
            .Select(entry => entry.RequestMessage)
            .OfType<WireMock.IRequestMessage>();

    public IEnumerable<WireMock.IRequestMessage> Requests(string path, HttpMethod method) =>
        AllRequests
            .Where(request => request.Path == path && request.Method == method.Method);

    public void Dispose() => Server.Stop();

    private void AnswerIdentity() =>
        Server.Given(Request.Create().WithPath("/me").UsingGet())
            .RespondWith(Json(
                $$"""
                {
                  "role": "ENERGY_COMMUNITY",
                  "energyCommunity": {
                    "id": "{{EnergyCommunityId}}",
                    "email": "eg@example.test",
                    "communityCode": "eg-test",
                    "name": "Test community",
                    "description": "Integration test",
                    "status": "ACTIVE",
                    "createdAt": "2026-11-17T08:00:00Z",
                    "updatedAt": "2026-11-17T09:30:00Z"
                  }
                }
                """));

    private void AnswerEnergyCommunity() =>
        Server.Given(Request.Create().WithPath($"/energy-communities/{EnergyCommunityId}").UsingGet())
            .RespondWith(Json(EnergyCommunityJson("Test community", "Integration test")));

    private void AnswerEnergyCommunityUpdate() =>
        Server.Given(Request.Create().WithPath($"/energy-communities/{EnergyCommunityId}").UsingPut())
            .RespondWith(Json(EnergyCommunityJson("Updated community", "Updated test profile")));

    private void AnswerMarkets() =>
        Server.Given(Request.Create().WithPath("/markets").UsingGet())
            .RespondWith(Json(
                $$"""
                [
                  {
                    "deliveryDate": "{{DeliveryDate}}",
                    "resolution": "DAY",
                    "status": "OPEN",
                    "closesAt": "2026-11-27T11:00:00Z"
                  }
                ]
                """));

    private void AnswerMarket() =>
        Server.Given(Request.Create().WithPath($"/markets/{DeliveryDate}").UsingGet())
            .RespondWith(Json($$"""
                {
                  "deliveryDate": "{{DeliveryDate}}",
                  "resolution": "DAY",
                  "status": "OPEN",
                  "prices": {
                    "deliveryDate": "{{DeliveryDate}}",
                    "buyPriceEurPerKwh": 0.1,
                    "sellPriceEurPerKwh": 0.14,
                    "reservePriceEurPerKwh": 0.2
                  },
                  "closesAt": "2026-11-27T11:00:00Z",
                  "closedAt": null,
                  "settledAt": null,
                  "newOptionalField": "ignored by the client"
                }
                """));

    private void AnswerPosition() =>
        Server.Given(Request.Create().WithPath("/positions").UsingPost())
            .RespondWith(Json(PositionJson("OPEN", 123.456m, 0.09m), 201));

    private void AnswerPositions() =>
        Server.Given(Request.Create().WithPath("/positions").UsingGet())
            .RespondWith(Json($"[{PositionJson("OPEN", 123.456m, 0.09m)}]"));

    private void AnswerPositionById() =>
        Server.Given(Request.Create().WithPath($"/positions/{PositionId}").UsingGet())
            .RespondWith(Json(PositionJson("OPEN", 123.456m, 0.09m)));

    private void AnswerPositionUpdate() =>
        Server.Given(Request.Create().WithPath($"/positions/{PositionId}").UsingPut())
            .RespondWith(Json(PositionJson("OPEN", 100m, null)));

    private void AnswerPositionCancellation() =>
        Server.Given(Request.Create().WithPath($"/positions/{PositionId}").UsingDelete())
            .RespondWith(Json(PositionJson("CANCELLED", 123.456m, 0.09m)));

    private void AnswerAllocations() =>
        Server.Given(Request.Create().WithPath($"/markets/{DeliveryDate}/allocations").UsingGet())
            .RespondWith(Json($$"""
                [
                  {
                    "deliveryDate": "{{DeliveryDate}}",
                    "intervalStart": null,
                    "positionId": "6b1a8f3e-2d94-4a77-9c1e-0f5e8a7b1234",
                    "energyCommunityId": "3f6c1c8e-5b1f-4c37-a8b1-1c6d9b9d2a10",
                    "type": "OFFER",
                    "requestedKwh": 123.456,
                    "allocatedKwh": 120.125,
                    "reason": "PARTIALLY_ALLOCATED"
                  }
                ]
                """));

    private void AnswerTrades() =>
        Server.Given(Request.Create().WithPath($"/markets/{DeliveryDate}/trades").UsingGet())
            .RespondWith(Json($$"""
                [
                  {
                    "id": "9d2e7a41-0c55-4b8e-9a3f-52c1d8e4f7b6",
                    "deliveryDate": "{{DeliveryDate}}",
                    "intervalStart": null,
                    "positionId": "6b1a8f3e-2d94-4a77-9c1e-0f5e8a7b1234",
                    "energyCommunityId": "3f6c1c8e-5b1f-4c37-a8b1-1c6d9b9d2a10",
                    "direction": "PLATFORM_BUYS",
                    "fromReserve": false,
                    "quantityKwh": 120.125,
                    "priceEurPerKwh": 0.1,
                    "amountEur": 12.01,
                    "createdAt": "2026-11-27T11:00:05Z"
                  }
                ]
                """));

    private void AnswerMarketError(string deliveryDate, int statusCode, string code, string requestId, string? retryAfter = null)
    {
        var response = Json(
            $$"""{"code":"{{code}}","message":"{{code}}","requestId":"{{requestId}}"}""",
            statusCode);
        if (retryAfter is not null)
        {
            response.WithHeader("Retry-After", retryAfter);
        }

        Server.Given(Request.Create().WithPath($"/markets/{deliveryDate}").UsingGet())
            .RespondWith(response);
    }

    private void AnswerNotSettled() =>
        Server.Given(Request.Create().WithPath("/markets/2026-12-06/allocations").UsingGet())
            .RespondWith(Json(
                """{"code":"MARKET_NOT_SETTLED","message":"The market is not settled.","requestId":"request-not-settled-001"}""",
                409));

    private void AnswerDelayedMarket() =>
        Server.Given(Request.Create().WithPath("/markets/2026-12-07").UsingGet())
            .RespondWith(Json(
                    $$"""{"deliveryDate":"2026-12-07","resolution":"DAY","status":"OPEN","closesAt":"2026-12-06T11:00:00Z"}""")
                .WithDelay(TimeSpan.FromSeconds(3)));

    private static string PositionJson(string status, decimal quantity, decimal? price) =>
        $$"""
        {
          "id": "{{PositionId}}",
          "energyCommunityId": "{{EnergyCommunityId}}",
          "deliveryDate": "{{DeliveryDate}}",
          "intervalStart": null,
          "type": "OFFER",
          "quantityKwh": {{quantity.ToString(System.Globalization.CultureInfo.InvariantCulture)}},
          "priceExpectationEurPerKwh": {{(price?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "null")}},
          "status": "{{status}}",
          "rejectionReason": null,
          "createdAt": "2026-11-27T09:00:00Z",
          "updatedAt": "2026-11-27T09:00:00Z"
        }
        """;

    private static string EnergyCommunityJson(string name, string description) =>
        $$"""
        {
          "id": "{{EnergyCommunityId}}",
          "email": "eg@example.test",
          "communityCode": "eg-test",
          "name": "{{name}}",
          "description": "{{description}}",
          "status": "ACTIVE",
          "createdAt": "2026-11-17T08:00:00Z",
          "updatedAt": "2026-11-17T09:30:00Z"
        }
        """;

    private static IResponseBuilder Json(string body, int statusCode = 200) =>
        Response.Create()
            .WithStatusCode(statusCode)
            .WithHeader("Content-Type", "application/json")
            .WithHeader("X-Request-Id", "fake-response-request-id")
            .WithHeader("Api-Version", "0.3.1")
            .WithBody(body);
}

/// <summary>The client from <c>AddTradingPlatform</c>, configured against <see cref="FakeTradingPlatform"/>.</summary>
public sealed class FakeTradingPlatformFactory : IDisposable
{
    private readonly ServiceProvider _services;

    public FakeTradingPlatformFactory()
    {
        _services = Build(TimeSpan.FromSeconds(10));
    }

    /// <summary>A second client against the same fake with its own timeout (for the timeout test).</summary>
    public ServiceProvider Build(TimeSpan requestTimeout)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["TradingPlatform:Enabled"] = "true",
                ["TradingPlatform:BaseUrl"] = TradingPlatform.Url,
                ["TradingPlatform:ApiKey"] = FakeTradingPlatform.ApiKey,
                ["TradingPlatform:RequestTimeout"] = requestTimeout.ToString("c", System.Globalization.CultureInfo.InvariantCulture),
            })
            .Build();
        return new ServiceCollection()
            .AddLogging()
            .AddTradingPlatform(configuration)
            .BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
    }

    public FakeTradingPlatform TradingPlatform { get; } = new();

    public IServiceProvider Services => _services;

    public void Dispose()
    {
        _services.Dispose();
        TradingPlatform.Dispose();
    }
}
