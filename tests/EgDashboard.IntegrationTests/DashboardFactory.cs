using EgDashboard.Web.Data;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace EgDashboard.IntegrationTests;

/// <summary>
/// The app in the environment "Testing": no user-secrets are loaded, so tests never use the real
/// client secret. OctoMesh points to addresses that do not exist unless a test overrides them; the
/// SQLite cache lives in a temporary folder that is deleted afterwards.
/// </summary>
public class DashboardFactory : WebApplicationFactory<Program>
{
    public const string FakeSecret = "integration-test-secret";

    /// <summary>"Now" inside the app: 15.11.2026 10:00 UTC, so 02.11. is frozen and 15.11. is open.</summary>
    public static readonly DateTimeOffset Now = new(2026, 11, 15, 10, 0, 0, TimeSpan.Zero);

    public string TempRoot { get; } = Path.Combine(Path.GetTempPath(), "eg-dashboard-it", Guid.NewGuid().ToString("N"));

    public FakeTimeProvider Clock { get; } = new(Now);

    protected virtual IDictionary<string, string?> Settings => new Dictionary<string, string?>
    {
        ["OctoMesh:Tenant"] = "eg-ttm",
        ["OctoMesh:ClientId"] = "eg-ttm-api",
        ["OctoMesh:ClientSecret"] = FakeSecret,
        ["OctoMesh:TokenUrl"] = "http://127.0.0.1:9/connect/token",
        ["OctoMesh:AssetsUrl"] = "http://127.0.0.1:9",
        ["OctoMesh:RetryAttempts"] = "1",
        ["OctoMesh:RetryDelay"] = "00:00:00.010",
        ["Data:CachePath"] = Path.Combine(TempRoot, "cache.db"),
    };

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(Settings));
        // Only the app's date logic runs on the fake clock; HTTP retries/timeouts stay on real time.
        builder.ConfigureTestServices(services => services.AddKeyedSingleton<TimeProvider>(DataServiceCollectionExtensions.ClockKey, Clock));
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try
        {
            if (Directory.Exists(TempRoot))
            {
                Directory.Delete(TempRoot, recursive: true);
            }
        }
        catch (IOException)
        {
            // best effort
        }
    }
}
