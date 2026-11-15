namespace EgDashboard.Web.Data;

/// <summary>Where a piece of data came from; shown on every page.</summary>
public enum DataOrigin
{
    /// <summary>Just read from OctoMesh.</summary>
    Live,

    /// <summary>Read from OctoMesh a short while ago (short in-memory cache).</summary>
    Memory,

    /// <summary>A frozen, complete day from the local SQLite cache.</summary>
    Cache,
}

/// <summary>A value with its origin and the time it was read from OctoMesh.</summary>
public sealed record Sourced<T>(T Value, DataOrigin Origin, DateTimeOffset RetrievedAt);

/// <summary>The result for one day of a date range: either data or a readable error.</summary>
public sealed record DayResult<T>(DateOnly Day, Sourced<T>? Data, string? Error)
{
    public bool Ok => Data is not null;
}
