using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Net.Http.Json;
using EgTtm.Trader.Contracts;
using Microsoft.Extensions.Options;

namespace EgDashboard.Web.Trading;

/// <summary>
/// Section <c>TraderApi</c>: where the trader service is and the dashboard's key for it (caller
/// "dashboard"). Without <c>BaseUrl</c> the trading page says that no trader is connected.
/// </summary>
public sealed class TraderApiOptions : IValidatableObject
{
    public const string SectionName = "TraderApi";

    public Uri? BaseUrl { get; set; }

    /// <summary>Secret: user-secrets locally, Kubernetes Secret otherwise.</summary>
    public string? ApiKey { get; set; }

    public TimeSpan RequestTimeout { get; set; } = TimeSpan.FromSeconds(15);

    public bool Configured => BaseUrl is not null;

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (BaseUrl is null)
        {
            yield break;
        }

        if (!BaseUrl.IsAbsoluteUri)
        {
            yield return new ValidationResult("TraderApi:BaseUrl must be an absolute URL.");
        }

        if (string.IsNullOrEmpty(ApiKey) || ApiKey.Length < 24)
        {
            yield return new ValidationResult("TraderApi:ApiKey is required with TraderApi:BaseUrl (at least 24 characters, the trader's key for caller 'dashboard').");
        }

        if (RequestTimeout <= TimeSpan.Zero || RequestTimeout > TimeSpan.FromMinutes(2))
        {
            yield return new ValidationResult("TraderApi:RequestTimeout must be between 0 and 2 minutes.");
        }
    }
}

/// <summary>The trader could not be asked; the message is shown on the page (never the key).</summary>
public sealed class TraderUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

public interface ITraderClient
{
    bool Configured { get; }

    /// <exception cref="TraderUnavailableException">The trader did not answer or refused.</exception>
    Task<IReadOnlyList<DeliveryDayDto>> GetDeliveryDaysAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken);
}

/// <summary>Reads the trader's API v1 with the dashboard's own key (docu/data-contract.md § 6).</summary>
public sealed class TraderClient(HttpClient http, IOptions<TraderApiOptions> options, ILogger<TraderClient> logger) : ITraderClient
{
    public bool Configured => options.Value.Configured;

    public async Task<IReadOnlyList<DeliveryDayDto>> GetDeliveryDaysAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        if (!Configured)
        {
            throw new TraderUnavailableException("No trader is connected (TraderApi:BaseUrl is not set).");
        }

        var requestId = Guid.NewGuid().ToString("D");
        using var request = new HttpRequestMessage(HttpMethod.Get,
            $"{TraderApi.Positions}?from={from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}&to={to.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}");
        request.Headers.Add(TraderApi.ApiKeyHeader, options.Value.ApiKey);
        request.Headers.Add(TraderApi.RequestIdHeader, requestId);
        try
        {
            using var response = await http.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning("Trader API answered HTTP {Status} (request {RequestId})", (int)response.StatusCode, requestId);
                throw new TraderUnavailableException($"The trader answered HTTP {(int)response.StatusCode} (request {requestId}).");
            }

            return await response.Content.ReadFromJsonAsync<List<DeliveryDayDto>>(cancellationToken)
                ?? throw new TraderUnavailableException("The trader sent an empty answer.");
        }
        catch (HttpRequestException ex)
        {
            logger.LogWarning("Trader API not reachable: {Error} (request {RequestId})", ex.Message, requestId);
            throw new TraderUnavailableException($"The trader is not reachable (request {requestId}).", ex);
        }
        catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TraderUnavailableException($"The trader did not answer in time (request {requestId}).", ex);
        }
    }
}

public static class TradingServiceCollectionExtensions
{
    public static IServiceCollection AddTraderClient(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<TraderApiOptions>()
            .Bind(configuration.GetSection(TraderApiOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddHttpClient<ITraderClient, TraderClient>((provider, http) =>
        {
            var options = provider.GetRequiredService<IOptions<TraderApiOptions>>().Value;
            if (options.BaseUrl is not null)
            {
                http.BaseAddress = options.BaseUrl;
            }

            http.Timeout = options.RequestTimeout;
        });
        return services;
    }
}
