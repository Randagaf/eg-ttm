using System.Text.Json.Nodes;
using EgTtm.TradingContract;

namespace EgTtm.TradingPlatform.Tests;

/// <summary>The contract checker itself, with valid and invalid requests and responses.</summary>
public sealed class OpenApiContractTests
{
    private static readonly OpenApiContract Contract = OpenApiContract.Default;

    private static Dictionary<string, string> Headers(params (string Name, string Value)[] headers) =>
        headers.ToDictionary(h => h.Name, h => h.Value, StringComparer.OrdinalIgnoreCase);

    private static readonly Dictionary<string, string> ApiKey = Headers(("X-API-Key", "key"));

    private static Dictionary<string, string> PostHeaders(string idempotencyKey = "a5e6457e-21c1-4f3a-a865-bac012b2ce90") =>
        Headers(("X-API-Key", "key"), ("Idempotency-Key", idempotencyKey));

    private static Dictionary<string, string> ResponseHeaders(string requestId = "r-1", string version = "0.3.1") =>
        Headers(("X-Request-Id", requestId), ("Api-Version", version));

    [Fact]
    public void Reads_the_contract_draft()
    {
        Assert.Equal("0.3.1", Contract.Version);
        Assert.Contains(Contract.Operations(), o => o.OperationId == "submitPosition" && o.Method == "POST" && o.Path == "/positions");
        Assert.Equal([201, 400, 401, 403, 404, 409, 500], Contract.DocumentedStatuses("POST", "/positions").Order());
    }

    [Fact]
    public void A_valid_offer_passes()
    {
        var errors = Contract.CheckRequest("POST", "/positions", PostHeaders(),
            """{"deliveryDate":"2026-11-20","type":"OFFER","quantityKwh":120.5,"priceExpectationEurPerKwh":0.09}""");

        Assert.Empty(errors);
    }

    [Theory]
    [InlineData("""{"deliveryDate":"2026-11-20","type":"OFFER","quantityKwh":1.2345}""", "x-maxDecimals")]       // > 3 decimals
    [InlineData("""{"deliveryDate":"2026-11-20","type":"OFFER","quantityKwh":0}""", "exclusiveMinimum")]
    [InlineData("""{"deliveryDate":"2026-11-20","type":"OFFER","quantityKwh":1000001}""", "maximum")]
    [InlineData("""{"deliveryDate":"2026-11-20","type":"DEMAND","quantityKwh":5,"priceExpectationEurPerKwh":0.1}""", "not")]
    [InlineData("""{"deliveryDate":"2026-11-20","type":"OFFER","quantityKwh":5,"comment":"x"}""", "additionalProperties")]
    [InlineData("""{"deliveryDate":"20.11.2026","type":"OFFER","quantityKwh":5}""", "pattern")]
    [InlineData("""{"deliveryDate":"2026-11-20","type":"BUY","quantityKwh":5}""", "enum")]
    [InlineData("""{"deliveryDate":"2026-11-20","type":"OFFER"}""", "required")]
    [InlineData("""{"deliveryDate":"2026-11-20","type":"OFFER","quantityKwh":5,"priceExpectationEurPerKwh":0.123456}""", "x-maxDecimals")]
    public void Invalid_position_bodies_are_reported(string body, string keyword)
    {
        var errors = Contract.CheckRequest("POST", "/positions", PostHeaders(), body);

        Assert.Contains(errors, e => e.Contains(keyword, StringComparison.Ordinal));
    }

    [Fact]
    public void Trailing_zeros_do_not_count_as_decimals()
    {
        var errors = Contract.CheckRequest("POST", "/positions", PostHeaders(),
            """{"deliveryDate":"2026-11-20","type":"OFFER","quantityKwh":120.1000}""");

        Assert.Empty(errors);
    }

    [Fact]
    public void Position_submission_needs_a_uuid_idempotency_key_and_credentials()
    {
        const string body = """{"deliveryDate":"2026-11-20","type":"OFFER","quantityKwh":5}""";

        Assert.Contains(Contract.CheckRequest("POST", "/positions", ApiKey, body), e => e.Contains("Idempotency-Key", StringComparison.Ordinal));
        Assert.Contains(Contract.CheckRequest("POST", "/positions", PostHeaders("not-a-uuid"), body), e => e.Contains("Idempotency-Key", StringComparison.Ordinal));
        Assert.Contains(
            Contract.CheckRequest("POST", "/positions", Headers(("Idempotency-Key", "a5e6457e-21c1-4f3a-a865-bac012b2ce90")), body),
            e => e.Contains("X-API-Key", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("/positions?deliveryDate=2026-11-28&intervalStart=2026-11-28T12%3A15%3A00Z&type=OFFER&status=OPEN", true)]
    [InlineData("/positions?intervalStart=2026-11-28T12%3A15%3A00.0000000%2B00%3A00", false)] // offset instead of Z
    [InlineData("/positions?intervalStart=2026-11-28T12%3A10%3A00Z", false)]                    // not a quarter hour
    [InlineData("/positions?status=DONE", false)]
    [InlineData("/positions?page=2", false)]                                                     // not in the contract
    [InlineData("/markets/2026-11-28/trades?direction=PLATFORM_BUYS&positionId=6b1a8f3e-2d94-4a77-9c1e-0f5e8a7b1234", true)]
    [InlineData("/markets/28.11.2026", false)]
    public void Query_and_path_parameters_follow_their_schemas(string pathAndQuery, bool valid)
    {
        var errors = Contract.CheckRequest("GET", pathAndQuery, ApiKey, body: null);

        Assert.Equal(valid, errors.Count == 0);
    }

    [Fact]
    public void Unknown_paths_and_methods_are_reported()
    {
        Assert.Contains(Contract.CheckRequest("GET", "/v1/positions", ApiKey, null), e => e.Contains("path not in the contract", StringComparison.Ordinal));
        Assert.Contains(Contract.CheckRequest("PATCH", "/positions", ApiKey, null), e => e.Contains("method not in the contract", StringComparison.Ordinal));
    }

    [Fact]
    public void A_documented_market_answer_passes()
    {
        var errors = Contract.CheckResponse("GET", "/markets/2026-11-20", 200, ResponseHeaders(),
            """{"deliveryDate":"2026-11-20","resolution":"DAY","status":"OPEN","closesAt":"2026-11-19T11:00:00Z","closedAt":null,"settledAt":null,"failureReason":null,"futureField":1}""");

        Assert.Empty(errors);
    }

    [Fact]
    public void Status_codes_the_operation_does_not_document_are_reported()
    {
        var conflict = Contract.CheckResponse("GET", "/markets/2026-11-20", 409, ResponseHeaders(),
            """{"code":"MARKET_CLOSED","message":"closed","requestId":"r-1"}""");
        var unavailable = Contract.CheckResponse("GET", "/markets/2026-11-20", 503, ResponseHeaders(),
            """{"code":"INTERNAL_ERROR","message":"x","requestId":"r-1"}""");

        Assert.Contains(conflict, e => e.Contains("not documented", StringComparison.Ordinal));
        Assert.Contains(unavailable, e => e.Contains("not documented", StringComparison.Ordinal));
    }

    [Fact]
    public void Response_headers_and_request_id_are_checked()
    {
        const string error = """{"code":"MARKET_NOT_FOUND","message":"No market","requestId":"r-1"}""";

        Assert.Contains(Contract.CheckResponse("GET", "/markets/2026-11-20", 404, Headers(("X-Request-Id", "r-1")), error),
            e => e.Contains("Api-Version", StringComparison.Ordinal));
        Assert.Contains(Contract.CheckResponse("GET", "/markets/2026-11-20", 404, ResponseHeaders(version: "0.2"), error),
            e => e.Contains("Api-Version", StringComparison.Ordinal));
        Assert.Contains(Contract.CheckResponse("GET", "/markets/2026-11-20", 404, ResponseHeaders(requestId: "other"), error),
            e => e.Contains("differs from the X-Request-Id", StringComparison.Ordinal));
        Assert.Contains(Contract.CheckResponse("GET", "/markets/2026-11-20", 404, ResponseHeaders(requestId: ""), error.Replace("r-1", "", StringComparison.Ordinal)),
            e => e.Contains("X-Request-Id", StringComparison.Ordinal));
        Assert.Empty(Contract.CheckResponse("GET", "/markets/2026-11-20", 404, ResponseHeaders(), error));
    }

    [Fact]
    public void A_null_price_expectation_is_not_allowed_in_a_position()
    {
        var errors = Contract.CheckSchema("Position",
            """
            {"id":"6b1a8f3e-2d94-4a77-9c1e-0f5e8a7b1234","energyCommunityId":"3f6c1c8e-5b1f-4c37-a8b1-1c6d9b9d2a10",
             "deliveryDate":"2026-11-20","intervalStart":null,"type":"OFFER","quantityKwh":100,
             "priceExpectationEurPerKwh":null,"status":"OPEN","rejectionReason":null,
             "createdAt":"2026-11-19T09:00:00Z","updatedAt":"2026-11-19T09:00:00Z"}
            """);

        Assert.NotEmpty(errors);
    }

    /// <summary>
    /// Every example in the contract must match its own schema. Proves the checker understands the
    /// file, and finds contradictions in the draft that we report to the IMC groups.
    /// </summary>
    [Fact]
    public void Every_example_in_the_contract_matches_its_schema()
    {
        var spec = Contract.Document;
        var failures = new List<string>();
        var checkedExamples = 0;
        foreach (var (method, path, operationId) in Contract.Operations())
        {
            var operation = spec["paths"]![path]![method.ToLowerInvariant()]!;
            var examplePath = path.Replace("{deliveryDate}", "2026-11-20", StringComparison.Ordinal)
                .Replace("{id}", "6b1a8f3e-2d94-4a77-9c1e-0f5e8a7b1234", StringComparison.Ordinal);

            foreach (var (name, value) in Examples(spec, operation["requestBody"]?["content"]?["application/json"]))
            {
                var headers = PostHeaders();
                checkedExamples++;
                failures.AddRange(Contract.CheckRequest(method, examplePath, headers, value)
                    .Where(e => e.Contains("request body", StringComparison.Ordinal))
                    .Select(e => $"{operationId} request example {name}: {e}"));
            }

            foreach (var (status, response) in operation["responses"]!.AsObject())
            {
                foreach (var (name, value) in Examples(spec, response!["content"]?["application/json"]))
                {
                    var requestId = JsonNode.Parse(value) is JsonObject o && o["requestId"] is JsonValue id ? id.GetValue<string>() : "r-1";
                    var headers = ResponseHeaders(requestId);
                    headers["Retry-After"] = "10";
                    checkedExamples++;
                    failures.AddRange(Contract.CheckResponse(method, examplePath, int.Parse(status), headers, value)
                        .Select(e => $"{operationId} {status} example {name}: {e}"));
                }
            }
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
        Assert.True(checkedExamples > 100, $"only {checkedExamples} examples found");
    }

    private static IEnumerable<(string Name, string Json)> Examples(JsonNode spec, JsonNode? mediaType)
    {
        if (mediaType?["examples"] is not JsonObject examples)
        {
            yield break;
        }

        foreach (var (name, example) in examples)
        {
            var resolved = example!["$ref"]?.GetValue<string>() is { } reference
                ? spec["components"]!["examples"]![reference.Split('/')[^1]]!
                : example;
            yield return (name, resolved["value"]!.ToJsonString());
        }
    }
}
