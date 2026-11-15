using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Polly.Timeout;

namespace EgDashboard.OctoMesh;

public interface IAccessTokenProvider
{
    /// <summary>A valid access token for the configured tenant; cached until shortly before it expires.</summary>
    Task<string> GetTokenAsync(CancellationToken cancellationToken);

    /// <summary>Forgets the cached token, e.g. after OctoMesh answered 401.</summary>
    void Invalidate();
}

/// <summary>
/// Gets tokens with the <c>client_credentials</c> flow. Both <c>scope=octo_api</c> and
/// <c>acr_values=tenant:&lt;tenant&gt;</c> are mandatory: without them OctoMesh answers 401.
/// The token lives only in memory and is never logged.
/// </summary>
public sealed partial class AccessTokenProvider : IAccessTokenProvider, IDisposable
{
    /// <summary>Name of the HTTP client used for the token endpoint.</summary>
    public const string HttpClientName = "octomesh-token";

    private readonly IHttpClientFactory _httpClients;
    private readonly OctoMeshOptions _options;
    private readonly TimeProvider _time;
    private readonly ILogger<AccessTokenProvider> _logger;
    private readonly SemaphoreSlim _lock = new(1, 1);

    private string? _token;
    private DateTimeOffset _renewAt;
    private OctoMeshException? _lastFailure;
    private DateTimeOffset _failedAt;

    public AccessTokenProvider(IHttpClientFactory httpClients, IOptions<OctoMeshOptions> options, TimeProvider time, ILogger<AccessTokenProvider> logger)
    {
        _httpClients = httpClients;
        _options = options.Value;
        _time = time;
        _logger = logger;
    }

    public async Task<string> GetTokenAsync(CancellationToken cancellationToken)
    {
        if (TryGetCached() is { } cached)
        {
            return cached;
        }

        // Only one request at a time fetches a new token; the others wait and reuse it.
        await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (TryGetCached() is { } token)
            {
                return token;
            }

            // Fail fast for a short while after a failed attempt: otherwise every waiting request
            // (e.g. 30 days of a page) would repeat the slow failing call one after another.
            if (_lastFailure is { } failure && _time.GetUtcNow() - _failedAt < _options.TokenFailureCooldown)
            {
                throw new OctoMeshException(failure.Kind, failure.Message, failure)
                {
                    StatusCode = failure.StatusCode,
                    ErrorCode = failure.ErrorCode,
                    Operation = failure.Operation,
                };
            }

            try
            {
                var fresh = await RequestTokenAsync(cancellationToken).ConfigureAwait(false);
                _lastFailure = null;
                return fresh;
            }
            catch (OctoMeshException ex)
            {
                _lastFailure = ex;
                _failedAt = _time.GetUtcNow();
                throw;
            }
        }
        finally
        {
            _lock.Release();
        }
    }

    public void Invalidate()
    {
        _lastFailure = null;
        _token = null;
        _renewAt = DateTimeOffset.MinValue;
    }

    public void Dispose() => _lock.Dispose();

    private string? TryGetCached() => _token is not null && _time.GetUtcNow() < _renewAt ? _token : null;

    private async Task<string> RequestTokenAsync(CancellationToken cancellationToken)
    {
        using var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "client_credentials",
            ["client_id"] = _options.ClientId,
            ["client_secret"] = _options.ClientSecret,
            ["scope"] = _options.Scope,
            ["acr_values"] = $"tenant:{_options.Tenant}",
        });

        HttpResponseMessage response;
        try
        {
            var http = _httpClients.CreateClient(HttpClientName);
            response = await http.PostAsync(_options.TokenUrl, content, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsTransportFailure(ex, cancellationToken))
        {
            LogTokenUnreachable(_logger, _options.TokenUrl.Host, ex.GetType().Name);
            throw new OctoMeshException(OctoMeshErrorKind.Unreachable, $"Identity service {_options.TokenUrl.Host} not reachable.", ex)
            {
                Operation = "token",
            };
        }

        using (response)
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if ((int)response.StatusCode >= 500)
            {
                // The identity service itself has a problem (after retries): an outage, not a wrong secret.
                LogTokenServiceUnavailable(_logger, _options.TokenUrl.Host, (int)response.StatusCode);
                throw new OctoMeshException(OctoMeshErrorKind.Unreachable,
                    $"Identity service {_options.TokenUrl.Host} unavailable: HTTP {(int)response.StatusCode}. Try again later.")
                {
                    StatusCode = response.StatusCode,
                    Operation = "token",
                };
            }

            if (!response.IsSuccessStatusCode)
            {
                // The OAuth error code ("invalid_client", "invalid_scope", ...) is safe to log; the body is not echoed.
                var error = TryReadString(body, "error") ?? "unknown";
                LogTokenRejected(_logger, (int)response.StatusCode, error, _options.Tenant, _options.ClientId);
                throw new OctoMeshException(OctoMeshErrorKind.Authentication,
                    $"Token request rejected: HTTP {(int)response.StatusCode} ({error}). Check client id, secret and tenant.")
                {
                    StatusCode = response.StatusCode,
                    ErrorCode = error,
                    Operation = "token",
                };
            }

            var token = TryReadString(body, "access_token");
            if (string.IsNullOrEmpty(token))
            {
                throw new OctoMeshException(OctoMeshErrorKind.InvalidResponse, "Token response without access_token.") { Operation = "token" };
            }

            var lifetime = TimeSpan.FromSeconds(TryReadInt(body, "expires_in") ?? 300);
            var margin = _options.TokenRefreshMargin < lifetime ? _options.TokenRefreshMargin : lifetime / 2;
            _token = token;
            _renewAt = _time.GetUtcNow() + lifetime - margin;
            LogTokenIssued(_logger, (int)lifetime.TotalSeconds, _options.Tenant);
            return token;
        }
    }

    internal static bool IsTransportFailure(Exception ex, CancellationToken cancellationToken) =>
        ex is HttpRequestException or TimeoutRejectedException
        || (ex is TaskCanceledException or OperationCanceledException && !cancellationToken.IsCancellationRequested);

    private static string? TryReadString(string json, string property)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.ValueKind == JsonValueKind.Object
                   && doc.RootElement.TryGetProperty(property, out var value)
                   && value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static int? TryReadInt(string json, string property)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.TryGetProperty(property, out var value) && value.TryGetInt32(out var number) && number > 0
                ? number
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "OctoMesh token issued for tenant {Tenant}, valid {LifetimeSeconds} s")]
    private static partial void LogTokenIssued(ILogger logger, int lifetimeSeconds, string tenant);

    [LoggerMessage(Level = LogLevel.Error, Message = "OctoMesh token request rejected: HTTP {StatusCode}, error {Error}, tenant {Tenant}, client {ClientId}")]
    private static partial void LogTokenRejected(ILogger logger, int statusCode, string error, string tenant, string clientId);

    [LoggerMessage(Level = LogLevel.Error, Message = "OctoMesh identity service {Host} unavailable: HTTP {StatusCode}")]
    private static partial void LogTokenServiceUnavailable(ILogger logger, string host, int statusCode);

    [LoggerMessage(Level = LogLevel.Error, Message = "OctoMesh identity service {Host} not reachable ({ExceptionType})")]
    private static partial void LogTokenUnreachable(ILogger logger, string host, string exceptionType);
}
