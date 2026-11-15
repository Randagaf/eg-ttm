namespace EgDashboard.OctoMesh;

/// <summary>
/// The GraphQL documents the dashboard sends. All read-only; field and column names were checked
/// against tenant eg-ttm (see docu/data-contract.md, section 5).
/// </summary>
internal static class Queries
{
    /// <summary>Page size for runtime entities (metering points).</summary>
    public const int EntityPageSize = 100;

    /// <summary>Page size for raw 15-minute rows.</summary>
    public const int RowPageSize = 1000;

    /// <summary>Maximum groups of a grouping query (one day: 100 slots × 6 registers = 600).</summary>
    public const int MaxGroups = 2000;

    private const string MeteringPointFields = """
        rtId meteringPointNumber name state partitionFactor meteringDataSource
        parent(first: 1, ckTypeIds: ["Basic.Energy/OperatingFacility"]) {
          items { ... on BasicEnergyOperatingFacility {
            name
            customer(first: 1, ckTypeIds: ["EnergyCommunity/Customer"]) { items { ... on EnergyCommunityCustomer { customerNumber } } }
          } }
        }
        children(first: 50, ckTypeIds: ["Basic.Energy/EnergyMeasurement"]) {
          items { ... on BasicEnergyEnergyMeasurement { rtId obisCode } }
        }
        """;

    public const string Consumers = $$"""
        query Consumers($first: Int, $after: String) {
          runtime {
            energyCommunityConsumer(first: $first, after: $after) {
              pageInfo { hasNextPage endCursor }
              items { {{MeteringPointFields}} energyConsumption }
            }
          }
        }
        """;

    public const string Producers = $$"""
        query Producers($first: Int, $after: String) {
          runtime {
            energyCommunityProducer(first: $first, after: $after) {
              pageInfo { hasNextPage endCursor }
              items { {{MeteringPointFields}} energyProductionCapacity productionType }
            }
          }
        }
        """;

    /// <summary>Sum and count of the 15-minute values per register in [from, to).</summary>
    public static readonly string DaySums = $$"""
        query DaySums($archive: OctoObjectId!, $from: DateTime, $to: DateTime) {
          streamData { transientStreamDataQuery {
            groupingAggregation(archiveRtId: $archive, groupByColumnPaths: ["obisCode"],
              columnPaths: [{ attributePath: "amount.value", aggregationType: SUM }, { attributePath: "amount.value", aggregationType: COUNT }],
              arg: { from: $from, to: $to, queryMode: DEFAULT }, first: 1) {
              items { rows(first: {{MaxGroups}}) { pageInfo { hasNextPage } items { cells(first: 10) { items { attributePath value } } } } }
            }
          } }
        }
        """;

    /// <summary>Community total per slot and register in [from, to).</summary>
    public static readonly string DayProfile = $$"""
        query DayProfile($archive: OctoObjectId!, $from: DateTime, $to: DateTime) {
          streamData { transientStreamDataQuery {
            groupingAggregation(archiveRtId: $archive, groupByColumnPaths: ["window_start", "obisCode"],
              columnPaths: [{ attributePath: "amount.value", aggregationType: SUM }],
              arg: { from: $from, to: $to, queryMode: DEFAULT }, first: 1) {
              items { rows(first: {{MaxGroups}}) { pageInfo { hasNextPage } items { cells(first: 10) { items { attributePath value } } } } }
            }
          } }
        }
        """;

    /// <summary>Number of values per register and data quality in [from, to).</summary>
    public static readonly string QualityCounts = $$"""
        query QualityCounts($archive: OctoObjectId!, $from: DateTime, $to: DateTime) {
          streamData { transientStreamDataQuery {
            groupingAggregation(archiveRtId: $archive, groupByColumnPaths: ["obisCode", "dataQuality"],
              columnPaths: [{ attributePath: "amount.value", aggregationType: COUNT }],
              arg: { from: $from, to: $to, queryMode: DEFAULT }, first: 1) {
              items { rows(first: {{MaxGroups}}) { pageInfo { hasNextPage } items { cells(first: 10) { items { attributePath value } } } } }
            }
          } }
        }
        """;

    /// <summary>
    /// Raw 15-minute values of the given anchors. Paging is only stable with a sort order on a unique
    /// key (window_start + rtId): without it OctoMesh returns rows twice and skips others.
    /// </summary>
    public const string MeterValues = """
        query MeterValues($archive: OctoObjectId!, $anchors: [OctoObjectId], $from: DateTime, $to: DateTime, $first: Int, $after: String) {
          streamData { transientStreamDataQuery {
            simple(archiveRtId: $archive, rtIds: $anchors,
              columnPaths: ["window_start", "amount.value", "obisCode", "dataQuality"],
              arg: { from: $from, to: $to, queryMode: DEFAULT },
              sortOrder: [{ attributePath: "window_start", sortOrder: ASCENDING }, { attributePath: "rtId", sortOrder: ASCENDING }],
              first: 1) {
              items { rows(first: $first, after: $after) { pageInfo { hasNextPage endCursor } items { rtId cells(first: 10) { items { attributePath value } } } } }
            }
          } }
        }
        """;
}
