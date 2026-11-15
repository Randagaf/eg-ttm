using EgDashboard.Core;

namespace EgDashboard.Core.Tests;

public class CommunityCalendarTests
{
    private static readonly CommunityCalendar Vienna = CommunityCalendar.Vienna();

    private static DateTimeOffset Utc(string iso) => DateTimeOffset.Parse(iso, System.Globalization.CultureInfo.InvariantCulture);

    [Fact]
    public void Summer_day_starts_at_22_utc_and_has_96_slots()
    {
        var range = Vienna.Day(new DateOnly(2026, 10, 6));

        Assert.Equal(Utc("2026-10-05T22:00:00Z"), range.StartUtc);
        Assert.Equal(Utc("2026-10-06T22:00:00Z"), range.EndUtc);
        Assert.Equal(96, range.Slots);
    }

    [Fact]
    public void Winter_day_starts_at_23_utc()
    {
        var range = Vienna.Day(new DateOnly(2026, 11, 15));

        Assert.Equal(Utc("2026-11-14T23:00:00Z"), range.StartUtc);
        Assert.Equal(96, range.Slots);
    }

    [Theory]
    [InlineData(2026, 3, 29, 92)]   // start of summer time: 23 hours
    [InlineData(2026, 10, 25, 100)] // end of summer time: 25 hours
    [InlineData(2026, 1, 15, 96)]
    public void Dst_days_have_92_or_100_slots(int year, int month, int day, int slots)
    {
        var date = new DateOnly(year, month, day);

        Assert.Equal(slots, Vienna.Day(date).Slots);
        Assert.Equal(slots, Vienna.SlotStarts(date).Count());
    }

    [Fact]
    public void Slot_starts_are_on_the_15_minute_grid_and_consecutive()
    {
        var starts = Vienna.SlotStarts(new DateOnly(2026, 10, 25)).ToList();

        Assert.All(starts, s => Assert.Equal(0, s.Minute % 15));
        Assert.All(starts.Zip(starts.Skip(1)), p => Assert.Equal(TimeSpan.FromMinutes(15), p.Second - p.First));
        Assert.Equal(Utc("2026-10-24T22:00:00Z"), starts[0]);
        Assert.Equal(Utc("2026-10-25T22:45:00Z"), starts[^1]);
    }

    [Fact]
    public void Days_spans_from_first_start_to_last_end()
    {
        var range = Vienna.Days(new DateOnly(2026, 10, 24), new DateOnly(2026, 10, 26));

        Assert.Equal(Utc("2026-10-23T22:00:00Z"), range.StartUtc);
        Assert.Equal(Utc("2026-10-26T23:00:00Z"), range.EndUtc);
        Assert.Equal(96 + 100 + 96, range.Slots);
    }

    [Fact]
    public void Days_rejects_reversed_range()
    {
        Assert.Throws<ArgumentException>(() => Vienna.Days(new DateOnly(2026, 10, 2), new DateOnly(2026, 10, 1)));
    }

    [Theory]
    [InlineData("2026-10-05T21:59:59Z", 2026, 10, 5)]
    [InlineData("2026-10-05T22:00:00Z", 2026, 10, 6)]
    [InlineData("2026-11-14T23:30:00Z", 2026, 11, 15)]
    public void DayOf_uses_local_midnight(string instant, int year, int month, int day)
    {
        Assert.Equal(new DateOnly(year, month, day), Vienna.DayOf(Utc(instant)));
    }

    [Fact]
    public void Day_is_frozen_from_06_00_vienna_on_the_next_day_in_winter()
    {
        var day = new DateOnly(2026, 11, 13);

        Assert.Equal(Utc("2026-11-14T05:00:00Z"), Vienna.FrozenFrom(day));
        Assert.False(Vienna.IsFrozen(day, Utc("2026-11-14T04:59:59Z")));
        Assert.True(Vienna.IsFrozen(day, Utc("2026-11-14T05:00:00Z")));
    }

    [Fact]
    public void Day_is_frozen_from_06_00_vienna_on_the_next_day_in_summer()
    {
        Assert.Equal(Utc("2026-07-02T04:00:00Z"), Vienna.FrozenFrom(new DateOnly(2026, 7, 1)));
    }

    [Fact]
    public void Today_and_future_days_are_not_frozen()
    {
        var now = Utc("2026-11-15T10:00:00Z");

        Assert.False(Vienna.IsFrozen(new DateOnly(2026, 11, 15), now));
        Assert.False(Vienna.IsFrozen(new DateOnly(2026, 11, 20), now));
        Assert.True(Vienna.IsFrozen(new DateOnly(2026, 11, 14), now));
    }

    [Theory]
    [InlineData("2026-11-15T04:59:00Z", 2026, 11, 13)] // 05:59 Vienna: yesterday is still open
    [InlineData("2026-11-15T05:00:00Z", 2026, 11, 14)] // 06:00 Vienna: yesterday frozen
    [InlineData("2026-11-14T23:30:00Z", 2026, 11, 13)] // just after local midnight
    public void LatestFrozenDay_depends_on_the_cut_off(string now, int year, int month, int day)
    {
        Assert.Equal(new DateOnly(year, month, day), Vienna.LatestFrozenDay(Utc(now)));
    }

    [Fact]
    public void Custom_cut_off_is_respected()
    {
        var calendar = CommunityCalendar.Vienna(new TimeOnly(8, 30));

        Assert.Equal(Utc("2026-11-14T07:30:00Z"), calendar.FrozenFrom(new DateOnly(2026, 11, 13)));
    }

    [Fact]
    public void Cut_off_inside_the_dst_gap_moves_forward()
    {
        // 02:30 on 29.03.2026 does not exist in Vienna (02:00 -> 03:00).
        var calendar = CommunityCalendar.Vienna(new TimeOnly(2, 30));

        Assert.Equal(Utc("2026-03-29T01:00:00Z"), calendar.FrozenFrom(new DateOnly(2026, 3, 28)));
    }
}
