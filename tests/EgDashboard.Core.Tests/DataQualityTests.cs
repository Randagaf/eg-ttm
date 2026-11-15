using EgDashboard.Core;

namespace EgDashboard.Core.Tests;

public class DataQualityTests
{
    private static RegisterQuality Register(int expected, int l1 = 0, int l2 = 0, int l3 = 0, int unknown = 0) =>
        new(ObisCodes.ConsumptionMeasured, expected, new Dictionary<DataQuality, int>
        {
            [DataQuality.L1] = l1,
            [DataQuality.L2] = l2,
            [DataQuality.L3] = l3,
            [DataQuality.Unknown] = unknown,
        });

    [Theory]
    [InlineData("L1", DataQuality.L1)]
    [InlineData("l2", DataQuality.L2)]
    [InlineData(" L3 ", DataQuality.L3)]
    [InlineData("1", DataQuality.L1)]
    [InlineData("L_2", DataQuality.L2)]
    [InlineData("3", DataQuality.L3)]
    [InlineData("Manual", DataQuality.Unknown)]
    [InlineData("", DataQuality.Unknown)]
    [InlineData(null, DataQuality.Unknown)]
    public void Quality_is_parsed_leniently(string? value, DataQuality expected)
    {
        Assert.Equal(expected, DataQualityParser.Parse(value));
    }

    [Fact]
    public void Register_counts_missing_values_and_completeness()
    {
        var register = Register(expected: 96, l1: 90, l3: 2);

        Assert.Equal(92, register.Received);
        Assert.Equal(4, register.Missing);
        Assert.Equal(92m / 96m, register.Completeness);
    }

    [Fact]
    public void Billable_share_counts_only_l1_and_l2()
    {
        var register = Register(expected: 4, l1: 2, l2: 1, l3: 1);

        Assert.Equal(0.75m, register.BillableShare);
    }

    [Fact]
    public void More_values_than_expected_are_not_negative_gaps()
    {
        // e.g. a metering point that left the community during the day
        var register = Register(expected: 96, l1: 100);

        Assert.Equal(0, register.Missing);
        Assert.Equal(1m, register.Completeness);
    }

    [Fact]
    public void Nothing_expected_and_nothing_received_gives_no_ratios()
    {
        var register = Register(expected: 0);

        Assert.Null(register.Completeness);
        Assert.Null(register.BillableShare);
    }

    [Fact]
    public void Day_level_complete_estimated_gaps_and_no_data()
    {
        var day = new DateOnly(2026, 10, 6);

        Assert.Equal(DayQualityLevel.Complete, new DayQuality(day, 96, [Register(96, l1: 90, l2: 6)]).Level);
        Assert.Equal(DayQualityLevel.Estimated, new DayQuality(day, 96, [Register(96, l1: 95, l3: 1)]).Level);
        Assert.Equal(DayQualityLevel.Estimated, new DayQuality(day, 96, [Register(96, l1: 95, unknown: 1)]).Level);
        Assert.Equal(DayQualityLevel.Gaps, new DayQuality(day, 96, [Register(96, l1: 95)]).Level);
        Assert.Equal(DayQualityLevel.NoData, new DayQuality(day, 96, [Register(96)]).Level);
        Assert.Equal(DayQualityLevel.NoData, new DayQuality(day, 96, []).Level);
    }

    [Fact]
    public void Day_totals_add_up_registers()
    {
        var quality = new DayQuality(new DateOnly(2026, 10, 6), 96, [Register(96, l1: 96), Register(192, l1: 190)]);

        Assert.Equal(288, quality.Expected);
        Assert.Equal(286, quality.Received);
        Assert.Equal(2, quality.Missing);
    }
}
