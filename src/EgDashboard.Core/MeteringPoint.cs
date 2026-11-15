namespace EgDashboard.Core;

public enum MeteringPointKind
{
    Consumer,
    Producer,
}

/// <summary>
/// Anchor entity of one register of one metering point (<c>Basic.Energy/EnergyMeasurement</c>).
/// The 15-minute values are stored as stream data under the anchor's runtime id.
/// </summary>
public sealed record RegisterAnchor(string RtId, string ObisCode);

/// <summary>Master data of a metering point (consumer or producer) with its register anchors.</summary>
public sealed record MeteringPoint
{
    public required string RtId { get; init; }

    /// <summary>33-character metering point number, e.g. AT0099980000000000000000000000081.</summary>
    public required string Number { get; init; }

    public required string Name { get; init; }

    public required MeteringPointKind Kind { get; init; }

    public string? FacilityName { get; init; }

    public string? CustomerNumber { get; init; }

    /// <summary>Production type of a producer (Solar, HEP, Wind, …); null for consumers.</summary>
    public string? ProductionType { get; init; }

    /// <summary>Installed capacity of a producer in kWp.</summary>
    public decimal? CapacityKwp { get; init; }

    /// <summary>Expected yearly consumption of a consumer in kWh.</summary>
    public decimal? YearlyConsumptionKwh { get; init; }

    /// <summary>Partition factor in percent (1–100): share of the metering point that belongs to this community.</summary>
    public decimal? PartitionFactorPercent { get; init; }

    /// <summary>Technical state: NEW, ACTIVE, INACTIVE or DELETED (OctoMesh <c>Basic.Energy/State</c>).</summary>
    public string? State { get; init; }

    /// <summary>Where the values come from: EDA, SIMULATED or SELF_REPORTED.</summary>
    public string? DataSource { get; init; }

    public IReadOnlyList<RegisterAnchor> Anchors { get; init; } = [];

    /// <summary>Active metering points are expected to deliver values. A missing state counts as active.</summary>
    public bool IsActive => State is null || string.Equals(State, "ACTIVE", StringComparison.OrdinalIgnoreCase);

    public RegisterAnchor? AnchorFor(string obisCode) => Anchors.FirstOrDefault(a => a.ObisCode == obisCode);
}
