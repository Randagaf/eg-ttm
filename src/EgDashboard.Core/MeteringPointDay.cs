namespace EgDashboard.Core;

/// <summary>The values of one register of one metering point on one day, with its gaps.</summary>
public sealed record RegisterSeries(string ObisCode, IReadOnlyList<MeterValue> Values, IReadOnlyList<Gap> Gaps)
{
    public decimal TotalKwh => Values.Sum(v => v.Kwh);

    public int Count(DataQuality quality) => Values.Count(v => v.Quality == quality);
}

/// <summary>One metering point on one day: a series per register it has an anchor for.</summary>
public sealed record MeteringPointDay(MeteringPoint Point, DateOnly Day, int Slots, IReadOnlyList<RegisterSeries> Registers)
{
    public bool HasGaps => Registers.Any(r => r.Gaps.Count > 0);

    /// <summary>
    /// Groups the values by register (only registers the metering point has an anchor for, in
    /// <see cref="ObisCodes.All"/> order), keeps one value per slot and finds the missing slots.
    /// </summary>
    public static MeteringPointDay Build(CommunityCalendar calendar, MeteringPoint point, DateOnly day, IEnumerable<MeterValue> values)
    {
        var expected = calendar.SlotStarts(day).ToList();
        var range = calendar.Day(day);
        var byAnchor = values
            .Where(v => v.StartUtc >= range.StartUtc && v.StartUtc < range.EndUtc)
            .ToLookup(v => v.AnchorRtId);

        var registers = point.Anchors
            .OrderBy(a => Order(a.ObisCode))
            .Select(anchor =>
            {
                // Idempotent view: a slot delivered twice counts once (the last value wins).
                var series = byAnchor[anchor.RtId]
                    .GroupBy(v => v.StartUtc)
                    .Select(g => g.Last())
                    .OrderBy(v => v.StartUtc)
                    .ToList();
                return new RegisterSeries(anchor.ObisCode, series, GapFinder.Find(expected, series.Select(v => v.StartUtc)));
            })
            .ToList();

        return new MeteringPointDay(point, day, expected.Count, registers);
    }

    private static int Order(string obisCode)
    {
        var index = ObisCodes.All.ToList().IndexOf(obisCode);
        return index < 0 ? int.MaxValue : index;
    }
}
