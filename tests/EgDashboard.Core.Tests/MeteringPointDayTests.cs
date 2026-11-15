using EgDashboard.Core;

namespace EgDashboard.Core.Tests;

public class MeteringPointDayTests
{
    private static readonly CommunityCalendar Vienna = CommunityCalendar.Vienna();
    private static readonly DateOnly Day = new(2026, 11, 2);

    private static MeteringPoint Point(string state = "ACTIVE", params RegisterAnchor[] anchors) => new()
    {
        RtId = "mp",
        Number = "AT0099990000001021000000000000023",
        Name = "Haushalt 023",
        Kind = MeteringPointKind.Consumer,
        State = state,
        Anchors = anchors.Length > 0 ? anchors : [new RegisterAnchor("a-cons", ObisCodes.ConsumptionMeasured), new RegisterAnchor("a-cov", ObisCodes.Covered)],
    };

    private static IEnumerable<MeterValue> FullDay(string anchor, string obis, decimal kwh = 0.25m, DataQuality quality = DataQuality.L1) =>
        Vienna.SlotStarts(Day).Select(s => new MeterValue(anchor, obis, s, kwh, quality));

    [Fact]
    public void Complete_day_has_one_series_per_anchor_without_gaps()
    {
        var day = MeteringPointDay.Build(Vienna, Point(), Day,
            FullDay("a-cons", ObisCodes.ConsumptionMeasured).Concat(FullDay("a-cov", ObisCodes.Covered, 0.1m)));

        Assert.Equal(96, day.Slots);
        Assert.False(day.HasGaps);
        Assert.Equal([ObisCodes.ConsumptionMeasured, ObisCodes.Covered], day.Registers.Select(r => r.ObisCode));
        Assert.Equal(24m, day.Registers[0].TotalKwh);
        Assert.Equal(96, day.Registers[0].Count(DataQuality.L1));
    }

    [Fact]
    public void Missing_slots_and_missing_registers_are_gaps()
    {
        var values = FullDay("a-cons", ObisCodes.ConsumptionMeasured).Where((_, i) => i is < 40 or >= 44);

        var day = MeteringPointDay.Build(Vienna, Point(), Day, values);

        Assert.True(day.HasGaps);
        var gap = Assert.Single(day.Registers[0].Gaps);
        Assert.Equal(4, gap.Slots);
        Assert.Equal(96, Assert.Single(day.Registers[1].Gaps).Slots); // no G.03 at all (not allocated)
    }

    [Fact]
    public void Duplicate_values_for_a_slot_count_once()
    {
        var values = FullDay("a-cons", ObisCodes.ConsumptionMeasured)
            .Append(new MeterValue("a-cons", ObisCodes.ConsumptionMeasured, Vienna.Day(Day).StartUtc, 0.75m, DataQuality.L2));

        var day = MeteringPointDay.Build(Vienna, Point(), Day, values);

        var series = day.Registers[0];
        Assert.Equal(96, series.Values.Count);
        Assert.Equal(0.75m, series.Values[0].Kwh);
        Assert.Equal(DataQuality.L2, series.Values[0].Quality);
    }

    [Fact]
    public void Values_of_other_anchors_and_days_are_ignored()
    {
        var values = FullDay("a-cons", ObisCodes.ConsumptionMeasured)
            .Append(new MeterValue("someone-else", ObisCodes.ConsumptionMeasured, Vienna.Day(Day).StartUtc, 99m, DataQuality.L1))
            .Append(new MeterValue("a-cons", ObisCodes.ConsumptionMeasured, Vienna.Day(Day).EndUtc, 99m, DataQuality.L1));

        var day = MeteringPointDay.Build(Vienna, Point(), Day, values);

        Assert.Equal(24m, day.Registers[0].TotalKwh);
    }

    [Fact]
    public void Day_quality_expects_slots_times_anchors_of_active_points()
    {
        var points = new[]
        {
            Point(),
            Point("ACTIVE"),
            Point("INACTIVE"), // not expected to deliver
        };
        var received = new[]
        {
            new RegisterQualityCounts(ObisCodes.ConsumptionMeasured, new Dictionary<DataQuality, int> { [DataQuality.L1] = 190, [DataQuality.L3] = 2 }),
            new RegisterQualityCounts("1-1:9.9.9 X.99", new Dictionary<DataQuality, int> { [DataQuality.L1] = 5 }),
        };

        var quality = DayQuality.Build(Vienna, Day, points, received);

        Assert.Equal(96, quality.Slots);
        var consumption = quality.Registers.Single(r => r.ObisCode == ObisCodes.ConsumptionMeasured);
        Assert.Equal(192, consumption.Expected);
        Assert.Equal(192, consumption.Received);
        var covered = quality.Registers.Single(r => r.ObisCode == ObisCodes.Covered);
        Assert.Equal(192, covered.Missing);
        var unknown = quality.Registers.Single(r => r.ObisCode == "1-1:9.9.9 X.99");
        Assert.Equal(0, unknown.Expected);
        Assert.Equal(DayQualityLevel.Gaps, quality.Level);
        Assert.Equal([ObisCodes.ConsumptionMeasured, ObisCodes.Covered, "1-1:9.9.9 X.99"], quality.Registers.Select(r => r.ObisCode));
    }

    [Fact]
    public void Day_quality_adds_counts_of_the_same_register()
    {
        var received = new[]
        {
            new RegisterQualityCounts(ObisCodes.ConsumptionMeasured, new Dictionary<DataQuality, int> { [DataQuality.L1] = 50 }),
            new RegisterQualityCounts(ObisCodes.ConsumptionMeasured, new Dictionary<DataQuality, int> { [DataQuality.L1] = 46 }),
        };

        var quality = DayQuality.Build(Vienna, Day, [Point(anchors: new RegisterAnchor("x", ObisCodes.ConsumptionMeasured))], received);

        Assert.Equal(DayQualityLevel.Complete, quality.Level);
    }

    [Theory]
    [InlineData("ACTIVE", true)]
    [InlineData("active", true)]
    [InlineData(null, true)]
    [InlineData("NEW", false)]
    [InlineData("INACTIVE", false)]
    [InlineData("DELETED", false)]
    public void Only_active_metering_points_count_as_active(string? state, bool active)
    {
        Assert.Equal(active, (Point() with { State = state }).IsActive);
    }
}
