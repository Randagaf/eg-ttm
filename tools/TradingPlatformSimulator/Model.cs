using System.Text.Json.Serialization;

namespace TradingPlatformSimulator;

// Names, enum values and shapes follow the schemas of the contract (components/schemas).
#pragma warning disable CA1707 // enum values are the contract's upper-case values

[JsonConverter(typeof(JsonStringEnumConverter<CommunityStatus>))]
public enum CommunityStatus { PENDING, ACTIVE, SUSPENDED }

[JsonConverter(typeof(JsonStringEnumConverter<Role>))]
public enum Role { ADMIN, ENERGY_COMMUNITY }

[JsonConverter(typeof(JsonStringEnumConverter<PositionType>))]
public enum PositionType { OFFER, DEMAND }

[JsonConverter(typeof(JsonStringEnumConverter<PositionStatus>))]
public enum PositionStatus { OPEN, CANCELLED, CLOSED, PROCESSED, REJECTED }

[JsonConverter(typeof(JsonStringEnumConverter<MarketStatus>))]
public enum MarketStatus { OPEN, CLOSED, SETTLED, FAILED }

[JsonConverter(typeof(JsonStringEnumConverter<Resolution>))]
public enum Resolution { DAY, QUARTER_HOUR }

[JsonConverter(typeof(JsonStringEnumConverter<TradeDirection>))]
public enum TradeDirection { PLATFORM_BUYS, PLATFORM_SELLS }

[JsonConverter(typeof(JsonStringEnumConverter<ReserveStatus>))]
public enum ReserveStatus { NOT_NEEDED, COVERED, PARTIAL, UNAVAILABLE }

[JsonConverter(typeof(JsonStringEnumConverter<AllocationReason>))]
public enum AllocationReason { FULLY_ALLOCATED, PARTIALLY_ALLOCATED, NOT_ALLOCATED, NOT_NEEDED, RESERVE_SHORTAGE }

#pragma warning restore CA1707

/// <summary>A community with its (hashed) credentials. Only <see cref="ToContract"/> leaves the simulator.</summary>
public sealed class Community
{
    public required Guid Id { get; init; }
    public required string Email { get; init; }
    public required string CommunityCode { get; init; }
    public required string Name { get; set; }
    public string? Description { get; set; }
    public required CommunityStatus Status { get; set; }
    public required DateTimeOffset CreatedAt { get; init; }
    public required DateTimeOffset UpdatedAt { get; set; }
    public string? ApiKeyHash { get; set; }
    public string? PasswordHash { get; set; }

    /// <summary>Raised with new credentials; tokens issued before are invalid.</summary>
    public int CredentialVersion { get; set; }

    public EnergyCommunityDto ToContract() =>
        new(Id, Email, CommunityCode, Name, Description, Status, CreatedAt, UpdatedAt);
}

public sealed class Market
{
    public required DateOnly DeliveryDate { get; init; }
    public required Resolution Resolution { get; init; }
    public required MarketStatus Status { get; set; }
    public required PriceIndicationDto Prices { get; init; }
    public required DateTimeOffset ClosesAt { get; init; }
    public DateTimeOffset? ClosedAt { get; set; }
    public DateTimeOffset? SettledAt { get; set; }
    public string? FailureReason { get; set; }
    public int SettlementAttempts { get; set; }
    public MarketResultDto? Result { get; set; }
    public List<AllocationDto> Allocations { get; set; } = [];
    public List<TradeDto> Trades { get; set; } = [];

    public MarketDto ToContract() =>
        new(DeliveryDate, Resolution, Status, Prices, ClosesAt, ClosedAt, SettledAt, FailureReason);
}

public sealed class Position
{
    public required Guid Id { get; init; }
    public required Guid EnergyCommunityId { get; init; }
    public required DateOnly DeliveryDate { get; init; }
    public DateTimeOffset? IntervalStart { get; init; }
    public required PositionType Type { get; init; }
    public required decimal QuantityKwh { get; set; }
    public decimal? PriceExpectationEurPerKwh { get; set; }
    public required PositionStatus Status { get; set; }
    public string? RejectionReason { get; set; }
    public required DateTimeOffset CreatedAt { get; init; }
    public required DateTimeOffset UpdatedAt { get; set; }

    public PositionDto ToContract() =>
        new(Id, EnergyCommunityId, DeliveryDate, IntervalStart, Type, Decimals.Normalize(QuantityKwh),
            Decimals.Normalize(PriceExpectationEurPerKwh), Status, RejectionReason, CreatedAt, UpdatedAt);
}

// ---- Contract shapes (what goes over the wire) ----

public sealed record EnergyCommunityDto(
    Guid Id,
    string Email,
    string CommunityCode,
    string Name,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Description,
    CommunityStatus Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record MeDto(
    Role Role,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] EnergyCommunityDto? EnergyCommunity);

public sealed record LoginResponseDto(
    string Token,
    string TokenType,
    int ExpiresIn,
    Role Role,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] EnergyCommunityDto? EnergyCommunity);

public sealed record CredentialsDto(string ApiKey, string Password);

public sealed record PriceIndicationDto(DateOnly DeliveryDate, decimal BuyPriceEurPerKwh, decimal SellPriceEurPerKwh, decimal ReservePriceEurPerKwh);

public sealed record MarketDto(
    DateOnly DeliveryDate,
    Resolution Resolution,
    MarketStatus Status,
    PriceIndicationDto Prices,
    DateTimeOffset ClosesAt,
    DateTimeOffset? ClosedAt,
    DateTimeOffset? SettledAt,
    string? FailureReason);

public sealed record PositionDto(
    Guid Id,
    Guid EnergyCommunityId,
    DateOnly DeliveryDate,
    DateTimeOffset? IntervalStart,
    PositionType Type,
    decimal QuantityKwh,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? PriceExpectationEurPerKwh,
    PositionStatus Status,
    string? RejectionReason,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record AllocationDto(
    DateOnly DeliveryDate,
    DateTimeOffset? IntervalStart,
    Guid PositionId,
    Guid EnergyCommunityId,
    PositionType Type,
    decimal RequestedKwh,
    decimal AllocatedKwh,
    AllocationReason Reason);

public sealed record TradeDto(
    Guid Id,
    DateOnly DeliveryDate,
    DateTimeOffset? IntervalStart,
    Guid PositionId,
    Guid EnergyCommunityId,
    TradeDirection Direction,
    bool FromReserve,
    decimal QuantityKwh,
    decimal PriceEurPerKwh,
    decimal AmountEur,
    DateTimeOffset CreatedAt);

public sealed record PricesDto(DateOnly DeliveryDate, decimal? BuyPriceEurPerKwh, decimal? SellPriceEurPerKwh, decimal? ReservePriceEurPerKwh);

public sealed record ReserveDto(DateOnly DeliveryDate, ReserveStatus Status, decimal RequiredKwh, decimal DispatchedKwh, decimal? PriceEurPerKwh, decimal CostEur);

public sealed record IntervalResultDto(
    DateTimeOffset IntervalStart,
    decimal TotalOfferedKwh,
    decimal TotalDemandKwh,
    decimal TotalPurchasedKwh,
    decimal TotalSoldKwh,
    ReserveDto Reserve);

public sealed record MarketResultDto(
    DateOnly DeliveryDate,
    Resolution Resolution,
    MarketStatus Status,
    DateTimeOffset SettledAt,
    string RuleVersion,
    decimal TotalOfferedKwh,
    decimal TotalDemandKwh,
    decimal TotalPurchasedKwh,
    decimal TotalSoldKwh,
    ReserveDto Reserve,
    PricesDto Prices,
    decimal PurchaseCostEur,
    decimal SalesRevenueEur,
    decimal MarginEur,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<IntervalResultDto>? Intervals);

public sealed record HealthDto(string Status, IReadOnlyDictionary<string, string> Checks);

public sealed record ErrorDetailDto(string Field, string Code, string Message);

public sealed record ErrorDto(
    string Code,
    string Message,
    string RequestId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<ErrorDetailDto>? Details);

public static class Decimals
{
    /// <summary>Removes trailing zeros (100.000 → 100) so JSON shows the plain value.</summary>
    public static decimal Normalize(decimal value) => value / 1.0000000000000000000000000000m;

    public static decimal? Normalize(decimal? value) => value is { } v ? Normalize(v) : null;

    public static int Places(decimal value) => Normalize(value).Scale;

    /// <summary>Rounds down to 0.001 kWh (reference rule of group 1).</summary>
    public static decimal FloorKwh(decimal value) => Math.Floor(value * 1000m) / 1000m;

    /// <summary>Commercial rounding to 0.01 EUR (contract invariant 7).</summary>
    public static decimal RoundEur(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);
}
