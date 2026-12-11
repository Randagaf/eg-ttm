using System.Globalization;
using WireMock.Matchers;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using WireMock.Server;

namespace EgDashboard.IntegrationTests;

/// <summary>
/// A local stand-in for OctoMesh (identity + GraphQL of tenant eg-ttm) built with WireMock.Net.
/// Answers are shaped like the real ones (see docu/data-contract.md, section 5). The identity part
/// also publishes a discovery document and signing keys and issues signed access tokens
/// (FakeOctoMesh.Identity.cs).
/// </summary>
public sealed partial class FakeOctoMesh : IDisposable
{
    public const string Token = "fake-access-token";
    public const string GraphQlPath = "/tenants/eg-ttm/GraphQL";

    private static readonly Guid TokenMapping = Guid.Parse("6f1f2a2e-0c1d-4f55-9a52-6a7c1b0e7d01");

    public FakeOctoMesh()
    {
        Server = WireMockServer.Start();
        Server.Given(Request.Create().WithPath("/connect/token").UsingPost())
            .WithGuid(TokenMapping)
            .RespondWith(Json($$"""{"access_token":"{{Token}}","expires_in":3600,"token_type":"Bearer"}"""));
        AnswerDiscovery();
        AnswerMasterData();
        AnswerDaySums(allocated: true);
        AnswerDayProfile();
        AnswerQualityCounts();
        AnswerMeterValues();
    }

    public WireMockServer Server { get; }

    public string Url => Server.Urls[0];

    public int Requests(string operation) =>
        Logged(GraphQlPath).Count(r => r.Body?.Contains($"query {operation}", StringComparison.Ordinal) == true);

    public int TokenRequests => Logged("/connect/token").Count();

    public IEnumerable<string?> Authorizations => Logged(GraphQlPath)
        .Select(r => r.Headers is { } headers && headers.TryGetValue("Authorization", out var v) ? v.FirstOrDefault() : null);

    private IEnumerable<WireMock.IRequestMessage> Logged(string path) =>
        Server.LogEntries.Select(e => e.RequestMessage).OfType<WireMock.IRequestMessage>().Where(r => r.Path == path);

    public void AnswerDaySums(bool allocated)
    {
        var rows = new List<string> { SumRow("1-1:1.9.0 G.01", 497.873857, 2400), SumRow("1-1:2.9.0 G.01", 450.39654600000003, 576) };
        if (allocated)
        {
            rows.Add(SumRow("1-1:2.9.0 G.03", 122.99000000000001, 2400));
            rows.Add(SumRow("1-1:2.9.0 G.01T", 450.284, 576));
            rows.Add(SumRow("1-1:2.9.0 P.01T", 327.294, 576));
        }

        Graph("DaySums", Grouping(rows));
    }

    /// <summary>Two quarter hours of 02.11.2026 (Vienna) with values; the rest of the day is empty.</summary>
    public void AnswerDayProfile() => Graph("DayProfile", Grouping(
    [
        Cells(("window_start", "\"2026-11-02T11:00:00Z\""), ("obisCode", "\"1-1:2.9.0 G.01\""), ("amountvalue_sum", "18.973916")),
        Cells(("window_start", "\"2026-11-02T11:00:00Z\""), ("obisCode", "\"1-1:1.9.0 G.01\""), ("amountvalue_sum", "5.1")),
        Cells(("window_start", "\"2026-11-02T11:00:00Z\""), ("obisCode", "\"1-1:2.9.0 G.03\""), ("amountvalue_sum", "5.1")),
    ]));

    /// <summary>All expected values of the five anchors on a 96-slot day, measured (L1).</summary>
    public void AnswerQualityCounts() => Graph("QualityCounts", Grouping(
        new[] { "1-1:1.9.0 G.01", "1-1:2.9.0 G.03", "1-1:2.9.0 G.01", "1-1:2.9.0 G.01T", "1-1:2.9.0 P.01T" }
            .Select(obis => Cells(("obisCode", $"\"{obis}\""), ("dataQuality", "\"L1\""), ("amountvalue_count", "96")))));

    /// <summary>One value of the consumer's consumption anchor; the rest of the day is missing (gaps).</summary>
    public void AnswerMeterValues() => Graph("MeterValues",
        "{\"data\":{\"streamData\":{\"transientStreamDataQuery\":{\"simple\":{\"items\":[{\"rows\":{\"pageInfo\":{\"hasNextPage\":false,\"endCursor\":\"x\"},\"items\":[{\"rtId\":\"c1-g01\","
        + Cells(("window_start", "\"2026-11-02T08:00:00Z\""), ("amount.value", "0.75"), ("obisCode", "\"1-1:1.9.0 G.01\""), ("dataQuality", "\"L1\""))[1..]
        + "]}}]}}}}}");

    /// <summary>Every DaySums query answers with a GraphQL error (HTTP 200).</summary>
    public void FailDaySums() =>
        Graph("DaySums", """{"errors":[{"message":"Invalid column paths: obisCode","extensions":{"code":"ASSET1004"}}],"data":null}""");

    /// <summary>The identity service is down: every token request fails with 503.</summary>
    public void FailTokens()
    {
        Server.DeleteMapping(TokenMapping);
        Server.Given(Request.Create().WithPath("/connect/token").UsingPost())
            .RespondWith(Response.Create().WithStatusCode(503));
    }

    public void Dispose()
    {
        Server.Stop();
        _signingKey.Dispose();
    }

    private void AnswerMasterData()
    {
        Graph("Consumers", """
            {"data":{"runtime":{"energyCommunityConsumer":{"pageInfo":{"hasNextPage":false,"endCursor":"c"},"items":[
              {"rtId":"c1","meteringPointNumber":"AT0099990000001021000000000000023","name":"Haushalt 023","state":"ACTIVE","partitionFactor":100,
               "meteringDataSource":"SIMULATED","energyConsumption":4000,
               "parent":{"items":[{"name":"Haus 023","customer":{"items":[{"customerNumber":"20023"}]}}]},
               "children":{"items":[{"rtId":"c1-g01","obisCode":"1-1:1.9.0 G.01"},{"rtId":"c1-g03","obisCode":"1-1:2.9.0 G.03"}]}}]}}}}
            """);
        Graph("Producers", """
            {"data":{"runtime":{"energyCommunityProducer":{"pageInfo":{"hasNextPage":false,"endCursor":"p"},"items":[
              {"rtId":"p1","meteringPointNumber":"AT0099990000001022000000000000002","name":"PV-Anlage 002","state":"ACTIVE","partitionFactor":100,
               "meteringDataSource":"SIMULATED","energyProductionCapacity":30,"productionType":"SOLAR",
               "parent":{"items":[{"name":"PV 027","customer":{"items":[{"customerNumber":"20027"}]}}]},
               "children":{"items":[{"rtId":"p1-g01","obisCode":"1-1:2.9.0 G.01"},{"rtId":"p1-g01t","obisCode":"1-1:2.9.0 G.01T"},{"rtId":"p1-p01t","obisCode":"1-1:2.9.0 P.01T"}]}}]}}}}
            """);
    }

    private void Graph(string operation, string body) =>
        Server.Given(Request.Create().WithPath(GraphQlPath).UsingPost().WithBody(new WildcardMatcher($"*query {operation}*")))
            .RespondWith(Json(body));

    private static IResponseBuilder Json(string body) =>
        Response.Create().WithStatusCode(200).WithHeader("Content-Type", "application/json").WithBody(body);

    private static string Cells(params (string Path, string Json)[] cells) =>
        "{\"cells\":{\"items\":[" + string.Join(',', cells.Select(c => $"{{\"attributePath\":\"{c.Path}\",\"value\":{c.Json}}}")) + "]}}";

    private static string SumRow(string obis, double kwh, int count) =>
        string.Create(CultureInfo.InvariantCulture,
            $$$"""{"cells":{"items":[{"attributePath":"obisCode","value":"{{{obis}}}"},{"attributePath":"amountvalue_sum","value":{{{kwh:R}}}},{"attributePath":"amountvalue_count","value":{{{count}}}}]}}""");

    private static string Grouping(IEnumerable<string> rows) =>
        """{"data":{"streamData":{"transientStreamDataQuery":{"groupingAggregation":{"items":[{"rows":{"pageInfo":{"hasNextPage":false},"items":["""
        + string.Join(',', rows)
        + "]}}]}}}}}";
}

/// <summary>The data cache service wired to a <see cref="FakeOctoMesh"/>.</summary>
public class FakeOctoMeshFactory : DataCacheFactory
{
    public FakeOctoMesh OctoMesh { get; } = new();

    protected override IDictionary<string, string?> Settings
    {
        get
        {
            var settings = base.Settings;
            settings["OctoMesh:TokenUrl"] = $"{OctoMesh.Url}/connect/token";
            settings["OctoMesh:AssetsUrl"] = OctoMesh.Url;
            return settings;
        }
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        OctoMesh.Dispose();
    }
}
