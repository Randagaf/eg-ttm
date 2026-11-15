using System.Net;
using System.Text.Json;
using EgDashboard.OctoMesh;
using Microsoft.Extensions.Logging.Testing;

namespace EgDashboard.OctoMesh.Tests;

public class GraphQlClientTests
{
    private const string Query = "query { runtime { energyCommunityConsumer(first: 1) { totalCount } } }";

    private readonly StaticTokenProvider _tokens = new();
    private readonly FakeLogger<GraphQlClient> _logger = new();

    private GraphQlClient Create(StubHandler handler) =>
        new(new HttpClient(handler), _tokens, Test.Wrap(Test.Options()), _logger);

    private static Task<JsonElement> Run(GraphQlClient client, string document = Query, object? variables = null) =>
        client.QueryAsync("test-op", document, variables, TestContext.Current.CancellationToken);

    [Fact]
    public async Task Posts_query_and_variables_with_bearer_token_to_the_tenant_endpoint()
    {
        var handler = new StubHandler(_ => StubHandler.Json(Test.Fixture("consumer-count.json")));

        await Run(Create(handler), variables: new { first = 1 });

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("https://assets.example.test/tenants/eg-ttm/GraphQL", request.Uri?.ToString());
        Assert.Equal("Bearer test-token-0", request.Authorization);
        Assert.Equal("application/json", request.MediaType);
        using var body = JsonDocument.Parse(request.Body);
        Assert.Equal(Query, body.RootElement.GetProperty("query").GetString());
        Assert.Equal(1, body.RootElement.GetProperty("variables").GetProperty("first").GetInt32());
    }

    [Fact]
    public async Task Returns_the_data_element()
    {
        var handler = new StubHandler(_ => StubHandler.Json(Test.Fixture("consumer-count.json")));

        var data = await Run(Create(handler));

        Assert.Equal(25, data.GetProperty("runtime").GetProperty("energyCommunityConsumer").GetProperty("totalCount").GetInt32());
    }

    [Fact]
    public async Task Graphql_errors_with_http_200_are_raised()
    {
        var handler = new StubHandler(_ => StubHandler.Json(Test.Fixture("error-invalid-column.json")));

        var ex = await Assert.ThrowsAsync<OctoMeshException>(() => Run(Create(handler)));

        Assert.Equal(OctoMeshErrorKind.GraphQl, ex.Kind);
        Assert.Equal("ASSET1004", ex.ErrorCode);
        Assert.Equal(HttpStatusCode.OK, ex.StatusCode);
        Assert.Equal("test-op", ex.Operation);
        Assert.Contains("Invalid column paths: obisCode", ex.Message);
        Assert.Contains("ASSET1004", Test.AllLogText(_logger.Collector));
    }

    [Fact]
    public async Task Validation_errors_with_http_400_are_raised_as_graphql_errors()
    {
        var handler = new StubHandler(_ => StubHandler.Json(Test.Fixture("error-missing-argument.json"), HttpStatusCode.BadRequest));

        var ex = await Assert.ThrowsAsync<OctoMeshException>(() => Run(Create(handler)));

        Assert.Equal(OctoMeshErrorKind.GraphQl, ex.Kind);
        Assert.Equal("PROVIDED_NON_NULL_ARGUMENTS", ex.ErrorCode);
        Assert.Equal(HttpStatusCode.BadRequest, ex.StatusCode);
    }

    [Theory]
    [InlineData("""{"data":null}""")]
    [InlineData("""{"errors":[]}""")]
    [InlineData("""[]""")]
    public async Task Response_without_data_is_invalid(string json)
    {
        var handler = new StubHandler(_ => StubHandler.Json(json));

        var ex = await Assert.ThrowsAsync<OctoMeshException>(() => Run(Create(handler)));

        Assert.Equal(OctoMeshErrorKind.InvalidResponse, ex.Kind);
    }

    [Fact]
    public async Task Invalid_json_is_reported()
    {
        var handler = new StubHandler(_ => StubHandler.Json("{ not json"));

        var ex = await Assert.ThrowsAsync<OctoMeshException>(() => Run(Create(handler)));

        Assert.Equal(OctoMeshErrorKind.InvalidResponse, ex.Kind);
    }

    [Fact]
    public async Task Unauthorized_renews_the_token_and_retries_once()
    {
        var calls = 0;
        var handler = new StubHandler(_ => ++calls == 1
            ? StubHandler.Text("", HttpStatusCode.Unauthorized)
            : StubHandler.Json(Test.Fixture("consumer-count.json")));

        await Run(Create(handler));

        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal(1, _tokens.Invalidations);
        Assert.Equal("Bearer test-token-0", handler.Requests[0].Authorization);
        Assert.Equal("Bearer test-token-1", handler.Requests[1].Authorization);
    }

    [Fact]
    public async Task Unauthorized_twice_is_an_authorization_error()
    {
        var handler = new StubHandler(_ => StubHandler.Text("", HttpStatusCode.Unauthorized));

        var ex = await Assert.ThrowsAsync<OctoMeshException>(() => Run(Create(handler)));

        Assert.Equal(OctoMeshErrorKind.Authorization, ex.Kind);
        Assert.Equal(HttpStatusCode.Unauthorized, ex.StatusCode);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task Forbidden_is_an_authorization_error_without_retry()
    {
        var handler = new StubHandler(_ => StubHandler.Text("", HttpStatusCode.Forbidden));

        var ex = await Assert.ThrowsAsync<OctoMeshException>(() => Run(Create(handler)));

        Assert.Equal(OctoMeshErrorKind.Authorization, ex.Kind);
        Assert.Single(handler.Requests);
        Assert.Equal(0, _tokens.Invalidations);
    }

    [Fact]
    public async Task Server_error_is_an_http_error()
    {
        var handler = new StubHandler(_ => StubHandler.Text("oops", HttpStatusCode.InternalServerError));

        var ex = await Assert.ThrowsAsync<OctoMeshException>(() => Run(Create(handler)));

        Assert.Equal(OctoMeshErrorKind.Http, ex.Kind);
        Assert.Equal(HttpStatusCode.InternalServerError, ex.StatusCode);
    }

    [Fact]
    public async Task Server_error_with_json_but_no_errors_is_an_http_error()
    {
        var handler = new StubHandler(_ => StubHandler.Json("""{"data":{"x":1}}""", HttpStatusCode.BadGateway));

        var ex = await Assert.ThrowsAsync<OctoMeshException>(() => Run(Create(handler)));

        Assert.Equal(OctoMeshErrorKind.Http, ex.Kind);
    }

    [Fact]
    public async Task Network_failure_is_reported_as_unreachable()
    {
        var handler = StubHandler.Throwing(new HttpRequestException("no route to host"));

        var ex = await Assert.ThrowsAsync<OctoMeshException>(() => Run(Create(handler)));

        Assert.Equal(OctoMeshErrorKind.Unreachable, ex.Kind);
        Assert.Contains("assets.example.test", ex.Message);
    }

    [Fact]
    public async Task Mutations_are_refused_before_anything_is_sent()
    {
        var handler = new StubHandler(_ => StubHandler.Json(Test.Fixture("consumer-count.json")));

        var ex = await Assert.ThrowsAsync<OctoMeshException>(() =>
            Run(Create(handler), "mutation { runtime { energyCommunityConsumers { delete(rtId: \"x\") } } }"));

        Assert.Equal(OctoMeshErrorKind.Rejected, ex.Kind);
        Assert.Empty(handler.Requests);
        Assert.Equal(0, _tokens.Requests);
    }

    [Fact]
    public async Task Token_is_never_logged()
    {
        var handler = new StubHandler(_ => StubHandler.Json(Test.Fixture("error-invalid-column.json")));

        await Assert.ThrowsAsync<OctoMeshException>(() => Run(Create(handler)));

        Assert.DoesNotContain("test-token", Test.AllLogText(_logger.Collector));
    }
}
