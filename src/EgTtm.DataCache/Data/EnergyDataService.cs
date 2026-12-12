using EgDashboard.Core;
using EgDashboard.OctoMesh;
using Microsoft.Extensions.Options;

namespace EgTtm.DataCache.Data;

/// <summary>
/// Read-through access for the pages. Every request goes to OctoMesh, except:
/// <list type="bullet">
/// <item>frozen and complete days, which are kept in the SQLite cache (they no longer change);</item>
/// <item>repeated requests within a short time (short in-memory cache).</item>
/// </list>
/// A day is complete when its D+1 allocation has arrived (daily values) or it has no gaps (one metering point).
/// </summary>
public sealed partial class EnergyDataService
{
    internal const string BalanceKind = "balance";
    internal const string ProfileKind = "profile";
    internal const string QualityKind = "quality-counts";
    internal const string ValuesKindPrefix = "values:";
    private const string MasterDataKey = "master-data";

    private readonly IEnergyDataSource _source;
    private readonly IDayCache _cache;
    private readonly ShortTermCache _shortTerm;
    private readonly CommunityCalendar _calendar;
    private readonly TimeProvider _time;
    private readonly OctoMeshStatus _status;
    private readonly DataCacheMetrics _metrics;
    private readonly DataOptions _options;
    private readonly ILogger<EnergyDataService> _logger;

    public EnergyDataService(
        IEnergyDataSource source,
        IDayCache cache,
        ShortTermCache shortTerm,
        CommunityCalendar calendar,
        [FromKeyedServices(DataCacheServiceCollectionExtensions.ClockKey)] TimeProvider time,
        OctoMeshStatus status,
        DataCacheMetrics metrics,
        IOptions<DataOptions> options,
        ILogger<EnergyDataService> logger)
    {
        _source = source;
        _cache = cache;
        _shortTerm = shortTerm;
        _calendar = calendar;
        _time = time;
        _status = status;
        _metrics = metrics;
        _options = options.Value;
        _logger = logger;
    }

    public CommunityCalendar Calendar => _calendar;

    /// <summary>The most recent frozen day: the default end of date ranges.</summary>
    public DateOnly LatestFrozenDay => _calendar.LatestFrozenDay(_time.GetUtcNow());

    public DateOnly Today => _calendar.DayOf(_time.GetUtcNow());

    public bool IsFrozen(DateOnly day) => _calendar.IsFrozen(day, _time.GetUtcNow());

    public async Task<Sourced<IReadOnlyList<MeteringPoint>>> GetMeteringPointsAsync(CancellationToken cancellationToken)
    {
        var (points, at, reused) = await _shortTerm.GetOrAddAsync(
            MasterDataKey,
            _options.MasterDataCacheDuration,
            ct => CallAsync("master-data", () => _source.GetMeteringPointsAsync(ct)),
            cancellationToken).ConfigureAwait(false);
        return new Sourced<IReadOnlyList<MeteringPoint>>(points, reused ? DataOrigin.Memory : DataOrigin.Live, at);
    }

    public Task<Sourced<DailyBalance>> GetDailyBalanceAsync(DateOnly day, CancellationToken cancellationToken) =>
        GetDayAsync(BalanceKind, day, ct => _source.GetDailyBalanceAsync(day, ct), b => b.IsAllocated, cancellationToken);

    public Task<IReadOnlyList<DayResult<DailyBalance>>> GetDailyBalancesAsync(DateOnly first, DateOnly last, CancellationToken cancellationToken) =>
        ForRangeAsync(first, last, GetDailyBalanceAsync, cancellationToken);

    public Task<Sourced<DayProfile>> GetDayProfileAsync(DateOnly day, CancellationToken cancellationToken) =>
        GetDayAsync(ProfileKind, day, ct => _source.GetDayProfileAsync(day, ct),
            p => p.Slots.Any(s => ObisCodes.Allocation.Any(s.KwhByRegister.ContainsKey)), cancellationToken);

    public Task<IReadOnlyList<DayResult<DayProfile>>> GetDayProfilesAsync(DateOnly first, DateOnly last, CancellationToken cancellationToken) =>
        ForRangeAsync(first, last, GetDayProfileAsync, cancellationToken);

    /// <summary>Data quality of a day: received values (cached like other days) against the current master data.</summary>
    public async Task<Sourced<DayQuality>> GetDayQualityAsync(DateOnly day, CancellationToken cancellationToken)
    {
        var points = await GetMeteringPointsAsync(cancellationToken).ConfigureAwait(false);
        var counts = await GetDayAsync<IReadOnlyList<RegisterQualityCounts>>(QualityKind, day,
            async ct => await _source.GetQualityCountsAsync(day, ct).ConfigureAwait(false),
            c => c.Any(r => ObisCodes.Allocation.Contains(r.ObisCode)), cancellationToken).ConfigureAwait(false);
        return new Sourced<DayQuality>(DayQuality.Build(_calendar, day, points.Value, counts.Value), counts.Origin, counts.RetrievedAt);
    }

    public Task<IReadOnlyList<DayResult<DayQuality>>> GetDayQualitiesAsync(DateOnly first, DateOnly last, CancellationToken cancellationToken) =>
        ForRangeAsync(first, last, GetDayQualityAsync, cancellationToken);

    /// <summary>One metering point on one day; null when the metering point is unknown.</summary>
    public async Task<Sourced<MeteringPointDay>?> GetMeteringPointDayAsync(string meteringPointRtId, DateOnly day, CancellationToken cancellationToken)
    {
        var points = await GetMeteringPointsAsync(cancellationToken).ConfigureAwait(false);
        var point = points.Value.FirstOrDefault(p => p.RtId == meteringPointRtId);
        if (point is null)
        {
            return null;
        }

        var values = await GetDayAsync<IReadOnlyList<MeterValue>>(ValuesKindPrefix + point.RtId, day,
            async ct => await _source.GetMeterValuesAsync(point.Anchors, day, ct).ConfigureAwait(false),
            v => !MeteringPointDay.Build(_calendar, point, day, v).HasGaps, cancellationToken).ConfigureAwait(false);
        return new Sourced<MeteringPointDay>(MeteringPointDay.Build(_calendar, point, day, values.Value), values.Origin, values.RetrievedAt);
    }

    public async Task<int> ClearCacheAsync(CancellationToken cancellationToken)
    {
        _shortTerm.Clear();
        return await _cache.ClearAsync(cancellationToken).ConfigureAwait(false);
    }

    public Task<CacheStatistics> GetCacheStatisticsAsync(CancellationToken cancellationToken) => _cache.GetStatisticsAsync(cancellationToken);

    private async Task<Sourced<T>> GetDayAsync<T>(string kind, DateOnly day, Func<CancellationToken, Task<T>> fetch, Func<T, bool> isComplete, CancellationToken cancellationToken)
        where T : notnull
    {
        var frozen = _calendar.IsFrozen(day, _time.GetUtcNow());
        if (frozen && _options.CacheEnabled)
        {
            if (await _cache.TryGetAsync<T>(kind, day, cancellationToken).ConfigureAwait(false) is { } cached)
            {
                _metrics.CacheHit(MetricKind(kind));
                return new Sourced<T>(cached.Value, DataOrigin.Cache, cached.StoredAt);
            }

            _metrics.CacheMiss(MetricKind(kind));
        }

        var (value, at, reused) = await _shortTerm.GetOrAddAsync($"{kind}|{day:yyyy-MM-dd}", _options.ShortCacheDuration, async ct =>
        {
            var result = await CallAsync(MetricKind(kind), () => fetch(ct)).ConfigureAwait(false);
            if (frozen && _options.CacheEnabled && isComplete(result))
            {
                await _cache.SetAsync(kind, day, result, ct).ConfigureAwait(false);
            }
            else if (frozen)
            {
                LogNotCached(_logger, kind, day);
            }

            return result;
        }, cancellationToken).ConfigureAwait(false);

        return new Sourced<T>(value, reused ? DataOrigin.Memory : DataOrigin.Live, at);
    }

    private async Task<IReadOnlyList<DayResult<T>>> ForRangeAsync<T>(
        DateOnly first, DateOnly last, Func<DateOnly, CancellationToken, Task<Sourced<T>>> load, CancellationToken cancellationToken)
    {
        if (last < first)
        {
            throw new ArgumentException($"Range end {last:yyyy-MM-dd} is before its start {first:yyyy-MM-dd}.", nameof(last));
        }

        var days = last.DayNumber - first.DayNumber + 1;
        if (days > _options.MaxRangeDays)
        {
            throw new ArgumentException($"At most {_options.MaxRangeDays} days per request, asked for {days}.", nameof(last));
        }

        using var gate = new SemaphoreSlim(_options.MaxParallelQueries);
        var tasks = Enumerable.Range(0, days).Select(async offset =>
        {
            var day = first.AddDays(offset);
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                return new DayResult<T>(day, await load(day, cancellationToken).ConfigureAwait(false), null);
            }
            catch (OctoMeshException ex)
            {
                return new DayResult<T>(day, null, ex.Message);
            }
            finally
            {
                gate.Release();
            }
        });

        return await Task.WhenAll(tasks).ConfigureAwait(false);
    }

    /// <summary>Calls OctoMesh and records the outcome for the status page and the metrics.</summary>
    private async Task<T> CallAsync<T>(string kind, Func<Task<T>> call)
    {
        try
        {
            var result = await call().ConfigureAwait(false);
            _status.RecordSuccess(_time.GetUtcNow(), kind);
            _metrics.OctoMeshCall(kind, "success");
            return result;
        }
        catch (OctoMeshException ex)
        {
            _status.RecordFailure(_time.GetUtcNow(), kind, ex);
            _metrics.OctoMeshCall(kind, "error");
            LogFailed(_logger, kind, ex.Kind, ex.Message);
            throw;
        }
    }

    private static string MetricKind(string kind) => kind.StartsWith(ValuesKindPrefix, StringComparison.Ordinal) ? "values" : kind;

    [LoggerMessage(Level = LogLevel.Information, Message = "Frozen day {Day} ({Kind}) is incomplete and stays live, not cached")]
    private static partial void LogNotCached(ILogger logger, string kind, DateOnly day);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Reading {Kind} from OctoMesh failed ({ErrorKind}): {Message}")]
    private static partial void LogFailed(ILogger logger, string kind, OctoMeshErrorKind errorKind, string message);
}
