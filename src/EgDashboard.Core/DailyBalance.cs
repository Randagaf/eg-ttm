namespace EgDashboard.Core;

/// <summary>Sum of one register over a period, with the number of 15-minute values it is made of.</summary>
public sealed record RegisterTotal(string ObisCode, decimal Kwh, int ValueCount);

/// <summary>Whether the community had energy to offer or needed energy (actuals, not forecast).</summary>
public enum NetPositionKind
{
    Zero,
    Offer,
    Demand,
}

/// <summary>
/// Community totals per register for one day, and the key figures derived from them.
/// Formulas: course page 1 ("Ist-Bilanz eines Tages") and page 3 (D and U).
/// </summary>
public sealed record DailyBalance(DateOnly Day, int Slots, IReadOnlyDictionary<string, RegisterTotal> Registers)
{
    public decimal Kwh(string obisCode) => Registers.TryGetValue(obisCode, out var total) ? total.Kwh : 0m;

    public int ValueCount(string obisCode) => Registers.TryGetValue(obisCode, out var total) ? total.ValueCount : 0;

    public decimal Consumption => Kwh(ObisCodes.ConsumptionMeasured);

    public decimal Production => Kwh(ObisCodes.ProductionMeasured);

    /// <summary>Consumption covered within the community (G.03).</summary>
    public decimal Covered => Kwh(ObisCodes.Covered);

    /// <summary>Production contributed to the community (G.01T).</summary>
    public decimal Contributed => Kwh(ObisCodes.ProductionContributed);

    /// <summary>Contributed production without a taker (P.01T).</summary>
    public decimal Surplus => Kwh(ObisCodes.Surplus);

    /// <summary>Consumption not covered within the community: consumption − G.03 (never negative).</summary>
    public decimal Shortfall => Math.Max(Consumption - Covered, 0m);

    /// <summary>Net = surplus − shortfall. Positive: the community could have offered energy.</summary>
    public decimal Net => Surplus - Shortfall;

    public NetPositionKind Position => KeyFigures.PositionOf(Net);

    /// <summary>Coverage ratio D = Σ G.03 / Σ consumption; null without consumption.</summary>
    public decimal? CoverageRatio => KeyFigures.Ratio(Covered, Consumption);

    /// <summary>Surplus ratio U = Σ P.01T / Σ G.01T; null without contributed production.</summary>
    public decimal? SurplusRatio => KeyFigures.Ratio(Surplus, Contributed);

    /// <summary>True when the D+1 allocation registers are present (only after the day is frozen).</summary>
    public bool IsAllocated => ObisCodes.Allocation.Any(code => ValueCount(code) > 0);
}

/// <summary>Totals over several days. Ratios are computed from the sums, not averaged per day.</summary>
public sealed record BalanceSummary(
    DateOnly First,
    DateOnly Last,
    int Days,
    decimal Consumption,
    decimal Production,
    decimal Covered,
    decimal Contributed,
    decimal Surplus,
    decimal Shortfall)
{
    public decimal Net => Surplus - Shortfall;

    public NetPositionKind Position => KeyFigures.PositionOf(Net);

    public decimal? CoverageRatio => KeyFigures.Ratio(Covered, Consumption);

    public decimal? SurplusRatio => KeyFigures.Ratio(Surplus, Contributed);

    /// <summary>Summary of the given days; null when there are none.</summary>
    public static BalanceSummary? Of(IEnumerable<DailyBalance> days)
    {
        var list = days.OrderBy(d => d.Day).ToList();
        if (list.Count == 0)
        {
            return null;
        }

        return new BalanceSummary(
            list[0].Day,
            list[^1].Day,
            list.Count,
            list.Sum(d => d.Consumption),
            list.Sum(d => d.Production),
            list.Sum(d => d.Covered),
            list.Sum(d => d.Contributed),
            list.Sum(d => d.Surplus),
            list.Sum(d => d.Shortfall));
    }
}

public static class KeyFigures
{
    /// <summary>numerator / denominator, or null when the denominator is zero.</summary>
    public static decimal? Ratio(decimal numerator, decimal denominator) =>
        denominator == 0m ? null : numerator / denominator;

    public static NetPositionKind PositionOf(decimal net) => net switch
    {
        > 0m => NetPositionKind.Offer,
        < 0m => NetPositionKind.Demand,
        _ => NetPositionKind.Zero,
    };
}
