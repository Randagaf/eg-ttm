using EgDashboard.Core;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Time.Testing;
using EgTtm.DataCache.Testing;
using EgTtm.DataCache.Data;

namespace EgTtm.DataCache.Tests;

public sealed class SqliteDayCacheTests : IDisposable
{
    private readonly TempCache _temp = new();
    private readonly FakeTimeProvider _clock = new(Samples.Now);

    public void Dispose() => _temp.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Missing_entry_is_null_and_the_file_is_created()
    {
        var cache = _temp.Create(_clock);

        Assert.Null(await cache.TryGetAsync<DailyBalance>("balance", Samples.FrozenDay, Ct));
        Assert.True(File.Exists(cache.Path));
        Assert.StartsWith(_temp.Root, cache.Path);
    }

    [Fact]
    public async Task Daily_balance_round_trips_with_store_time()
    {
        var cache = _temp.Create(_clock);
        var balance = Samples.Balance(Samples.FrozenDay);

        await cache.SetAsync("balance", Samples.FrozenDay, balance, Ct);
        var entry = await cache.TryGetAsync<DailyBalance>("balance", Samples.FrozenDay, Ct);

        Assert.NotNull(entry);
        Assert.Equal(Samples.Now, entry.StoredAt);
        Assert.Equal(balance.Day, entry.Value.Day);
        Assert.Equal(balance.Slots, entry.Value.Slots);
        Assert.Equal(balance.Consumption, entry.Value.Consumption);
        Assert.Equal(balance.Surplus, entry.Value.Surplus);
        Assert.Equal(2400, entry.Value.ValueCount(ObisCodes.Covered));
        Assert.Equal(balance.CoverageRatio, entry.Value.CoverageRatio);
    }

    [Fact]
    public async Task Profile_quality_counts_and_meter_values_round_trip()
    {
        var cache = _temp.Create(_clock);
        var profile = Samples.Profile(Samples.FrozenDay);
        var counts = Samples.QualityCounts();
        var values = Samples.Values(Samples.Producer(), Samples.FrozenDay);

        await cache.SetAsync("profile", Samples.FrozenDay, profile, Ct);
        await cache.SetAsync<IReadOnlyList<RegisterQualityCounts>>("quality-counts", Samples.FrozenDay, counts, Ct);
        await cache.SetAsync<IReadOnlyList<MeterValue>>("values:p1", Samples.FrozenDay, values, Ct);

        var p = (await cache.TryGetAsync<DayProfile>("profile", Samples.FrozenDay, Ct))!.Value;
        Assert.Equal(96, p.Slots.Count);
        Assert.Equal(profile.Slots[10].StartUtc, p.Slots[10].StartUtc);
        Assert.Equal(1m, p.Slots[10].Kwh(ObisCodes.Covered));

        var c = (await cache.TryGetAsync<IReadOnlyList<RegisterQualityCounts>>("quality-counts", Samples.FrozenDay, Ct))!.Value;
        Assert.Equal(96, c.Single(r => r.ObisCode == ObisCodes.Covered).Counts[DataQuality.L1]);

        var v = (await cache.TryGetAsync<IReadOnlyList<MeterValue>>("values:p1", Samples.FrozenDay, Ct))!.Value;
        Assert.Equal(values, v);
    }

    [Fact]
    public async Task Kind_and_day_are_the_key()
    {
        var cache = _temp.Create(_clock);
        await cache.SetAsync("balance", Samples.FrozenDay, Samples.Balance(Samples.FrozenDay), Ct);

        Assert.Null(await cache.TryGetAsync<DailyBalance>("balance", Samples.FrozenDay.AddDays(1), Ct));
        Assert.Null(await cache.TryGetAsync<DailyBalance>("other", Samples.FrozenDay, Ct));
    }

    [Fact]
    public async Task Storing_again_replaces_the_entry()
    {
        var cache = _temp.Create(_clock);
        await cache.SetAsync("balance", Samples.FrozenDay, Samples.Balance(Samples.FrozenDay, allocated: false), Ct);
        _clock.Advance(TimeSpan.FromHours(1));
        await cache.SetAsync("balance", Samples.FrozenDay, Samples.Balance(Samples.FrozenDay), Ct);

        var entry = await cache.TryGetAsync<DailyBalance>("balance", Samples.FrozenDay, Ct);

        Assert.True(entry!.Value.IsAllocated);
        Assert.Equal(Samples.Now.AddHours(1), entry.StoredAt);
        Assert.Equal(1, (await cache.GetStatisticsAsync(Ct)).Entries);
    }

    [Fact]
    public async Task Entries_survive_a_new_instance_on_the_same_file()
    {
        await _temp.Create(_clock).SetAsync("balance", Samples.FrozenDay, Samples.Balance(Samples.FrozenDay), Ct);

        var entry = await _temp.Create(_clock).TryGetAsync<DailyBalance>("balance", Samples.FrozenDay, Ct);

        Assert.NotNull(entry);
    }

    [Fact]
    public async Task Clear_removes_everything_and_statistics_report_it()
    {
        var cache = _temp.Create(_clock);
        await cache.SetAsync("balance", Samples.FrozenDay, Samples.Balance(Samples.FrozenDay), Ct);
        _clock.Advance(TimeSpan.FromMinutes(5));
        await cache.SetAsync("balance", Samples.FrozenDay.AddDays(1), Samples.Balance(Samples.FrozenDay.AddDays(1)), Ct);

        var stats = await cache.GetStatisticsAsync(Ct);
        Assert.True(stats.Enabled);
        Assert.Equal(2, stats.Entries);
        Assert.True(stats.PayloadBytes > 0);
        Assert.Equal(Samples.Now, stats.Oldest);
        Assert.Equal(Samples.Now.AddMinutes(5), stats.Newest);

        Assert.Equal(2, await cache.ClearAsync(Ct));
        Assert.Equal(0, (await cache.GetStatisticsAsync(Ct)).Entries);
    }

    [Fact]
    public async Task Unreadable_or_outdated_rows_count_as_missing()
    {
        var cache = _temp.Create(_clock);
        await cache.SetAsync("balance", Samples.FrozenDay, Samples.Balance(Samples.FrozenDay), Ct);
        await cache.SetAsync("balance", Samples.FrozenDay.AddDays(1), Samples.Balance(Samples.FrozenDay), Ct);
        await using (var connection = new SqliteConnection($"Data Source={cache.Path}"))
        {
            await connection.OpenAsync(Ct);
            await using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE day_cache SET payload = '{ broken' WHERE day = '2026-11-02';
                UPDATE day_cache SET schema = 0 WHERE day = '2026-11-03';
                """;
            await command.ExecuteNonQueryAsync(Ct);
        }

        Assert.Null(await cache.TryGetAsync<DailyBalance>("balance", Samples.FrozenDay, Ct));
        Assert.Null(await cache.TryGetAsync<DailyBalance>("balance", Samples.FrozenDay.AddDays(1), Ct));
    }

    [Fact]
    public async Task Disabled_cache_stores_nothing_and_creates_no_file()
    {
        var cache = _temp.Create(_clock, new DataOptions { CacheEnabled = false });

        await cache.SetAsync("balance", Samples.FrozenDay, Samples.Balance(Samples.FrozenDay), Ct);

        Assert.Null(await cache.TryGetAsync<DailyBalance>("balance", Samples.FrozenDay, Ct));
        Assert.Equal(0, await cache.ClearAsync(Ct));
        Assert.False((await cache.GetStatisticsAsync(Ct)).Enabled);
        Assert.True(await cache.IsUsableAsync(Ct));
        Assert.False(File.Exists(cache.Path));
    }

    [Fact]
    public async Task Cache_in_a_usable_place_is_usable()
    {
        Assert.True(await _temp.Create(_clock).IsUsableAsync(Ct));
    }

    [Fact]
    public async Task Cache_path_that_cannot_be_created_is_reported_unusable()
    {
        // A file where the cache directory should be.
        var blocker = Path.Combine(_temp.Root, "blocked");
        await File.WriteAllTextAsync(blocker, "x", Ct);
        var cache = _temp.Create(_clock, new DataOptions { CachePath = "blocked/cache.db" });

        Assert.False(await cache.IsUsableAsync(Ct));
    }
}
