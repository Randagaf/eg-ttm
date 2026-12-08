namespace TradingPlatformSimulator;

/// <summary>
/// Settlement with the reference rule of group 1 (contract "Handelslogik", not binding for other
/// platforms) under the binding invariants 1–9, per interval (DAY: one interval without start):
/// fixed prices; S &gt; D: every offer gets the share D/S, rounded down to 0.001 kWh, the rest in
/// 0.001 steps by createdAt (then id); a covered demand gets one trade from offers and, if needed,
/// one from the reserve, both at the sell price; the reserve share is split pro rata over demands.
/// Pure function: same input, same output (invariant 9) except for the generated trade IDs.
/// </summary>
public static class Settlement
{
    public const string RuleVersion = "gruppe1-prorata-1.0";
    private const decimal Step = 0.001m;

    public sealed record Outcome(
        IReadOnlyList<AllocationDto> Allocations,
        IReadOnlyList<TradeDto> Trades,
        MarketResultDto Result);

    public static Outcome Settle(
        Market market,
        IReadOnlyList<Position> closedPositions,
        decimal? reserveCapacityKwh,
        DateTimeOffset settledAt,
        Func<Guid> newId)
    {
        var allocations = new List<AllocationDto>();
        var trades = new List<TradeDto>();
        var intervals = new List<IntervalResultDto>();
        var reserveTotals = new List<(ReserveStatus Status, decimal Required, decimal Dispatched)>();
        var prices = market.Prices;

        var groups = closedPositions
            .Where(p => p.Status == PositionStatus.CLOSED) // invariant 1
            .GroupBy(p => p.IntervalStart)
            .OrderBy(g => g.Key);

        foreach (var group in groups)
        {
            var offers = Ordered(group.Where(p => p.Type == PositionType.OFFER));
            var demands = Ordered(group.Where(p => p.Type == PositionType.DEMAND));
            var s = offers.Sum(p => p.QuantityKwh);
            var d = demands.Sum(p => p.QuantityKwh);

            // Offers: the platform buys min(S, D) (invariant 3), never more than offered (invariant 2).
            var offerAllocations = d == 0
                ? offers.Select(_ => 0m).ToList()
                : s <= d ? offers.Select(p => p.QuantityKwh).ToList() : ProRata(offers, d);
            for (var i = 0; i < offers.Count; i++)
            {
                var offer = offers[i];
                var allocated = offerAllocations[i];
                var reason = d == 0 ? AllocationReason.NOT_NEEDED
                    : allocated == offer.QuantityKwh ? AllocationReason.FULLY_ALLOCATED
                    : allocated == 0 ? AllocationReason.NOT_ALLOCATED
                    : AllocationReason.PARTIALLY_ALLOCATED;
                allocations.Add(Allocation(market, offer, allocated, reason));
                if (allocated > 0)
                {
                    trades.Add(Trade(market, offer, TradeDirection.PLATFORM_BUYS, false, allocated, prices.BuyPriceEurPerKwh, settledAt, newId));
                }
            }

            // Reserve: required = max(D − S, 0) (invariant 4).
            var required = Math.Max(d - s, 0m);
            var dispatched = reserveCapacityKwh is { } capacity ? Math.Min(required, Math.Max(capacity, 0m)) : required;
            var reserveStatus = required == 0 ? ReserveStatus.NOT_NEEDED
                : dispatched == required ? ReserveStatus.COVERED
                : dispatched > 0 ? ReserveStatus.PARTIAL
                : ReserveStatus.UNAVAILABLE;

            // Demands: share of the offers, then the reserve pro rata on what is still missing (invariant 5).
            var fromOffers = s >= d ? demands.Select(p => p.QuantityKwh).ToList() : ProRata(demands, s);
            var missing = demands.Select((p, i) => p.QuantityKwh - fromOffers[i]).ToList();
            var fromReserve = dispatched == 0 ? demands.Select(_ => 0m).ToList() : ProRata(demands, dispatched, missing);
            for (var i = 0; i < demands.Count; i++)
            {
                var demand = demands[i];
                var allocated = fromOffers[i] + fromReserve[i];
                var reason = allocated == demand.QuantityKwh ? AllocationReason.FULLY_ALLOCATED : AllocationReason.RESERVE_SHORTAGE;
                allocations.Add(Allocation(market, demand, allocated, reason));
                if (fromOffers[i] > 0)
                {
                    trades.Add(Trade(market, demand, TradeDirection.PLATFORM_SELLS, false, fromOffers[i], prices.SellPriceEurPerKwh, settledAt, newId));
                }

                if (fromReserve[i] > 0)
                {
                    trades.Add(Trade(market, demand, TradeDirection.PLATFORM_SELLS, true, fromReserve[i], prices.SellPriceEurPerKwh, settledAt, newId));
                }
            }

            var intervalTrades = trades.Where(t => t.IntervalStart == group.Key).ToList();
            if (market.Resolution == Resolution.QUARTER_HOUR && group.Key is { } start)
            {
                intervals.Add(new IntervalResultDto(
                    start,
                    Decimals.Normalize(s),
                    Decimals.Normalize(d),
                    Sum(intervalTrades, TradeDirection.PLATFORM_BUYS),
                    Sum(intervalTrades, TradeDirection.PLATFORM_SELLS),
                    Reserve(market, reserveStatus, required, dispatched)));
            }

            reserveTotals.Add((reserveStatus, required, dispatched));
        }

        var buys = trades.Where(t => t.Direction == TradeDirection.PLATFORM_BUYS).ToList();
        var sells = trades.Where(t => t.Direction == TradeDirection.PLATFORM_SELLS).ToList();
        var totals = reserveTotals;
        var totalRequired = totals.Sum(t => t.Required);
        var totalDispatched = totals.Sum(t => t.Dispatched);
        var dayReserveStatus = totalRequired == 0 ? ReserveStatus.NOT_NEEDED
            : totals.Any(t => t.Status == ReserveStatus.UNAVAILABLE) && totalDispatched == 0 ? ReserveStatus.UNAVAILABLE
            : totalDispatched < totalRequired ? ReserveStatus.PARTIAL
            : ReserveStatus.COVERED;
        var reserve = Reserve(market, dayReserveStatus, totalRequired, totalDispatched);
        var purchaseCost = buys.Sum(t => t.AmountEur);
        var salesRevenue = sells.Sum(t => t.AmountEur);
        var closed = closedPositions.Where(p => p.Status == PositionStatus.CLOSED).ToList();

        var result = new MarketResultDto(
            market.DeliveryDate,
            market.Resolution,
            MarketStatus.SETTLED,
            settledAt,
            RuleVersion,
            Decimals.Normalize(closed.Where(p => p.Type == PositionType.OFFER).Sum(p => p.QuantityKwh)),
            Decimals.Normalize(closed.Where(p => p.Type == PositionType.DEMAND).Sum(p => p.QuantityKwh)),
            Sum(trades, TradeDirection.PLATFORM_BUYS),   // invariant 6
            Sum(trades, TradeDirection.PLATFORM_SELLS),
            reserve,
            new PricesDto(
                market.DeliveryDate,
                WeightedPrice(buys),
                WeightedPrice(sells),
                totalDispatched > 0 ? Decimals.Normalize(prices.ReservePriceEurPerKwh) : null),
            Decimals.Normalize(purchaseCost),
            Decimals.Normalize(salesRevenue),
            Decimals.Normalize(salesRevenue - purchaseCost - reserve.CostEur), // invariant 8
            market.Resolution == Resolution.QUARTER_HOUR ? intervals : null);

        return new Outcome(allocations, trades, result);
    }

    /// <summary>
    /// Splits <paramref name="total"/> over the positions in proportion to <paramref name="weights"/>
    /// (default: their quantities), rounded down to 0.001 kWh; the rest goes in 0.001 steps to the
    /// positions in order (createdAt, then id), never above a position's weight.
    /// </summary>
    internal static List<decimal> ProRata(IReadOnlyList<Position> ordered, decimal total, IReadOnlyList<decimal>? weights = null)
    {
        var w = weights ?? ordered.Select(p => p.QuantityKwh).ToList();
        var sum = w.Sum();
        if (sum == 0 || total <= 0)
        {
            return ordered.Select(_ => 0m).ToList();
        }

        var share = Math.Min(total, sum);
        var result = w.Select(x => Decimals.FloorKwh(x * share / sum)).ToList();
        var rest = share - result.Sum();
        while (rest >= Step)
        {
            var progressed = false;
            for (var i = 0; i < result.Count && rest >= Step; i++)
            {
                if (result[i] + Step <= w[i])
                {
                    result[i] += Step;
                    rest -= Step;
                    progressed = true;
                }
            }

            if (!progressed)
            {
                break;
            }
        }

        return result;
    }

    private static List<Position> Ordered(IEnumerable<Position> positions) =>
        positions.OrderBy(p => p.CreatedAt).ThenBy(p => p.Id).ToList();

    private static AllocationDto Allocation(Market market, Position position, decimal allocated, AllocationReason reason) =>
        new(market.DeliveryDate, position.IntervalStart, position.Id, position.EnergyCommunityId, position.Type,
            Decimals.Normalize(position.QuantityKwh), Decimals.Normalize(allocated), reason);

    private static TradeDto Trade(
        Market market, Position position, TradeDirection direction, bool fromReserve, decimal quantity, decimal price, DateTimeOffset at, Func<Guid> newId) =>
        new(newId(), market.DeliveryDate, position.IntervalStart, position.Id, position.EnergyCommunityId, direction, fromReserve,
            Decimals.Normalize(quantity), Decimals.Normalize(price), Decimals.Normalize(Decimals.RoundEur(quantity * price)), at);

    private static ReserveDto Reserve(Market market, ReserveStatus status, decimal required, decimal dispatched) =>
        new(market.DeliveryDate, status, Decimals.Normalize(required), Decimals.Normalize(dispatched),
            dispatched > 0 ? Decimals.Normalize(market.Prices.ReservePriceEurPerKwh) : null,
            Decimals.Normalize(Decimals.RoundEur(dispatched * market.Prices.ReservePriceEurPerKwh)));

    private static decimal Sum(IEnumerable<TradeDto> trades, TradeDirection direction) =>
        Decimals.Normalize(trades.Where(t => t.Direction == direction).Sum(t => t.QuantityKwh));

    // Average price weighted by quantity; null without trades in that direction (contract "Preise").
    private static decimal? WeightedPrice(IReadOnlyList<TradeDto> trades)
    {
        var quantity = trades.Sum(t => t.QuantityKwh);
        return quantity == 0 ? null : Decimals.Normalize(Math.Round(trades.Sum(t => t.QuantityKwh * t.PriceEurPerKwh) / quantity, 5));
    }
}
