using System.Net;
using EgDashboard.OctoMesh;
using EgDashboard.Web.TradingPlatform;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Options;

namespace EgDashboard.IntegrationTests;

public class AppStartupTests(DashboardFactory factory) : IClassFixture<DashboardFactory>
{
    [Fact]
    public async Task A_page_is_served_without_octomesh()
    {
        using var client = factory.CreateClient();

        // The status page reads no OctoMesh data; pages with data are tested in DashboardPageTests.
        var response = await client.GetAsync("/status", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public void OctoMesh_settings_come_from_configuration()
    {
        var options = factory.Services.GetRequiredService<IOptions<OctoMeshOptions>>().Value;

        Assert.Equal("eg-ttm", options.Tenant);
        Assert.Equal("eg-ttm-api", options.ClientId);
        Assert.Equal(DashboardFactory.FakeSecret, options.ClientSecret);
        Assert.Equal("ec0000000000000000000a01", options.QuarterHourArchiveId);
    }

    [Fact]
    public async Task Trading_platform_client_is_disabled_by_default()
    {
        var client = factory.Services.GetRequiredService<ITradingPlatformClient>();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            client.GetMarketAsync(new DateOnly(2026, 11, 28), TestContext.Current.CancellationToken));
    }

    [Fact]
    public void App_does_not_start_without_client_secret_and_says_why()
    {
        var logs = new FakeLogCollector();
        using var noSecret = new DashboardFactory().WithWebHostBuilder(b =>
        {
            b.ConfigureAppConfiguration((_, c) => c.AddInMemoryCollection(new Dictionary<string, string?> { ["OctoMesh:ClientSecret"] = "" }));
            b.ConfigureLogging(l => l.AddProvider(new FakeLoggerProvider(logs)));
        });

        Assert.ThrowsAny<Exception>(() => noSecret.CreateClient());

        var critical = Assert.Single(logs.GetSnapshot(), r => r.Level == LogLevel.Critical);
        Assert.Contains("Invalid configuration", critical.Message);
        Assert.Contains("ClientSecret", critical.Message);
    }
}
