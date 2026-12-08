using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using EgTtm.TradingContract;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Time.Testing;
using TradingPlatformSimulator;

namespace TradingPlatformSimulator.Tests;

/// <summary>
/// The simulator in memory with a fake clock. "Now" is 02.12.2026 11:00 Vienna (10:00 UTC), so markets
/// exist from 25.11. to 05.12.; 03.12. closes at 02.12. 12:00 Vienna, 04.12. and 05.12. a day later;
/// past days close one hour after start. 05.12. is a quarter-hour market; the first settlement of
/// 04.12. fails. Communities: eg-ttm and eg-other ACTIVE, eg-pending PENDING, eg-suspended SUSPENDED.
/// </summary>
public sealed class SimulatorFactory : WebApplicationFactory<Program>
{
    public const string AdminKey = "test-admin-key";
    public const string AdminEmail = "admin@simulator.test";
    public const string AdminPassword = "test-admin-password";
    public const string TtmKey = "test-eg-ttm-key";
    public const string TtmEmail = "eg-ttm@simulator.test";
    public const string TtmPassword = "test-eg-ttm-password";
    public const string OtherKey = "test-eg-other-key";
    public const string PendingKey = "test-eg-pending-key";
    public const string SuspendedKey = "test-eg-suspended-key";
    public static readonly Guid TtmId = Guid.Parse("3f6c1c8e-5b1f-4c37-a8b1-1c6d9b9d2a10");
    public static readonly Guid OtherId = Guid.Parse("5a2d9e71-8c4b-4f1e-9b3a-7e6f2c1d0b21");
    public static readonly Guid PendingId = Guid.Parse("8e4b2f19-1d7a-4c6e-a5b2-3c9d8e7f6a32");
    public static readonly Guid SuspendedId = Guid.Parse("9f5c3a2b-2e8b-4d7f-b6c3-4d0e9f8a7b43");
    public static readonly DateTimeOffset Start = new(2026, 12, 2, 10, 0, 0, TimeSpan.Zero);

    public FakeTimeProvider Clock { get; } = new(Start);

    public FakeLogCollector Logs { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Simulator:Admin:Email"] = AdminEmail,
            ["Simulator:Admin:Password"] = AdminPassword,
            ["Simulator:Admin:ApiKey"] = AdminKey,
            ["Simulator:Markets:DaysBack"] = "7",
            ["Simulator:Markets:DaysAhead"] = "3",
            ["Simulator:Markets:QuarterHourDates:0"] = "2026-12-05",
            ["Simulator:FailFirstSettlementOf:0"] = "2026-12-04",
            ["Simulator:RateLimit:PermitLimit"] = "1000",
            ["Simulator:RateLimit:MaxFailedLogins"] = "3",
            ["Simulator:Communities:0:Id"] = TtmId.ToString(),
            ["Simulator:Communities:0:Email"] = TtmEmail,
            ["Simulator:Communities:0:CommunityCode"] = "eg-ttm",
            ["Simulator:Communities:0:Name"] = "EG TTM",
            ["Simulator:Communities:0:Status"] = "ACTIVE",
            ["Simulator:Communities:0:ApiKey"] = TtmKey,
            ["Simulator:Communities:0:Password"] = TtmPassword,
            ["Simulator:Communities:1:Id"] = OtherId.ToString(),
            ["Simulator:Communities:1:Email"] = "eg-other@simulator.test",
            ["Simulator:Communities:1:CommunityCode"] = "eg-other",
            ["Simulator:Communities:1:Name"] = "Other",
            ["Simulator:Communities:1:Status"] = "ACTIVE",
            ["Simulator:Communities:1:ApiKey"] = OtherKey,
            ["Simulator:Communities:2:Id"] = PendingId.ToString(),
            ["Simulator:Communities:2:Email"] = "eg-pending@simulator.test",
            ["Simulator:Communities:2:CommunityCode"] = "eg-pending",
            ["Simulator:Communities:2:Name"] = "Pending",
            ["Simulator:Communities:2:Status"] = "PENDING",
            ["Simulator:Communities:2:ApiKey"] = PendingKey,
            ["Simulator:Communities:3:Id"] = SuspendedId.ToString(),
            ["Simulator:Communities:3:Email"] = "eg-suspended@simulator.test",
            ["Simulator:Communities:3:CommunityCode"] = "eg-suspended",
            ["Simulator:Communities:3:Name"] = "Suspended",
            ["Simulator:Communities:3:Status"] = "SUSPENDED",
            ["Simulator:Communities:3:ApiKey"] = SuspendedKey,
        }));
        builder.ConfigureLogging(logging => logging.AddProvider(new FakeLoggerProvider(Logs)));
        builder.ConfigureTestServices(services => services.AddKeyedSingleton<TimeProvider>(Platform.ClockKey, Clock));
    }

    public Api Api() => new(CreateClient());
}

/// <summary>Raw HTTP against the simulator; every exchange is checked against the contract and counted per operation and status.</summary>
public sealed class Api(HttpClient http)
{
    private static readonly OpenApiContract Contract = OpenApiContract.Default;

    public List<string> Violations { get; } = [];

    public HashSet<(string Method, string Path, int Status)> Seen { get; } = [];

    public async Task<Answer> Send(
        string method,
        string pathAndQuery,
        string? apiKey = null,
        object? body = null,
        string? idempotencyKey = null,
        string? bearer = null,
        string? rawBody = null)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), pathAndQuery);
        var requestId = Guid.NewGuid().ToString("D");
        request.Headers.Add("X-Request-Id", requestId);
        if (apiKey is not null)
        {
            request.Headers.Add("X-API-Key", apiKey);
        }

        if (bearer is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        }

        if (idempotencyKey is not null)
        {
            request.Headers.Add("Idempotency-Key", idempotencyKey);
        }

        var text = rawBody ?? (body is null ? null : body as string ?? System.Text.Json.JsonSerializer.Serialize(body));
        if (text is not null)
        {
            request.Content = new StringContent(text, Encoding.UTF8, "application/json");
        }

        using var response = await http.SendAsync(request, TestContext.Current.CancellationToken);
        var responseText = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        var status = (int)response.StatusCode;
        var headers = response.Headers.Concat(response.Content.Headers)
            .ToDictionary(h => h.Key, h => string.Join(",", h.Value), StringComparer.OrdinalIgnoreCase);

        var template = Contract.PathTemplateOf(method, pathAndQuery);
        if (template is not null)
        {
            Seen.Add((method, template, status));
        }

        // Only well-formed requests are checked as requests; deliberately broken ones test the server.
        Violations.AddRange(Contract.CheckResponse(method, pathAndQuery, status, headers, responseText.Length == 0 ? null : responseText));
        if (headers.TryGetValue("X-Request-Id", out var echoed) && echoed != requestId)
        {
            Violations.Add($"{method} {pathAndQuery}: X-Request-Id {echoed} is not the one sent ({requestId})");
        }

        return new Answer(status, responseText.Length == 0 ? null : JsonNode.Parse(responseText), headers);
    }

    public void AssertContractKept() => Assert.True(Violations.Count == 0, string.Join(Environment.NewLine, Violations));
}

public sealed record Answer(int Status, JsonNode? Body, IReadOnlyDictionary<string, string> Headers)
{
    public string? Code => Body?["code"]?.GetValue<string>();

    public string Text(string property) => Body![property]!.GetValue<string>();
}
