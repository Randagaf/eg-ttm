using EgDashboard.Core;

namespace EgDashboard.Core.Tests;

public class AllocationConsistencyTests
{
    private static readonly DateOnly Day = new(2026, 11, 20);
    private static readonly CommunityCalendar Calendar = CommunityCalendar.Vienna();

    // 25 consumers (G.03) and 6 producers (G.01T, P.01T): 37 anchors, like preset "landwirtschaft".
    private static DailyBalance Balance(decimal covered, decimal contributed, decimal surplus) =>
        new(Day, 96, new Dictionary<string, RegisterTotal>
        {
            [ObisCodes.Covered] = new(ObisCodes.Covered, covered, 25 * 96),
            [ObisCodes.ProductionContributed] = new(ObisCodes.ProductionContributed, contributed, 6 * 96),
            [ObisCodes.Surplus] = new(ObisCodes.Surplus, surplus, 6 * 96),
        });

    private static DayProfile Profile(params (int Slot, decimal Covered, decimal Contributed, decimal Surplus)[] slots)
    {
        var starts = Calendar.SlotStarts(Day).ToList();
        return DayProfile.Build(Calendar, Day, slots.Select(s => new ProfileSlot(starts[s.Slot], new Dictionary<string, decimal>
        {
            [ObisCodes.Covered] = s.Covered,
            [ObisCodes.ProductionContributed] = s.Contributed,
            [ObisCodes.Surplus] = s.Surplus,
        })));
    }

    [Fact]
    public void A_day_that_satisfies_the_invariant_is_consistent()
    {
        var check = AllocationConsistency.Check(DailyBalanceTests.TutorialDay());

        Assert.True(check.Checked);
        Assert.True(check.IsConsistent);
        Assert.Equal(0m, check.DifferenceKwh);
    }

    [Fact]
    public void Rounding_down_per_anchor_and_quarter_hour_is_tolerated()
    {
        // 37 anchors × 0.001 kWh per quarter hour may get lost by rounding down.
        var check = AllocationConsistency.Check(
            Balance(122.990m, 450.284m, 327.330m),
            Profile((40, 1.500m, 4.536m, 3.000m)));

        Assert.Equal(37, check.Anchors);
        Assert.Equal(0.037m * 96, check.ToleranceKwh);
        Assert.Equal(0.036m, check.DifferenceKwh);
        Assert.True(check.IsConsistent);
    }

    [Fact]
    public void A_daily_difference_above_the_tolerance_is_inconsistent()
    {
        var check = AllocationConsistency.Check(Balance(120m, 450m, 320m));

        Assert.False(check.IsConsistent);
        Assert.Equal(-10m, check.DifferenceKwh);
    }

    [Fact]
    public void Quarter_hours_are_checked_on_their_own()
    {
        // The day matches (+2 and −2 cancel out), two quarter hours do not.
        var check = AllocationConsistency.Check(
            Balance(10m, 20m, 10m),
            Profile((40, 5m, 5m, 2m), (41, 5m, 9m, 2m), (42, 0m, 0m, 0m)));

        Assert.Equal(0m, check.DifferenceKwh);
        Assert.False(check.IsConsistent);
        Assert.Equal([2m, -2m], check.SlotDeviations.Select(s => s.DifferenceKwh));
    }

    [Fact]
    public void A_day_without_allocation_is_not_checked()
    {
        var day = DailyBalanceTests.Balance(Day, (ObisCodes.ConsumptionMeasured, 400m), (ObisCodes.ProductionMeasured, 300m));

        var check = AllocationConsistency.Check(day);

        Assert.False(check.Checked);
        Assert.True(check.IsConsistent);
    }

    [Fact]
    public void The_report_names_tenant_day_registers_and_quarter_hours_in_vienna_time()
    {
        var check = AllocationConsistency.Check(Balance(10m, 20m, 10m), Profile((40, 5m, 5m, 2m), (41, 5m, 9m, 2m)));

        var report = AllocationConsistency.Report(check, "eg-ttm", Calendar);

        Assert.Contains("tenant eg-ttm, day 2026-11-20", report, StringComparison.Ordinal);
        Assert.Contains("1-1:2.9.0 G.03", report, StringComparison.Ordinal);
        Assert.Contains("1-1:2.9.0 P.01T", report, StringComparison.Ordinal);
        Assert.Contains("- 10:00:", report, StringComparison.Ordinal);   // slot 40 = 10:00 Vienna
        Assert.Contains("- 10:15:", report, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", report, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("token", report, StringComparison.OrdinalIgnoreCase);
    }
}
