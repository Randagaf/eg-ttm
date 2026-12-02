using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace EgTtm.TradingPlatform;

public sealed class TradingPlatformClient : ITradingPlatformClient
{
    private static readonly JsonSerializerOptions JsonOptions = CreateJsonOptions();

    private readonly HttpClient _httpClient;
    private readonly TradingPlatformOptions _options;
    private readonly ILogger<TradingPlatformClient> _logger;

    public TradingPlatformClient(
        HttpClient httpClient,
        IOptions<TradingPlatformOptions> options,
        ILogger<TradingPlatformClient> logger)
    {
        _httpClient = httpClient;
        _options = options.Value;
        _logger = logger;
    }

    public Task<TradingIdentity> GetIdentityAsync(CancellationToken cancellationToken = default) =>
        SendAsync<TradingIdentity>(CreateRequest(HttpMethod.Get, "me"), "get-identity", cancellationToken);

    public Task<TradingEnergyCommunity> GetEnergyCommunityAsync(
        Guid energyCommunityId,
        CancellationToken cancellationToken = default) =>
        SendAsync<TradingEnergyCommunity>(
            CreateRequest(HttpMethod.Get, $"energy-communities/{energyCommunityId:D}"),
            "get-energy-community",
            cancellationToken);

    public Task<TradingEnergyCommunity> UpdateEnergyCommunityAsync(
        Guid energyCommunityId,
        TradingEnergyCommunityUpdate profile,
        CancellationToken cancellationToken = default)
    {
        TradingContractRules.EnsureValid(profile);
        var request = CreateRequest(HttpMethod.Put, $"energy-communities/{energyCommunityId:D}");
        request.Content = JsonContent.Create(profile, options: JsonOptions);
        return SendAsync<TradingEnergyCommunity>(request, "update-energy-community", cancellationToken);
    }

    public Task<TradingMarket[]> ListMarketsAsync(
        TradingMarketStatus? status = null,
        CancellationToken cancellationToken = default) =>
        SendAsync<TradingMarket[]>(
            CreateRequest(HttpMethod.Get, Query("markets", ("status", status?.ToString()))),
            "list-markets",
            cancellationToken);

    public Task<TradingMarket> GetMarketAsync(DateOnly deliveryDate, CancellationToken cancellationToken = default) =>
        SendAsync<TradingMarket>(
            CreateRequest(HttpMethod.Get, $"markets/{FormatDate(deliveryDate)}"),
            "get-market",
            cancellationToken);

    public Task<TradingPosition> SubmitPositionAsync(
        TradingPositionRequest position,
        Guid idempotencyKey,
        CancellationToken cancellationToken = default)
    {
        TradingContractRules.EnsureValid(position);
        if (idempotencyKey == Guid.Empty)
        {
            throw new ArgumentException("The idempotency key must be a non-empty UUID.", nameof(idempotencyKey));
        }

        var request = CreateRequest(HttpMethod.Post, "positions");
        request.Headers.Add("Idempotency-Key", idempotencyKey.ToString("D"));
        request.Content = JsonContent.Create(position, options: JsonOptions);

        return SendAsync<TradingPosition>(request, "submit-position", cancellationToken);
    }

    public Task<TradingPosition[]> ListPositionsAsync(
        TradingPositionFilters? filters = null,
        CancellationToken cancellationToken = default) =>
        SendAsync<TradingPosition[]>(
            CreateRequest(
                HttpMethod.Get,
                Query(
                    "positions",
                    ("deliveryDate", filters?.DeliveryDate is { } date ? FormatDate(date) : null),
                    ("intervalStart", filters?.IntervalStart is { } start ? FormatTimestamp(start) : null),
                    ("type", filters?.Type?.ToString()),
                    ("status", filters?.Status?.ToString()))),
            "list-positions",
            cancellationToken);

    public Task<TradingPosition> GetPositionAsync(Guid positionId, CancellationToken cancellationToken = default) =>
        SendAsync<TradingPosition>(
            CreateRequest(HttpMethod.Get, $"positions/{positionId:D}"),
            "get-position",
            cancellationToken);

    public Task<TradingPosition> UpdatePositionAsync(
        Guid positionId,
        TradingPositionUpdate position,
        CancellationToken cancellationToken = default)
    {
        TradingContractRules.EnsureValid(position);
        var request = CreateRequest(HttpMethod.Put, $"positions/{positionId:D}");
        request.Content = JsonContent.Create(position, options: JsonOptions);
        return SendAsync<TradingPosition>(request, "update-position", cancellationToken);
    }

    public Task<TradingPosition> CancelPositionAsync(Guid positionId, CancellationToken cancellationToken = default) =>
        SendAsync<TradingPosition>(
            CreateRequest(HttpMethod.Delete, $"positions/{positionId:D}"),
            "cancel-position",
            cancellationToken);

    public Task<TradingAllocation[]> ListAllocationsAsync(
        DateOnly deliveryDate,
        TradingAllocationFilters? filters = null,
        CancellationToken cancellationToken = default) =>
        SendAsync<TradingAllocation[]>(
            CreateRequest(
                HttpMethod.Get,
                Query(
                    $"markets/{FormatDate(deliveryDate)}/allocations",
                    ("intervalStart", filters?.IntervalStart is { } start ? FormatTimestamp(start) : null))),
            "list-allocations",
            cancellationToken);

    public Task<TradingTrade[]> ListTradesAsync(
        DateOnly deliveryDate,
        TradingTradeFilters? filters = null,
        CancellationToken cancellationToken = default) =>
        SendAsync<TradingTrade[]>(
            CreateRequest(
                HttpMethod.Get,
                Query(
                    $"markets/{FormatDate(deliveryDate)}/trades",
                    ("direction", filters?.Direction?.ToString()),
                    ("intervalStart", filters?.IntervalStart is { } start ? FormatTimestamp(start) : null),
                    ("positionId", filters?.PositionId?.ToString("D")))),
            "list-trades",
            cancellationToken);

    private HttpRequestMessage CreateRequest(HttpMethod method, string path)
    {
        EnsureEnabled();

        var request = new HttpRequestMessage(method, path);
        request.Headers.Add("X-API-Key", _options.ApiKey!);
        request.Headers.Add("X-Request-Id", Guid.NewGuid().ToString("D"));
        return request;
    }

    private async Task<T> SendAsync<T>(
        HttpRequestMessage request,
        string operation,
        CancellationToken cancellationToken)
    {
        using (request)
        using (var response = await _httpClient.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken))
        {
            if (!response.IsSuccessStatusCode)
            {
                var exception = await ReadApiErrorAsync(response, cancellationToken);
                _logger.LogWarning(
                    "Trading platform operation {Operation} returned HTTP {StatusCode} ({ErrorCode}), request {RequestId}.",
                    operation,
                    (int)exception.StatusCode,
                    exception.ErrorCode,
                    exception.RequestId);
                throw exception;
            }

            try
            {
                var result = await response.Content.ReadFromJsonAsync<T>(JsonOptions, cancellationToken);
                return result ?? throw InvalidSuccessResponse(response.StatusCode, operation);
            }
            catch (JsonException exception)
            {
                _logger.LogWarning(
                    exception,
                    "Trading platform operation {Operation} returned an invalid response (HTTP {StatusCode}).",
                    operation,
                    (int)response.StatusCode);
                throw new TradingPlatformException(
                    response.StatusCode,
                    $"The trading platform returned an invalid response for {operation}.",
                    innerException: exception);
            }
        }
    }

    private static async Task<TradingPlatformException> ReadApiErrorAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        try
        {
            var error = await response.Content.ReadFromJsonAsync<TradingPlatformError>(JsonOptions, cancellationToken);
            return error is null
                ? new TradingPlatformException(
                    response.StatusCode,
                    "The trading platform returned an empty error response.",
                    retryAfter: GetRetryAfter(response))
                : new TradingPlatformException(
                    response.StatusCode,
                    error.Message,
                    error.Code,
                    error.RequestId ?? GetHeader(response, "X-Request-Id"),
                    error.Details,
                    retryAfter: GetRetryAfter(response));
        }
        catch (JsonException exception)
        {
            return new TradingPlatformException(
                response.StatusCode,
                "The trading platform returned an invalid error response.",
                requestId: GetHeader(response, "X-Request-Id"),
                innerException: exception,
                retryAfter: GetRetryAfter(response));
        }
    }

    private static string? GetRetryAfter(HttpResponseMessage response) => GetHeader(response, "Retry-After");

    private static string? GetHeader(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues(name, out var values) ? values.FirstOrDefault() : null;

    private static TradingPlatformException InvalidSuccessResponse(HttpStatusCode statusCode, string operation) =>
        new(statusCode, $"The trading platform returned an empty response for {operation}.");

    private void EnsureEnabled()
    {
        if (!_options.Enabled || _options.BaseUrl is null || string.IsNullOrWhiteSpace(_options.ApiKey))
        {
            throw new InvalidOperationException(
                $"The trading platform client is disabled or not configured. Configure {TradingPlatformOptions.SectionName} before using it.");
        }
    }

    private static string Query(string path, params (string Name, string? Value)[] parameters)
    {
        var values = parameters
            .Where(parameter => parameter.Value is not null)
            .Select(parameter =>
                $"{Uri.EscapeDataString(parameter.Name)}={Uri.EscapeDataString(parameter.Value!)}")
            .ToArray();

        return values.Length == 0 ? path : $"{path}?{string.Join("&", values)}";
    }

    private static string FormatDate(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    // Contract pattern for intervalStart: UTC with "Z" on a full quarter hour (not "+00:00").
    private static string FormatTimestamp(DateTimeOffset timestamp)
    {
        TradingContractRules.EnsureQuarterHour(timestamp);
        return timestamp.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
    }

    private static JsonSerializerOptions CreateJsonOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            PropertyNameCaseInsensitive = true,
        };
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }
}
