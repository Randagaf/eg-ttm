using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace EgDashboard.OctoMesh;

public interface IGraphQlClient
{
    /// <summary>
    /// Sends a read-only GraphQL query and returns its <c>data</c> element.
    /// Throws <see cref="OctoMeshException"/> on any failure, including GraphQL errors sent with HTTP 200.
    /// </summary>
    Task<JsonElement> QueryAsync(string operation, string document, object? variables, CancellationToken cancellationToken);
}

/// <summary>GraphQL client for <c>https://assets.…/tenants/&lt;tenant&gt;/GraphQL</c>.</summary>
public sealed partial class GraphQlClient : IGraphQlClient
{
    private readonly HttpClient _http;
    private readonly IAccessTokenProvider _tokens;
    private readonly OctoMeshOptions _options;
    private readonly ILogger<GraphQlClient> _logger;

    public GraphQlClient(HttpClient http, IAccessTokenProvider tokens, IOptions<OctoMeshOptions> options, ILogger<GraphQlClient> logger)
    {
        _http = http;
        _tokens = tokens;
        _options = options.Value;
        _logger = logger;
    }

    public async Task<JsonElement> QueryAsync(string operation, string document, object? variables, CancellationToken cancellationToken)
    {
        GraphQlDocumentGuard.EnsureReadOnly(document);
        var started = Stopwatch.GetTimestamp();

        var response = await SendAsync(operation, document, variables, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            // Token expired or revoked early: fetch a new one and try once more.
            response.Dispose();
            _tokens.Invalidate();
            response = await SendAsync(operation, document, variables, cancellationToken).ConfigureAwait(false);
        }

        using (response)
        {
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                LogFailed(_logger, operation, (int)response.StatusCode, "authorization");
                throw new OctoMeshException(OctoMeshErrorKind.Authorization,
                    $"OctoMesh refused '{operation}': HTTP {(int)response.StatusCode}. Check the client's roles and tenant.")
                {
                    StatusCode = response.StatusCode,
                    Operation = operation,
                };
            }

            if (!response.IsSuccessStatusCode)
            {
                // Schema validation errors come as HTTP 400 with a GraphQL "errors" body: report those.
                if (response.Content.Headers.ContentType?.MediaType?.Contains("json", StringComparison.OrdinalIgnoreCase) == true)
                {
                    await ReadDataAsync(operation, response, cancellationToken).ConfigureAwait(false);
                }

                LogFailed(_logger, operation, (int)response.StatusCode, "http");
                throw new OctoMeshException(OctoMeshErrorKind.Http, $"OctoMesh answered '{operation}' with HTTP {(int)response.StatusCode}.")
                {
                    StatusCode = response.StatusCode,
                    Operation = operation,
                };
            }

            var data = await ReadDataAsync(operation, response, cancellationToken).ConfigureAwait(false);
            LogSucceeded(_logger, operation, (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            return data;
        }
    }

    private async Task<HttpResponseMessage> SendAsync(string operation, string document, object? variables, CancellationToken cancellationToken)
    {
        var token = await _tokens.GetTokenAsync(cancellationToken).ConfigureAwait(false);
        using var request = new HttpRequestMessage(HttpMethod.Post, _options.GraphQlUrl)
        {
            Content = JsonContent.Create(new { query = document, variables }),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        try
        {
            return await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (AccessTokenProvider.IsTransportFailure(ex, cancellationToken))
        {
            LogUnreachable(_logger, operation, _options.GraphQlUrl.Host, ex.GetType().Name);
            throw new OctoMeshException(OctoMeshErrorKind.Unreachable, $"OctoMesh {_options.GraphQlUrl.Host} not reachable.", ex)
            {
                Operation = operation,
            };
        }
    }

    private async Task<JsonElement> ReadDataAsync(string operation, HttpResponseMessage response, CancellationToken cancellationToken)
    {
        JsonDocument json;
        try
        {
            var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            json = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        catch (JsonException ex)
        {
            LogFailed(_logger, operation, (int)response.StatusCode, "invalid-json");
            throw new OctoMeshException(OctoMeshErrorKind.InvalidResponse, $"OctoMesh answered '{operation}' with invalid JSON.", ex)
            {
                Operation = operation,
            };
        }

        using (json)
        {
            var root = json.RootElement;

            // GraphQL reports execution errors with HTTP 200 in "errors".
            if (root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("errors", out var errors)
                && errors.ValueKind == JsonValueKind.Array
                && errors.GetArrayLength() > 0)
            {
                var first = errors[0];
                var message = first.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString() : null;
                var code = first.TryGetProperty("extensions", out var ext) && ext.ValueKind == JsonValueKind.Object
                           && ext.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.String
                    ? c.GetString()
                    : null;
                LogGraphQlError(_logger, operation, code ?? "-", message ?? "-", errors.GetArrayLength());
                throw new OctoMeshException(OctoMeshErrorKind.GraphQl, $"GraphQL error in '{operation}': {message ?? "unknown error"}")
                {
                    StatusCode = response.StatusCode,
                    ErrorCode = code,
                    Operation = operation,
                };
            }

            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("data", out var data)
                || data.ValueKind != JsonValueKind.Object)
            {
                LogFailed(_logger, operation, (int)response.StatusCode, "no-data");
                throw new OctoMeshException(OctoMeshErrorKind.InvalidResponse, $"OctoMesh answered '{operation}' without data.")
                {
                    Operation = operation,
                };
            }

            return data.Clone();
        }
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "OctoMesh query {Operation} succeeded in {ElapsedMs} ms")]
    private static partial void LogSucceeded(ILogger logger, string operation, long elapsedMs);

    [LoggerMessage(Level = LogLevel.Warning, Message = "OctoMesh query {Operation} failed: HTTP {StatusCode} ({Reason})")]
    private static partial void LogFailed(ILogger logger, string operation, int statusCode, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "OctoMesh query {Operation} returned {ErrorCount} GraphQL error(s), first {ErrorCode}: {ErrorMessage}")]
    private static partial void LogGraphQlError(ILogger logger, string operation, string errorCode, string errorMessage, int errorCount);

    [LoggerMessage(Level = LogLevel.Error, Message = "OctoMesh query {Operation}: {Host} not reachable ({ExceptionType})")]
    private static partial void LogUnreachable(ILogger logger, string operation, string host, string exceptionType);
}
