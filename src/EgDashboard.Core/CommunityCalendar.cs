namespace EgDashboard.Core;

/// <summary>A half-open UTC interval <c>[StartUtc, EndUtc)</c>.</summary>
public readonly record struct UtcRange(DateTimeOffset StartUtc, DateTimeOffset EndUtc)
{
    public static readonly TimeSpan SlotLength = TimeSpan.FromMinutes(15);

    /// <summary>Number of 15-minute slots in the range.</summary>
    public int Slots => (int)((EndUtc - StartUtc).Ticks / SlotLength.Ticks);
}

/// <summary>
/// Calendar of the energy community. A community day starts at local midnight in the community's
/// time zone (Europe/Vienna: 22:00Z in summer, 23:00Z in winter), so it has 92, 96 or 100 quarter hours.
/// Archives store UTC; every query and every "day" in the app goes through this class.
/// </summary>
public sealed class CommunityCalendar
{
    /// <summary>IANA id of the time zone the lab uses for community days.</summary>
    public const string ViennaTimeZoneId = "Europe/Vienna";

    /// <summary>Default allocation cut-off (<c>CommunitySettings.AllocationCutOffTime</c>): 06:00 local on day d+1.</summary>
    public static readonly TimeOnly DefaultCutOff = new(6, 0);

    public CommunityCalendar(TimeZoneInfo timeZone, TimeOnly cutOff)
    {
        TimeZone = timeZone;
        CutOff = cutOff;
    }

    public TimeZoneInfo TimeZone { get; }

    /// <summary>Local time on day d+1 after which day d is frozen (allocated, no more readings accepted).</summary>
    public TimeOnly CutOff { get; }

    /// <summary>Calendar for Europe/Vienna with the given (or default 06:00) cut-off.</summary>
    public static CommunityCalendar Vienna(TimeOnly? cutOff = null) =>
        new(TimeZoneInfo.FindSystemTimeZoneById(ViennaTimeZoneId), cutOff ?? DefaultCutOff);

    /// <summary>UTC boundaries of a community day.</summary>
    public UtcRange Day(DateOnly day) => new(LocalToUtc(day, TimeOnly.MinValue), LocalToUtc(day.AddDays(1), TimeOnly.MinValue));

    /// <summary>UTC boundaries from the start of <paramref name="first"/> to the end of <paramref name="last"/>.</summary>
    public UtcRange Days(DateOnly first, DateOnly last)
    {
        if (last < first)
        {
            throw new ArgumentException($"Last day {last:yyyy-MM-dd} is before first day {first:yyyy-MM-dd}.", nameof(last));
        }

        return new UtcRange(Day(first).StartUtc, Day(last).EndUtc);
    }

    /// <summary>The community day an instant belongs to.</summary>
    public DateOnly DayOf(DateTimeOffset instant) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant, TimeZone).DateTime);

    /// <summary>Start of the 15-minute slots of a day, in UTC.</summary>
    public IEnumerable<DateTimeOffset> SlotStarts(DateOnly day)
    {
        var range = Day(day);
        for (var t = range.StartUtc; t < range.EndUtc; t += UtcRange.SlotLength)
        {
            yield return t;
        }
    }

    /// <summary>Instant from which day <paramref name="day"/> is frozen: d+1 at the cut-off, local time.</summary>
    public DateTimeOffset FrozenFrom(DateOnly day) => LocalToUtc(day.AddDays(1), CutOff);

    /// <summary>
    /// A day is frozen once the cut-off on the following day has passed. Its values and allocation
    /// no longer change, so it can be cached.
    /// </summary>
    public bool IsFrozen(DateOnly day, DateTimeOffset now) => now >= FrozenFrom(day);

    /// <summary>The most recent frozen day at <paramref name="now"/>.</summary>
    public DateOnly LatestFrozenDay(DateTimeOffset now)
    {
        var day = DayOf(now).AddDays(-1);
        return IsFrozen(day, now) ? day : day.AddDays(-1);
    }

    private DateTimeOffset LocalToUtc(DateOnly day, TimeOnly time)
    {
        var local = day.ToDateTime(time, DateTimeKind.Unspecified);

        // Midnight and 06:00 never fall into the DST gap in Europe/Vienna (switch at 02:00/03:00),
        // but other zones or cut-offs might: move forward out of the gap in that case.
        while (TimeZone.IsInvalidTime(local))
        {
            local = local.AddMinutes(15);
        }

        return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(local, TimeZone), TimeSpan.Zero);
    }
}
