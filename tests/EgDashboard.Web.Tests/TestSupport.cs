using EgDashboard.Core;
using EgDashboard.OctoMesh;
using EgDashboard.Web.Data;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace EgDashboard.Web.Tests;

/// <summary>Sample data shaped like tenant eg-ttm.</summary>
internal static class Samples
{
    public static readonly CommunityCalendar Vienna = CommunityCalendar.Vienna();

    /// <summary>"Now" for the tests: Sunday 15.11.2026 10:00 UTC. Latest frozen day: 14.11.</summary>
    public static readonly DateTimeOffset Now = new(2026, 11, 15, 10, 0, 0, TimeSpan.Zero);

    public static readonly DateOnly FrozenDay = new(2026, 11, 2);
    public static readonly DateOnly Yesterday = new(2026, 11, 14);
    public static readonly DateOnly Today = new(2026, 11, 15);

    public static MeteringPoint Consumer(string id = "c1") => new()
    {
        RtId = id,
        Number = $"AT00999900000010210000000000000{id.PadLeft(2, '0')}"[..33],
        Name = $"Haushalt {id}",
        Kind = MeteringPointKind.Consumer,
        State = "ACTIVE",
        Anchors = [new RegisterAnchor($"{id}-g01", ObisCodes.ConsumptionMeasured), new RegisterAnchor($"{id}-g03", ObisCodes.Covered)],
    };

    public static MeteringPoint Producer(string id = "p1") => new()
    {
        RtId = id,
        Number = $"AT00999900000010220000000000000{id.PadLeft(2, '0')}"[..33],
        Name = $"PV {id}",
        Kind = MeteringPointKind.Producer,
        State = "ACTIVE",
        ProductionType = "SOLAR",
        CapacityKwp = 30,
        Anchors =
        [
            new RegisterAnchor($"{id}-g01", ObisCodes.ProductionMeasured),
            new RegisterAnchor($"{id}-g01t", ObisCodes.ProductionContributed),
            new RegisterAnchor($"{id}-p01t", ObisCodes.Surplus),
        ],
    };

    /// <summary>A day of the tenant (02.11.2026); <paramref name="coveredOffset"/> breaks Σ G.03 = Σ (G.01T − P.01T).</summary>
    public static DailyBalance Balance(DateOnly day, bool allocated = true, decimal coveredOffset = 0m)
    {
        var registers = new List<RegisterTotal>
        {
            new(ObisCodes.ConsumptionMeasured, 497.873857m, 2400),
            new(ObisCodes.ProductionMeasured, 450.396546m, 576),
        };
        if (allocated)
        {
            registers.Add(new(ObisCodes.Covered, 122.99m + coveredOffset, 2400));
            registers.Add(new(ObisCodes.ProductionContributed, 450.284m, 576));
            registers.Add(new(ObisCodes.Surplus, 327.294m, 576));
        }

        return new DailyBalance(day, Vienna.Day(day).Slots, registers.ToDictionary(r => r.ObisCode));
    }

    public static DayProfile Profile(DateOnly day, bool allocated = true, decimal coveredOffset = 0m)
    {
        // Every slot: G.03 = G.01T − P.01T (1 = 3 − 2); the offset goes into the first slot.
        var first = Vienna.SlotStarts(day).First();
        var slots = Vienna.SlotStarts(day).Select(s => new ProfileSlot(s, allocated
            ? new Dictionary<string, decimal>
            {
                [ObisCodes.ConsumptionMeasured] = 5m,
                [ObisCodes.Covered] = 1m + (s == first ? coveredOffset : 0m),
                [ObisCodes.ProductionContributed] = 3m,
                [ObisCodes.Surplus] = 2m,
            }
            : new Dictionary<string, decimal> { [ObisCodes.ConsumptionMeasured] = 5m }));
        return DayProfile.Build(Vienna, day, slots);
    }

    public static IReadOnlyList<RegisterQualityCounts> QualityCounts(bool allocated = true)
    {
        var list = new List<RegisterQualityCounts>
        {
            new(ObisCodes.ConsumptionMeasured, new Dictionary<DataQuality, int> { [DataQuality.L1] = 96 }),
        };
        if (allocated)
        {
            list.Add(new(ObisCodes.Covered, new Dictionary<DataQuality, int> { [DataQuality.L1] = 96 }));
        }

        return list;
    }

    public static IReadOnlyList<MeterValue> Values(MeteringPoint point, DateOnly day, int skipSlots = 0) =>
        point.Anchors.SelectMany(a => Vienna.SlotStarts(day).Skip(skipSlots)
            .Select(s => new MeterValue(a.RtId, a.ObisCode, s, 0.25m, DataQuality.L1))).ToList();
}

/// <summary>Data source double: answers from the samples, counts calls and can fail on demand.</summary>
internal sealed class FakeEnergyDataSource : IEnergyDataSource
{
    public List<MeteringPoint> Points { get; } = [Samples.Consumer(), Samples.Producer()];

    public Func<DateOnly, bool> IsAllocated { get; set; } = _ => true;

    /// <summary>Added to G.03 (day total and first quarter hour) to simulate an inconsistent allocation.</summary>
    public Func<DateOnly, decimal> CoveredOffset { get; set; } = _ => 0m;

    public Func<string, DateOnly?, OctoMeshException?> FailWith { get; set; } = (_, _) => null;

    public int Gaps { get; set; }

    public Dictionary<string, int> Calls { get; } = [];

    public int CallsTo(string method) => Calls.GetValueOrDefault(method);

    public Task<IReadOnlyList<MeteringPoint>> GetMeteringPointsAsync(CancellationToken cancellationToken) =>
        Answer<IReadOnlyList<MeteringPoint>>(nameof(GetMeteringPointsAsync), null, () => Points.ToList());

    public Task<DailyBalance> GetDailyBalanceAsync(DateOnly day, CancellationToken cancellationToken) =>
        Answer(nameof(GetDailyBalanceAsync), day, () => Samples.Balance(day, IsAllocated(day), CoveredOffset(day)));

    public Task<DayProfile> GetDayProfileAsync(DateOnly day, CancellationToken cancellationToken) =>
        Answer(nameof(GetDayProfileAsync), day, () => Samples.Profile(day, IsAllocated(day), CoveredOffset(day)));

    public Task<IReadOnlyList<RegisterQualityCounts>> GetQualityCountsAsync(DateOnly day, CancellationToken cancellationToken) =>
        Answer(nameof(GetQualityCountsAsync), day, () => Samples.QualityCounts(IsAllocated(day)));

    public Task<IReadOnlyList<MeterValue>> GetMeterValuesAsync(IReadOnlyCollection<RegisterAnchor> anchors, DateOnly day, CancellationToken cancellationToken) =>
        Answer(nameof(GetMeterValuesAsync), day, () =>
        {
            var point = Points.First(p => p.Anchors.Any(a => anchors.Contains(a)));
            return Samples.Values(point, day, Gaps);
        });

    private Task<T> Answer<T>(string method, DateOnly? day, Func<T> value)
    {
        lock (Calls)
        {
            Calls[method] = Calls.GetValueOrDefault(method) + 1;
        }

        return FailWith(method, day) is { } error ? Task.FromException<T>(error) : Task.FromResult(value());
    }
}

internal sealed class TestEnvironment(string contentRoot) : IHostEnvironment
{
    public string EnvironmentName { get; set; } = "Testing";

    public string ApplicationName { get; set; } = "EgDashboard.Web.Tests";

    public string ContentRootPath { get; set; } = contentRoot;

    public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
}

/// <summary>A temporary SQLite cache file that is deleted after the test.</summary>
internal sealed class TempCache : IDisposable
{
    public TempCache()
    {
        Root = Path.Combine(Path.GetTempPath(), "eg-dashboard-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
    }

    public string Root { get; }

    public SqliteDayCache Create(TimeProvider time, DashboardDataOptions? options = null) =>
        new(Options.Create(options ?? new DashboardDataOptions()), new TestEnvironment(Root), time, NullLogger<SqliteDayCache>.Instance);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
            // best effort: a locked temp file does not fail the test
        }
    }
}

/// <summary>Everything an <see cref="EnergyDataService"/> needs, wired with test doubles.</summary>
internal sealed class ServiceHarness : IDisposable
{
    private readonly TempCache _temp = new();
    private readonly System.Diagnostics.Metrics.IMeterFactory _meters;

    public ServiceHarness(DashboardDataOptions? options = null, DateTimeOffset? now = null)
    {
        Clock = new FakeTimeProvider(now ?? Samples.Now);
        Options = options ?? new DashboardDataOptions();
        Cache = _temp.Create(Clock, Options);
        _meters = new TestMeterFactory();
        Metrics = new DashboardMetrics(_meters);
        Hits = new MetricCollector<long>(_meters, DashboardMetrics.MeterName, "eg_dashboard.cache.hits");
        Calls = new MetricCollector<long>(_meters, DashboardMetrics.MeterName, "eg_dashboard.octomesh.calls");
    }

    public FakeTimeProvider Clock { get; }

    public FakeEnergyDataSource Source { get; } = new();

    public DashboardDataOptions Options { get; }

    public SqliteDayCache Cache { get; private set; }

    public ShortTermCache ShortTerm { get; private set; } = null!;

    public OctoMeshStatus Status { get; } = new();

    public DashboardMetrics Metrics { get; }

    public MetricCollector<long> Hits { get; }

    public MetricCollector<long> Calls { get; }

    public EnergyDataService Service() => Service(new ShortTermCache(Clock));

    /// <summary>A fresh service as after an app restart: new short-term cache, same SQLite file.</summary>
    public EnergyDataService Restarted() => Service(new ShortTermCache(Clock), _temp.Create(Clock, Options));

    private EnergyDataService Service(ShortTermCache shortTerm, SqliteDayCache? cache = null)
    {
        ShortTerm = shortTerm;
        Cache = cache ?? Cache;
        return new EnergyDataService(Source, Cache, shortTerm, Samples.Vienna, Clock, Status, Metrics,
            Microsoft.Extensions.Options.Options.Create(Options), NullLogger<EnergyDataService>.Instance);
    }

    public void Dispose()
    {
        Hits.Dispose();
        Calls.Dispose();
        _meters.Dispose();
        _temp.Dispose();
    }
}

internal sealed class TestMeterFactory : System.Diagnostics.Metrics.IMeterFactory
{
    private readonly List<System.Diagnostics.Metrics.Meter> _meters = [];

    public System.Diagnostics.Metrics.Meter Create(System.Diagnostics.Metrics.MeterOptions options)
    {
        var meter = new System.Diagnostics.Metrics.Meter(options.Name, options.Version, options.Tags, scope: this);
        _meters.Add(meter);
        return meter;
    }

    public void Dispose()
    {
        foreach (var meter in _meters)
        {
            meter.Dispose();
        }
    }
}
