using System.Text.Json;
using EgDashboard.Core;
using EgDashboard.OctoMesh;
using Microsoft.Extensions.Logging.Abstractions;

namespace EgDashboard.OctoMesh.Tests;

/// <summary>GraphQL client double: answers each call with the "data" of a reference response.</summary>
public sealed class FakeGraphQlClient(Func<string, JsonElement, string> fixtureFor) : IGraphQlClient
{
    public List<(string Operation, string Document, JsonElement Variables)> Calls { get; } = [];

    public Task<JsonElement> QueryAsync(string operation, string document, object? variables, CancellationToken cancellationToken)
    {
        var vars = JsonSerializer.SerializeToElement(variables);
        Calls.Add((operation, document, vars));
        GraphQlDocumentGuard.EnsureReadOnly(document);
        using var json = JsonDocument.Parse(Test.Fixture(Path.Combine("datasource", fixtureFor(operation, vars))));
        return Task.FromResult(json.RootElement.GetProperty("data").Clone());
    }
}

public class OctoMeshEnergyDataSourceTests
{
    private static readonly CommunityCalendar Vienna = CommunityCalendar.Vienna();
    private static readonly DateOnly Nov2 = new(2026, 11, 2);

    private static OctoMeshEnergyDataSource Create(FakeGraphQlClient client) =>
        new(client, Vienna, Test.Wrap(Test.Options()), NullLogger<OctoMeshEnergyDataSource>.Instance);

    private static OctoMeshEnergyDataSource Create(string fixture, out FakeGraphQlClient client)
    {
        client = new FakeGraphQlClient((_, _) => fixture);
        return Create(client);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static FakeGraphQlClient PagedConsumers() => new((op, vars) => op switch
    {
        "Consumers" when vars.GetProperty("after").ValueKind == JsonValueKind.Null => "consumers-page1.json",
        "Consumers" => "consumers-page2.json",
        _ => "producers.json",
    });

    [Fact]
    public async Task Metering_points_are_read_page_by_page_for_consumers_and_producers()
    {
        var client = PagedConsumers();

        var points = await Create(client).GetMeteringPointsAsync(Ct);

        Assert.Equal(["Consumers", "Consumers", "Producers"], client.Calls.Select(c => c.Operation));
        Assert.Equal("cursor-1", client.Calls[1].Variables.GetProperty("after").GetString());
        Assert.Equal(100, client.Calls[0].Variables.GetProperty("first").GetInt32());
        Assert.Equal(3, points.Count);
        Assert.Equal(2, points.Count(p => p.Kind == MeteringPointKind.Consumer));
    }

    [Fact]
    public async Task Consumer_master_data_is_mapped()
    {
        var points = await Create(PagedConsumers()).GetMeteringPointsAsync(Ct);

        var household = points.Single(p => p.Name == "Haushalt 023");
        Assert.Equal("6af4ca50c2007f0da0332390", household.RtId);
        Assert.Equal("AT0099990000001021000000000000023", household.Number);
        Assert.Equal(MeteringPointKind.Consumer, household.Kind);
        Assert.Equal("Haus 023", household.FacilityName);
        Assert.Equal("20023", household.CustomerNumber);
        Assert.Equal(4000m, household.YearlyConsumptionKwh);
        Assert.Equal(100m, household.PartitionFactorPercent);
        Assert.Equal("ACTIVE", household.State);
        Assert.Equal("SIMULATED", household.DataSource);
        Assert.True(household.IsActive);
        Assert.Equal("6af4e4f0c2007f0da033246d", household.AnchorFor(ObisCodes.Covered)?.RtId);
    }

    [Fact]
    public async Task Paging_that_does_not_advance_is_rejected_instead_of_looping()
    {
        // Every call answers page 1 again: same cursor, "hasNextPage" true.
        var client = new FakeGraphQlClient((op, _) => op == "Consumers" ? "consumers-page1.json" : "producers.json");

        var ex = await Assert.ThrowsAsync<OctoMeshException>(() => Create(client).GetMeteringPointsAsync(Ct));

        Assert.Equal(OctoMeshErrorKind.InvalidResponse, ex.Kind);
        Assert.Contains("cursor", ex.Message);
        Assert.Equal(2, client.Calls.Count);
    }

    [Fact]
    public async Task Producer_master_data_is_mapped()
    {
        var client = new FakeGraphQlClient((op, _) => op == "Consumers" ? "consumers-page2.json" : "producers.json");
        var points = await Create(client).GetMeteringPointsAsync(Ct);

        var pv = points.Single(p => p.Kind == MeteringPointKind.Producer);
        Assert.Equal("SOLAR", pv.ProductionType);
        Assert.Equal(30m, pv.CapacityKwp);
        Assert.Equal([ObisCodes.ProductionMeasured, ObisCodes.ProductionContributed, ObisCodes.Surplus], pv.Anchors.Select(a => a.ObisCode));
    }

    [Fact]
    public async Task Metering_point_without_facility_or_anchors_is_still_listed()
    {
        var client = new FakeGraphQlClient((op, _) => op == "Consumers" ? "consumers-page2.json" : "producers.json");
        var points = await Create(client).GetMeteringPointsAsync(Ct);

        var battery = points.Single(p => p.Name == "Speicher Laden");
        Assert.Null(battery.FacilityName);
        Assert.Null(battery.CustomerNumber);
        Assert.Null(battery.PartitionFactorPercent);
        Assert.Empty(battery.Anchors);
        Assert.False(battery.IsActive);
        Assert.Equal("SELF_REPORTED", battery.DataSource);
    }

    [Fact]
    public async Task Daily_balance_queries_the_vienna_day_in_utc_on_the_quarter_hour_archive()
    {
        var source = Create("day-sums-allocated.json", out var client);

        await source.GetDailyBalanceAsync(Nov2, Ct);

        var call = Assert.Single(client.Calls);
        Assert.Equal("DaySums", call.Operation);
        Assert.Equal("ec0000000000000000000a01", call.Variables.GetProperty("archive").GetString());
        Assert.Equal("2026-11-01T23:00:00Z", call.Variables.GetProperty("from").GetString());
        Assert.Equal("2026-11-02T23:00:00Z", call.Variables.GetProperty("to").GetString());
        Assert.Contains("groupByColumnPaths: [\"obisCode\"]", call.Document);
    }

    [Fact]
    public async Task Daily_balance_maps_sums_and_counts_and_removes_float_noise()
    {
        var balance = await Create("day-sums-allocated.json", out _).GetDailyBalanceAsync(Nov2, Ct);

        Assert.Equal(96, balance.Slots);
        Assert.Equal(497.873857m, balance.Consumption);
        Assert.Equal(450.396546m, balance.Production);
        Assert.Equal(122.99m, balance.Covered);
        Assert.Equal(450.284m, balance.Contributed);
        Assert.Equal(327.294m, balance.Surplus);
        Assert.Equal(2400, balance.ValueCount(ObisCodes.ConsumptionMeasured));
        Assert.True(balance.IsAllocated);
        Assert.Equal(NetPositionKind.Demand, balance.Position);
        Assert.Equal(0.247, Math.Round((double)balance.CoverageRatio!.Value, 3));
    }

    [Fact]
    public async Task Day_without_allocation_is_reported_as_not_allocated()
    {
        var balance = await Create("day-sums-measured-only.json", out _).GetDailyBalanceAsync(new DateOnly(2026, 11, 14), Ct);

        Assert.False(balance.IsAllocated);
        Assert.Equal(497.873857m, balance.Consumption); // numeric strings are accepted
        Assert.Equal(2400, balance.ValueCount(ObisCodes.ConsumptionMeasured));
        Assert.Equal(0m, balance.Covered);
    }

    [Fact]
    public async Task Day_without_any_data_gives_an_empty_balance()
    {
        var balance = await Create("day-sums-no-data.json", out _).GetDailyBalanceAsync(Nov2, Ct);

        Assert.Empty(balance.Registers);
        Assert.Equal(NetPositionKind.Zero, balance.Position);
    }

    [Theory]
    [InlineData("day-sums-row-without-obis.json", "obisCode")]
    [InlineData("day-sums-too-many-groups.json", "groups")]
    [InlineData("day-sums-missing-grouping.json", "groupingAggregation")]
    public async Task Invalid_sum_responses_are_rejected(string fixture, string detail)
    {
        var ex = await Assert.ThrowsAsync<OctoMeshException>(() => Create(fixture, out _).GetDailyBalanceAsync(Nov2, Ct));

        Assert.Equal(OctoMeshErrorKind.InvalidResponse, ex.Kind);
        Assert.Equal("DaySums", ex.Operation);
        Assert.Contains(detail, ex.Message);
    }

    [Fact]
    public async Task Day_profile_has_every_slot_and_ignores_values_outside_the_day()
    {
        var profile = await Create("day-profile.json", out var client).GetDayProfileAsync(Nov2, Ct);

        Assert.Contains("groupByColumnPaths: [\"window_start\", \"obisCode\"]", Assert.Single(client.Calls).Document);
        Assert.Equal(96, profile.Slots.Count);
        var noon = profile.Slots.Single(s => s.StartUtc == new DateTimeOffset(2026, 11, 2, 11, 0, 0, TimeSpan.Zero));
        Assert.Equal(18.973916m, noon.Kwh(ObisCodes.ProductionMeasured));
        Assert.Equal(5.1m, noon.Kwh(ObisCodes.ConsumptionMeasured));
        var evening = profile.Slots.Single(s => s.StartUtc == new DateTimeOffset(2026, 11, 2, 18, 30, 0, TimeSpan.Zero));
        Assert.Equal(0m, evening.Kwh(ObisCodes.ProductionMeasured)); // 2.2e-16 rounded away
        Assert.Equal(5.1m, profile.Slots.Sum(s => s.Kwh(ObisCodes.ConsumptionMeasured))); // 22:45Z on 01.11. is not part of 02.11.
    }

    [Fact]
    public async Task Day_profile_row_without_window_is_rejected()
    {
        var ex = await Assert.ThrowsAsync<OctoMeshException>(() => Create("day-profile-row-without-window.json", out _).GetDayProfileAsync(Nov2, Ct));

        Assert.Equal(OctoMeshErrorKind.InvalidResponse, ex.Kind);
    }

    [Fact]
    public async Task Quality_counts_are_grouped_per_register_and_quality()
    {
        var counts = await Create("quality-counts.json", out var client).GetQualityCountsAsync(Nov2, Ct);

        Assert.Contains("groupByColumnPaths: [\"obisCode\", \"dataQuality\"]", Assert.Single(client.Calls).Document);
        var consumption = counts.Single(c => c.ObisCode == ObisCodes.ConsumptionMeasured);
        Assert.Equal(2300, consumption.Counts[DataQuality.L1]);
        Assert.Equal(96, consumption.Counts[DataQuality.L3]);
        Assert.Equal(2400, counts.Single(c => c.ObisCode == ObisCodes.Covered).Counts[DataQuality.L1]);
        Assert.Equal(4, counts.Single(c => c.ObisCode == ObisCodes.ProductionMeasured).Counts[DataQuality.Unknown]);
    }

    [Fact]
    public async Task Meter_values_are_paged_with_a_stable_sort_order()
    {
        var anchors = new[] { new RegisterAnchor("6af4ca50c2007f0da03323a5", ObisCodes.ProductionMeasured), new RegisterAnchor("6af4e4f0c2007f0da0332472", ObisCodes.ProductionContributed) };
        var client = new FakeGraphQlClient((_, vars) =>
            vars.GetProperty("after").ValueKind == JsonValueKind.Null ? "meter-values-page1.json" : "meter-values-page2.json");

        var values = await Create(client).GetMeterValuesAsync(anchors, Nov2, Ct);

        Assert.Equal(2, client.Calls.Count);
        Assert.Equal("page-1", client.Calls[1].Variables.GetProperty("after").GetString());
        Assert.Equal(anchors.Select(a => a.RtId), client.Calls[0].Variables.GetProperty("anchors").EnumerateArray().Select(e => e.GetString()));
        Assert.Contains("sortOrder: [{ attributePath: \"window_start\"", client.Calls[0].Document);
        Assert.Contains("{ attributePath: \"rtId\"", client.Calls[0].Document);
        Assert.Equal(3, values.Count);
        var late = values.Single(v => v.StartUtc.Hour == 10);
        Assert.Equal(4.25m, late.Kwh);
        Assert.Equal(DataQuality.L2, late.Quality);
        Assert.Equal(ObisCodes.ProductionMeasured, late.ObisCode);
    }

    [Fact]
    public async Task No_anchors_means_no_query()
    {
        var source = Create("meter-values-page1.json", out var client);

        var values = await source.GetMeterValuesAsync([], Nov2, Ct);

        Assert.Empty(values);
        Assert.Empty(client.Calls);
    }

    [Fact]
    public async Task Meter_value_without_amount_is_rejected()
    {
        var ex = await Assert.ThrowsAsync<OctoMeshException>(() =>
            Create("meter-values-missing-amount.json", out _).GetMeterValuesAsync([new RegisterAnchor("a", ObisCodes.ProductionMeasured)], Nov2, Ct));

        Assert.Equal(OctoMeshErrorKind.InvalidResponse, ex.Kind);
    }

    [Fact]
    public void All_queries_are_read_only()
    {
        foreach (var document in new[] { Queries.Consumers, Queries.Producers, Queries.DaySums, Queries.DayProfile, Queries.QualityCounts, Queries.MeterValues })
        {
            GraphQlDocumentGuard.EnsureReadOnly(document);
        }
    }
}
