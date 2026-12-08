namespace EgTtm.Trader.Contracts;

/// <summary>
/// Internal API of the trader, version 1 (docu/data-contract.md § 6). Header <see cref="ApiKeyHeader"/>
/// with the key of the calling service; the dashboard reads, the operator starts runs.
/// </summary>
public static class TraderApi
{
    public const string BasePath = "/api/v1";
    public const string ApiKeyHeader = "X-Api-Key";
    public const string RequestIdHeader = "X-Request-Id";

    /// <summary>GET ?from=&amp;to= (delivery days, Vienna) → list of <see cref="DeliveryDayDto"/>.</summary>
    public const string Positions = BasePath + "/positions";

    /// <summary>GET → <see cref="DeliveryDayDto"/> of one delivery day; 404 when the trader has nothing for it.</summary>
    public const string Position = BasePath + "/positions/{deliveryDate}";

    /// <summary>POST ?deliveryDate= (optional, default: the next delivery day) → <see cref="RunResultDto"/>.</summary>
    public const string Runs = BasePath + "/runs";

    public static class Callers
    {
        public const string Dashboard = "dashboard";
        public const string Operator = "operator";
    }

    public static class Errors
    {
        public const string Unauthorized = "UNAUTHORIZED";
        public const string Forbidden = "FORBIDDEN";
        public const string ValidationFailed = "VALIDATION_FAILED";
        public const string NotFound = "NOT_FOUND";

        /// <summary>409 on <c>POST /runs</c>: no trading platform configured (<c>TradingPlatform:Enabled=false</c>).</summary>
        public const string PlatformNotConfigured = "PLATFORM_NOT_CONFIGURED";
    }
}

/// <summary>Where a delivery day stands from the trader's point of view.</summary>
public static class TraderStatus
{
    /// <summary>No market for the day on the platform (yet).</summary>
    public const string NoMarket = "NO_MARKET";

    /// <summary>Neither the AIT forecast nor the fallback was available; no position.</summary>
    public const string ForecastUnavailable = "FORECAST_UNAVAILABLE";

    /// <summary>E_net rounds to 0 kWh: no trade message (status kept, assignment slide 13).</summary>
    public const string ZeroPosition = "ZERO_POSITION";

    /// <summary>The submission is stored with its idempotency key but not confirmed yet (retried with the same key).</summary>
    public const string PendingSubmission = "PENDING_SUBMISSION";

    /// <summary>The position is OPEN on the platform.</summary>
    public const string Submitted = "SUBMITTED";

    /// <summary>closesAt passed before a position could be sent.</summary>
    public const string TooLate = "TOO_LATE";

    /// <summary>The market is closed; waiting for the settlement.</summary>
    public const string Closed = "CLOSED";

    /// <summary>Allocation and trades are stored.</summary>
    public const string Settled = "SETTLED";

    /// <summary>The platform rejected the position at market close.</summary>
    public const string Rejected = "REJECTED";

    /// <summary>The platform's settlement failed; the trader keeps polling.</summary>
    public const string MarketFailed = "MARKET_FAILED";

    /// <summary>A request was refused for a reason a retry cannot fix (see lastError).</summary>
    public const string Error = "ERROR";
}

public sealed record ForecastDto(string Source, string Version, decimal ProductionKwh, decimal ConsumptionKwh, DateOnly? BasedOn, DateTimeOffset RetrievedAt);

public sealed record PlatformPositionDto(Guid? PositionId, Guid? IdempotencyKey, string? Status, string? RejectionReason, decimal? QuantityKwh, string? Type);

public sealed record MarketStateDto(string Status, DateTimeOffset ClosesAt, DateTimeOffset? ClosedAt, DateTimeOffset? SettledAt, string? FailureReason);

public sealed record TradeDto(Guid Id, string Direction, bool FromReserve, decimal QuantityKwh, decimal PriceEurPerKwh, decimal AmountEur);

/// <summary>Result of the market for our position: accepted and uncovered/unsold amount, prices, trades.</summary>
public sealed record SettlementDto(decimal RequestedKwh, decimal AllocatedKwh, decimal NotAllocatedKwh, string Reason, decimal AmountEur, IReadOnlyList<TradeDto> Trades);

public sealed record ErrorDto(string Code, string Message, string? RequestId, DateTimeOffset At);

public sealed record HistoryEntryDto(DateTimeOffset At, string Event, string Detail);

public sealed record DeliveryDayDto(
    DateOnly DeliveryDate,
    string Status,
    string? StatusReason,
    ForecastDto? Forecast,
    decimal? NetKwh,
    string? PositionType,
    decimal? QuantityKwh,
    PlatformPositionDto? Platform,
    MarketStateDto? Market,
    SettlementDto? Settlement,
    ErrorDto? LastError,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    IReadOnlyList<HistoryEntryDto> History);

public sealed record RunResultDto(DateTimeOffset StartedAt, IReadOnlyList<DeliveryDayDto> Days);

public sealed record ApiErrorDto(string Code, string Message, string RequestId);
