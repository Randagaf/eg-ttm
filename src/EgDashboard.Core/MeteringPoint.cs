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

    public IReadOnlyList<RegisterAnchor> Anchors { get; init; } = [];

    public RegisterAnchor? AnchorFor(string obisCode) => Anchors.FirstOrDefault(a => a.ObisCode == obisCode);
}
