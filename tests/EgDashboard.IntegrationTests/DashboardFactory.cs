using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;

namespace EgDashboard.IntegrationTests;

/// <summary>
/// The app in the environment "Testing": no user-secrets are loaded, so tests never use the real
/// client secret. OctoMesh points to addresses that do not exist unless a test overrides them.
/// </summary>
public class DashboardFactory : WebApplicationFactory<Program>
{
    public const string FakeSecret = "integration-test-secret";

    protected virtual IDictionary<string, string?> Settings => new Dictionary<string, string?>
    {
        ["OctoMesh:Tenant"] = "eg-ttm",
        ["OctoMesh:ClientId"] = "eg-ttm-api",
        ["OctoMesh:ClientSecret"] = FakeSecret,
        ["OctoMesh:TokenUrl"] = "http://127.0.0.1:9/connect/token",
        ["OctoMesh:AssetsUrl"] = "http://127.0.0.1:9",
    };

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(Settings));
    }
}
