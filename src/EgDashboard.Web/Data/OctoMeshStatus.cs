using System.Diagnostics.Metrics;
using EgDashboard.OctoMesh;

namespace EgDashboard.Web.Data;

public sealed record OctoMeshCallInfo(DateTimeOffset At, string Operation, OctoMeshErrorKind? ErrorKind, string? Message);

/// <summary>Remembers the last successful and the last failed OctoMesh call (status page, metrics).</summary>
public sealed class OctoMeshStatus
{
    private readonly Lock _lock = new();
    private OctoMeshCallInfo? _lastSuccess;
    private OctoMeshCallInfo? _lastFailure;

    public OctoMeshCallInfo? LastSuccess
    {
        get { lock (_lock) { return _lastSuccess; } }
    }

    public OctoMeshCallInfo? LastFailure
    {
        get { lock (_lock) { return _lastFailure; } }
    }

    /// <summary>Unknown until the first call; afterwards: did the most recent call succeed?</summary>
    public bool? Reachable
    {
        get
        {
            lock (_lock)
            {
                if (_lastSuccess is null && _lastFailure is null)
                {
                    return null;
                }

                return _lastFailure is null || (_lastSuccess is not null && _lastSuccess.At >= _lastFailure.At);
            }
        }
    }

    public void RecordSuccess(DateTimeOffset at, string operation)
    {
        lock (_lock)
        {
            _lastSuccess = new OctoMeshCallInfo(at, operation, null, null);
        }
    }

    public void RecordFailure(DateTimeOffset at, string operation, OctoMeshException error)
    {
        lock (_lock)
        {
            _lastFailure = new OctoMeshCallInfo(at, operation, error.Kind, error.Message);
        }
    }
}

/// <summary>Counters of the dashboard (meter "EgDashboard"), exported via OpenTelemetry.</summary>
public sealed class DashboardMetrics
{
    public const string MeterName = "EgDashboard";

    private readonly Counter<long> _cacheHits;
    private readonly Counter<long> _cacheMisses;
    private readonly Counter<long> _octoMeshCalls;

    public DashboardMetrics(IMeterFactory meterFactory)
    {
        var meter = meterFactory.Create(MeterName);
        _cacheHits = meter.CreateCounter<long>("eg_dashboard.cache.hits", description: "Days served from the SQLite cache");
        _cacheMisses = meter.CreateCounter<long>("eg_dashboard.cache.misses", description: "Days not in the SQLite cache");
        _octoMeshCalls = meter.CreateCounter<long>("eg_dashboard.octomesh.calls", description: "Data requests sent to OctoMesh, by kind and outcome");
    }

    public void CacheHit(string kind) => _cacheHits.Add(1, new KeyValuePair<string, object?>("kind", kind));

    public void CacheMiss(string kind) => _cacheMisses.Add(1, new KeyValuePair<string, object?>("kind", kind));

    public void OctoMeshCall(string kind, string outcome) =>
        _octoMeshCalls.Add(1, new KeyValuePair<string, object?>("kind", kind), new KeyValuePair<string, object?>("outcome", outcome));
}
