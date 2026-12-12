namespace EgTtm.DataCache.Contracts;

/// <summary>
/// Internal API of the data cache, version 1 (docu/data-contract.md § 5). Every request needs the
/// header <see cref="ApiKeyHeader"/> with the key of the calling service, or (only for
/// <see cref="Callers.Ait"/>) an OctoMesh access token as <c>Authorization: Bearer</c>; each endpoint
/// allows only some callers. Community aggregates for <see cref="Callers.Trader"/>; per-meter
/// (personal) data only for <see cref="Callers.Dashboard"/>.
/// </summary>
public static class DataCacheApi
{
    public const string Version = "v1";
    public const string BasePath = "/api/v1";
    public const string ApiKeyHeader = "X-Api-Key";
    public const string RequestIdHeader = "X-Request-Id";

    /// <summary>
    /// Base path of the interface for AIT (decision #41), versioned on its own and the only path the
    /// AIT Ingress forwards (<c>deploy/cloud-lab/ait</c>). Only caller <see cref="Callers.Ait"/>.
    /// </summary>
    public const string AitBasePath = "/ait/v1";

    /// <summary>
    /// GET ?from=YYYY-MM-DD&amp;to=YYYY-MM-DD (Vienna days, at most <see cref="AitMaxProfileDays"/>) →
    /// <see cref="AitProfileDto"/>: the community's 15-minute values per register, never per metering
    /// point. Provisional format until agreed with AIT (decision #45).
    /// </summary>
    public const string AitProfile = AitBasePath + "/community/profile";

    /// <summary>Largest period of one <see cref="AitProfile"/> request, in days.</summary>
    public const int AitMaxProfileDays = 31;

    /// <summary>GET ?from=YYYY-MM-DD&amp;to=YYYY-MM-DD (Vienna days) → <see cref="DayRangeDto{T}"/> of <see cref="DailyBalanceDto"/>.</summary>
    public const string DailyBalances = BasePath + "/community/daily-balances";

    /// <summary>GET ?date=YYYY-MM-DD → <see cref="DayProfileDto"/>.</summary>
    public const string DayProfile = BasePath + "/community/day-profile";

    /// <summary>GET ?from=&amp;to= → <see cref="DayRangeDto{T}"/> of <see cref="DayQualityDto"/>.</summary>
    public const string Quality = BasePath + "/community/quality";

    /// <summary>GET → list of <see cref="MeteringPointDto"/> (personal data).</summary>
    public const string MeteringPoints = BasePath + "/metering-points";

    /// <summary>GET {rtId}/values?date= → <see cref="MeteringPointDayDto"/> (personal data).</summary>
    public const string MeteringPointValues = BasePath + "/metering-points/{rtId}/values";

    /// <summary>GET → <see cref="DataCacheStatusDto"/>: OctoMesh connection, settings (never the secret), cache (dashboard only).</summary>
    public const string Status = BasePath + "/status";

    /// <summary>POST → <see cref="CacheClearedDto"/>: removes all cached days, e.g. after a simulation reset (dashboard only).</summary>
    public const string ClearCache = BasePath + "/cache/clear";

    /// <summary>Names of the calling services: our own each with its own key, AIT with an OctoMesh token.</summary>
    public static class Callers
    {
        public const string Dashboard = "dashboard";
        public const string Trader = "trader";

        /// <summary>The AIT forecast service: OctoMesh token of our client <c>eg-ttm-ait</c>, never a key.</summary>
        public const string Ait = "ait";
    }

    /// <summary>Error codes in <see cref="ApiErrorDto.Code"/>.</summary>
    public static class Errors
    {
        public const string Unauthorized = "UNAUTHORIZED";
        public const string Forbidden = "FORBIDDEN";
        public const string ValidationFailed = "VALIDATION_FAILED";
        public const string NotFound = "NOT_FOUND";
        public const string UpstreamError = "UPSTREAM_ERROR";
    }
}

/// <summary>Error answer. <see cref="UpstreamKind"/> names the kind of OctoMesh failure for <c>UPSTREAM_ERROR</c> (e.g. Unreachable, Authentication).</summary>
public sealed record ApiErrorDto(string Code, string Message, string RequestId, string? UpstreamKind = null);

/// <summary>Where a value came from: the OctoMesh platform now (Live), the in-memory cache or the day cache on disk.</summary>
public sealed record SourceDto(string Origin, DateTimeOffset RetrievedAt);

public sealed record DayResultDto<T>(DateOnly Day, T? Data, SourceDto? Source, string? Error);

public sealed record DayRangeDto<T>(DateOnly From, DateOnly To, string TimeZone, IReadOnlyList<DayResultDto<T>> Days);

public sealed record RegisterTotalDto(string ObisCode, decimal Kwh, int ValueCount);

public sealed record AllocationCheckDto(bool Checked, bool Consistent, decimal DifferenceKwh, decimal ToleranceKwh);

/// <summary>Community totals of one Vienna day (actuals). Net = surplus − shortfall; positive could have been offered.</summary>
public sealed record DailyBalanceDto(
    DateOnly Day,
    int Slots,
    bool Frozen,
    bool Allocated,
    decimal ConsumptionKwh,
    decimal ProductionKwh,
    decimal CoveredKwh,
    decimal ContributedKwh,
    decimal SurplusKwh,
    decimal ShortfallKwh,
    decimal NetKwh,
    decimal? CoverageRatio,
    decimal? SurplusRatio,
    AllocationCheckDto AllocationCheck,
    IReadOnlyList<RegisterTotalDto> Registers);

public sealed record ProfileSlotDto(DateTimeOffset StartUtc, IReadOnlyDictionary<string, decimal> KwhByRegister);

public sealed record DayProfileDto(DateOnly Day, string TimeZone, bool Frozen, SourceDto Source, IReadOnlyList<ProfileSlotDto> Slots);

public sealed record RegisterQualityDto(string ObisCode, int Expected, int Received, int Missing, IReadOnlyDictionary<string, int> ReceivedByQuality);

public sealed record DayQualityDto(DateOnly Day, int Slots, string Level, int Expected, int Received, int Missing, IReadOnlyList<RegisterQualityDto> Registers);

public sealed record MeteringPointDto(
    string RtId,
    string Number,
    string Name,
    string Kind,
    string? FacilityName,
    string? CustomerNumber,
    string? ProductionType,
    decimal? CapacityKwp,
    decimal? YearlyConsumptionKwh,
    decimal? PartitionFactorPercent,
    string? State,
    string? DataSource,
    bool Active,
    IReadOnlyList<string> Registers);

public sealed record MeterValueDto(DateTimeOffset StartUtc, decimal Kwh, string Quality);

public sealed record GapDto(DateTimeOffset StartUtc, DateTimeOffset EndUtc, int Slots);

public sealed record RegisterSeriesDto(string ObisCode, decimal TotalKwh, IReadOnlyList<MeterValueDto> Values, IReadOnlyList<GapDto> Gaps);

public sealed record MeteringPointDayDto(MeteringPointDto Point, DateOnly Day, int Slots, SourceDto Source, IReadOnlyList<RegisterSeriesDto> Registers);

public sealed record OctoMeshCallDto(DateTimeOffset At, string Operation, string? ErrorKind, string? Message);

public sealed record CacheStatisticsDto(bool Enabled, string Path, int Entries, long PayloadBytes, DateTimeOffset? Oldest, DateTimeOffset? Newest);

/// <summary>State of the data cache for the dashboard's status page. Never contains the client secret.</summary>
public sealed record DataCacheStatusDto(
    bool? OctoMeshReachable,
    OctoMeshCallDto? LastSuccess,
    OctoMeshCallDto? LastFailure,
    string Tenant,
    string ClientId,
    string GraphQlUrl,
    string TokenUrl,
    CacheStatisticsDto Cache,
    string CutOff,
    string TimeZone,
    DateOnly LatestFrozenDay);

public sealed record CacheClearedDto(int Removed);

/// <summary>
/// The community's 15-minute values for AIT (<see cref="DataCacheApi.AitProfile"/>). Community totals
/// only, in kWh; every day of the period appears once, in order.
/// </summary>
/// <param name="CommunityId">Our community (the tenant, <c>eg-ttm</c>): the <c>communityId</c> of the forecast contract.</param>
/// <param name="Registers">The OBIS registers delivered, the keys of <see cref="AitIntervalDto.Kwh"/>.</param>
public sealed record AitProfileDto(
    string CommunityId,
    DateOnly From,
    DateOnly To,
    string TimeZone,
    string Unit,
    int IntervalMinutes,
    IReadOnlyList<string> Registers,
    IReadOnlyList<AitProfileDayDto> Days);

/// <summary>
/// One Vienna day. <see cref="Final"/>: the reporting deadline (06:00 Vienna on the next day) has
/// passed, so values arriving later are late corrections. <see cref="Intervals"/> has one entry per
/// quarter hour of the day (92/96/100); <see cref="ValueCounts"/> counts the quarter hours that have a
/// value per register (fewer than <see cref="Slots"/> = gaps). On a read error for this day
/// <see cref="Intervals"/> and <see cref="ValueCounts"/> are null and <see cref="Error"/> says so.
/// </summary>
public sealed record AitProfileDayDto(
    DateOnly Day,
    bool Final,
    int Slots,
    IReadOnlyDictionary<string, int>? ValueCounts,
    IReadOnlyList<AitIntervalDto>? Intervals,
    string? Error);

/// <summary>A quarter hour [<see cref="Start"/>, <see cref="End"/>) in Vienna time with offset; kWh per register, null = no value.</summary>
public sealed record AitIntervalDto(DateTimeOffset Start, DateTimeOffset End, IReadOnlyDictionary<string, decimal?> Kwh);
