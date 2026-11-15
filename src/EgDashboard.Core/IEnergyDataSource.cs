namespace EgDashboard.Core;

/// <summary>
/// Read access to the data of the community (implemented by the OctoMesh client).
/// All days are community days (see <see cref="CommunityCalendar"/>).
/// </summary>
public interface IEnergyDataSource
{
    /// <summary>All consumer and producer metering points with their register anchors.</summary>
    Task<IReadOnlyList<MeteringPoint>> GetMeteringPointsAsync(CancellationToken cancellationToken);

    /// <summary>Community totals per register for one day.</summary>
    Task<DailyBalance> GetDailyBalanceAsync(DateOnly day, CancellationToken cancellationToken);

    /// <summary>Community totals per register and 15-minute slot for one day.</summary>
    Task<DayProfile> GetDayProfileAsync(DateOnly day, CancellationToken cancellationToken);

    /// <summary>Number of received values per register and data quality for one day.</summary>
    Task<IReadOnlyList<RegisterQualityCounts>> GetQualityCountsAsync(DateOnly day, CancellationToken cancellationToken);

    /// <summary>The 15-minute values of the given anchors (usually one metering point) for one day.</summary>
    Task<IReadOnlyList<MeterValue>> GetMeterValuesAsync(IReadOnlyCollection<RegisterAnchor> anchors, DateOnly day, CancellationToken cancellationToken);
}

/// <summary>Received values of one register, counted per data quality.</summary>
public sealed record RegisterQualityCounts(string ObisCode, IReadOnlyDictionary<DataQuality, int> Counts);

/// <summary>One 15-minute value of one register anchor.</summary>
public sealed record MeterValue(string AnchorRtId, string ObisCode, DateTimeOffset StartUtc, decimal Kwh, DataQuality Quality);
