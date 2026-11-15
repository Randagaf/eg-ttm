using EgDashboard.Core;

namespace EgDashboard.Core.Tests;

public class GapFinderTests
{
    private static readonly CommunityCalendar Vienna = CommunityCalendar.Vienna();
    private static readonly DateOnly Day = new(2026, 10, 6);

    private static DateTimeOffset Utc(string iso) => DateTimeOffset.Parse(iso, System.Globalization.CultureInfo.InvariantCulture);

    [Fact]
    public void Complete_day_has_no_gaps()
    {
        var slots = Vienna.SlotStarts(Day).ToList();

        Assert.Empty(GapFinder.Find(slots, slots));
    }

    [Fact]
    public void Consecutive_missing_slots_are_merged()
    {
        var expected = Vienna.SlotStarts(Day).ToList();
        var missing = new[] { "2026-10-06T08:00:00Z", "2026-10-06T08:15:00Z", "2026-10-06T08:30:00Z", "2026-10-06T12:00:00Z" }
            .Select(Utc).ToHashSet();

        var gaps = GapFinder.Find(expected, expected.Where(s => !missing.Contains(s)));

        Assert.Equal(2, gaps.Count);
        Assert.Equal(new Gap(Utc("2026-10-06T08:00:00Z"), Utc("2026-10-06T08:45:00Z")), gaps[0]);
        Assert.Equal(3, gaps[0].Slots);
        Assert.Equal(new Gap(Utc("2026-10-06T12:00:00Z"), Utc("2026-10-06T12:15:00Z")), gaps[1]);
    }

    [Fact]
    public void Day_without_values_is_one_gap_over_the_whole_day()
    {
        var gaps = GapFinder.Find(Vienna.SlotStarts(Day), []);

        var gap = Assert.Single(gaps);
        Assert.Equal(Vienna.Day(Day).StartUtc, gap.StartUtc);
        Assert.Equal(Vienna.Day(Day).EndUtc, gap.EndUtc);
        Assert.Equal(96, gap.Slots);
    }

    [Fact]
    public void Gaps_at_start_and_end_of_the_day_are_found()
    {
        var expected = Vienna.SlotStarts(Day).ToList();

        var gaps = GapFinder.Find(expected, expected.Skip(1).SkipLast(2));

        Assert.Equal(2, gaps.Count);
        Assert.Equal(1, gaps[0].Slots);
        Assert.Equal(2, gaps[1].Slots);
        Assert.Equal(Vienna.Day(Day).EndUtc, gaps[1].EndUtc);
    }

    [Fact]
    public void Unexpected_and_offset_received_slots_are_ignored()
    {
        var expected = Vienna.SlotStarts(Day).ToList();
        var received = expected.Select(s => s.ToOffset(TimeSpan.FromHours(2))) // same instants, other offset
            .Append(Utc("2026-10-07T12:00:00Z"));                            // outside the day

        Assert.Empty(GapFinder.Find(expected, received));
    }
}
