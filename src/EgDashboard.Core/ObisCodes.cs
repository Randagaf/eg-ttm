namespace EgDashboard.Core;

/// <summary>
/// OBIS registers used by the energy community (course page 3, OctoMesh "Understanding energy data").
/// The register is the meaning of a value; it is stored as <c>obisCode</c> on each value.
/// </summary>
public static class ObisCodes
{
    /// <summary>Consumption of a consumer metering point, measured.</summary>
    public const string ConsumptionMeasured = "1-1:1.9.0 G.01";

    /// <summary>Production of a producer metering point fed into the grid, measured.</summary>
    public const string ProductionMeasured = "1-1:2.9.0 G.01";

    /// <summary>Share from a static allocation key (consumer). Not used with the dynamic key of the lab.</summary>
    public const string StaticShare = "1-1:2.9.0 G.02";

    /// <summary>Self-coverage: part of the consumption covered within the community (consumer, billed).</summary>
    public const string Covered = "1-1:2.9.0 G.03";

    /// <summary>Production contributed to the community = production × partition factor (producer).</summary>
    public const string ProductionContributed = "1-1:2.9.0 G.01T";

    /// <summary>Contributed production that was not distributed: surplus (producer).</summary>
    public const string Surplus = "1-1:2.9.0 P.01T";

    /// <summary>All registers the dashboard knows, in display order.</summary>
    public static IReadOnlyList<string> All { get; } =
    [
        ConsumptionMeasured, ProductionMeasured, Covered, ProductionContributed, Surplus, StaticShare,
    ];

    /// <summary>Registers written by the D+1 allocation (only available for frozen days).</summary>
    public static IReadOnlyList<string> Allocation { get; } = [Covered, ProductionContributed, Surplus, StaticShare];

    public static bool IsKnown(string? obisCode) => obisCode is not null && All.Contains(obisCode);

    /// <summary>Short English label for UI and logs; the code itself for unknown registers.</summary>
    public static string Describe(string obisCode) => obisCode switch
    {
        ConsumptionMeasured => "Consumption",
        ProductionMeasured => "Production",
        StaticShare => "Static share",
        Covered => "Covered in community",
        ProductionContributed => "Production contributed",
        Surplus => "Surplus",
        _ => obisCode,
    };
}
