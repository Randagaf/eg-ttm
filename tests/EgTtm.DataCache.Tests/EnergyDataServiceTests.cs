using EgDashboard.Core;
using EgDashboard.OctoMesh;
using EgTtm.DataCache.Testing;
using EgTtm.DataCache.Data;

namespace EgTtm.DataCache.Tests;

public sealed class EnergyDataServiceTests : IDisposable
{
    private readonly ServiceHarness _h = new();

    public void Dispose() => _h.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Frozen_complete_day_is_read_once_then_served_from_the_cache()
    {
        var service = _h.Service();

        var first = await service.GetDailyBalanceAsync(Samples.FrozenDay, Ct);
        _h.ShortTerm.Clear();
        var second = await service.GetDailyBalanceAsync(Samples.FrozenDay, Ct);

        Assert.Equal(DataOrigin.Live, first.Origin);
        Assert.Equal(DataOrigin.Cache, second.Origin);
        Assert.Equal(first.Value.Consumption, second.Value.Consumption);
        Assert.Equal(1, _h.Source.CallsTo(nameof(IEnergyDataSource.GetDailyBalanceAsync)));
    }

    [Fact]
    public async Task Cached_days_are_available_after_a_restart_even_when_octomesh_is_down()
    {
        await _h.Service().GetDailyBalanceAsync(Samples.FrozenDay, Ct);
        _h.Source.FailWith = (_, _) => new OctoMeshException(OctoMeshErrorKind.Unreachable, "OctoMesh down");

        var afterRestart = await _h.Restarted().GetDailyBalanceAsync(Samples.FrozenDay, Ct);

        Assert.Equal(DataOrigin.Cache, afterRestart.Origin);
        Assert.True(afterRestart.Value.IsAllocated);
    }

    [Fact]
    public async Task Frozen_day_without_allocation_stays_live()
    {
        _h.Source.IsAllocated = _ => false;
        var service = _h.Service();

        await service.GetDailyBalanceAsync(Samples.Yesterday, Ct);
        _h.ShortTerm.Clear();
        var again = await service.GetDailyBalanceAsync(Samples.Yesterday, Ct);

        Assert.Equal(DataOrigin.Live, again.Origin);
        Assert.Equal(2, _h.Source.CallsTo(nameof(IEnergyDataSource.GetDailyBalanceAsync)));
        Assert.Equal(0, (await _h.Cache.GetStatisticsAsync(Ct)).Entries);
    }

    [Fact]
    public async Task Open_day_is_never_stored_but_reused_for_a_short_time()
    {
        var service = _h.Service();

        var first = await service.GetDailyBalanceAsync(Samples.Today, Ct);
        _h.Clock.Advance(TimeSpan.FromSeconds(30));
        var second = await service.GetDailyBalanceAsync(Samples.Today, Ct);
        _h.Clock.Advance(TimeSpan.FromSeconds(31));
        var third = await service.GetDailyBalanceAsync(Samples.Today, Ct);

        Assert.Equal(DataOrigin.Live, first.Origin);
        Assert.Equal(DataOrigin.Memory, second.Origin);
        Assert.Equal(first.RetrievedAt, second.RetrievedAt);
        Assert.Equal(DataOrigin.Live, third.Origin);
        Assert.Equal(2, _h.Source.CallsTo(nameof(IEnergyDataSource.GetDailyBalanceAsync)));
        Assert.Equal(0, (await _h.Cache.GetStatisticsAsync(Ct)).Entries);
    }

    [Fact]
    public async Task Yesterday_becomes_cacheable_at_the_cut_off()
    {
        using var h = new ServiceHarness(now: new DateTimeOffset(2026, 11, 15, 4, 59, 0, TimeSpan.Zero)); // 05:59 Vienna
        var service = h.Service();

        await service.GetDailyBalanceAsync(Samples.Yesterday, Ct);
        Assert.Equal(0, (await h.Cache.GetStatisticsAsync(Ct)).Entries);

        h.Clock.Advance(TimeSpan.FromMinutes(1)); // 06:00 Vienna
        h.ShortTerm.Clear();
        await service.GetDailyBalanceAsync(Samples.Yesterday, Ct);
        Assert.Equal(1, (await h.Cache.GetStatisticsAsync(Ct)).Entries);
    }

    [Fact]
    public async Task Disabled_cache_reads_frozen_days_live()
    {
        using var h = new ServiceHarness(new DataOptions { CacheEnabled = false });
        var service = h.Service();

        await service.GetDailyBalanceAsync(Samples.FrozenDay, Ct);
        h.ShortTerm.Clear();
        var again = await service.GetDailyBalanceAsync(Samples.FrozenDay, Ct);

        Assert.Equal(DataOrigin.Live, again.Origin);
        Assert.Equal(2, h.Source.CallsTo(nameof(IEnergyDataSource.GetDailyBalanceAsync)));
    }

    [Fact]
    public async Task Clearing_the_cache_reads_again()
    {
        var service = _h.Service();
        await service.GetDailyBalanceAsync(Samples.FrozenDay, Ct);

        Assert.Equal(1, await service.ClearCacheAsync(Ct));
        var again = await service.GetDailyBalanceAsync(Samples.FrozenDay, Ct);

        Assert.Equal(DataOrigin.Live, again.Origin);
        Assert.Equal(2, _h.Source.CallsTo(nameof(IEnergyDataSource.GetDailyBalanceAsync)));
    }

    [Fact]
    public async Task Range_returns_one_result_per_day_and_keeps_going_when_a_day_fails()
    {
        var failing = new DateOnly(2026, 11, 3);
        _h.Source.FailWith = (_, day) => day == failing ? new OctoMeshException(OctoMeshErrorKind.GraphQl, "GraphQL error in 'DaySums': boom") : null;

        var results = await _h.Service().GetDailyBalancesAsync(new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 5), Ct);

        Assert.Equal(5, results.Count);
        Assert.Equal(new DateOnly(2026, 11, 1), results[0].Day);
        Assert.Equal(new DateOnly(2026, 11, 5), results[^1].Day);
        var failed = Assert.Single(results, r => !r.Ok);
        Assert.Equal(failing, failed.Day);
        Assert.Contains("boom", failed.Error);
        Assert.Equal(4, results.Count(r => r.Ok));
    }

    [Theory]
    [InlineData(2026, 11, 5, 2026, 11, 1)] // reversed
    [InlineData(2026, 1, 1, 2026, 12, 31)] // longer than 92 days
    public async Task Invalid_ranges_are_refused(int y1, int m1, int d1, int y2, int m2, int d2)
    {
        await Assert.ThrowsAsync<ArgumentException>(() =>
            _h.Service().GetDailyBalancesAsync(new DateOnly(y1, m1, d1), new DateOnly(y2, m2, d2), Ct));
        Assert.Equal(0, _h.Source.CallsTo(nameof(IEnergyDataSource.GetDailyBalanceAsync)));
    }

    [Fact]
    public async Task Profile_is_cached_only_with_allocation()
    {
        _h.Source.IsAllocated = day => day == Samples.FrozenDay;
        var service = _h.Service();

        await service.GetDayProfileAsync(Samples.FrozenDay, Ct);
        await service.GetDayProfileAsync(Samples.Yesterday, Ct);

        Assert.Equal(1, (await _h.Cache.GetStatisticsAsync(Ct)).Entries);
    }

    [Fact]
    public async Task Day_quality_compares_counts_with_the_master_data()
    {
        _h.Source.Points.Clear();
        _h.Source.Points.Add(Samples.Consumer());

        var quality = await _h.Service().GetDayQualityAsync(Samples.FrozenDay, Ct);

        Assert.Equal(DayQualityLevel.Complete, quality.Value.Level);
        Assert.Equal(192, quality.Value.Expected);
        Assert.Equal(DataOrigin.Live, quality.Origin);
    }

    [Fact]
    public async Task Day_qualities_for_a_range_reuse_the_master_data()
    {
        var results = await _h.Service().GetDayQualitiesAsync(new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 7), Ct);

        Assert.Equal(7, results.Count(r => r.Ok));
        Assert.Equal(1, _h.Source.CallsTo(nameof(IEnergyDataSource.GetMeteringPointsAsync)));
    }

    [Fact]
    public async Task Metering_point_day_is_built_and_cached_only_without_gaps()
    {
        var service = _h.Service();

        var complete = await service.GetMeteringPointDayAsync("p1", Samples.FrozenDay, Ct);
        _h.Source.Gaps = 4;
        var withGaps = await service.GetMeteringPointDayAsync("c1", Samples.FrozenDay, Ct);

        Assert.NotNull(complete);
        Assert.False(complete.Value.HasGaps);
        Assert.Equal(3, complete.Value.Registers.Count);
        Assert.True(withGaps!.Value.HasGaps);
        Assert.Equal(1, (await _h.Cache.GetStatisticsAsync(Ct)).Entries);
    }

    [Fact]
    public async Task Unknown_metering_point_gives_null()
    {
        Assert.Null(await _h.Service().GetMeteringPointDayAsync("nope", Samples.FrozenDay, Ct));
        Assert.Equal(0, _h.Source.CallsTo(nameof(IEnergyDataSource.GetMeterValuesAsync)));
    }

    [Fact]
    public async Task Master_data_is_reused_for_the_configured_time()
    {
        var service = _h.Service();

        await service.GetMeteringPointsAsync(Ct);
        _h.Clock.Advance(TimeSpan.FromMinutes(4));
        var reused = await service.GetMeteringPointsAsync(Ct);
        _h.Clock.Advance(TimeSpan.FromMinutes(2));
        var fresh = await service.GetMeteringPointsAsync(Ct);

        Assert.Equal(DataOrigin.Memory, reused.Origin);
        Assert.Equal(DataOrigin.Live, fresh.Origin);
        Assert.Equal(2, _h.Source.CallsTo(nameof(IEnergyDataSource.GetMeteringPointsAsync)));
    }

    [Fact]
    public async Task Octomesh_failures_are_recorded_and_rethrown()
    {
        var service = _h.Service();
        Assert.Null(_h.Status.Reachable);

        await service.GetDailyBalanceAsync(Samples.Today, Ct);
        Assert.True(_h.Status.Reachable);

        _h.Clock.Advance(TimeSpan.FromMinutes(2));
        _h.Source.FailWith = (_, _) => new OctoMeshException(OctoMeshErrorKind.Unreachable, "OctoMesh assets.machasing.com not reachable.");
        var ex = await Assert.ThrowsAsync<OctoMeshException>(() => service.GetDailyBalanceAsync(Samples.Today, Ct));

        Assert.Equal(OctoMeshErrorKind.Unreachable, ex.Kind);
        Assert.False(_h.Status.Reachable);
        Assert.Equal("balance", _h.Status.LastFailure?.Operation);
        Assert.Equal(OctoMeshErrorKind.Unreachable, _h.Status.LastFailure?.ErrorKind);
        Assert.Equal(Samples.Now, _h.Status.LastSuccess?.At);
    }

    [Fact]
    public async Task Metrics_count_cache_hits_and_octomesh_calls()
    {
        var service = _h.Service();

        await service.GetDailyBalanceAsync(Samples.FrozenDay, Ct);
        _h.ShortTerm.Clear();
        await service.GetDailyBalanceAsync(Samples.FrozenDay, Ct);

        Assert.Equal(1, _h.Hits.GetMeasurementSnapshot().Sum(m => m.Value));
        var calls = _h.Calls.GetMeasurementSnapshot();
        Assert.Equal(1, calls.Sum(m => m.Value));
        Assert.Equal("success", calls[0].Tags["outcome"]);
        Assert.Equal("balance", calls[0].Tags["kind"]);
    }

    [Fact]
    public void Calendar_helpers_use_the_clock()
    {
        var service = _h.Service();

        Assert.Equal(Samples.Today, service.Today);
        Assert.Equal(Samples.Yesterday, service.LatestFrozenDay);
        Assert.True(service.IsFrozen(Samples.Yesterday));
        Assert.False(service.IsFrozen(Samples.Today));
    }
}
