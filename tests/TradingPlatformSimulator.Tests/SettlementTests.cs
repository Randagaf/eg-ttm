namespace TradingPlatformSimulator.Tests;

/// <summary>Settlement with the reference rule of group 1 against the contract's examples and invariants.</summary>
public sealed class SettlementTests
{
    private static readonly DateOnly Day = new(2026, 11, 20);
    private static readonly DateTimeOffset At = new(2026, 11, 19, 11, 0, 5, TimeSpan.Zero);
    private static readonly Guid A = Guid.Parse("3f6c1c8e-5b1f-4c37-a8b1-1c6d9b9d2a10");
    private static readonly Guid B = Guid.Parse("5a2d9e71-8c4b-4f1e-9b3a-7e6f2c1d0b21");
    private static readonly Guid C = Guid.Parse("8e4b2f19-1d7a-4c6e-a5b2-3c9d8e7f6a32");

    private static Market DayMarket(Resolution resolution = Resolution.DAY) => new()
    {
        DeliveryDate = Day,
        Resolution = resolution,
        Status = MarketStatus.CLOSED,
        Prices = new PriceIndicationDto(Day, 0.1m, 0.14m, 0.2m),
        ClosesAt = new DateTimeOffset(2026, 11, 19, 11, 0, 0, TimeSpan.Zero),
    };

    private static Position Closed(Guid community, PositionType type, decimal kwh, int minute, DateTimeOffset? interval = null) => new()
    {
        Id = Guid.NewGuid(),
        EnergyCommunityId = community,
        DeliveryDate = Day,
        IntervalStart = interval,
        Type = type,
        QuantityKwh = kwh,
        Status = PositionStatus.CLOSED,
        CreatedAt = new DateTimeOffset(2026, 11, 19, 9, minute, 0, TimeSpan.Zero),
        UpdatedAt = new DateTimeOffset(2026, 11, 19, 9, minute, 0, TimeSpan.Zero),
    };

    private static Settlement.Outcome Settle(IReadOnlyList<Position> positions, decimal? capacity = null, Resolution resolution = Resolution.DAY) =>
        Settlement.Settle(DayMarket(resolution), positions, capacity, At, Guid.NewGuid);

    [Fact]
    public void Contract_example_of_20_11_gives_the_documented_result()
    {
        // Offers 100 kWh (after the update of flow 8) and 50 kWh, demand 170 kWh: reserve 20 kWh.
        var offerA = Closed(A, PositionType.OFFER, 100m, 0);
        var offerB = Closed(B, PositionType.OFFER, 50m, 9);
        var demandC = Closed(C, PositionType.DEMAND, 170m, 10);

        var outcome = Settle([offerA, offerB, demandC]);

        var r = outcome.Result;
        Assert.Equal((150m, 170m, 150m, 170m), (r.TotalOfferedKwh, r.TotalDemandKwh, r.TotalPurchasedKwh, r.TotalSoldKwh));
        Assert.Equal((ReserveStatus.COVERED, 20m, 20m, 0.2m, 4.0m), (r.Reserve.Status, r.Reserve.RequiredKwh, r.Reserve.DispatchedKwh, r.Reserve.PriceEurPerKwh, r.Reserve.CostEur));
        Assert.Equal((15.0m, 23.8m, 4.8m), (r.PurchaseCostEur, r.SalesRevenueEur, r.MarginEur));
        Assert.Equal((0.1m, 0.14m, 0.2m), (r.Prices.BuyPriceEurPerKwh, r.Prices.SellPriceEurPerKwh, r.Prices.ReservePriceEurPerKwh));
        Assert.Equal("gruppe1-prorata-1.0", r.RuleVersion);
        Assert.All(outcome.Allocations, a => Assert.Equal(AllocationReason.FULLY_ALLOCATED, a.Reason));
        Assert.Equal(
            [(offerA.Id, TradeDirection.PLATFORM_BUYS, false, 100m, 10.0m), (offerB.Id, TradeDirection.PLATFORM_BUYS, false, 50m, 5.0m),
             (demandC.Id, TradeDirection.PLATFORM_SELLS, false, 150m, 21.0m), (demandC.Id, TradeDirection.PLATFORM_SELLS, true, 20m, 2.8m)],
            outcome.Trades.Select(t => (t.PositionId, t.Direction, t.FromReserve, t.QuantityKwh, t.AmountEur)));
    }

    [Fact]
    public void Contract_oversupply_example_gives_every_offer_the_same_share()
    {
        // Offers 100 and 60 kWh, demand 120 kWh: share 0.75 → 75 and 45 kWh, no reserve.
        var outcome = Settle([Closed(A, PositionType.OFFER, 100m, 0), Closed(B, PositionType.OFFER, 60m, 1), Closed(C, PositionType.DEMAND, 120m, 2)]);

        Assert.Equal([75m, 45m, 120m], outcome.Allocations.Select(a => a.AllocatedKwh));
        Assert.Equal([AllocationReason.PARTIALLY_ALLOCATED, AllocationReason.PARTIALLY_ALLOCATED, AllocationReason.FULLY_ALLOCATED],
            outcome.Allocations.Select(a => a.Reason));
        Assert.Equal(ReserveStatus.NOT_NEEDED, outcome.Result.Reserve.Status);
        Assert.Null(outcome.Result.Reserve.PriceEurPerKwh);
        Assert.Equal(120m, outcome.Result.TotalPurchasedKwh);
    }

    [Fact]
    public void The_rest_after_rounding_down_goes_by_creation_time()
    {
        // 3 × 1 kWh offered, 1 kWh demanded: 0.333 each, the remaining 0.001 to the earliest offer.
        var outcome = Settle([Closed(A, PositionType.OFFER, 1m, 2), Closed(B, PositionType.OFFER, 1m, 1), Closed(C, PositionType.OFFER, 1m, 3), Closed(C, PositionType.DEMAND, 1m, 4)]);

        var offers = outcome.Allocations.Where(a => a.Type == PositionType.OFFER).ToList();
        Assert.Equal([0.334m, 0.333m, 0.333m], offers.Select(a => a.AllocatedKwh));
        Assert.Equal(B, offers[0].EnergyCommunityId); // created first
    }

    [Fact]
    public void Without_demand_nothing_is_bought_and_no_reserve_is_used()
    {
        var outcome = Settle([Closed(A, PositionType.OFFER, 80m, 0)]);

        var allocation = Assert.Single(outcome.Allocations);
        Assert.Equal((0m, AllocationReason.NOT_NEEDED), (allocation.AllocatedKwh, allocation.Reason));
        Assert.Empty(outcome.Trades); // 0 kWh gives no trade
        Assert.Null(outcome.Result.Prices.BuyPriceEurPerKwh);
        Assert.Equal(0m, outcome.Result.MarginEur);
    }

    [Theory]
    [InlineData(5, ReserveStatus.PARTIAL)]
    [InlineData(0, ReserveStatus.UNAVAILABLE)]
    public void A_short_reserve_cuts_the_demands(int capacity, ReserveStatus status)
    {
        var outcome = Settle([Closed(A, PositionType.OFFER, 10m, 0), Closed(B, PositionType.DEMAND, 20m, 1), Closed(C, PositionType.DEMAND, 10m, 2)], capacity);

        Assert.Equal(status, outcome.Result.Reserve.Status);
        Assert.Equal(capacity, outcome.Result.Reserve.DispatchedKwh);
        var demands = outcome.Allocations.Where(a => a.Type == PositionType.DEMAND).ToList();
        Assert.All(demands, d => Assert.Equal(AllocationReason.RESERVE_SHORTAGE, d.Reason));
        Assert.Equal(10m + capacity, demands.Sum(d => d.AllocatedKwh));
    }

    [Fact]
    public void Quarter_hour_markets_settle_every_interval_on_its_own()
    {
        var first = new DateTimeOffset(2026, 11, 19, 23, 0, 0, TimeSpan.Zero);
        var second = first.AddMinutes(15);
        var outcome = Settle(
            [Closed(A, PositionType.OFFER, 4m, 0, first), Closed(B, PositionType.DEMAND, 2m, 1, first), Closed(A, PositionType.OFFER, 1m, 2, second), Closed(B, PositionType.DEMAND, 3m, 3, second)],
            resolution: Resolution.QUARTER_HOUR);

        var intervals = outcome.Result.Intervals!;
        Assert.Equal([first, second], intervals.Select(i => i.IntervalStart));
        Assert.Equal((2m, 2m, ReserveStatus.NOT_NEEDED), (intervals[0].TotalPurchasedKwh, intervals[0].TotalSoldKwh, intervals[0].Reserve.Status));
        Assert.Equal((1m, 3m, 2m), (intervals[1].TotalPurchasedKwh, intervals[1].TotalSoldKwh, intervals[1].Reserve.DispatchedKwh));
        Assert.Equal((3m, 5m), (outcome.Result.TotalPurchasedKwh, outcome.Result.TotalSoldKwh));
        Assert.All(outcome.Trades, t => Assert.NotNull(t.IntervalStart));
    }

    /// <summary>The binding invariants of the contract (section "Handelslogik") on random markets.</summary>
    [Fact]
    public void The_binding_invariants_hold_for_random_markets()
    {
        var random = new Random(4711);
        for (var run = 0; run < 300; run++)
        {
            var positions = Enumerable.Range(0, random.Next(0, 8))
                .Select(i => Closed(Guid.NewGuid(), random.Next(2) == 0 ? PositionType.OFFER : PositionType.DEMAND, random.Next(1, 100_000) / 1000m, i))
                .ToList();
            decimal? capacity = random.Next(3) == 0 ? random.Next(0, 50) : null;

            var outcome = Settle(positions, capacity);
            var again = Settle(positions, capacity);
            var r = outcome.Result;
            var s = positions.Where(p => p.Type == PositionType.OFFER).Sum(p => p.QuantityKwh);
            var d = positions.Where(p => p.Type == PositionType.DEMAND).Sum(p => p.QuantityKwh);
            var buys = outcome.Trades.Where(t => t.Direction == TradeDirection.PLATFORM_BUYS).ToList();
            var sells = outcome.Trades.Where(t => t.Direction == TradeDirection.PLATFORM_SELLS).ToList();

            Assert.All(outcome.Allocations, a => Assert.True(a.AllocatedKwh <= a.RequestedKwh));                 // 2
            Assert.Equal(Math.Min(s, d), buys.Sum(t => t.QuantityKwh));                                           // 3
            Assert.Equal(Math.Max(d - s, 0m), r.Reserve.RequiredKwh);                                             // 4
            if (d == 0) { Assert.Empty(buys); Assert.Equal(0m, r.Reserve.DispatchedKwh); }
            if (r.Reserve.Status is ReserveStatus.COVERED or ReserveStatus.NOT_NEEDED)                            // 5
            {
                Assert.All(outcome.Allocations.Where(a => a.Type == PositionType.DEMAND), a => Assert.Equal(a.RequestedKwh, a.AllocatedKwh));
            }

            Assert.Equal(buys.Sum(t => t.QuantityKwh), r.TotalPurchasedKwh);                                     // 6
            Assert.Equal(sells.Sum(t => t.QuantityKwh), r.TotalSoldKwh);
            Assert.All(outcome.Trades, t => Assert.Equal(Math.Round(t.QuantityKwh * t.PriceEurPerKwh, 2, MidpointRounding.AwayFromZero), t.AmountEur)); // 7
            Assert.Equal(r.SalesRevenueEur - r.PurchaseCostEur - r.Reserve.CostEur, r.MarginEur);                // 8
            Assert.Equal(outcome.Allocations, again.Allocations);                                                 // 9
            Assert.Equal(outcome.Trades.Select(t => (t.PositionId, t.Direction, t.FromReserve, t.QuantityKwh, t.AmountEur)),
                again.Trades.Select(t => (t.PositionId, t.Direction, t.FromReserve, t.QuantityKwh, t.AmountEur)));
            Assert.All(outcome.Trades, t => Assert.True(t.QuantityKwh > 0));                                      // no 0 kWh trades
            Assert.All(outcome.Trades, t => Assert.True(Decimals.Places(t.QuantityKwh) <= 3 && Decimals.Places(t.AmountEur) <= 2));
        }
    }
}
