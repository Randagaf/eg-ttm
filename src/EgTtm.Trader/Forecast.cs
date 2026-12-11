using System.Globalization;
using System.Net.Http.Json;
using EgTtm.DataCache.Contracts;
using Microsoft.Extensions.Options;

namespace EgTtm.Trader;

/// <summary>
/// Forecast of the community for one delivery day (community totals only). <see cref="NetKwh"/> is set
/// when the source gives its own net (AIT: surplus − shortfall); the position uses it (decision #44).
/// </summary>
public sealed record Forecast(DateOnly DeliveryDate, string Source, string Version, decimal ProductionKwh, decimal ConsumptionKwh, DateOnly? BasedOn, DateTimeOffset RetrievedAt)
{
    public decimal? NetKwh { get; init; }

    public AitForecastDetails? Ait { get; init; }

    /// <summary>Set when this forecast stands in for AIT: why AIT had none.</summary>
    public string? FallbackReason { get; init; }
}

/// <summary>AIT's information about its forecast (stored and shown).</summary>
public sealed record AitForecastDetails(Guid RequestId, decimal? BacktestMaeNetKwh, int BacktestDays, decimal? NetKwhLower, decimal? NetKwhUpper, decimal? UncertaintyLevel, string WeatherSource, bool WeatherFallback);

/// <summary>Why there is no forecast: the reason is stored and shown (scenario "analytics outage").</summary>
public sealed class ForecastUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

public interface IForecastSource
{
    /// <exception cref="ForecastUnavailableException">No forecast for the day.</exception>
    Task<Forecast> GetAsync(DateOnly deliveryDate, CancellationToken cancellationToken);
}

/// <summary>
/// Stand-in while AIT is not configured (decision #29) and fallback while AIT has no forecast
/// (decision #44): the community's actuals of the same weekday one week earlier, from the data cache.
/// Marked as source <c>SIMULATED</c> everywhere it shows up.
/// </summary>
public sealed class SimulatedForecastSource(DataCacheClient dataCache, IOptions<TraderOptions> options, [FromKeyedServices(TraderClock.Key)] TimeProvider clock) : IForecastSource
{
    public const string SourceName = "SIMULATED";
    public const string Version = "same-weekday-last-week-1";

    public async Task<Forecast> GetAsync(DateOnly deliveryDate, CancellationToken cancellationToken)
    {
        var basedOn = deliveryDate.AddDays(-options.Value.SimulatedForecastLagDays);
        DayResultDto<DailyBalanceDto> day;
        try
        {
            var range = await dataCache.GetDailyBalancesAsync(basedOn, basedOn, cancellationToken);
            day = range.Days.Single();
        }
        catch (DataCacheException ex)
        {
            throw new ForecastUnavailableException($"Data cache not available: {ex.Message}", ex);
        }

        if (day.Data is not { } balance)
        {
            throw new ForecastUnavailableException($"No actuals for {basedOn.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}: {day.Error ?? "missing"}.");
        }

        if (!balance.Frozen)
        {
            throw new ForecastUnavailableException($"Actuals of {basedOn.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)} are not final yet.");
        }

        return new Forecast(deliveryDate, SourceName, Version, balance.ProductionKwh, balance.ConsumptionKwh, basedOn, clock.GetUtcNow());
    }
}

public sealed class DataCacheException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Client of the data cache's internal API v1 (community totals only: caller "trader").</summary>
public sealed class DataCacheClient(HttpClient http, IOptions<DataCacheOptions> options)
{
    public async Task<DayRangeDto<DailyBalanceDto>> GetDailyBalancesAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        var url = $"{DataCacheApi.DailyBalances}?from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}";
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Add(DataCacheApi.ApiKeyHeader, options.Value.ApiKey);
        request.Headers.Add(DataCacheApi.RequestIdHeader, Guid.NewGuid().ToString("D"));
        try
        {
            using var response = await http.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                var error = await TryReadError(response, cancellationToken);
                throw new DataCacheException($"HTTP {(int)response.StatusCode} {error?.Code} (request {error?.RequestId})");
            }

            return await response.Content.ReadFromJsonAsync<DayRangeDto<DailyBalanceDto>>(cancellationToken)
                ?? throw new DataCacheException("empty answer");
        }
        catch (HttpRequestException ex)
        {
            throw new DataCacheException(ex.Message, ex);
        }
        catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new DataCacheException("timeout", ex);
        }
    }

    private static async Task<ApiErrorDto?> TryReadError(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            return await response.Content.ReadFromJsonAsync<ApiErrorDto>(cancellationToken);
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }
}

/// <summary>The trader's own clock (keyed), replaced in tests; HTTP timeouts stay on real time.</summary>
public static class TraderClock
{
    public const string Key = "trader-clock";
}
