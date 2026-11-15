namespace EgDashboard.Core;

/// <summary>Community totals per register in one 15-minute slot.</summary>
public sealed record ProfileSlot(DateTimeOffset StartUtc, IReadOnlyDictionary<string, decimal> KwhByRegister)
{
    public decimal Kwh(string obisCode) => KwhByRegister.TryGetValue(obisCode, out var kwh) ? kwh : 0m;
}

/// <summary>
/// The 15-minute profile of one community day. Contains one entry per slot of the day
/// (92/96/100); slots without values have no registers.
/// </summary>
public sealed record DayProfile(DateOnly Day, IReadOnlyList<ProfileSlot> Slots)
{
    /// <summary>
    /// Builds the full profile of a day from the slots that have values: every slot of the day is
    /// present, in order; values outside the day are ignored.
    /// </summary>
    public static DayProfile Build(CommunityCalendar calendar, DateOnly day, IEnumerable<ProfileSlot> slotsWithValues)
    {
        var byStart = slotsWithValues
            .GroupBy(s => s.StartUtc)
            .ToDictionary(
                g => g.Key,
                g => (IReadOnlyDictionary<string, decimal>)g
                    .SelectMany(s => s.KwhByRegister)
                    .GroupBy(kv => kv.Key)
                    .ToDictionary(kv => kv.Key, kv => kv.Sum(x => x.Value)));

        var empty = new Dictionary<string, decimal>();
        var slots = calendar.SlotStarts(day)
            .Select(start => new ProfileSlot(start, byStart.TryGetValue(start, out var values) ? values : empty))
            .ToList();

        return new DayProfile(day, slots);
    }
}
