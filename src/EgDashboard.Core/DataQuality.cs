namespace EgDashboard.Core;

/// <summary>
/// Quality of a 15-minute value (<c>Basic.Energy/DataQuality</c>): L1 measured, L2 interpolated,
/// L3 estimated. Only L1 and L2 may be billed.
/// </summary>
public enum DataQuality
{
    Unknown = 0,
    L1 = 1,
    L2 = 2,
    L3 = 3,
}

public static class DataQualityParser
{
    /// <summary>
    /// Parses "L1" (stream data), "L_1" (GraphQL enum), "1" etc.; anything else is <see cref="DataQuality.Unknown"/>.
    /// </summary>
    public static DataQuality Parse(string? value) => value?.Trim().ToUpperInvariant() switch
    {
        "L1" or "L_1" or "1" => DataQuality.L1,
        "L2" or "L_2" or "2" => DataQuality.L2,
        "L3" or "L_3" or "3" => DataQuality.L3,
        _ => DataQuality.Unknown,
    };
}

/// <summary>
/// Received values of one register on one day, compared with what is expected
/// (slots of the day × number of anchors of that register).
/// </summary>
public sealed record RegisterQuality(string ObisCode, int Expected, IReadOnlyDictionary<DataQuality, int> ReceivedByQuality)
{
    public int Received => ReceivedByQuality.Values.Sum();

    /// <summary>Expected values that did not arrive (gaps). Never negative.</summary>
    public int Missing => Math.Max(Expected - Received, 0);

    public int Count(DataQuality quality) => ReceivedByQuality.TryGetValue(quality, out var n) ? n : 0;

    /// <summary>Received / expected, at most 1; null when nothing is expected.</summary>
    public decimal? Completeness => Expected == 0 ? null : Math.Min((decimal)Received / Expected, 1m);

    /// <summary>Share of received values that may be billed (L1 + L2); null when nothing arrived.</summary>
    public decimal? BillableShare => KeyFigures.Ratio(Count(DataQuality.L1) + Count(DataQuality.L2), Received);
}

public enum DayQualityLevel
{
    /// <summary>Every expected value arrived and all are L1/L2.</summary>
    Complete,

    /// <summary>All values arrived, but some are estimated (L3) or of unknown quality.</summary>
    Estimated,

    /// <summary>Some expected values are missing.</summary>
    Gaps,

    /// <summary>No values at all for the day.</summary>
    NoData,
}

/// <summary>Data quality of one community day over all registers.</summary>
public sealed record DayQuality(DateOnly Day, int Slots, IReadOnlyList<RegisterQuality> Registers)
{
    /// <summary>
    /// Compares received counts with what is expected: for every register, slots of the day × number
    /// of anchors of active metering points. Registers that arrive without any expected anchor are kept.
    /// </summary>
    public static DayQuality Build(CommunityCalendar calendar, DateOnly day, IEnumerable<MeteringPoint> points, IEnumerable<RegisterQualityCounts> received)
    {
        var slots = calendar.Day(day).Slots;
        var anchors = points.Where(p => p.IsActive)
            .SelectMany(p => p.Anchors)
            .GroupBy(a => a.ObisCode)
            .ToDictionary(g => g.Key, g => g.Count());
        var counts = received
            .GroupBy(r => r.ObisCode)
            .ToDictionary(g => g.Key, g => (IReadOnlyDictionary<DataQuality, int>)g
                .SelectMany(r => r.Counts)
                .GroupBy(kv => kv.Key)
                .ToDictionary(kv => kv.Key, kv => kv.Sum(x => x.Value)));

        var registers = anchors.Keys.Union(counts.Keys)
            .OrderBy(code => ObisCodes.All.ToList().IndexOf(code) is var i && i >= 0 ? i : int.MaxValue)
            .ThenBy(code => code, StringComparer.Ordinal)
            .Select(code => new RegisterQuality(
                code,
                anchors.GetValueOrDefault(code) * slots,
                counts.TryGetValue(code, out var c) ? c : new Dictionary<DataQuality, int>()))
            .ToList();

        return new DayQuality(day, slots, registers);
    }

    public int Expected => Registers.Sum(r => r.Expected);

    public int Received => Registers.Sum(r => r.Received);

    public int Missing => Registers.Sum(r => r.Missing);

    public DayQualityLevel Level
    {
        get
        {
            if (Received == 0)
            {
                return DayQualityLevel.NoData;
            }

            if (Missing > 0)
            {
                return DayQualityLevel.Gaps;
            }

            var notBillable = Registers.Sum(r => r.Count(DataQuality.L3) + r.Count(DataQuality.Unknown));
            return notBillable > 0 ? DayQualityLevel.Estimated : DayQualityLevel.Complete;
        }
    }
}

/// <summary>A run of consecutive missing 15-minute slots, half-open <c>[StartUtc, EndUtc)</c>.</summary>
public sealed record Gap(DateTimeOffset StartUtc, DateTimeOffset EndUtc)
{
    public int Slots => new UtcRange(StartUtc, EndUtc).Slots;
}

public static class GapFinder
{
    /// <summary>
    /// Compares the expected slot starts with the received ones and returns the missing slots,
    /// merged into consecutive runs. Received slots that were not expected are ignored.
    /// </summary>
    public static IReadOnlyList<Gap> Find(IEnumerable<DateTimeOffset> expectedSlotStarts, IEnumerable<DateTimeOffset> receivedSlotStarts)
    {
        var received = receivedSlotStarts.Select(t => t.ToUniversalTime()).ToHashSet();
        var gaps = new List<Gap>();
        DateTimeOffset? runStart = null;
        DateTimeOffset runEnd = default;

        foreach (var start in expectedSlotStarts.Select(t => t.ToUniversalTime()).Distinct().Order())
        {
            if (received.Contains(start))
            {
                continue;
            }

            if (runStart is not null && start == runEnd)
            {
                runEnd = start + UtcRange.SlotLength;
                continue;
            }

            if (runStart is not null)
            {
                gaps.Add(new Gap(runStart.Value, runEnd));
            }

            runStart = start;
            runEnd = start + UtcRange.SlotLength;
        }

        if (runStart is not null)
        {
            gaps.Add(new Gap(runStart.Value, runEnd));
        }

        return gaps;
    }
}
