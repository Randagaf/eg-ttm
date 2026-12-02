using System.Net;
using System.Web;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using WireMock.Server;

namespace EgDashboard.IntegrationTests;

/// <summary>
/// The OIDC login (section "Authentication") against a fake OctoMesh Identity that only serves the
/// discovery document. Checks the infra AAA rule: nothing without a login except the probes.
/// </summary>
public sealed class LoginTests(LoginEnabledFactory factory) : IClassFixture<LoginEnabledFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private HttpClient Client() => factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    [Theory]
    [InlineData("/")]
    [InlineData("/metering-points")]
    [InlineData("/status")]
    public async Task Pages_redirect_to_OctoMesh_Identity_with_tenant_and_PKCE(string path)
    {
        var response = await Client().GetAsync(path, Ct);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var location = Assert.IsType<Uri>(response.Headers.Location);
        Assert.StartsWith(factory.Identity.Url + "/connect/authorize", location.ToString(), StringComparison.Ordinal);
        var query = HttpUtility.ParseQueryString(location.Query);
        Assert.Equal(LoginEnabledFactory.ClientId, query["client_id"]);
        Assert.Equal("code", query["response_type"]);
        Assert.Equal("tenant:eg-ttm", query["acr_values"]);
        Assert.Equal("S256", query["code_challenge_method"]);
        Assert.False(string.IsNullOrEmpty(query["code_challenge"]));
        Assert.Contains("openid", query["scope"], StringComparison.Ordinal);
        Assert.EndsWith("/signin-oidc", query["redirect_uri"], StringComparison.Ordinal);
        Assert.DoesNotContain(LoginEnabledFactory.ClientSecret, location.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("/healthz")]
    [InlineData("/readyz")]
    public async Task Probes_stay_reachable_without_a_login(string path)
    {
        var response = await Client().GetAsync(path, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Theory]
    [InlineData("/health")]
    [InlineData("/metrics")]
    public async Task Operational_data_needs_a_login(string path)
    {
        var response = await Client().GetAsync(path, Ct);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith(factory.Identity.Url, response.Headers.Location?.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Behind_the_ingress_the_redirect_uri_is_https()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/");
        request.Headers.Add("X-Forwarded-Proto", "https");

        var response = await Client().SendAsync(request, Ct);

        var query = HttpUtility.ParseQueryString(response.Headers.Location!.Query);
        Assert.StartsWith("https://", query["redirect_uri"], StringComparison.Ordinal);
    }

    [Fact]
    public void App_does_not_start_with_login_enabled_but_without_client_secret()
    {
        var logs = new FakeLogCollector();
        using var noSecret = new LoginEnabledFactory().WithWebHostBuilder(b =>
        {
            b.ConfigureAppConfiguration((_, c) => c.AddInMemoryCollection(new Dictionary<string, string?> { ["Authentication:ClientSecret"] = "" }));
            b.ConfigureLogging(l => l.AddProvider(new FakeLoggerProvider(logs)));
        });

        Assert.ThrowsAny<Exception>(() => noSecret.CreateClient());

        var critical = Assert.Single(logs.GetSnapshot(), r => r.Level == LogLevel.Critical);
        Assert.Contains("Authentication:ClientSecret", critical.Message, StringComparison.Ordinal);
    }
}

public sealed class LoginDisabledTests(DashboardFactory factory) : IClassFixture<DashboardFactory>
{
    [Fact]
    public async Task Without_the_login_pages_are_served_directly_and_there_is_no_logout()
    {
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        var page = await client.GetAsync("/status", TestContext.Current.CancellationToken);
        var logout = await client.PostAsync("/logout", content: null, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Contains("no login", await page.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);
        Assert.NotEqual(HttpStatusCode.Redirect, logout.StatusCode);
        Assert.NotEqual(HttpStatusCode.OK, logout.StatusCode);
    }
}

/// <summary>The app with the login switched on, against a fake identity server (HTTP, so HTTPS metadata is off).</summary>
public sealed class LoginEnabledFactory : DashboardFactory
{
    public const string ClientId = "eg-ttm-dashboard-test";
    public const string ClientSecret = "integration-test-oidc-secret";

    public FakeIdentity Identity { get; } = new();

    protected override IDictionary<string, string?> Settings
    {
        get
        {
            var settings = base.Settings;
            settings["Authentication:Enabled"] = "true";
            settings["Authentication:Authority"] = Identity.Url;
            settings["Authentication:RequireHttpsMetadata"] = "false";
            settings["Authentication:ClientId"] = ClientId;
            settings["Authentication:ClientSecret"] = ClientSecret;
            return settings;
        }
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        // The switch must be visible while Program registers its services (like appsettings or the
        // environment in production); ConfigureAppConfiguration only applies later.
        builder.UseSetting("Authentication:Enabled", "true");
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        Identity.Dispose();
    }
}

/// <summary>Serves the OIDC discovery document and an empty key set, like OctoMesh Identity.</summary>
public sealed class FakeIdentity : IDisposable
{
    private readonly WireMockServer _server = WireMockServer.Start();

    public FakeIdentity()
    {
        _server.Given(Request.Create().WithPath("/.well-known/openid-configuration").UsingGet())
            .RespondWith(Response.Create().WithHeader("Content-Type", "application/json").WithBody(
                $$"""
                {
                  "issuer": "{{Url}}",
                  "authorization_endpoint": "{{Url}}/connect/authorize",
                  "token_endpoint": "{{Url}}/connect/token",
                  "userinfo_endpoint": "{{Url}}/connect/userinfo",
                  "end_session_endpoint": "{{Url}}/connect/endsession",
                  "jwks_uri": "{{Url}}/.well-known/openid-configuration/jwks",
                  "response_types_supported": ["code"],
                  "subject_types_supported": ["public"],
                  "id_token_signing_alg_values_supported": ["RS256"],
                  "code_challenge_methods_supported": ["S256"]
                }
                """));
        _server.Given(Request.Create().WithPath("/.well-known/openid-configuration/jwks").UsingGet())
            .RespondWith(Response.Create().WithHeader("Content-Type", "application/json").WithBody("""{"keys":[]}"""));
    }

    public string Url => _server.Urls[0];

    public void Dispose() => _server.Stop();
}
