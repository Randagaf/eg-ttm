using System.Net;
using EgDashboard.OctoMesh;
using Microsoft.Extensions.Logging.Testing;

namespace EgDashboard.OctoMesh.Tests;

public class AccessTokenProviderTests
{
    private const string TokenJson = """{"access_token":"abc.def.ghi","expires_in":3600,"token_type":"Bearer","scope":"octo_api"}""";

    private readonly Microsoft.Extensions.Time.Testing.FakeTimeProvider _clock = Test.Clock();
    private readonly FakeLogger<AccessTokenProvider> _logger = new();

    private AccessTokenProvider Create(StubHandler handler, OctoMeshOptions? options = null) =>
        new(new StubHttpClientFactory(handler), Test.Wrap(options ?? Test.Options()), _clock, _logger);

    [Fact]
    public async Task Requests_client_credentials_with_scope_and_tenant()
    {
        var handler = new StubHandler(_ => StubHandler.Json(TokenJson));

        var token = await Create(handler).GetTokenAsync(TestContext.Current.CancellationToken);

        Assert.Equal("abc.def.ghi", token);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("https://connect.example.test/connect/token", request.Uri?.ToString());
        Assert.Equal("application/x-www-form-urlencoded", request.MediaType);
        var form = request.Body.Split('&').Select(p => p.Split('=')).ToDictionary(p => p[0], p => Uri.UnescapeDataString(p[1]));
        Assert.Equal("client_credentials", form["grant_type"]);
        Assert.Equal("eg-ttm-api", form["client_id"]);
        Assert.Equal(Test.Secret, form["client_secret"]);
        Assert.Equal("octo_api", form["scope"]);
        Assert.Equal("tenant:eg-ttm", form["acr_values"]);
    }

    [Fact]
    public async Task Token_is_cached_until_shortly_before_expiry()
    {
        var handler = new StubHandler(_ => StubHandler.Json(TokenJson));
        var provider = Create(handler);
        var ct = TestContext.Current.CancellationToken;

        await provider.GetTokenAsync(ct);
        _clock.Advance(TimeSpan.FromSeconds(3600 - 61));
        await provider.GetTokenAsync(ct);
        Assert.Single(handler.Requests);

        _clock.Advance(TimeSpan.FromSeconds(1)); // now within the 60 s refresh margin
        await provider.GetTokenAsync(ct);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task Short_lived_token_is_renewed_after_half_its_lifetime()
    {
        var handler = new StubHandler(_ => StubHandler.Json("""{"access_token":"t","expires_in":30}"""));
        var provider = Create(handler);
        var ct = TestContext.Current.CancellationToken;

        await provider.GetTokenAsync(ct);
        _clock.Advance(TimeSpan.FromSeconds(14));
        await provider.GetTokenAsync(ct);
        Assert.Single(handler.Requests);

        _clock.Advance(TimeSpan.FromSeconds(1));
        await provider.GetTokenAsync(ct);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task Missing_expires_in_defaults_to_five_minutes()
    {
        var handler = new StubHandler(_ => StubHandler.Json("""{"access_token":"t"}"""));
        var provider = Create(handler);
        var ct = TestContext.Current.CancellationToken;

        await provider.GetTokenAsync(ct);
        _clock.Advance(TimeSpan.FromSeconds(239));
        await provider.GetTokenAsync(ct);

        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task Invalidate_forces_a_new_token()
    {
        var handler = new StubHandler(_ => StubHandler.Json(TokenJson));
        var provider = Create(handler);
        var ct = TestContext.Current.CancellationToken;

        await provider.GetTokenAsync(ct);
        provider.Invalidate();
        await provider.GetTokenAsync(ct);

        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task Concurrent_callers_share_one_token_request()
    {
        var release = new TaskCompletionSource();
        var handler = new StubHandler(async _ =>
        {
            await release.Task;
            return StubHandler.Json(TokenJson);
        });
        var provider = Create(handler);
        var ct = TestContext.Current.CancellationToken;

        var calls = Enumerable.Range(0, 5).Select(_ => provider.GetTokenAsync(ct)).ToList();
        release.SetResult();
        var tokens = await Task.WhenAll(calls);

        Assert.All(tokens, t => Assert.Equal("abc.def.ghi", t));
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task Rejected_request_reports_the_oauth_error_without_the_secret()
    {
        var handler = new StubHandler(_ => StubHandler.Json(
            $$"""{"error":"invalid_client","error_description":"bad secret {{Test.Secret}}"}""", HttpStatusCode.BadRequest));

        var ex = await Assert.ThrowsAsync<OctoMeshException>(() => Create(handler).GetTokenAsync(TestContext.Current.CancellationToken));

        Assert.Equal(OctoMeshErrorKind.Authentication, ex.Kind);
        Assert.Equal(HttpStatusCode.BadRequest, ex.StatusCode);
        Assert.Equal("invalid_client", ex.ErrorCode);
        Assert.Equal("token", ex.Operation);
        Assert.DoesNotContain(Test.Secret, ex.Message);
        var logs = Test.AllLogText(_logger.Collector);
        Assert.Contains("invalid_client", logs);
        Assert.DoesNotContain(Test.Secret, logs);
    }

    [Fact]
    public async Task Rejection_without_json_body_is_still_reported()
    {
        var handler = new StubHandler(_ => StubHandler.Text("<html>nope</html>", HttpStatusCode.Unauthorized));

        var ex = await Assert.ThrowsAsync<OctoMeshException>(() => Create(handler).GetTokenAsync(TestContext.Current.CancellationToken));

        Assert.Equal(OctoMeshErrorKind.Authentication, ex.Kind);
        Assert.Equal("unknown", ex.ErrorCode);
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.BadGateway)]
    public async Task Server_errors_of_the_identity_service_are_an_outage_not_bad_credentials(HttpStatusCode status)
    {
        var handler = new StubHandler(_ => StubHandler.Text("", status));

        var ex = await Assert.ThrowsAsync<OctoMeshException>(() => Create(handler).GetTokenAsync(TestContext.Current.CancellationToken));

        Assert.Equal(OctoMeshErrorKind.Unreachable, ex.Kind);
        Assert.Equal(status, ex.StatusCode);
        Assert.Contains("unavailable", ex.Message);
        Assert.DoesNotContain("secret", ex.Message);
    }

    [Theory]
    [InlineData("""{"token_type":"Bearer"}""")]
    [InlineData("""{"access_token":""}""")]
    [InlineData("not json")]
    public async Task Response_without_token_is_invalid(string body)
    {
        var handler = new StubHandler(_ => StubHandler.Json(body));

        var ex = await Assert.ThrowsAsync<OctoMeshException>(() => Create(handler).GetTokenAsync(TestContext.Current.CancellationToken));

        Assert.Equal(OctoMeshErrorKind.InvalidResponse, ex.Kind);
    }

    [Fact]
    public async Task After_a_failure_requests_fail_fast_until_the_cooldown_has_passed()
    {
        var calls = 0;
        var handler = new StubHandler(_ => ++calls == 1 ? StubHandler.Text("", HttpStatusCode.ServiceUnavailable) : StubHandler.Json(TokenJson));
        var provider = Create(handler);
        var ct = TestContext.Current.CancellationToken;

        await Assert.ThrowsAsync<OctoMeshException>(() => provider.GetTokenAsync(ct));
        _clock.Advance(TimeSpan.FromSeconds(9));
        var fast = await Assert.ThrowsAsync<OctoMeshException>(() => provider.GetTokenAsync(ct));
        Assert.Single(handler.Requests);
        Assert.Equal(OctoMeshErrorKind.Unreachable, fast.Kind);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, fast.StatusCode);

        _clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal("abc.def.ghi", await provider.GetTokenAsync(ct));
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task Invalidate_ends_the_cooldown()
    {
        var calls = 0;
        var handler = new StubHandler(_ => ++calls == 1 ? StubHandler.Text("", HttpStatusCode.ServiceUnavailable) : StubHandler.Json(TokenJson));
        var provider = Create(handler);
        var ct = TestContext.Current.CancellationToken;

        await Assert.ThrowsAsync<OctoMeshException>(() => provider.GetTokenAsync(ct));
        provider.Invalidate();

        Assert.Equal("abc.def.ghi", await provider.GetTokenAsync(ct));
    }

    [Fact]
    public async Task Network_failure_is_reported_as_unreachable()
    {
        var handler = StubHandler.Throwing(new HttpRequestException("connection refused"));

        var ex = await Assert.ThrowsAsync<OctoMeshException>(() => Create(handler).GetTokenAsync(TestContext.Current.CancellationToken));

        Assert.Equal(OctoMeshErrorKind.Unreachable, ex.Kind);
        Assert.Contains("connect.example.test", ex.Message);
    }

    [Fact]
    public async Task Caller_cancellation_is_not_turned_into_an_error()
    {
        using var cts = new CancellationTokenSource();
        var handler = new StubHandler(async _ =>
        {
            await cts.CancelAsync();
            cts.Token.ThrowIfCancellationRequested();
            return StubHandler.Json(TokenJson);
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Create(handler).GetTokenAsync(cts.Token));
    }

    [Fact]
    public async Task Token_value_is_never_logged()
    {
        var handler = new StubHandler(_ => StubHandler.Json(TokenJson));

        await Create(handler).GetTokenAsync(TestContext.Current.CancellationToken);

        var logs = Test.AllLogText(_logger.Collector);
        Assert.Contains("eg-ttm", logs);
        Assert.DoesNotContain("abc.def.ghi", logs);
        Assert.DoesNotContain(Test.Secret, logs);
    }
}
