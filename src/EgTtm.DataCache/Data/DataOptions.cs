using EgDashboard.Core;
using System.ComponentModel.DataAnnotations;

namespace EgTtm.DataCache.Data;

/// <summary>Settings of the data cache's read-through layer (configuration section <c>Data</c>).</summary>
public sealed class DataOptions
{
    public const string SectionName = "Data";

    /// <summary>Store frozen, complete days in SQLite. False: every request goes to OctoMesh (apart from the short cache).</summary>
    public bool CacheEnabled { get; set; } = true;

    /// <summary>SQLite file; relative paths are relative to the content root.</summary>
    [Required]
    public string CachePath { get; set; } = "cache/eg-ttm-data-cache.db";

    /// <summary>How long data of open days (and master data) is reused before OctoMesh is asked again.</summary>
    [Range(typeof(TimeSpan), "00:00:00", "01:00:00")]
    public TimeSpan ShortCacheDuration { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>How long master data (metering points) is reused.</summary>
    [Range(typeof(TimeSpan), "00:00:00", "1.00:00:00")]
    public TimeSpan MasterDataCacheDuration { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>Largest date range one request may cover (one OctoMesh query per day).</summary>
    [Range(1, 366)]
    public int MaxRangeDays { get; set; } = 92;

    /// <summary>OctoMesh queries running at the same time for one date range.</summary>
    [Range(1, 16)]
    public int MaxParallelQueries { get; set; } = 4;

    /// <summary>Local time on day d+1 after which day d is frozen (OctoMesh CommunitySettings.AllocationCutOffTime).</summary>
    public TimeOnly CutOff { get; set; } = new(6, 0);
}
