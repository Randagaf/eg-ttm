using EgTtm.TradingPlatform;

namespace EgTtm.Trader;

/// <summary>What the forecast asks for: an offer, a demand, or nothing (rounded to the contract's 0.001 kWh).</summary>
public sealed record PlannedPosition(decimal NetKwh, TradingPositionType? Type, decimal QuantityKwh)
{
    public bool IsZero => Type is null;
}

public enum PositionAction
{
    /// <summary>Nothing to send.</summary>
    None,

    /// <summary>POST a new position.</summary>
    Submit,

    /// <summary>PUT the open position with the new quantity (correction before close).</summary>
    Update,

    /// <summary>The type changes (offer ↔ demand): cancel the open position, then submit a new one.</summary>
    Replace,

    /// <summary>The forecast now gives 0: cancel the open position.</summary>
    Cancel,
}

/// <summary>
/// The day-ahead rule of the assignment (slides 6, 13): E_net = E_prod − E_cons from the forecast;
/// positive → one offer, negative → one demand, zero → no trade message. With an AIT forecast E_net is
/// AIT's <c>netKwh</c> (surplus − shortfall = contributed production − consumption, decision #44). At most one position per
/// delivery day; it is changed only while the market accepts changes.
/// </summary>
public static class PositionPlanner
{
    public static PlannedPosition Plan(Forecast forecast)
    {
        ArgumentNullException.ThrowIfNull(forecast);
        var net = forecast.NetKwh ?? forecast.ProductionKwh - forecast.ConsumptionKwh;
        var quantity = Math.Round(Math.Abs(net), TradingContractRules.QuantityDecimals, MidpointRounding.AwayFromZero);
        if (quantity == 0m)
        {
            return new PlannedPosition(net, null, 0m);
        }

        return new PlannedPosition(net, net > 0 ? TradingPositionType.OFFER : TradingPositionType.DEMAND,
            Math.Min(quantity, TradingContractRules.MaxQuantityKwh));
    }

    /// <summary>What to do with the platform, given the open position we have there (or none).</summary>
    public static PositionAction Decide(PlannedPosition planned, TradingPositionType? openType, decimal? openQuantity)
    {
        ArgumentNullException.ThrowIfNull(planned);
        if (openType is null)
        {
            return planned.IsZero ? PositionAction.None : PositionAction.Submit;
        }

        if (planned.IsZero)
        {
            return PositionAction.Cancel;
        }

        if (planned.Type != openType)
        {
            return PositionAction.Replace;
        }

        return planned.QuantityKwh == openQuantity ? PositionAction.None : PositionAction.Update;
    }
}
