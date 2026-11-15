using System.Globalization;
using System.Text.Json;
using EgDashboard.Core;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace EgDashboard.OctoMesh;

/// <summary>
/// Reads master data and 15-minute values of the community from OctoMesh GraphQL and maps them to
/// the Core model. Always uses the raw 15-minute archive: the rollup archives ignore the anchor
/// filter and did not match the raw sums (spike 15.11.2026, docu/data-contract.md).
/// </summary>
public sealed partial class OctoMeshEnergyDataSource : IEnergyDataSource
{
    private readonly IGraphQlClient _graphQl;
    private readonly CommunityCalendar _calendar;
    private readonly OctoMeshOptions _options;
    private readonly ILogger<OctoMeshEnergyDataSource> _logger;

    public OctoMeshEnergyDataSource(IGraphQlClient graphQl, CommunityCalendar calendar, IOptions<OctoMeshOptions> options, ILogger<OctoMeshEnergyDataSource> logger)
    {
        _graphQl = graphQl;
        _calendar = calendar;
        _options = options.Value;
        _logger = logger;
    }

    public async Task<IReadOnlyList<MeteringPoint>> GetMeteringPointsAsync(CancellationToken cancellationToken)
    {
        var consumers = await ReadAllAsync("Consumers", Queries.Consumers, "energyCommunityConsumer", MeteringPointKind.Consumer, cancellationToken)
            .ConfigureAwait(false);
        var producers = await ReadAllAsync("Producers", Queries.Producers, "energyCommunityProducer", MeteringPointKind.Producer, cancellationToken)
            .ConfigureAwait(false);
        LogMasterData(_logger, consumers.Count, producers.Count);
        return [.. consumers, .. producers];
    }

    public async Task<DailyBalance> GetDailyBalanceAsync(DateOnly day, CancellationToken cancellationToken)
    {
        const string operation = "DaySums";
        var range = _calendar.Day(day);
        var rows = await GroupingRowsAsync(operation, Queries.DaySums, range, cancellationToken).ConfigureAwait(false);

        var totals = new Dictionary<string, RegisterTotal>();
        foreach (var cells in rows)
        {
            var obis = Required(cells, "obisCode", operation);
            var kwh = cells.TryGetValue("amountvalue_sum", out var sum) ? GraphQlJson.AsDecimal(sum) ?? 0m : 0m;
            var count = cells.TryGetValue("amountvalue_count", out var n) ? GraphQlJson.AsInt(n) ?? 0 : 0;
            totals[obis] = new RegisterTotal(obis, kwh, count);
        }

        return new DailyBalance(day, range.Slots, totals);
    }

    public async Task<DayProfile> GetDayProfileAsync(DateOnly day, CancellationToken cancellationToken)
    {
        const string operation = "DayProfile";
        var range = _calendar.Day(day);
        var rows = await GroupingRowsAsync(operation, Queries.DayProfile, range, cancellationToken).ConfigureAwait(false);

        var slots = rows.Select(cells =>
        {
            var start = cells.TryGetValue("window_start", out var w) ? GraphQlJson.AsInstant(w) : null;
            if (start is null)
            {
                throw GraphQlJson.Invalid(operation, "row without window_start");
            }

            var kwh = cells.TryGetValue("amountvalue_sum", out var sum) ? GraphQlJson.AsDecimal(sum) ?? 0m : 0m;
            return new ProfileSlot(start.Value, new Dictionary<string, decimal> { [Required(cells, "obisCode", operation)] = kwh });
        });

        return DayProfile.Build(_calendar, day, slots.ToList());
    }

    public async Task<IReadOnlyList<RegisterQualityCounts>> GetQualityCountsAsync(DateOnly day, CancellationToken cancellationToken)
    {
        const string operation = "QualityCounts";
        var rows = await GroupingRowsAsync(operation, Queries.QualityCounts, _calendar.Day(day), cancellationToken).ConfigureAwait(false);

        return rows
            .Select(cells => (
                Obis: Required(cells, "obisCode", operation),
                Quality: DataQualityParser.Parse(cells.TryGetValue("dataQuality", out var q) ? GraphQlJson.AsString(q) : null),
                Count: cells.TryGetValue("amountvalue_count", out var n) ? GraphQlJson.AsInt(n) ?? 0 : 0))
            .GroupBy(r => r.Obis)
            .Select(g => new RegisterQualityCounts(g.Key, g.GroupBy(r => r.Quality).ToDictionary(q => q.Key, q => q.Sum(r => r.Count))))
            .ToList();
    }

    public async Task<IReadOnlyList<MeterValue>> GetMeterValuesAsync(IReadOnlyCollection<RegisterAnchor> anchors, DateOnly day, CancellationToken cancellationToken)
    {
        const string operation = "MeterValues";
        if (anchors.Count == 0)
        {
            return [];
        }

        var range = _calendar.Day(day);
        var obisByAnchor = anchors.ToDictionary(a => a.RtId, a => a.ObisCode);
        var values = new List<MeterValue>();
        string? after = null;
        do
        {
            var data = await _graphQl.QueryAsync(operation, Queries.MeterValues, new
            {
                archive = _options.QuarterHourArchiveId,
                anchors = obisByAnchor.Keys,
                from = Format(range.StartUtc),
                to = Format(range.EndUtc),
                first = Queries.RowPageSize,
                after,
            }, cancellationToken).ConfigureAwait(false);

            var rows = RowsConnection(data, "simple", operation);
            foreach (var row in GraphQlJson.Items(rows, operation))
            {
                var anchor = GraphQlJson.String(row, "rtId") ?? throw GraphQlJson.Invalid(operation, "row without rtId");
                var cells = GraphQlJson.Cells(row, operation);
                var start = cells.TryGetValue("window_start", out var w) ? GraphQlJson.AsInstant(w) : null;
                var kwh = cells.TryGetValue("amount.value", out var v) ? GraphQlJson.AsDecimal(v) : null;
                if (start is null || kwh is null)
                {
                    throw GraphQlJson.Invalid(operation, "row without window_start or amount.value");
                }

                var obis = cells.TryGetValue("obisCode", out var o) ? GraphQlJson.AsString(o) : null;
                var quality = DataQualityParser.Parse(cells.TryGetValue("dataQuality", out var q) ? GraphQlJson.AsString(q) : null);
                values.Add(new MeterValue(anchor, obis ?? obisByAnchor.GetValueOrDefault(anchor, "?"), start.Value, kwh.Value, quality));
            }

            after = GraphQlJson.NextCursor(rows, after, operation);
        }
        while (after is not null);

        return values;
    }

    private async Task<List<MeteringPoint>> ReadAllAsync(string operation, string document, string field, MeteringPointKind kind, CancellationToken cancellationToken)
    {
        var points = new List<MeteringPoint>();
        string? after = null;
        do
        {
            var data = await _graphQl.QueryAsync(operation, document, new { first = Queries.EntityPageSize, after }, cancellationToken)
                .ConfigureAwait(false);
            var connection = GraphQlJson.Path(data, operation, "runtime", field);
            points.AddRange(GraphQlJson.Items(connection, operation).Select(item => MapMeteringPoint(item, kind, operation)));

            after = GraphQlJson.NextCursor(connection, after, operation);
        }
        while (after is not null);

        return points;
    }

    internal static MeteringPoint MapMeteringPoint(JsonElement item, MeteringPointKind kind, string operation)
    {
        var facility = FirstItem(item, "parent");
        var customer = facility is { } f ? FirstItem(f, "customer") : null;
        var anchors = item.TryGetProperty("children", out var children) && children.ValueKind == JsonValueKind.Object
            ? GraphQlJson.Items(children, operation)
                .Select(a => (RtId: GraphQlJson.String(a, "rtId"), Obis: GraphQlJson.String(a, "obisCode")))
                .Where(a => a.RtId is not null && a.Obis is not null)
                .Select(a => new RegisterAnchor(a.RtId!, a.Obis!))
                .ToList()
            : [];

        return new MeteringPoint
        {
            RtId = GraphQlJson.String(item, "rtId") ?? throw GraphQlJson.Invalid(operation, "metering point without rtId"),
            Number = GraphQlJson.String(item, "meteringPointNumber") ?? "",
            Name = GraphQlJson.String(item, "name") ?? "",
            Kind = kind,
            FacilityName = facility is { } fa ? GraphQlJson.String(fa, "name") : null,
            CustomerNumber = customer is { } c ? GraphQlJson.String(c, "customerNumber") : null,
            ProductionType = GraphQlJson.String(item, "productionType"),
            CapacityKwp = GraphQlJson.Decimal(item, "energyProductionCapacity"),
            YearlyConsumptionKwh = GraphQlJson.Decimal(item, "energyConsumption"),
            PartitionFactorPercent = GraphQlJson.Decimal(item, "partitionFactor"),
            State = GraphQlJson.String(item, "state"),
            DataSource = GraphQlJson.String(item, "meteringDataSource"),
            Anchors = anchors,
        };
    }

    private static JsonElement? FirstItem(JsonElement element, string association) =>
        element.TryGetProperty(association, out var connection)
        && connection.ValueKind == JsonValueKind.Object
        && connection.TryGetProperty("items", out var items)
        && items.ValueKind == JsonValueKind.Array
        && items.GetArrayLength() > 0
            ? items[0]
            : null;

    private async Task<List<Dictionary<string, JsonElement>>> GroupingRowsAsync(string operation, string document, UtcRange range, CancellationToken cancellationToken)
    {
        var data = await _graphQl.QueryAsync(operation, document, new
        {
            archive = _options.QuarterHourArchiveId,
            from = Format(range.StartUtc),
            to = Format(range.EndUtc),
        }, cancellationToken).ConfigureAwait(false);

        var rows = RowsConnection(data, "groupingAggregation", operation);
        if (GraphQlJson.PageInfo(rows, operation).HasNextPage)
        {
            throw GraphQlJson.Invalid(operation, $"more than {Queries.MaxGroups} groups");
        }

        return GraphQlJson.Items(rows, operation).Select(r => GraphQlJson.Cells(r, operation)).ToList();
    }

    /// <summary>
    /// streamData.transientStreamDataQuery.&lt;kind&gt;.items[0].rows; an empty items list means "no data"
    /// and is returned as an empty rows connection.
    /// </summary>
    private static JsonElement RowsConnection(JsonElement data, string kind, string operation)
    {
        var query = GraphQlJson.Path(data, operation, "streamData", "transientStreamDataQuery", kind);
        var first = GraphQlJson.Items(query, operation).FirstOrDefault();
        return first.ValueKind == JsonValueKind.Object
            ? GraphQlJson.Path(first, operation, "rows")
            : EmptyRows;
    }

    private static readonly JsonElement EmptyRows =
        JsonDocument.Parse("""{"pageInfo":{"hasNextPage":false},"items":[]}""").RootElement.Clone();

    private static string Required(Dictionary<string, JsonElement> cells, string column, string operation) =>
        cells.TryGetValue(column, out var value) && GraphQlJson.AsString(value) is { Length: > 0 } text
            ? text
            : throw GraphQlJson.Invalid(operation, $"row without {column}");

    private static string Format(DateTimeOffset instant) =>
        instant.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    [LoggerMessage(Level = LogLevel.Information, Message = "Loaded master data: {Consumers} consumers, {Producers} producers")]
    private static partial void LogMasterData(ILogger logger, int consumers, int producers);
}
