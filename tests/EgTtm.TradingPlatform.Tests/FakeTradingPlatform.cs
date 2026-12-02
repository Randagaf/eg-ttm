using System.Globalization;
using EgTtm.TradingContract;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using WireMock;
using WireMock.Matchers;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using WireMock.Server;

namespace EgTtm.TradingPlatform.Tests;

/// <summary>
/// Static answers of a trading platform for the client tests (WireMock). The answers follow contract
/// draft 0.3.1 and are checked with <see cref="OpenApiContract"/>; for a platform with real state and
/// rules use the simulator (tools/TradingPlatformSimulator). Scenario:
/// <list type="bullet">
/// <item>2026-11-28: day market OPEN, our offer <see cref="PositionId"/> OPEN.</item>
/// <item>2026-11-20: day market SETTLED (contract example), our offer <see cref="SettledPositionId"/> PROCESSED,
/// partly allocated, one trade.</item>
/// <item>2026-11-21: quarter-hour market (filters with intervalStart).</item>
/// <item>Errors of GET /markets/{date}: 11-30 401, 12-01 403, 12-02 404, 12-03 429, 12-04 500; 12-07 answers after 3 s.</item>
/// <item>POST /positions for 2026-11-29: 409 MARKET_CLOSED. Allocations of 2026-12-06: 409 MARKET_NOT_SETTLED.</item>
/// <item>Every request without the right X-API-Key: 401; POST /positions without Idempotency-Key: 400.</item>
/// </list>
/// </summary>
public sealed class FakeTradingPlatform : IDisposable
{
    public const string ApiKey = "integration-test-api-key";
    public const string DeliveryDate = "2026-11-28";
    public const string SettledDeliveryDate = "2026-11-20";
    public const string QuarterHourDeliveryDate = "2026-11-21";
    public const string PositionId = "6b1a8f3e-2d94-4a77-9c1e-0f5e8a7b1234";
    public const string SettledPositionId = "0d4c3b2a-1f0e-4d9c-8b7a-6f5e4d3c2b1a";
    public const string EnergyCommunityId = "3f6c1c8e-5b1f-4c37-a8b1-1c6d9b9d2a10";

    /// <summary>Placeholder in answer bodies for the request ID the client sent (response templating).</summary>
    private const string RequestIdPlaceholder = "@REQUEST_ID@";

    public FakeTradingPlatform()
    {
        Server = WireMockServer.Start();

        // Lowest priority (highest number): anything without the right API key.
        Server.Given(Request.Create().WithPath(new WildcardMatcher("*")).UsingAnyMethod())
            .AtPriority(100)
            .RespondWith(Error(401, "UNAUTHORIZED", "API key or token is missing, invalid or expired."));

        AnswerIdentity();
        AnswerEnergyCommunity();
        AnswerMarkets();
        AnswerPositions();
        AnswerSettlement();
        AnswerErrors();
    }

    public WireMockServer Server { get; }

    // 127.0.0.1 instead of "localhost": on Windows the IPv6 attempt first costs about a second.
    public string Url => Server.Urls[0].Replace("localhost", "127.0.0.1", StringComparison.Ordinal);

    public IEnumerable<IRequestMessage> AllRequests =>
        Server.LogEntries
            .Select(entry => entry.RequestMessage)
            .OfType<IRequestMessage>();

    public IEnumerable<IRequestMessage> Requests(string path, HttpMethod method) =>
        AllRequests
            .Where(request => request.Path == path && request.Method == method.Method);

    /// <summary>Every exchange so far, checked against the contract; empty means all conform.</summary>
    public IReadOnlyList<string> ContractViolations(Func<IRequestMessage, int, bool>? allowUndocumented = null)
    {
        var violations = new List<string>();
        foreach (var entry in Server.LogEntries)
        {
            var request = entry.RequestMessage!;
            var response = entry.ResponseMessage!;
            var pathAndQuery = request.Path + (string.IsNullOrEmpty(request.RawQuery) ? string.Empty : "?" + request.RawQuery.TrimStart('?'));
            var status = Convert.ToInt32(response.StatusCode, CultureInfo.InvariantCulture);
            var requestHeaders = request.Headers!.ToDictionary(h => h.Key, h => h.Value.ToString()!, StringComparer.OrdinalIgnoreCase);
            var responseHeaders = (response.Headers ?? new Dictionary<string, WireMock.Types.WireMockList<string>>())
                .ToDictionary(h => h.Key, h => h.Value.ToString()!, StringComparer.OrdinalIgnoreCase);

            violations.AddRange(OpenApiContract.Default.CheckRequest(request.Method, pathAndQuery, requestHeaders, request.Body));
            var responseViolations = OpenApiContract.Default.CheckResponse(
                request.Method, pathAndQuery, status, responseHeaders, response.BodyData?.BodyAsString);
            if (allowUndocumented?.Invoke(request, status) == true)
            {
                responseViolations = [.. responseViolations.Where(v => !v.Contains("not documented", StringComparison.Ordinal))];
            }

            violations.AddRange(responseViolations);
        }

        return violations;
    }

    public void Dispose() => Server.Stop();

    private static IRequestBuilder Authorized(string path) =>
        Request.Create().WithPath(path).WithHeader("X-API-Key", ApiKey);

    private void AnswerIdentity() =>
        Server.Given(Authorized("/me").UsingGet())
            .RespondWith(Json($$"""{"role":"ENERGY_COMMUNITY","energyCommunity":{{EnergyCommunityJson("Test community", "Integration test")}}}"""));

    private void AnswerEnergyCommunity()
    {
        Server.Given(Authorized($"/energy-communities/{EnergyCommunityId}").UsingGet())
            .RespondWith(Json(EnergyCommunityJson("Test community", "Integration test")));
        Server.Given(Authorized($"/energy-communities/{EnergyCommunityId}").UsingPut())
            .RespondWith(Json(EnergyCommunityJson("Updated community", "Updated test profile")));
    }

    private void AnswerMarkets()
    {
        Server.Given(Authorized("/markets").UsingGet())
            .RespondWith(Json($"[{OpenMarketJson}]"));
        Server.Given(Authorized($"/markets/{DeliveryDate}").UsingGet())
            .RespondWith(Json(OpenMarketJson.Replace("\"closedAt\"", "\"newOptionalField\":\"ignored by the client\",\"closedAt\"", StringComparison.Ordinal)));
        Server.Given(Authorized($"/markets/{SettledDeliveryDate}").UsingGet())
            .RespondWith(Json($$"""
                {"deliveryDate":"{{SettledDeliveryDate}}","resolution":"DAY","status":"SETTLED",
                 "prices":{"deliveryDate":"{{SettledDeliveryDate}}","buyPriceEurPerKwh":0.1,"sellPriceEurPerKwh":0.14,"reservePriceEurPerKwh":0.2},
                 "closesAt":"2026-11-19T11:00:00Z","closedAt":"2026-11-19T11:00:02Z","settledAt":"2026-11-19T11:00:05Z","failureReason":null}
                """));
        // Delivered after 3 s, for the timeout test.
        Server.Given(Authorized("/markets/2026-12-07").UsingGet())
            .RespondWith(Json("""{"deliveryDate":"2026-12-07","resolution":"DAY","status":"OPEN","closesAt":"2026-12-06T11:00:00Z"}""")
                .WithDelay(TimeSpan.FromSeconds(3)));
    }

    private void AnswerPositions()
    {
        // POST: with Idempotency-Key the position (same answer for a repeated key); without it 400.
        Server.Given(Authorized("/positions").UsingPost().WithHeader("Idempotency-Key", "*"))
            .AtPriority(10)
            .RespondWith(Json(PositionJson(PositionId, DeliveryDate, "OFFER", "OPEN", 123.456m, 0.09m), 201));
        Server.Given(Authorized("/positions").UsingPost().WithHeader("Idempotency-Key", "*")
                .WithBody(new JsonPartialMatcher("""{"type":"DEMAND"}""")))
            .AtPriority(5)
            .RespondWith(Json(PositionJson("9a8b7c6d-5e4f-4a3b-9c2d-1e0f9a8b7c6d", DeliveryDate, "DEMAND", "OPEN", 12.5m, null), 201));
        Server.Given(Authorized("/positions").UsingPost().WithHeader("Idempotency-Key", "*")
                .WithBody(new JsonPartialMatcher("""{"deliveryDate":"2026-11-29"}""")))
            .AtPriority(1)
            .RespondWith(Error(409, "MARKET_CLOSED", "The market is already closed."));
        Server.Given(Authorized("/positions").UsingPost())
            .AtPriority(50)
            .RespondWith(Error(400, "VALIDATION_FAILED", "At least one field is invalid.",
                """[{"field":"header:Idempotency-Key","code":"VALIDATION_FAILED","message":"Idempotency-Key is required and must be a UUID."}]"""));

        Server.Given(Authorized("/positions").UsingGet())
            .RespondWith(Json($"[{PositionJson(PositionId, DeliveryDate, "OFFER", "OPEN", 123.456m, 0.09m)}]"));
        Server.Given(Authorized($"/positions/{PositionId}").UsingGet())
            .RespondWith(Json(PositionJson(PositionId, DeliveryDate, "OFFER", "OPEN", 123.456m, 0.09m)));
        // PUT without priceExpectationEurPerKwh: the position has none afterwards (contract).
        Server.Given(Authorized($"/positions/{PositionId}").UsingPut())
            .RespondWith(Json(PositionJson(PositionId, DeliveryDate, "OFFER", "OPEN", 100m, null)));
        Server.Given(Authorized($"/positions/{PositionId}").UsingDelete())
            .RespondWith(Json(PositionJson(PositionId, DeliveryDate, "OFFER", "CANCELLED", 100m, null)));
    }

    private void AnswerSettlement()
    {
        Server.Given(Authorized($"/markets/{SettledDeliveryDate}/allocations").UsingGet())
            .RespondWith(Json($$"""
                [{"deliveryDate":"{{SettledDeliveryDate}}","intervalStart":null,"positionId":"{{SettledPositionId}}",
                  "energyCommunityId":"{{EnergyCommunityId}}","type":"OFFER","requestedKwh":123.456,"allocatedKwh":120.125,
                  "reason":"PARTIALLY_ALLOCATED"}]
                """));
        Server.Given(Authorized($"/markets/{SettledDeliveryDate}/trades").UsingGet())
            .RespondWith(Json($$"""
                [{"id":"9d2e7a41-0c55-4b8e-9a3f-52c1d8e4f7b6","deliveryDate":"{{SettledDeliveryDate}}","intervalStart":null,
                  "positionId":"{{SettledPositionId}}","energyCommunityId":"{{EnergyCommunityId}}","direction":"PLATFORM_BUYS",
                  "fromReserve":false,"quantityKwh":120.125,"priceEurPerKwh":0.1,"amountEur":12.01,"createdAt":"2026-11-19T11:00:05Z"}]
                """));
        Server.Given(Authorized("/markets/2026-12-06/allocations").UsingGet())
            .RespondWith(Error(409, "MARKET_NOT_SETTLED", "The market result is not available yet."));
    }

    private void AnswerErrors()
    {
        MarketError("2026-11-30", 401, "UNAUTHORIZED", "API key or token is missing, invalid or expired.");
        MarketError("2026-12-01", 403, "ENERGY_COMMUNITY_NOT_ACTIVE", "The energy community is not active (pending approval or suspended).");
        MarketError("2026-12-02", 404, "MARKET_NOT_FOUND", "No market exists for the delivery date.");
        // 429 is in the contract's check order for every endpoint, but not documented for this
        // operation (open question, docu/data-contract.md); the client must cope with it anyway.
        MarketError("2026-12-03", 429, "RATE_LIMITED", "Too many requests. Retry after the time given in Retry-After.", retryAfter: "10");
        MarketError("2026-12-04", 500, "INTERNAL_ERROR", "Internal error.");
    }

    private void MarketError(string deliveryDate, int status, string code, string message, string? retryAfter = null) =>
        Server.Given(Authorized($"/markets/{deliveryDate}").UsingGet())
            .RespondWith(Error(status, code, message, retryAfter: retryAfter));

    private const string OpenMarketJson = $$"""
        {"deliveryDate":"{{DeliveryDate}}","resolution":"DAY","status":"OPEN",
         "prices":{"deliveryDate":"{{DeliveryDate}}","buyPriceEurPerKwh":0.1,"sellPriceEurPerKwh":0.14,"reservePriceEurPerKwh":0.2},
         "closesAt":"2026-11-27T11:00:00Z","closedAt":null,"settledAt":null,"failureReason":null}
        """;

    private static string PositionJson(string id, string deliveryDate, string type, string status, decimal quantity, decimal? price) =>
        $$"""
        {"id":"{{id}}","energyCommunityId":"{{EnergyCommunityId}}","deliveryDate":"{{deliveryDate}}","intervalStart":null,
         "type":"{{type}}","quantityKwh":{{quantity.ToString(CultureInfo.InvariantCulture)}},
         {{(price is null ? string.Empty : $"\"priceExpectationEurPerKwh\":{price.Value.ToString(CultureInfo.InvariantCulture)},")}}
         "status":"{{status}}","rejectionReason":null,"createdAt":"2026-11-27T09:00:00Z","updatedAt":"2026-11-27T09:00:00Z"}
        """;

    private static string EnergyCommunityJson(string name, string description) =>
        $$"""
        {"id":"{{EnergyCommunityId}}","email":"eg@example.test","communityCode":"eg-test","name":"{{name}}",
         "description":"{{description}}","status":"ACTIVE","createdAt":"2026-11-17T08:00:00Z","updatedAt":"2026-11-17T09:30:00Z"}
        """;

    private static IResponseBuilder Error(int status, string code, string message, string? details = null, string? retryAfter = null) =>
        Json(
            details is null
                ? $$"""{"code":"{{code}}","message":"{{message}}","requestId":"{{RequestIdPlaceholder}}"}"""
                : $$"""{"code":"{{code}}","message":"{{message}}","requestId":"{{RequestIdPlaceholder}}","details":{{details}}}""",
            status,
            retryAfter);

    // The X-Request-Id of the request goes into the answer (header and error body), as the contract
    // asks; without one the server makes up a UUID.
    private static IResponseBuilder Json(string body, int statusCode = 200, string? retryAfter = null) =>
        Response.Create().WithCallback(request =>
        {
            var requestId = request.Headers?.FirstOrDefault(h => string.Equals(h.Key, "X-Request-Id", StringComparison.OrdinalIgnoreCase)).Value?.FirstOrDefault()
                ?? Guid.NewGuid().ToString("D");
            var headers = new Dictionary<string, WireMock.Types.WireMockList<string>>
            {
                ["Content-Type"] = new("application/json"),
                ["X-Request-Id"] = new(requestId),
                ["Api-Version"] = new("0.3.1"),
            };
            if (retryAfter is not null)
            {
                headers["Retry-After"] = new(retryAfter);
            }

            return new WireMock.ResponseMessage
            {
                StatusCode = statusCode,
                Headers = headers,
                BodyData = new WireMock.Util.BodyData
                {
                    BodyAsString = body.Replace(RequestIdPlaceholder, requestId, StringComparison.Ordinal),
                    DetectedBodyType = WireMock.Types.BodyType.String,
                },
            };
        });
}

/// <summary>The client from <c>AddTradingPlatform</c>, configured against <see cref="FakeTradingPlatform"/>.</summary>
public sealed class FakeTradingPlatformFactory : IDisposable
{
    private readonly ServiceProvider _services;

    public FakeTradingPlatformFactory()
    {
        _services = Build(TimeSpan.FromSeconds(10));
    }

    public FakeTradingPlatform TradingPlatform { get; } = new();

    public IServiceProvider Services => _services;

    /// <summary>A further client against the same fake with its own timeout or API key.</summary>
    public ServiceProvider Build(TimeSpan requestTimeout, string apiKey = FakeTradingPlatform.ApiKey)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["TradingPlatform:Enabled"] = "true",
                ["TradingPlatform:BaseUrl"] = TradingPlatform.Url,
                ["TradingPlatform:ApiKey"] = apiKey,
                ["TradingPlatform:RequestTimeout"] = requestTimeout.ToString("c", CultureInfo.InvariantCulture),
            })
            .Build();
        return new ServiceCollection()
            .AddLogging()
            .AddTradingPlatform(configuration)
            .BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
    }

    public void Dispose()
    {
        _services.Dispose();
        TradingPlatform.Dispose();
    }
}
