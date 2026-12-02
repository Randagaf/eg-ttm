namespace TradingPlatformSimulator;

/// <summary>Section <c>Simulator</c>. Credentials only in appsettings.Development.json (obvious dev values).</summary>
public sealed class SimulatorOptions
{
    public const string SectionName = "Simulator";

    /// <summary>Contract version sent in the <c>Api-Version</c> header.</summary>
    public string ApiVersion { get; set; } = "0.3.1";

    public AccountOptions? Admin { get; set; }

    /// <summary>Communities known at start (the contract registers them via the API; this saves the steps in demos).</summary>
    public List<CommunityOptions> Communities { get; set; } = [];

    public MarketOptions Markets { get; set; } = new();

    public PriceOptions Prices { get; set; } = new();

    public ReserveOptions Reserve { get; set; } = new();

    public RateLimitOptions RateLimit { get; set; } = new();

    public TimeSpan TokenLifetime { get; set; } = TimeSpan.FromHours(1);

    /// <summary>Delivery days whose first settlement attempt fails (to test FAILED and the retry by close).</summary>
    public List<DateOnly> FailFirstSettlementOf { get; set; } = [];

    public sealed class AccountOptions
    {
        public string Email { get; set; } = string.Empty;

        public string? Password { get; set; }

        public string? ApiKey { get; set; }
    }

    public sealed class CommunityOptions
    {
        public Guid Id { get; set; }

        public string Email { get; set; } = string.Empty;

        public string CommunityCode { get; set; } = string.Empty;

        public string Name { get; set; } = string.Empty;

        public string? Description { get; set; }

        public CommunityStatus Status { get; set; } = CommunityStatus.ACTIVE;

        public string? ApiKey { get; set; }

        public string? Password { get; set; }
    }

    /// <summary>
    /// The operator creates markets outside the API (contract "Marktanlage"). At start the simulator
    /// opens a market for every day from today − DaysBack to today + DaysAhead (Vienna).
    /// </summary>
    public sealed class MarketOptions
    {
        public int DaysBack { get; set; } = 7;

        public int DaysAhead { get; set; } = 3;

        /// <summary>closesAt = day before delivery at this Vienna time …</summary>
        public TimeOnly ClosesAtLocalTime { get; set; } = new(12, 0);

        /// <summary>… or, if that is already past at start (historical market runs), start + this window.</summary>
        public TimeSpan LateMarketWindow { get; set; } = TimeSpan.FromHours(1);

        /// <summary>Delivery days with QUARTER_HOUR resolution (optional extension); all others are DAY.</summary>
        public List<DateOnly> QuarterHourDates { get; set; } = [];
    }

    /// <summary>Fixed prices per market, like the reference rule of group 1.</summary>
    public sealed class PriceOptions
    {
        public decimal BuyEurPerKwh { get; set; } = 0.10m;

        public decimal SellEurPerKwh { get; set; } = 0.14m;

        public decimal ReserveEurPerKwh { get; set; } = 0.20m;
    }

    public sealed class ReserveOptions
    {
        /// <summary>Most the reserve plant can deliver per interval; null = always enough (COVERED).</summary>
        public decimal? CapacityKwh { get; set; }
    }

    /// <summary>Limits of the public endpoints (login, registration); the contract leaves them to each platform.</summary>
    public sealed class RateLimitOptions
    {
        public int PermitLimit { get; set; } = 20;

        public TimeSpan Window { get; set; } = TimeSpan.FromMinutes(1);

        public int MaxFailedLogins { get; set; } = 5;

        public TimeSpan Lockout { get; set; } = TimeSpan.FromMinutes(1);
    }
}
