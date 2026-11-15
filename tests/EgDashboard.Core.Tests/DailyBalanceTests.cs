using EgDashboard.Core;

namespace EgDashboard.Core.Tests;

public class DailyBalanceTests
{
    /// <summary>Example day from the OctoMesh tutorial "Understanding energy data" (06.10.2026).</summary>
    internal static DailyBalance TutorialDay() => Balance(new DateOnly(2026, 10, 6),
        (ObisCodes.ConsumptionMeasured, 431.36m),
        (ObisCodes.ProductionMeasured, 474.27m),
        (ObisCodes.ProductionContributed, 474.01m),
        (ObisCodes.Covered, 207.63m),
        (ObisCodes.Surplus, 266.38m));

    internal static DailyBalance Balance(DateOnly day, params (string Obis, decimal Kwh)[] registers) =>
        new(day, 96, registers.ToDictionary(r => r.Obis, r => new RegisterTotal(r.Obis, r.Kwh, 96)));

    [Fact]
    public void Registers_are_exposed_by_meaning()
    {
        var day = TutorialDay();

        Assert.Equal(431.36m, day.Consumption);
        Assert.Equal(474.27m, day.Production);
        Assert.Equal(207.63m, day.Covered);
        Assert.Equal(474.01m, day.Contributed);
        Assert.Equal(266.38m, day.Surplus);
    }

    [Fact]
    public void Tutorial_day_satisfies_the_allocation_invariant()
    {
        var day = TutorialDay();

        // Σ G.03 = Σ (G.01T − P.01T)
        Assert.Equal(day.Covered, day.Contributed - day.Surplus);
    }

    [Fact]
    public void Shortfall_net_and_position_follow_the_course_formula()
    {
        var day = TutorialDay();

        Assert.Equal(223.73m, day.Shortfall); // 431.36 − 207.63
        Assert.Equal(42.65m, day.Net);         // 266.38 − 223.73
        Assert.Equal(NetPositionKind.Offer, day.Position);
    }

    [Fact]
    public void Coverage_and_surplus_ratio()
    {
        var day = TutorialDay();

        Assert.Equal(0.4813, Math.Round((double)day.CoverageRatio!.Value, 4));
        Assert.Equal(0.5620, Math.Round((double)day.SurplusRatio!.Value, 4));
    }

    [Fact]
    public void Day_without_production_is_a_demand_with_no_surplus_ratio()
    {
        var day = Balance(new DateOnly(2026, 12, 21), (ObisCodes.ConsumptionMeasured, 100m), (ObisCodes.Covered, 0m));

        Assert.Equal(-100m, day.Net);
        Assert.Equal(NetPositionKind.Demand, day.Position);
        Assert.Equal(0m, day.CoverageRatio);
        Assert.Null(day.SurplusRatio);
    }

    [Fact]
    public void Empty_day_has_zero_position_and_no_ratios()
    {
        var day = Balance(new DateOnly(2026, 10, 6));

        Assert.Equal(0m, day.Net);
        Assert.Equal(NetPositionKind.Zero, day.Position);
        Assert.Null(day.CoverageRatio);
        Assert.Null(day.SurplusRatio);
        Assert.False(day.IsAllocated);
    }

    [Fact]
    public void Shortfall_is_never_negative()
    {
        // Inconsistent data (G.03 > consumption) must not turn into a fake surplus.
        var day = Balance(new DateOnly(2026, 10, 6), (ObisCodes.ConsumptionMeasured, 10m), (ObisCodes.Covered, 12m));

        Assert.Equal(0m, day.Shortfall);
    }

    [Fact]
    public void Day_is_allocated_only_with_allocation_registers()
    {
        var measuredOnly = Balance(new DateOnly(2026, 11, 15),
            (ObisCodes.ConsumptionMeasured, 50m), (ObisCodes.ProductionMeasured, 20m));

        Assert.False(measuredOnly.IsAllocated);
        Assert.True(TutorialDay().IsAllocated);
    }

    [Fact]
    public void Unknown_register_reads_as_zero()
    {
        var day = TutorialDay();

        Assert.Equal(0m, day.Kwh("1-1:9.9.9 X.99"));
        Assert.Equal(0, day.ValueCount("1-1:9.9.9 X.99"));
    }

    [Fact]
    public void Summary_sums_days_and_computes_ratios_from_sums()
    {
        var a = Balance(new DateOnly(2026, 10, 7), (ObisCodes.ConsumptionMeasured, 100m), (ObisCodes.Covered, 100m),
            (ObisCodes.ProductionContributed, 100m), (ObisCodes.Surplus, 0m));
        var b = Balance(new DateOnly(2026, 10, 6), (ObisCodes.ConsumptionMeasured, 300m), (ObisCodes.Covered, 0m),
            (ObisCodes.ProductionContributed, 0m), (ObisCodes.Surplus, 0m));

        var summary = BalanceSummary.Of([a, b])!;

        Assert.Equal(new DateOnly(2026, 10, 6), summary.First);
        Assert.Equal(new DateOnly(2026, 10, 7), summary.Last);
        Assert.Equal(2, summary.Days);
        Assert.Equal(400m, summary.Consumption);
        Assert.Equal(300m, summary.Shortfall);
        Assert.Equal(-300m, summary.Net);
        Assert.Equal(NetPositionKind.Demand, summary.Position);
        Assert.Equal(0.25m, summary.CoverageRatio); // 100 / 400, not the mean of 1.0 and 0.0
        Assert.Equal(0m, summary.SurplusRatio);
    }

    [Fact]
    public void Summary_of_no_days_is_null()
    {
        Assert.Null(BalanceSummary.Of([]));
    }

    [Theory]
    [InlineData(0.001, NetPositionKind.Offer)]
    [InlineData(-0.001, NetPositionKind.Demand)]
    [InlineData(0, NetPositionKind.Zero)]
    public void PositionOf_uses_the_sign(double net, NetPositionKind expected)
    {
        Assert.Equal(expected, KeyFigures.PositionOf((decimal)net));
    }
}
