using System.Net;
using System.Text;
using EgDashboard.OctoMesh;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace EgDashboard.OctoMesh.Tests;

/// <summary>A request as the stub handler saw it (body read eagerly, so it survives disposal).</summary>
public sealed record RecordedRequest(HttpMethod Method, Uri? Uri, string? Authorization, string? MediaType, string Body);

/// <summary>HTTP handler that answers from a function and records every request.</summary>
public sealed class StubHandler(Func<RecordedRequest, Task<HttpResponseMessage>> respond) : HttpMessageHandler
{
    public StubHandler(Func<RecordedRequest, HttpResponseMessage> respond)
        : this(r => Task.FromResult(respond(r)))
    {
    }

    public List<RecordedRequest> Requests { get; } = [];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
        var recorded = new RecordedRequest(request.Method, request.RequestUri, request.Headers.Authorization?.ToString(),
            request.Content?.Headers.ContentType?.MediaType, body);
        lock (Requests)
        {
            Requests.Add(recorded);
        }

        return await respond(recorded);
    }

    /// <summary>A handler whose every request fails with <paramref name="exception"/> (e.g. a network error).</summary>
    public static StubHandler Throwing(Exception exception) =>
        new(new Func<RecordedRequest, HttpResponseMessage>(_ => throw exception));

    public static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    public static HttpResponseMessage Text(string text, HttpStatusCode status) =>
        new(status) { Content = new StringContent(text, Encoding.UTF8, "text/plain") };
}

public sealed class StubHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
{
    public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
}

public sealed class StaticTokenProvider(string token = "test-token") : IAccessTokenProvider
{
    public int Invalidations { get; private set; }

    public int Requests { get; private set; }

    public Task<string> GetTokenAsync(CancellationToken cancellationToken)
    {
        Requests++;
        return Task.FromResult($"{token}-{Invalidations}");
    }

    public void Invalidate() => Invalidations++;
}

internal static class Test
{
    public const string Secret = "s3cr3t-value-never-logged";

    public static OctoMeshOptions Options() => new()
    {
        Tenant = "eg-ttm",
        ClientId = "eg-ttm-api",
        ClientSecret = Secret,
        TokenUrl = new Uri("https://connect.example.test/connect/token"),
        AssetsUrl = new Uri("https://assets.example.test/"),
    };

    public static IOptions<OctoMeshOptions> Wrap(OctoMeshOptions options) => Microsoft.Extensions.Options.Options.Create(options);

    public static FakeTimeProvider Clock() => new(new DateTimeOffset(2026, 11, 15, 10, 0, 0, TimeSpan.Zero));

    public static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));

    /// <summary>All log messages and their structured state, as text.</summary>
    public static string AllLogText(FakeLogCollector logs) =>
        string.Join('\n', logs.GetSnapshot().Select(r => r.Message + " " + string.Join(';', r.StructuredState ?? [])));
}
