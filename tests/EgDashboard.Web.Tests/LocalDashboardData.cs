using EgDashboard.Core;
using EgDashboard.Web.Data;
using EgTtm.DataCache.Contracts;
using EgTtm.DataCache.Data;
using EgTtm.DataCache.Testing;

namespace EgDashboard.Web.Tests;

/// <summary>
/// The pages' data straight from the data cache's read-through service (no HTTP), so page tests
/// keep using the fake data source. The HTTP client itself is tested end to end in the integration tests.
/// </summary>
internal sealed class LocalDashboardData(ServiceHarness harness, EnergyDataService service) : IDashboardData
{
    public CommunityCalendar Calendar => service.Calendar;

    public DateOnly Today => service.Today;

    public DateOnly LatestFrozenDay => service.LatestFrozenDay;

    public string Tenant => "eg-ttm";

    public bool IsFrozen(DateOnly day) => service.IsFrozen(day);

    public Task<Sourced<IReadOnlyList<MeteringPoint>>> GetMeteringPointsAsync(CancellationToken cancellationToken) =>
        Wrap(() => service.GetMeteringPointsAsync(cancellationToken));

    public Task<Sourced<DailyBalance>> GetDailyBalanceAsync(DateOnly day, CancellationToken cancellationToken) =>
        Wrap(() => service.GetDailyBalanceAsync(day, cancellationToken));

    public Task<IReadOnlyList<DayResult<DailyBalance>>> GetDailyBalancesAsync(DateOnly first, DateOnly last, CancellationToken cancellationToken) =>
        service.GetDailyBalancesAsync(first, last, cancellationToken);

    public Task<Sourced<DayProfile>> GetDayProfileAsync(DateOnly day, CancellationToken cancellationToken) =>
        Wrap(() => service.GetDayProfileAsync(day, cancellationToken));

    public Task<IReadOnlyList<DayResult<DayQuality>>> GetDayQualitiesAsync(DateOnly first, DateOnly last, CancellationToken cancellationToken) =>
        service.GetDayQualitiesAsync(first, last, cancellationToken);

    public Task<Sourced<MeteringPointDay>?> GetMeteringPointDayAsync(string meteringPointRtId, DateOnly day, CancellationToken cancellationToken) =>
        Wrap(() => service.GetMeteringPointDayAsync(meteringPointRtId, day, cancellationToken));

    public async Task<DataCacheStatusDto> GetStatusAsync(CancellationToken cancellationToken)
    {
        var stats = await service.GetCacheStatisticsAsync(cancellationToken);
        static OctoMeshCallDto? Call(OctoMeshCallInfo? c) => c is null ? null : new(c.At, c.Operation, c.ErrorKind?.ToString(), c.Message);
        return new DataCacheStatusDto(harness.Status.Reachable, Call(harness.Status.LastSuccess), Call(harness.Status.LastFailure),
            "eg-ttm", "eg-ttm-api", "https://assets.machasing.com/tenants/eg-ttm/GraphQL", "https://connect.machasing.com/connect/token",
            new CacheStatisticsDto(stats.Enabled, stats.Path, stats.Entries, stats.PayloadBytes, stats.Oldest, stats.Newest),
            "06:00", "Europe/Vienna", service.LatestFrozenDay);
    }

    public Task<int> ClearCacheAsync(CancellationToken cancellationToken) => service.ClearCacheAsync(cancellationToken);

    // OctoMesh failures reach the pages as the data cache API reports them: kind + readable message.
    private static async Task<T> Wrap<T>(Func<Task<T>> call)
    {
        try
        {
            return await call();
        }
        catch (EgDashboard.OctoMesh.OctoMeshException ex)
        {
            var kind = ex.Kind switch
            {
                EgDashboard.OctoMesh.OctoMeshErrorKind.Unreachable => DataProblem.OctoMeshUnreachable,
                EgDashboard.OctoMesh.OctoMeshErrorKind.Authentication => DataProblem.OctoMeshAuthentication,
                EgDashboard.OctoMesh.OctoMeshErrorKind.Authorization => DataProblem.OctoMeshAuthorization,
                EgDashboard.OctoMesh.OctoMeshErrorKind.GraphQl => DataProblem.OctoMeshQuery,
                _ => DataProblem.Other,
            };
            throw new DataUnavailableException(kind, ex.Message, null, ex);
        }
    }
}
