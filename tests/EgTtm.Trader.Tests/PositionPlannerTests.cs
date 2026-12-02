using EgTtm.TradingPlatform;

namespace EgTtm.Trader.Tests;

public sealed class PositionPlannerTests
{
    private static Forecast Forecast(decimal production, decimal consumption) =>
        new(new DateOnly(2026, 12, 3), "SIMULATED", "v", production, consumption, new DateOnly(2026, 11, 26), DateTimeOffset.UnixEpoch);

    [Theory]
    [InlineData("500", "400", TradingPositionType.OFFER, "100")]
    [InlineData("450.396546", "497.873857", TradingPositionType.DEMAND, "47.477")]  // tenant example of 02.11., rounded to 0.001 kWh
    [InlineData("10.0005", "10", TradingPositionType.OFFER, "0.001")]               // rounds away from zero
    public void Net_energy_gives_offer_or_demand_with_three_decimals(string productionText, string consumptionText, TradingPositionType type, string quantityText)
    {
        var (production, consumption, quantity) = (D(productionText), D(consumptionText), D(quantityText));
        var planned = PositionPlanner.Plan(Forecast(production, consumption));

        Assert.Equal(type, planned.Type);
        Assert.Equal(quantity, planned.QuantityKwh);
        Assert.Equal(production - consumption, planned.NetKwh);
    }

    [Theory]
    [InlineData("400", "400")]
    [InlineData("400.0004", "400")] // below 0.0005 kWh: 0 after rounding
    public void Zero_after_rounding_means_no_trade_message(string production, string consumption)
    {
        var planned = PositionPlanner.Plan(Forecast(D(production), D(consumption)));

        Assert.True(planned.IsZero);
        Assert.Null(planned.Type);
    }

    [Theory]
    [InlineData(null, null, 100, PositionAction.Submit)]
    [InlineData(null, null, 0, PositionAction.None)]
    [InlineData(TradingPositionType.OFFER, 100.0, 100, PositionAction.None)]
    [InlineData(TradingPositionType.OFFER, 100.0, 80, PositionAction.Update)]
    [InlineData(TradingPositionType.OFFER, 100.0, -80, PositionAction.Replace)]
    [InlineData(TradingPositionType.OFFER, 100.0, 0, PositionAction.Cancel)]
    public void Decides_what_to_do_with_the_open_position(TradingPositionType? openType, double? openQuantity, int net, PositionAction expected)
    {
        var planned = PositionPlanner.Plan(Forecast(400m + net, 400m));

        Assert.Equal(expected, PositionPlanner.Decide(planned, openType, (decimal?)openQuantity));
    }

    private static decimal D(string text) => decimal.Parse(text, System.Globalization.CultureInfo.InvariantCulture);
}
