using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using EgTtm.DataCache.Api;
using EgTtm.DataCache.Contracts;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;

namespace EgDashboard.IntegrationTests;

/// <summary>
/// OctoMesh access tokens on the data cache's API v1 (roadmap WP-38, decision #41): only a token of
/// our tenant from our client <c>eg-ttm-ait</c>, signed by the issuer, makes the caller <c>ait</c>;
/// everything else is 401 and logged with the reason, never with the token (T25, R-SE-1). <c>ait</c>
/// may use no endpoint of <c>/api/v1</c>, so an accepted token gets 403 there; its own route is
/// tested in <see cref="AitProfileTests"/>.
/// </summary>
public sealed class DataCacheTokenTests : IDisposable
{
    private readonly TokenFactory _app = new();

    public void Dispose() => _app.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private FakeOctoMesh OctoMesh => _app.OctoMesh;

    private const string DailyBalances = DataCacheApi.DailyBalances + "?from=2026-11-02&to=2026-11-02";

    private async Task<HttpResponseMessage> Send(string path, string? token, string? key = null, HttpMethod? method = null, string? requestId = null)
    {
        using var request = new HttpRequestMessage(method ?? HttpMethod.Get, path);
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        if (key is not null)
        {
            request.Headers.Add(DataCacheApi.ApiKeyHeader, key);
        }

        if (requestId is not null)
        {
            request.Headers.Add(DataCacheApi.RequestIdHeader, requestId);
        }

        return await _app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false }).SendAsync(request, Ct);
    }

    private IReadOnlyList<FakeLogRecord> AccessLogs => _app.Logs.GetSnapshot().Where(r => r.Category == "EgTtm.DataCache.Access").ToList();

    private void AssertNotLogged(string token)
    {
        var signature = token.Split('.')[^1];
        Assert.All(_app.Logs.GetSnapshot(), r =>
        {
            Assert.DoesNotContain(token, r.Message, StringComparison.Ordinal);
            if (signature.Length > 0)
            {
                Assert.DoesNotContain(signature, r.Message, StringComparison.Ordinal);
            }
        });
    }

    [Theory]
    [InlineData("GET", DailyBalances)]
    [InlineData("GET", DataCacheApi.DayProfile + "?date=2026-11-02")]
    [InlineData("GET", DataCacheApi.Quality + "?from=2026-11-02&to=2026-11-02")]
    [InlineData("GET", DataCacheApi.MeteringPoints)]
    [InlineData("GET", "/api/v1/metering-points/x/values?date=2026-11-02")]
    [InlineData("GET", DataCacheApi.Status)]
    [InlineData("POST", DataCacheApi.ClearCache)]
    public async Task A_valid_AIT_token_is_the_caller_ait_which_may_use_none_of_todays_endpoints(string method, string path)
    {
        var token = OctoMesh.AccessToken();

        var response = await Send(path, token, method: new HttpMethod(method), requestId: "ait-req-1");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var error = await response.Content.ReadFromJsonAsync<ApiErrorDto>(Ct);
        Assert.Equal((DataCacheApi.Errors.Forbidden, "ait-req-1"), (error!.Code, error.RequestId));
        var log = Assert.Single(AccessLogs, r => r.Message.Contains("ait-req-1", StringComparison.Ordinal));
        Assert.Equal(LogLevel.Warning, log.Level);
        Assert.Contains("403", log.Message, StringComparison.Ordinal);
        Assert.Contains("caller ait (token)", log.Message, StringComparison.Ordinal);
        AssertNotLogged(token);
        Assert.Equal(0, OctoMesh.Requests("DaySums"));
        Assert.Equal(0, OctoMesh.Requests("Consumers"));
    }

    public static TheoryData<string, string> RejectedTokens => new()
    {
        { "expired", "token expired" },
        { "foreign-tenant", "token of tenant eg-other" },
        { "no-tenant", "token of tenant (none)" },
        { "our-api-client", "token of client eg-ttm-api" },
        { "no-client", "token of client (none)" },
        { "wrong-issuer", "wrong issuer" },
        { "foreign-key-same-kid", "signature not valid" },
        { "foreign-key-other-kid", "signature not valid" },
        { "unsigned", "" },
        { "garbage", "" },
    };

    private string Token(string kind) => kind switch
    {
        "expired" => OctoMesh.AccessToken(expires: DateTimeOffset.UtcNow.AddMinutes(-10)),
        "foreign-tenant" => OctoMesh.AccessToken(tenant: "eg-other"),
        "no-tenant" => OctoMesh.AccessToken(tenant: null),
        "our-api-client" => OctoMesh.AccessToken(clientId: "eg-ttm-api"),
        "no-client" => OctoMesh.AccessToken(clientId: null),
        "wrong-issuer" => OctoMesh.AccessToken(issuer: "https://connect.example.org/"),
        "foreign-key-same-kid" => OctoMesh.AccessToken(key: FakeOctoMesh.ForeignKey()),
        "foreign-key-other-kid" => OctoMesh.AccessToken(key: FakeOctoMesh.ForeignKey("attacker-key")),
        "unsigned" => OctoMesh.AccessToken(unsigned: true),
        "garbage" => "not-a-jwt",
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    [Theory]
    [MemberData(nameof(RejectedTokens))]
    public async Task Tokens_of_other_tenants_clients_issuers_or_keys_get_401_and_are_logged_without_the_token(string kind, string reason)
    {
        var token = Token(kind);

        var response = await Send(DailyBalances, token, requestId: $"bad-{kind}");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("Bearer", response.Headers.WwwAuthenticate.Single().Scheme);
        Assert.Equal(DataCacheApi.Errors.Unauthorized, (await response.Content.ReadFromJsonAsync<ApiErrorDto>(Ct))!.Code);
        var log = Assert.Single(AccessLogs, r => r.Message.Contains($"bad-{kind}", StringComparison.Ordinal));
        Assert.Contains("401", log.Message, StringComparison.Ordinal);
        Assert.Contains("caller (unknown)", log.Message, StringComparison.Ordinal);
        Assert.Contains($"({reason}", log.Message, StringComparison.Ordinal);
        AssertNotLogged(token);
        Assert.Equal(0, OctoMesh.Requests("DaySums"));
    }

    [Fact]
    public async Task A_token_together_with_an_api_key_is_refused()
    {
        var response = await Send(DailyBalances, OctoMesh.AccessToken(), key: DataCacheFactory.TraderKey, requestId: "both-1");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Contains(AccessLogs, r => r.Message.Contains("both-1", StringComparison.Ordinal) && r.Message.Contains("both an API key", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Without_token_callers_every_token_is_refused_without_asking_the_issuer()
    {
        using var app = new TokenFactory(new() { ["InternalApi:Tokens:Clients:ait"] = "" });
        using var request = new HttpRequestMessage(HttpMethod.Get, DailyBalances);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", app.OctoMesh.AccessToken());

        var response = await app.CreateClient().SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Contains(app.Logs.GetSnapshot(), r => r.Message.Contains("tokens are not accepted", StringComparison.Ordinal));
        Assert.Equal(0, app.OctoMesh.DiscoveryRequests);
    }

    [Fact]
    public async Task With_an_audience_configured_only_tokens_for_it_are_accepted()
    {
        using var app = new TokenFactory(new() { ["InternalApi:Tokens:Audience"] = "octo-api" });
        var client = app.CreateClient();

        async Task<HttpStatusCode> Status(string token)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, DailyBalances);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            return (await client.SendAsync(request, Ct)).StatusCode;
        }

        Assert.Equal(HttpStatusCode.Forbidden, await Status(app.OctoMesh.AccessToken(audience: "octo-api")));
        Assert.Equal(HttpStatusCode.Unauthorized, await Status(app.OctoMesh.AccessToken(audience: "something-else")));
        Assert.Equal(HttpStatusCode.Unauthorized, await Status(app.OctoMesh.AccessToken()));
        Assert.Contains(app.Logs.GetSnapshot(), r => r.Message.Contains("(wrong audience)", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_unreachable_issuer_is_503_not_401()
    {
        using var app = new TokenFactory(new() { ["InternalApi:Tokens:Issuer"] = "http://127.0.0.1:9/" });
        using var request = new HttpRequestMessage(HttpMethod.Get, DailyBalances);
        request.Headers.Add(DataCacheApi.RequestIdHeader, "keys-down-1");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", app.OctoMesh.AccessToken(issuer: "http://127.0.0.1:9/"));

        var response = await app.CreateClient().SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        var error = await response.Content.ReadFromJsonAsync<ApiErrorDto>(Ct);
        Assert.Equal((DataCacheApi.Errors.UpstreamError, "Identity"), (error!.Code, error.UpstreamKind));
        var log = Assert.Single(app.Logs.GetSnapshot(), r => r.Category == "EgTtm.DataCache.Access" && r.Message.Contains("keys-down-1", StringComparison.Ordinal));
        Assert.Equal(LogLevel.Error, log.Level);
    }

    [Fact]
    public async Task The_keys_are_fetched_once_and_reused()
    {
        await Send(DailyBalances, OctoMesh.AccessToken());
        var afterFirst = OctoMesh.DiscoveryRequests;
        await Send(DailyBalances, OctoMesh.AccessToken());
        await Send(DailyBalances, OctoMesh.AccessToken());

        Assert.Equal(2, afterFirst); // discovery + keys
        Assert.Equal(afterFirst, OctoMesh.DiscoveryRequests);
    }

    [Fact]
    public void Only_routes_under_the_AIT_path_allow_ait_and_they_allow_nobody_else()
    {
        _app.CreateClient();
        var routes = _app.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText is { } raw
                && (raw.StartsWith(DataCacheApi.BasePath, StringComparison.Ordinal) || raw.StartsWith(DataCacheApi.AitBasePath, StringComparison.Ordinal)))
            .ToList();

        Assert.NotEmpty(routes);
        Assert.All(routes, route =>
        {
            var callers = route.Metadata.GetMetadata<DataCacheApiEndpoints.AllowedCallers>();
            Assert.NotNull(callers); // deny by default: every route names its callers
            var underAit = route.RoutePattern.RawText!.StartsWith(DataCacheApi.AitBasePath, StringComparison.Ordinal);
            if (underAit)
            {
                Assert.Equal([DataCacheApi.Callers.Ait], callers.Names);
            }
            else
            {
                Assert.DoesNotContain(DataCacheApi.Callers.Ait, callers.Names);
            }
        });
    }

    [Fact]
    public async Task Api_keys_keep_working_next_to_tokens()
    {
        var response = await Send(DailyBalances, token: null, key: DataCacheFactory.TraderKey);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(0, OctoMesh.DiscoveryRequests);
    }

    private sealed class TokenFactory(Dictionary<string, string?>? overrides = null) : FakeOctoMeshFactory
    {
        public FakeLogCollector Logs { get; } = new();

        protected override IDictionary<string, string?> Settings
        {
            get
            {
                var settings = base.Settings;
                settings["InternalApi:Tokens:Issuer"] = OctoMesh.Issuer;
                settings["InternalApi:Tokens:Tenant"] = "eg-ttm";
                settings["InternalApi:Tokens:Clients:ait"] = "eg-ttm-ait";
                foreach (var (key, value) in overrides ?? [])
                {
                    settings[key] = value;
                }

                return settings;
            }
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureLogging(l => l.AddProvider(new FakeLoggerProvider(Logs)));
        }
    }
}

public sealed class OctoMeshTokenOptionsTests
{
    [Theory]
    [InlineData("InternalApi:Tokens:Clients:trader", "eg-ttm-trader")]        // our services use keys
    [InlineData("InternalApi:Tokens:Clients:ait", "eg-other-ait")]            // not a client of our tenant
    [InlineData("InternalApi:Tokens:Issuer", "http://connect.machasing.com/")] // http off loopback
    [InlineData("InternalApi:Tokens:Issuer", "")]
    [InlineData("InternalApi:Tokens:ClockSkew", "00:10:00")]
    public void Unsafe_token_configuration_stops_the_start(string key, string value)
    {
        using var app = new DataCacheFactory().WithWebHostBuilder(b =>
            b.ConfigureAppConfiguration((_, c) => c.AddInMemoryCollection(new Dictionary<string, string?> { [key] = value })));

        Assert.ThrowsAny<Exception>(() => app.CreateClient());
    }

    [Fact]
    public void The_shipped_settings_accept_tokens_of_eg_ttm_ait_from_octomesh_identity()
    {
        using var app = new DataCacheFactory();
        app.CreateClient();
        var options = app.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<EgTtm.DataCache.Api.OctoMeshTokenOptions>>().Value;

        Assert.Equal("https://connect.machasing.com/", options.Issuer);
        Assert.Equal(("eg-ttm", "tenant_id", "client_id"), (options.Tenant, options.TenantClaim, options.ClientIdClaim));
        Assert.Equal("ait", options.CallerFor("eg-ttm-ait"));
        Assert.Null(options.CallerFor("eg-ttm-api"));
    }
}
