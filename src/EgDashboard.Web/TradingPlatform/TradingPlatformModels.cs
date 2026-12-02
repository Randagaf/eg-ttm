namespace EgDashboard.Web.TradingPlatform;

public enum TradingPositionType
{
    OFFER,
    DEMAND,
}

public enum TradingPositionStatus
{
    OPEN,
    CANCELLED,
    CLOSED,
    PROCESSED,
    REJECTED,
}

public enum TradingMarketResolution
{
    DAY,
    QUARTER_HOUR,
}

public enum TradingMarketStatus
{
    OPEN,
    CLOSED,
    SETTLED,
    FAILED,
}

public enum TradingDirection
{
    PLATFORM_BUYS,
    PLATFORM_SELLS,
}

public enum TradingEnergyCommunityStatus
{
    PENDING,
    ACTIVE,
    SUSPENDED,
}

public enum TradingIdentityRole
{
    ADMIN,
    ENERGY_COMMUNITY,
}

public sealed record TradingEnergyCommunity
{
    public required Guid Id { get; init; }

    public required string Email { get; init; }

    public required string CommunityCode { get; init; }

    public required string Name { get; init; }

    public string? Description { get; init; }

    public required TradingEnergyCommunityStatus Status { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }

    public required DateTimeOffset UpdatedAt { get; init; }
}

public sealed record TradingIdentity
{
    public required TradingIdentityRole Role { get; init; }

    public TradingEnergyCommunity? EnergyCommunity { get; init; }
}

public sealed record TradingEnergyCommunityUpdate
{
    public string? Name { get; init; }

    public string? Description { get; init; }
}

public sealed record TradingPositionRequest
{
    public required DateOnly DeliveryDate { get; init; }

    public required TradingPositionType Type { get; init; }

    public required decimal QuantityKwh { get; init; }

    public DateTimeOffset? IntervalStart { get; init; }

    public decimal? PriceExpectationEurPerKwh { get; init; }
}

public sealed record TradingPositionUpdate
{
    public required decimal QuantityKwh { get; init; }

    public decimal? PriceExpectationEurPerKwh { get; init; }
}

public sealed record TradingPositionFilters
{
    public DateOnly? DeliveryDate { get; init; }

    public DateTimeOffset? IntervalStart { get; init; }

    public TradingPositionType? Type { get; init; }

    public TradingPositionStatus? Status { get; init; }
}

public sealed record TradingAllocationFilters
{
    public DateTimeOffset? IntervalStart { get; init; }
}

public sealed record TradingTradeFilters
{
    public TradingDirection? Direction { get; init; }

    public DateTimeOffset? IntervalStart { get; init; }

    public Guid? PositionId { get; init; }
}

public sealed record TradingMarket
{
    public required DateOnly DeliveryDate { get; init; }

    public required TradingMarketResolution Resolution { get; init; }

    public required TradingMarketStatus Status { get; init; }

    public TradingPriceIndication? Prices { get; init; }

    public required DateTimeOffset ClosesAt { get; init; }

    public DateTimeOffset? ClosedAt { get; init; }

    public DateTimeOffset? SettledAt { get; init; }

    public string? FailureReason { get; init; }
}

public sealed record TradingPriceIndication
{
    public required DateOnly DeliveryDate { get; init; }

    public decimal? BuyPriceEurPerKwh { get; init; }

    public decimal? SellPriceEurPerKwh { get; init; }

    public decimal? ReservePriceEurPerKwh { get; init; }
}

public sealed record TradingPosition
{
    public required Guid Id { get; init; }

    public required Guid EnergyCommunityId { get; init; }

    public required DateOnly DeliveryDate { get; init; }

    public DateTimeOffset? IntervalStart { get; init; }

    public required TradingPositionType Type { get; init; }

    public required decimal QuantityKwh { get; init; }

    public decimal? PriceExpectationEurPerKwh { get; init; }

    public required TradingPositionStatus Status { get; init; }

    public string? RejectionReason { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }

    public required DateTimeOffset UpdatedAt { get; init; }
}

public sealed record TradingAllocation
{
    public required DateOnly DeliveryDate { get; init; }

    public DateTimeOffset? IntervalStart { get; init; }

    public required Guid PositionId { get; init; }

    public required Guid EnergyCommunityId { get; init; }

    public required TradingPositionType Type { get; init; }

    public required decimal RequestedKwh { get; init; }

    public required decimal AllocatedKwh { get; init; }

    public required string Reason { get; init; }
}

public sealed record TradingTrade
{
    public required Guid Id { get; init; }

    public required DateOnly DeliveryDate { get; init; }

    public DateTimeOffset? IntervalStart { get; init; }

    public required Guid PositionId { get; init; }

    public required Guid EnergyCommunityId { get; init; }

    public required TradingDirection Direction { get; init; }

    public required bool FromReserve { get; init; }

    public required decimal QuantityKwh { get; init; }

    public required decimal PriceEurPerKwh { get; init; }

    public required decimal AmountEur { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }
}

public sealed record TradingPlatformError
{
    public required string Code { get; init; }

    public required string Message { get; init; }

    public required string RequestId { get; init; }

    public IReadOnlyList<TradingPlatformErrorDetail>? Details { get; init; }
}

public sealed record TradingPlatformErrorDetail
{
    public required string Field { get; init; }

    public string? Code { get; init; }

    public required string Message { get; init; }
}
