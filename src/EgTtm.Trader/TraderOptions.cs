using System.ComponentModel.DataAnnotations;

namespace EgTtm.Trader;

/// <summary>Section <c>Trader</c>.</summary>
public sealed class TraderOptions : IValidatableObject
{
    public const string SectionName = "Trader";

    /// <summary>SQLite file with positions, forecasts, results and history (on the PVC in Kubernetes).</summary>
    [Required]
    public string StorePath { get; set; } = "cache/eg-ttm-trader.db";

    /// <summary>From this Vienna time on, the daily run plans the next delivery day (before that only results are fetched).</summary>
    public TimeOnly RunAtLocalTime { get; set; } = new(9, 0);

    /// <summary>How often the scheduler runs (plan before close, results after settlement).</summary>
    public TimeSpan Interval { get; set; } = TimeSpan.FromMinutes(15);

    public bool SchedulerEnabled { get; set; } = true;

    public const string ForecastSimulated = "Simulated";
    public const string ForecastAit = "Ait";

    /// <summary>Forecast source: <c>Simulated</c> (decision #29) or <c>Ait</c> (section <c>Ait</c>, decision #44).</summary>
    public string Forecast { get; set; } = ForecastSimulated;

    /// <summary>The simulated forecast for day d uses the actuals of day d − this many days (same weekday a week before).</summary>
    [Range(2, 28)]
    public int SimulatedForecastLagDays { get; set; } = 7;

    /// <summary>One key per calling service: <c>Trader:Callers:dashboard</c>, <c>Trader:Callers:operator</c> (secrets).</summary>
    public Dictionary<string, string> Callers { get; set; } = new(StringComparer.Ordinal);

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (Interval < TimeSpan.FromSeconds(10))
        {
            yield return new ValidationResult("Trader:Interval must be at least 10 seconds.");
        }

        if (Forecast is not (ForecastSimulated or ForecastAit))
        {
            yield return new ValidationResult("Trader:Forecast must be Simulated or Ait.");
        }

        foreach (var (name, key) in Callers)
        {
            if (name is not (Contracts.TraderApi.Callers.Dashboard or Contracts.TraderApi.Callers.Operator))
            {
                yield return new ValidationResult($"Trader:Callers:{name} is not a known caller (dashboard, operator).");
            }
            else if (string.IsNullOrEmpty(key) || key.Length < 24)
            {
                yield return new ValidationResult($"Trader:Callers:{name} needs a key of at least 24 characters.");
            }
        }
    }
}

/// <summary>Section <c>DataCache</c>: where the data cache's internal API is and the trader's key for it.</summary>
public sealed class DataCacheOptions : IValidatableObject
{
    public const string SectionName = "DataCache";

    [Required]
    public Uri? BaseUrl { get; set; }

    /// <summary>Secret: the key the data cache knows as caller "trader".</summary>
    public string? ApiKey { get; set; }

    public TimeSpan RequestTimeout { get; set; } = TimeSpan.FromSeconds(30);

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (BaseUrl is not { IsAbsoluteUri: true })
        {
            yield return new ValidationResult("DataCache:BaseUrl must be an absolute URL.");
        }

        if (string.IsNullOrEmpty(ApiKey) || ApiKey.Length < 24)
        {
            yield return new ValidationResult("DataCache:ApiKey is required (at least 24 characters, the data cache's key for caller 'trader').");
        }

        if (RequestTimeout <= TimeSpan.Zero || RequestTimeout > TimeSpan.FromMinutes(5))
        {
            yield return new ValidationResult("DataCache:RequestTimeout must be between 0 and 5 minutes.");
        }
    }
}
