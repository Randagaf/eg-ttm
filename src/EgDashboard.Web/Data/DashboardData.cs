using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using EgDashboard.Core;
using EgTtm.DataCache.Contracts;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace EgDashboard.Web.Data;

/// <summary>
/// Section <c>DataCache</c>: where the data cache service is and the dashboard's key for it (caller
/// "dashboard"). The dashboard itself never talks to OctoMesh (docu/architecture.md, decision #24).
/// </summary>
public sealed class DataCacheClientOptions : IValidatableObject
{
    public const string SectionName = "DataCache";

    [Required]
    public Uri? BaseUrl { get; set; }

    /// <summary>Secret: the data cache's key for caller "dashboard" (user-secrets, Kubernetes Secret).</summary>
    public string? ApiKey { get; set; }

    /// <summary>Tenant named in the report text for the course staff.</summary>
    public string Tenant { get; set; } = "eg-ttm";

    /// <summary>Local time on day d+1 after which day d is frozen; the same value as the data cache's Data:CutOff.</summary>
    public TimeOnly CutOff { get; set; } = new(6, 0);

    public TimeSpan RequestTimeout { get; set; } = TimeSpan.FromSeconds(60);

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (BaseUrl is not { IsAbsoluteUri: true })
        {
            yield return new ValidationResult("DataCache:BaseUrl must be an absolute URL.", [nameof(BaseUrl)]);
        }

        if (string.IsNullOrEmpty(ApiKey) || ApiKey.Length < 24)
        {
            yield return new ValidationResult("DataCache:ApiKey is required (at least 24 characters, the data cache's key for caller 'dashboard').", [nameof(ApiKey)]);
        }

        if (RequestTimeout <= TimeSpan.Zero || RequestTimeout > TimeSpan.FromMinutes(5))
        {
            yield return new ValidationResult("DataCache:RequestTimeout must be between 0 and 5 minutes.", [nameof(RequestTimeout)]);
        }
    }
}

/// <summary>Why data is missing: the data cache itself, or OctoMesh behind it (kind from the data cache's answer).</summary>
public enum DataProblem
{
    DataCacheUnreachable,
    DataCacheRefused,
    OctoMeshUnreachable,
    OctoMeshAuthentication,
    OctoMeshAuthorization,
    OctoMeshQuery,
    Other,
}

/// <summary>Data could not be loaded; shown as a readable banner (no stack trace, no secret).</summary>
public sealed class DataUnavailableException(DataProblem kind, string message, string? requestId = null, Exception? inner = null)
    : Exception(message, inner)
{
    public DataProblem Kind { get; } = kind;

    public string? RequestId { get; } = requestId;
}

/// <summary>Everything the pages read; the data cache API behind it (tests: the read-through service directly).</summary>
public interface IDashboardData
{
    CommunityCalendar Calendar { get; }

    DateOnly Today { get; }

    DateOnly LatestFrozenDay { get; }

    string Tenant { get; }

    bool IsFrozen(DateOnly day);

    Task<Sourced<IReadOnlyList<MeteringPoint>>> GetMeteringPointsAsync(CancellationToken cancellationToken);

    Task<Sourced<DailyBalance>> GetDailyBalanceAsync(DateOnly day, CancellationToken cancellationToken);

    /// <exception cref="ArgumentException">The range is invalid or too long.</exception>
    Task<IReadOnlyList<DayResult<DailyBalance>>> GetDailyBalancesAsync(DateOnly first, DateOnly last, CancellationToken cancellationToken);

    Task<Sourced<DayProfile>> GetDayProfileAsync(DateOnly day, CancellationToken cancellationToken);

    /// <exception cref="ArgumentException">The range is invalid or too long.</exception>
    Task<IReadOnlyList<DayResult<DayQuality>>> GetDayQualitiesAsync(DateOnly first, DateOnly last, CancellationToken cancellationToken);

    /// <summary>Null when the metering point is unknown.</summary>
    Task<Sourced<MeteringPointDay>?> GetMeteringPointDayAsync(string meteringPointRtId, DateOnly day, CancellationToken cancellationToken);

    Task<DataCacheStatusDto> GetStatusAsync(CancellationToken cancellationToken);

    Task<int> ClearCacheAsync(CancellationToken cancellationToken);
}

/// <summary>Outcome of the last call to the data cache (for /health; never part of readiness).</summary>
public sealed class DataCacheCallStatus
{
    private readonly Lock _lock = new();

    public (DateTimeOffset At, bool Ok, string? Problem)? Last { get; private set; }

    public void Record(DateTimeOffset at, bool ok, string? problem)
    {
        lock (_lock)
        {
            Last = (at, ok, problem);
        }
    }
}

/// <summary>Reads the data cache's internal API v1 with the dashboard's key and maps the answers to the domain model.</summary>
public sealed class DataCacheClient(
    HttpClient http,
    IOptions<DataCacheClientOptions> options,
    CommunityCalendar calendar,
    [FromKeyedServices(DashboardDataServiceCollectionExtensions.ClockKey)] TimeProvider clock,
    DataCacheCallStatus status,
    ILogger<DataCacheClient> logger) : IDashboardData
{
    public CommunityCalendar Calendar => calendar;

    public DateOnly Today => calendar.DayOf(clock.GetUtcNow());

    public DateOnly LatestFrozenDay => calendar.LatestFrozenDay(clock.GetUtcNow());

    public string Tenant => options.Value.Tenant;

    public bool IsFrozen(DateOnly day) => calendar.IsFrozen(day, clock.GetUtcNow());

    public async Task<Sourced<IReadOnlyList<MeteringPoint>>> GetMeteringPointsAsync(CancellationToken cancellationToken)
    {
        var points = await GetAsync<List<MeteringPointDto>>(DataCacheApi.MeteringPoints, cancellationToken);
        // The list has no origin of its own; master data is reused briefly by the data cache.
        return new Sourced<IReadOnlyList<MeteringPoint>>(points.Select(ToDomain).ToList(), DataOrigin.Memory, clock.GetUtcNow());
    }

    public async Task<Sourced<DailyBalance>> GetDailyBalanceAsync(DateOnly day, CancellationToken cancellationToken)
    {
        var range = await GetDailyBalancesAsync(day, day, cancellationToken);
        var result = range.Single();
        return result.Data ?? throw new DataUnavailableException(DataProblem.Other, result.Error ?? "Day not loaded.");
    }

    public async Task<IReadOnlyList<DayResult<DailyBalance>>> GetDailyBalancesAsync(DateOnly first, DateOnly last, CancellationToken cancellationToken)
    {
        var range = await GetAsync<DayRangeDto<DailyBalanceDto>>($"{DataCacheApi.DailyBalances}?from={Iso(first)}&to={Iso(last)}", cancellationToken);
        return range.Days.Select(d => new DayResult<DailyBalance>(d.Day, d.Data is { } b && d.Source is { } s ? Sourced(ToDomain(b), s) : null, d.Error)).ToList();
    }

    public async Task<Sourced<DayProfile>> GetDayProfileAsync(DateOnly day, CancellationToken cancellationToken)
    {
        var profile = await GetAsync<DayProfileDto>($"{DataCacheApi.DayProfile}?date={Iso(day)}", cancellationToken);
        return Sourced(new DayProfile(profile.Day, profile.Slots.Select(s => new ProfileSlot(s.StartUtc, s.KwhByRegister)).ToList()), profile.Source);
    }

    public async Task<IReadOnlyList<DayResult<DayQuality>>> GetDayQualitiesAsync(DateOnly first, DateOnly last, CancellationToken cancellationToken)
    {
        var range = await GetAsync<DayRangeDto<DayQualityDto>>($"{DataCacheApi.Quality}?from={Iso(first)}&to={Iso(last)}", cancellationToken);
        return range.Days.Select(d => new DayResult<DayQuality>(d.Day, d.Data is { } q && d.Source is { } s ? Sourced(ToDomain(q), s) : null, d.Error)).ToList();
    }

    public async Task<Sourced<MeteringPointDay>?> GetMeteringPointDayAsync(string meteringPointRtId, DateOnly day, CancellationToken cancellationToken)
    {
        var path = DataCacheApi.MeteringPointValues.Replace("{rtId}", Uri.EscapeDataString(meteringPointRtId), StringComparison.Ordinal) + $"?date={Iso(day)}";
        var dto = await GetAsync<MeteringPointDayDto>(path, cancellationToken, nullOnNotFound: true);
        if (dto is null)
        {
            return null;
        }

        var point = ToDomain(dto.Point);
        var registers = dto.Registers.Select(r => new RegisterSeries(
            r.ObisCode,
            r.Values.Select(v => new MeterValue(point.AnchorFor(r.ObisCode)?.RtId ?? string.Empty, r.ObisCode, v.StartUtc, v.Kwh, DataQualityExtensions.Parse(v.Quality))).ToList(),
            r.Gaps.Select(g => new Gap(g.StartUtc, g.EndUtc)).ToList())).ToList();
        return Sourced(new MeteringPointDay(point, dto.Day, dto.Slots, registers), dto.Source);
    }

    public Task<DataCacheStatusDto> GetStatusAsync(CancellationToken cancellationToken) =>
        GetAsync<DataCacheStatusDto>(DataCacheApi.Status, cancellationToken)!;

    public async Task<int> ClearCacheAsync(CancellationToken cancellationToken) =>
        (await SendAsync<CacheClearedDto>(HttpMethod.Post, DataCacheApi.ClearCache, cancellationToken, nullOnNotFound: false))!.Removed;

    // ---------------------------------------------------------------- HTTP

    private Task<T> GetAsync<T>(string pathAndQuery, CancellationToken cancellationToken) =>
        SendAsync<T>(HttpMethod.Get, pathAndQuery, cancellationToken, nullOnNotFound: false)!;

    private Task<T?> GetAsync<T>(string pathAndQuery, CancellationToken cancellationToken, bool nullOnNotFound) =>
        SendAsync<T>(HttpMethod.Get, pathAndQuery, cancellationToken, nullOnNotFound);

    private async Task<T?> SendAsync<T>(HttpMethod method, string pathAndQuery, CancellationToken cancellationToken, bool nullOnNotFound)
    {
        var requestId = Guid.NewGuid().ToString("D");
        using var request = new HttpRequestMessage(method, pathAndQuery);
        request.Headers.Add(DataCacheApi.ApiKeyHeader, options.Value.ApiKey);
        request.Headers.Add(DataCacheApi.RequestIdHeader, requestId);
        try
        {
            using var response = await http.SendAsync(request, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                status.Record(clock.GetUtcNow(), true, null);
                return await response.Content.ReadFromJsonAsync<T>(cancellationToken)
                    ?? throw new DataUnavailableException(DataProblem.Other, "The data cache sent an empty answer.", requestId);
            }

            var error = await TryReadError(response, cancellationToken);
            if (response.StatusCode == HttpStatusCode.NotFound && nullOnNotFound)
            {
                status.Record(clock.GetUtcNow(), true, null);
                return default;
            }

            if (response.StatusCode == HttpStatusCode.BadRequest)
            {
                throw new ArgumentException(error?.Message ?? "The data cache refused the request.");
            }

            var problem = response.StatusCode == HttpStatusCode.BadGateway ? Upstream(error?.UpstreamKind) : DataProblem.DataCacheRefused;
            var message = problem == DataProblem.DataCacheRefused
                ? $"The data cache answered HTTP {(int)response.StatusCode} {error?.Code}."
                : error?.Message ?? "OctoMesh failed.";
            status.Record(clock.GetUtcNow(), false, $"{problem}: {message}");
            logger.LogWarning("Data cache call {Path} failed: HTTP {Status} {Code} (request {RequestId})", pathAndQuery.Split('?')[0], (int)response.StatusCode, error?.Code, requestId);
            throw new DataUnavailableException(problem, message, error?.RequestId ?? requestId);
        }
        catch (HttpRequestException ex)
        {
            status.Record(clock.GetUtcNow(), false, $"{DataProblem.DataCacheUnreachable}: {ex.Message}");
            logger.LogWarning("Data cache not reachable for {Path}: {Error} (request {RequestId})", pathAndQuery.Split('?')[0], ex.Message, requestId);
            throw new DataUnavailableException(DataProblem.DataCacheUnreachable, "The data cache could not be reached.", requestId, ex);
        }
        catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            status.Record(clock.GetUtcNow(), false, $"{DataProblem.DataCacheUnreachable}: timeout");
            throw new DataUnavailableException(DataProblem.DataCacheUnreachable, "The data cache did not answer in time.", requestId, ex);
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

    private static DataProblem Upstream(string? kind) => kind switch
    {
        "Unreachable" => DataProblem.OctoMeshUnreachable,
        "Authentication" => DataProblem.OctoMeshAuthentication,
        "Authorization" => DataProblem.OctoMeshAuthorization,
        "GraphQl" => DataProblem.OctoMeshQuery,
        _ => DataProblem.Other,
    };

    // ---------------------------------------------------------------- mapping

    private static Sourced<T> Sourced<T>(T value, SourceDto source) =>
        new(value, Enum.TryParse<DataOrigin>(source.Origin, out var origin) ? origin : DataOrigin.Live, source.RetrievedAt);

    private static DailyBalance ToDomain(DailyBalanceDto b) =>
        new(b.Day, b.Slots, b.Registers.ToDictionary(r => r.ObisCode, r => new RegisterTotal(r.ObisCode, r.Kwh, r.ValueCount)));

    private static DayQuality ToDomain(DayQualityDto q) =>
        new(q.Day, q.Slots, q.Registers.Select(r => new RegisterQuality(r.ObisCode, r.Expected,
            r.ReceivedByQuality.ToDictionary(kv => DataQualityExtensions.Parse(kv.Key), kv => kv.Value))).ToList());

    private static MeteringPoint ToDomain(MeteringPointDto p) => new()
    {
        RtId = p.RtId,
        Number = p.Number,
        Name = p.Name,
        Kind = Enum.TryParse<MeteringPointKind>(p.Kind, out var kind) ? kind : MeteringPointKind.Consumer,
        FacilityName = p.FacilityName,
        CustomerNumber = p.CustomerNumber,
        ProductionType = p.ProductionType,
        CapacityKwp = p.CapacityKwp,
        YearlyConsumptionKwh = p.YearlyConsumptionKwh,
        PartitionFactorPercent = p.PartitionFactorPercent,
        State = p.State,
        DataSource = p.DataSource,
        // The anchors' OctoMesh IDs stay in the data cache; the dashboard only needs the registers.
        Anchors = p.Registers.Select(r => new RegisterAnchor(string.Empty, r)).ToList(),
    };

    private static string Iso(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}

internal static class DataQualityExtensions
{
    public static Core.DataQuality Parse(string text) => Enum.TryParse<Core.DataQuality>(text, out var q) ? q : Core.DataQualityParser.Parse(text);
}

public static class DashboardDataServiceCollectionExtensions
{
    /// <summary>
    /// Key of the clock for the dashboard's date logic (today, frozen days). Tests replace only this
    /// one, so HTTP timeouts keep running on real time.
    /// </summary>
    public const string ClockKey = "dashboard-clock";

    public static IServiceCollection AddDashboardData(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<DataCacheClientOptions>()
            .Bind(configuration.GetSection(DataCacheClientOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddKeyedSingleton<TimeProvider>(ClockKey, (sp, _) => sp.GetRequiredService<TimeProvider>());
        services.TryAddSingleton(sp => CommunityCalendar.Vienna(sp.GetRequiredService<IOptions<DataCacheClientOptions>>().Value.CutOff));
        services.TryAddSingleton<DataCacheCallStatus>();
        services.AddHttpClient<IDashboardData, DataCacheClient>((sp, http) =>
        {
            var options = sp.GetRequiredService<IOptions<DataCacheClientOptions>>().Value;
            http.BaseAddress = options.BaseUrl;
            http.Timeout = options.RequestTimeout;
        });
        return services;
    }
}
