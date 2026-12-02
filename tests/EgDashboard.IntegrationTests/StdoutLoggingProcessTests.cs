using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace EgDashboard.IntegrationTests;

/// <summary>
/// Starts the built dashboard as a real process (like in a container) and checks what it writes:
/// every line on stdout is one JSON log entry, nothing goes to stderr, and the secret never shows up.
/// </summary>
public sealed partial class StdoutLoggingProcessTests : IDisposable
{
    private const string Secret = "process-test-secret-do-not-print";
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), "eg-dashboard-proc", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
        catch (IOException)
        {
            // best effort (also: nothing was written)
        }
    }

    [Fact]
    public async Task App_logs_json_lines_to_stdout_only_and_never_the_secret()
    {
        var ct = TestContext.Current.CancellationToken;
        var webDll = Path.Combine(AppContext.BaseDirectory, "EgTtm.DataCache.dll");
        Assert.True(File.Exists(webDll), $"Data cache not found next to the tests: {webDll}");

        var start = new ProcessStartInfo("dotnet", [webDll, "--urls", "http://127.0.0.1:0", "--contentRoot", ContentRoot()])
        {
            WorkingDirectory = AppContext.BaseDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            StandardOutputEncoding = Encoding.UTF8,
        };
        start.Environment["ASPNETCORE_ENVIRONMENT"] = "Production";
        start.Environment["OctoMesh__ClientSecret"] = Secret;
        start.Environment["OctoMesh__TokenUrl"] = "http://127.0.0.1:9/connect/token";
        start.Environment["OctoMesh__AssetsUrl"] = "http://127.0.0.1:9";
        start.Environment["Data__CachePath"] = Path.Combine(_tempRoot, "cache.db");

        var stdout = new List<string>();
        var stderr = new List<string>();
        var listening = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var process = new Process { StartInfo = start };
        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data is null)
            {
                return;
            }

            lock (stdout)
            {
                stdout.Add(e.Data);
            }

            if (ListeningOn().Match(e.Data) is { Success: true } m)
            {
                listening.TrySetResult(m.Groups["url"].Value);
            }
        };
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is not null)
            {
                lock (stderr)
                {
                    stderr.Add(e.Data);
                }
            }
        };

        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        try
        {
            var url = await listening.Task.WaitAsync(TimeSpan.FromSeconds(60), ct);
            using var http = new HttpClient { BaseAddress = new Uri(url) };
            Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/healthz", ct)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/readyz", ct)).StatusCode);
            await Task.Delay(500, ct); // let the console logger flush
        }
        finally
        {
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync(ct);
        }

        string[] lines;
        lock (stdout)
        {
            lines = [.. stdout];
        }

        Assert.NotEmpty(lines);
        foreach (var line in lines)
        {
            using var entry = JsonDocument.Parse(line); // throws if a line is not JSON
            Assert.True(entry.RootElement.TryGetProperty("Timestamp", out _), line);
            Assert.True(entry.RootElement.TryGetProperty("LogLevel", out _), line);
            Assert.True(entry.RootElement.TryGetProperty("Category", out _), line);
        }

        var all = string.Join('\n', lines);
        Assert.Contains("Data cache for tenant eg-ttm (client eg-ttm-api)", all);
        Assert.DoesNotContain(Secret, all);
        Assert.Empty(stderr);
    }

    [Fact]
    public async Task Missing_secret_stops_the_app_with_exit_code_1_and_one_critical_json_line()
    {
        var ct = TestContext.Current.CancellationToken;
        var start = new ProcessStartInfo("dotnet", [Path.Combine(AppContext.BaseDirectory, "EgTtm.DataCache.dll"), "--urls", "http://127.0.0.1:0", "--contentRoot", ContentRoot()])
        {
            WorkingDirectory = AppContext.BaseDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        start.Environment["ASPNETCORE_ENVIRONMENT"] = "Production";
        start.Environment["OctoMesh__ClientSecret"] = "";
        start.Environment["Data__CachePath"] = Path.Combine(_tempRoot, "cache.db");

        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync(ct);
        var stderr = process.StandardError.ReadToEndAsync(ct);
        await process.WaitForExitAsync(ct).WaitAsync(TimeSpan.FromSeconds(60), ct);

        Assert.Equal(1, process.ExitCode);
        var entries = (await stdout).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(line => JsonDocument.Parse(line).RootElement.Clone())
            .ToList();
        var critical = Assert.Single(entries, e => e.GetProperty("LogLevel").GetString() == "Critical");
        Assert.Contains("ClientSecret", critical.GetProperty("Message").GetString());
        Assert.Empty(await stderr);
    }

    // The test output folder holds the appsettings.json of both apps (one overwrites the other), so the
    // data cache runs with its own project folder as content root.
    private static string ContentRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(dir.FullName, "EG-TTM.slnx")))
        {
            dir = dir.Parent!;
        }

        return Path.Combine(dir.FullName, "src", "EgTtm.DataCache");
    }

    [GeneratedRegex("Now listening on: (?<url>http://127\\.0\\.0\\.1:\\d+)")]
    private static partial Regex ListeningOn();
}
