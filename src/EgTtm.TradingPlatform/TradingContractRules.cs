namespace EgTtm.TradingPlatform;

/// <summary>
/// The contract's validation rules (draft 0.3.1, section "Validierung") checked before a request is
/// sent, so that a request the platform would answer with 400 is never sent at all.
/// </summary>
public static class TradingContractRules
{
    public const decimal MaxQuantityKwh = 1_000_000m;
    public const int QuantityDecimals = 3;
    public const decimal MaxPriceEurPerKwh = 100m;
    public const int PriceDecimals = 5;

    /// <summary>Decimal places without trailing zeros (120.0 has none).</summary>
    public static int DecimalPlaces(decimal value) => (value / 1.0000000000000000000000000000m).Scale;

    public static void EnsureValid(TradingPositionRequest position)
    {
        ArgumentNullException.ThrowIfNull(position);
        EnsureQuantity(position.QuantityKwh);
        if (position.PriceExpectationEurPerKwh is { } price)
        {
            if (position.Type != TradingPositionType.OFFER)
            {
                throw new ArgumentException("priceExpectationEurPerKwh is only allowed for an OFFER.", nameof(position));
            }

            EnsurePrice(price);
        }

        if (position.IntervalStart is { } start)
        {
            EnsureQuarterHour(start);
        }
    }

    public static void EnsureValid(TradingPositionUpdate position)
    {
        ArgumentNullException.ThrowIfNull(position);
        EnsureQuantity(position.QuantityKwh);
        if (position.PriceExpectationEurPerKwh is { } price)
        {
            EnsurePrice(price);
        }
    }

    public static void EnsureValid(TradingEnergyCommunityUpdate profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (profile.Name is null && profile.Description is null)
        {
            throw new ArgumentException("A profile update needs name or description.", nameof(profile));
        }

        if (profile.Name is { } name && (name.Length is < 1 or > 120 || string.IsNullOrWhiteSpace(name)))
        {
            throw new ArgumentException("name must have 1-120 characters and not only spaces.", nameof(profile));
        }

        if (profile.Description is { Length: < 1 or > 500 })
        {
            throw new ArgumentException("description must have 1-500 characters.", nameof(profile));
        }
    }

    /// <summary><c>intervalStart</c>: UTC on a full quarter hour (pattern <c>…:(00|15|30|45):00Z</c>).</summary>
    public static void EnsureQuarterHour(DateTimeOffset start)
    {
        var utc = start.UtcDateTime;
        if (utc.Minute % 15 != 0 || utc.Second != 0 || utc.Ticks % TimeSpan.TicksPerSecond != 0)
        {
            throw new ArgumentException($"intervalStart {start:O} is not on a full quarter hour.", nameof(start));
        }
    }

    private static void EnsureQuantity(decimal quantity)
    {
        if (quantity <= 0 || quantity > MaxQuantityKwh)
        {
            throw new ArgumentOutOfRangeException(nameof(quantity), quantity, "quantityKwh must be greater than 0 and at most 1,000,000.");
        }

        if (DecimalPlaces(quantity) > QuantityDecimals)
        {
            throw new ArgumentException($"quantityKwh {quantity} has more than {QuantityDecimals} decimal places; round it first.", nameof(quantity));
        }
    }

    private static void EnsurePrice(decimal price)
    {
        if (price < 0 || price > MaxPriceEurPerKwh)
        {
            throw new ArgumentOutOfRangeException(nameof(price), price, "Prices must be between 0 and 100 EUR/kWh.");
        }

        if (DecimalPlaces(price) > PriceDecimals)
        {
            throw new ArgumentException($"price {price} has more than {PriceDecimals} decimal places.", nameof(price));
        }
    }
}
