using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;

namespace TradingPlatformSimulator;

/// <summary>Who is calling: the admin or one community (from API key or token, never from the request).</summary>
public sealed record Caller(Role Role, Community? Community, string? Token)
{
    /// <summary>Scope of idempotency keys and name in the access log.</summary>
    public string Identity => Community is { } c ? $"community:{c.Id:D}" : "admin";
}

/// <summary>
/// The whole platform state in memory and every contract operation. All operations run one after the
/// other behind one gate, so parallel requests (also with the same idempotency key) never overbook.
/// Each operation follows the contract's check order: 401 → 429 → 403 (role, community active) →
/// idempotency → 400 → 404 → 403 (own resource) → 409.
/// </summary>
public sealed class Platform
{
    public const string ClockKey = "simulator-clock";
    public static readonly TimeZoneInfo Vienna = TimeZoneInfo.FindSystemTimeZoneById("Europe/Vienna");

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly SimulatorOptions _options;
    private readonly TimeProvider _clock;
    private readonly ILogger<Platform> _logger;
    private readonly Dictionary<Guid, Community> _communities = [];
    private readonly SortedDictionary<DateOnly, Market> _markets = [];
    private readonly Dictionary<Guid, Position> _positions = [];
    private readonly Dictionary<string, (Caller Caller, DateTimeOffset ExpiresAt, int CredentialVersion)> _tokens = [];
    private readonly Dictionary<(string Identity, Guid Key), StoredResponse> _idempotency = [];
    private readonly RateLimiter _rateLimiter;
    private readonly string? _adminApiKeyHash;
    private readonly string? _adminPasswordHash;

    public Platform(IOptions<SimulatorOptions> options, [FromKeyedServices(ClockKey)] TimeProvider clock, ILogger<Platform> logger)
    {
        _options = options.Value;
        _clock = clock;
        _logger = logger;
        _rateLimiter = new RateLimiter(_options.RateLimit, clock);
        _adminApiKeyHash = _options.Admin?.ApiKey is { Length: > 0 } key ? Secrets.HashApiKey(key) : null;
        _adminPasswordHash = _options.Admin?.Password is { Length: > 0 } password ? Secrets.HashPassword(password) : null;

        var now = clock.GetUtcNow();
        foreach (var seed in _options.Communities)
        {
            _communities[seed.Id] = new Community
            {
                Id = seed.Id,
                Email = seed.Email,
                CommunityCode = seed.CommunityCode,
                Name = seed.Name,
                Description = seed.Description,
                Status = seed.Status,
                CreatedAt = now,
                UpdatedAt = now,
                ApiKeyHash = seed.ApiKey is { Length: > 0 } k ? Secrets.HashApiKey(k) : null,
                PasswordHash = seed.Password is { Length: > 0 } p ? Secrets.HashPassword(p) : null,
            };
        }

        SeedMarkets(now);
    }

    public string ApiVersion => _options.ApiVersion;

    public DateTimeOffset Now => _clock.GetUtcNow();

    public async Task<T> Run<T>(Func<T> operation, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            return operation();
        }
        finally
        {
            _gate.Release();
        }
    }

    // ---------------------------------------------------------------- authentication

    /// <summary>Stage 401: X-API-Key (systems) or Bearer token (web UI).</summary>
    public Caller Authenticate(HttpRequest request)
    {
        var apiKey = request.Headers["X-API-Key"].ToString();
        if (apiKey.Length > 0)
        {
            var hash = Secrets.HashApiKey(apiKey);
            if (_adminApiKeyHash is not null && CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(hash), Encoding.ASCII.GetBytes(_adminApiKeyHash)))
            {
                return new Caller(Role.ADMIN, null, null);
            }

            var community = _communities.Values.FirstOrDefault(c => c.ApiKeyHash is not null
                && CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(hash), Encoding.ASCII.GetBytes(c.ApiKeyHash)));
            return community is null ? throw ApiError.Unauthorized() : new Caller(Role.ENERGY_COMMUNITY, community, null);
        }

        var authorization = request.Headers.Authorization.ToString();
        if (authorization.StartsWith("Bearer ", StringComparison.Ordinal)
            && _tokens.TryGetValue(Secrets.HashApiKey(authorization["Bearer ".Length..]), out var session)
            && session.ExpiresAt > Now
            && (session.Caller.Community is null || session.Caller.Community.CredentialVersion == session.CredentialVersion))
        {
            return session.Caller;
        }

        throw ApiError.Unauthorized();
    }

    /// <summary>Stage "403 role, community active".</summary>
    public static void Require(Caller caller, params Role[] roles)
    {
        if (!roles.Contains(caller.Role))
        {
            throw ApiError.Forbidden();
        }

        if (caller.Community is { Status: not CommunityStatus.ACTIVE })
        {
            throw ApiError.NotActive();
        }
    }

    // ---------------------------------------------------------------- auth endpoints

    public LoginResponseDto Login(string remote, JsonNode? body)
    {
        // Public: 429 → 400 → 401 → 403 (contract check order for login).
        _rateLimiter.Hit(remote);
        var validation = new Validation();
        var json = validation.Object(body);
        string? email = null, password = null;

        // A locked-out login gets 429 even with a wrong or invalid password (check order).
        if (json?["email"] is JsonValue rawEmail && rawEmail.TryGetValue<string>(out var lockoutEmail))
        {
            _rateLimiter.EnsureNotLockedOut(lockoutEmail);
        }

        if (json is not null)
        {
            validation.OnlyFields(json, "email", "password");
            if (validation.Required(json, "email"))
            {
                email = validation.Email(validation.String(json, "email"), "/email");
            }

            if (validation.Required(json, "password"))
            {
                password = validation.Text(validation.String(json, "password"), "/password", 1, 128, notBlank: false);
            }
        }

        validation.ThrowIfAny();

        Caller? caller = null;
        if (_options.Admin is { } admin && _adminPasswordHash is not null
            && string.Equals(admin.Email, email, StringComparison.OrdinalIgnoreCase) && Secrets.VerifyPassword(password!, _adminPasswordHash))
        {
            caller = new Caller(Role.ADMIN, null, null);
        }
        else if (_communities.Values.FirstOrDefault(c => string.Equals(c.Email, email, StringComparison.OrdinalIgnoreCase)) is { PasswordHash: { } hash } community
                 && Secrets.VerifyPassword(password!, hash))
        {
            caller = new Caller(Role.ENERGY_COMMUNITY, community, null);
        }

        if (caller is null)
        {
            _rateLimiter.Failed(email!);
            throw ApiError.InvalidCredentials();
        }

        _rateLimiter.Succeeded(email!);
        if (caller.Community is { Status: not CommunityStatus.ACTIVE })
        {
            throw ApiError.NotActive();
        }

        var token = Secrets.NewSecret();
        _tokens[Secrets.HashApiKey(token)] = (caller with { Token = token }, Now + _options.TokenLifetime, caller.Community?.CredentialVersion ?? 0);
        return new LoginResponseDto(token, "Bearer", (int)_options.TokenLifetime.TotalSeconds, caller.Role, caller.Community?.ToContract());
    }

    public void Logout(Caller caller)
    {
        Require(caller, Role.ADMIN, Role.ENERGY_COMMUNITY);
        if (caller.Token is { } token)
        {
            _tokens.Remove(Secrets.HashApiKey(token));
        }
    }

    public static MeDto Me(Caller caller)
    {
        Require(caller, Role.ADMIN, Role.ENERGY_COMMUNITY);
        return new MeDto(caller.Role, caller.Community?.ToContract());
    }

    // ---------------------------------------------------------------- energy communities

    public (int Status, object Body) Register(string remote, string? idempotencyKey, JsonNode? body, string rawBody)
    {
        // Public: 429 → idempotency → 400 → 409 (contract check order for registration).
        _rateLimiter.Hit(remote);
        var key = ParseIdempotencyKey(idempotencyKey, required: false);
        if (key is { } k && Replay("registration", k, rawBody) is { } stored)
        {
            return stored;
        }

        try
        {
            var result = RegisterCore(body);
            Remember("registration", key, rawBody, 201, result, TimeSpan.FromHours(24));
            return (201, result);
        }
        catch (ApiError error) when (error.Status is >= 400 and < 500 && error.Status is not 401 and not 429)
        {
            Remember("registration", key, rawBody, error.Status, error, TimeSpan.FromHours(24));
            throw;
        }
    }

    private EnergyCommunityDto RegisterCore(JsonNode? body)
    {
        var validation = new Validation();
        var json = validation.Object(body);
        string? email = null, code = null, name = null, description = null;
        if (json is not null)
        {
            validation.OnlyFields(json, "email", "communityCode", "name", "description");
            if (validation.Required(json, "email"))
            {
                email = validation.Email(validation.String(json, "email"), "/email");
            }

            if (validation.Required(json, "communityCode"))
            {
                code = validation.CommunityCode(validation.String(json, "communityCode"), "/communityCode");
            }

            if (validation.Required(json, "name"))
            {
                name = validation.Text(validation.String(json, "name"), "/name", 1, 120, notBlank: true);
            }

            description = validation.Text(validation.String(json, "description"), "/description", 1, 500, notBlank: false);
        }

        validation.ThrowIfAny();
        if (_communities.Values.Any(c => string.Equals(c.Email, email, StringComparison.OrdinalIgnoreCase)))
        {
            throw new ApiError(409, "EMAIL_ALREADY_REGISTERED", "An energy community with this email is already registered.");
        }

        if (_communities.Values.Any(c => c.CommunityCode == code))
        {
            throw new ApiError(409, "COMMUNITY_CODE_ALREADY_REGISTERED", "This communityCode is already registered.");
        }

        var community = new Community
        {
            Id = Guid.NewGuid(),
            Email = email!,
            CommunityCode = code!,
            Name = name!,
            Description = description,
            Status = CommunityStatus.PENDING,
            CreatedAt = Now,
            UpdatedAt = Now,
        };
        _communities[community.Id] = community;
        return community.ToContract();
    }

    public List<EnergyCommunityDto> ListCommunities(Caller caller, IQueryCollection query)
    {
        Require(caller, Role.ADMIN);
        var validation = new Validation();
        var status = validation.Enum<CommunityStatus>(Query(query, "status"), "query:status", "VALIDATION_FAILED");
        validation.ThrowIfAny();
        return _communities.Values
            .Where(c => status is null || c.Status == status)
            .OrderBy(c => c.CreatedAt).ThenBy(c => c.CommunityCode)
            .Select(c => c.ToContract())
            .ToList();
    }

    public EnergyCommunityDto GetCommunity(Caller caller, string id, RequestTrace trace)
    {
        Require(caller, Role.ADMIN, Role.ENERGY_COMMUNITY);
        var community = FindCommunity(caller, id, trace);
        return community.ToContract();
    }

    public EnergyCommunityDto UpdateCommunity(Caller caller, string id, JsonNode? body, RequestTrace trace)
    {
        Require(caller, Role.ADMIN, Role.ENERGY_COMMUNITY);
        var validation = new Validation();
        var communityId = validation.Id(id, "path:id");
        var json = validation.Object(body);
        string? name = null, description = null;
        if (json is not null)
        {
            validation.OnlyFields(json, "name", "description");
            if (json.Count == 0)
            {
                validation.Add("/", "VALIDATION_FAILED", "name or description is required.");
            }

            name = validation.Text(validation.String(json, "name"), "/name", 1, 120, notBlank: true);
            description = validation.Text(validation.String(json, "description"), "/description", 1, 500, notBlank: false);
        }

        validation.ThrowIfAny();
        var community = FindCommunity(caller, communityId!.Value, trace);
        if (name is not null)
        {
            community.Name = name;
        }

        if (description is not null)
        {
            community.Description = description;
        }

        community.UpdatedAt = Now;
        return community.ToContract();
    }

    public void DeleteCommunity(Caller caller, string id, RequestTrace trace)
    {
        Require(caller, Role.ADMIN);
        var community = FindCommunity(caller, id, trace);
        if (_positions.Values.Any(p => p.EnergyCommunityId == community.Id))
        {
            throw new ApiError(409, "ENERGY_COMMUNITY_IN_USE", "The energy community cannot be deleted because it has positions or trades.");
        }

        _communities.Remove(community.Id);
    }

    public CredentialsDto IssueCredentials(Caller caller, string id, RequestTrace trace)
    {
        Require(caller, Role.ADMIN);
        var community = FindCommunity(caller, id, trace);
        var apiKey = Secrets.NewSecret();
        var password = Secrets.NewSecret()[..20];
        community.ApiKeyHash = Secrets.HashApiKey(apiKey);
        community.PasswordHash = Secrets.HashPassword(password);
        community.CredentialVersion++; // old API keys and tokens stop working
        community.UpdatedAt = Now;
        return new CredentialsDto(apiKey, password);
    }

    public EnergyCommunityDto ChangeStatus(Caller caller, string id, JsonNode? body, RequestTrace trace)
    {
        Require(caller, Role.ADMIN);
        var validation = new Validation();
        var communityId = validation.Id(id, "path:id");
        var json = validation.Object(body);
        CommunityStatus? status = null;
        if (json is not null)
        {
            validation.OnlyFields(json, "status");
            if (validation.Required(json, "status"))
            {
                status = validation.Enum<CommunityStatus>(validation.String(json, "status"), "/status", "VALIDATION_FAILED");
            }
        }

        validation.ThrowIfAny();
        var community = FindCommunity(caller, communityId!.Value, trace);
        if (community.Status == status)
        {
            return community.ToContract(); // same status: 200 without change
        }

        var allowed = (community.Status, status) is
            (CommunityStatus.PENDING, CommunityStatus.ACTIVE) or (CommunityStatus.PENDING, CommunityStatus.SUSPENDED)
            or (CommunityStatus.ACTIVE, CommunityStatus.SUSPENDED) or (CommunityStatus.SUSPENDED, CommunityStatus.ACTIVE);
        if (!allowed)
        {
            throw new ApiError(409, "INVALID_STATUS_TRANSITION", "This status change is not allowed.");
        }

        _logger.LogInformation("Community {CommunityId} status {From} -> {To} by {Identity}", community.Id, community.Status, status, caller.Identity);
        community.Status = status!.Value;
        community.UpdatedAt = Now;
        return community.ToContract();
    }

    private Community FindCommunity(Caller caller, string id, RequestTrace trace)
    {
        var validation = new Validation();
        var communityId = validation.Id(id, "path:id");
        validation.ThrowIfAny();
        return FindCommunity(caller, communityId!.Value, trace);
    }

    private Community FindCommunity(Caller caller, Guid id, RequestTrace trace)
    {
        trace.TargetCommunity = id;
        if (!_communities.TryGetValue(id, out var community))
        {
            throw ApiError.CommunityNotFound();
        }

        if (caller.Role == Role.ENERGY_COMMUNITY && caller.Community!.Id != id)
        {
            throw ApiError.Forbidden();
        }

        return community;
    }

    // ---------------------------------------------------------------- positions

    public (int Status, object Body) SubmitPosition(Caller caller, string? idempotencyKey, JsonNode? body, string rawBody, RequestTrace trace)
    {
        Require(caller, Role.ENERGY_COMMUNITY);
        var key = ParseIdempotencyKey(idempotencyKey, required: true)!.Value;
        if (Replay(caller.Identity, key, rawBody) is { } stored)
        {
            return stored;
        }

        try
        {
            var position = SubmitCore(caller, body, trace);
            Remember(caller.Identity, key, rawBody, 201, position, null);
            return (201, position);
        }
        catch (ApiError error) when (error.Status is >= 400 and < 500 && error.Status is not 401 and not 429)
        {
            Remember(caller.Identity, key, rawBody, error.Status, error, null);
            throw;
        }
    }

    private PositionDto SubmitCore(Caller caller, JsonNode? body, RequestTrace trace)
    {
        var validation = new Validation();
        var json = validation.Object(body);
        Guid? communityId = null;
        DateOnly? deliveryDate = null;
        DateTimeOffset? intervalStart = null;
        PositionType? type = null;
        decimal? quantity = null, price = null;
        if (json is not null)
        {
            validation.OnlyFields(json, "energyCommunityId", "deliveryDate", "intervalStart", "type", "quantityKwh", "priceExpectationEurPerKwh");
            communityId = validation.Id(validation.String(json, "energyCommunityId", "INVALID_ID"), "/energyCommunityId");
            if (validation.Required(json, "deliveryDate"))
            {
                deliveryDate = validation.Date(validation.String(json, "deliveryDate", "INVALID_DELIVERY_DATE"), "/deliveryDate");
            }

            intervalStart = validation.Interval(validation.String(json, "intervalStart", "INVALID_INTERVAL"), "/intervalStart");
            if (validation.Required(json, "type"))
            {
                type = validation.Enum<PositionType>(validation.String(json, "type", "INVALID_POSITION_TYPE"), "/type", "INVALID_POSITION_TYPE");
            }

            if (validation.Required(json, "quantityKwh"))
            {
                quantity = validation.Quantity(validation.Number(json, "quantityKwh", "INVALID_QUANTITY"), "/quantityKwh");
            }

            price = validation.Price(validation.Number(json, "priceExpectationEurPerKwh", "INVALID_PRICE"), "/priceExpectationEurPerKwh");
            if (json.ContainsKey("priceExpectationEurPerKwh") && type == PositionType.DEMAND)
            {
                validation.Add("/priceExpectationEurPerKwh", "VALIDATION_FAILED", "priceExpectationEurPerKwh is only allowed for an OFFER.");
            }
        }

        validation.ThrowIfAny();

        // 404: market (and a given community) must exist.
        if (!_markets.TryGetValue(deliveryDate!.Value, out var market))
        {
            throw ApiError.MarketNotFound();
        }

        ValidateInterval(market, intervalStart, "/intervalStart");
        if (communityId is { } given)
        {
            trace.TargetCommunity = given;
            if (!_communities.ContainsKey(given))
            {
                throw ApiError.CommunityNotFound();
            }

            if (given != caller.Community!.Id)
            {
                throw ApiError.Forbidden("energyCommunityId does not belong to the authenticated energy community.");
            }
        }

        // 409: market open and before closesAt; one position per community, day and interval.
        EnsureMarketAcceptsChanges(market);
        if (_positions.Values.Any(p => p.EnergyCommunityId == caller.Community!.Id && p.DeliveryDate == market.DeliveryDate
                                       && p.IntervalStart == intervalStart && p.Status != PositionStatus.CANCELLED))
        {
            throw new ApiError(409, "POSITION_ALREADY_EXISTS", "A position already exists for this energy community, delivery date and interval.");
        }

        var position = new Position
        {
            Id = Guid.NewGuid(),
            EnergyCommunityId = caller.Community!.Id,
            DeliveryDate = market.DeliveryDate,
            IntervalStart = intervalStart,
            Type = type!.Value,
            QuantityKwh = quantity!.Value,
            PriceExpectationEurPerKwh = price,
            Status = PositionStatus.OPEN,
            CreatedAt = Now,
            UpdatedAt = Now,
        };
        _positions[position.Id] = position;
        _logger.LogInformation("Position {PositionId} {Type} {Quantity} kWh for {DeliveryDate} by {Identity}",
            position.Id, position.Type, position.QuantityKwh, position.DeliveryDate, caller.Identity);
        return position.ToContract();
    }

    public List<PositionDto> ListPositions(Caller caller, IQueryCollection query, RequestTrace trace)
    {
        Require(caller, Role.ADMIN, Role.ENERGY_COMMUNITY);
        var validation = new Validation();
        var communityId = validation.Id(Query(query, "energyCommunityId"), "query:energyCommunityId");
        var deliveryDate = validation.Date(Query(query, "deliveryDate"), "query:deliveryDate");
        var intervalStart = validation.Interval(Query(query, "intervalStart"), "query:intervalStart");
        var type = validation.Enum<PositionType>(Query(query, "type"), "query:type", "INVALID_POSITION_TYPE");
        var status = validation.Enum<PositionStatus>(Query(query, "status"), "query:status", "VALIDATION_FAILED");
        validation.ThrowIfAny();
        var owner = OwnFilter(caller, communityId, trace);
        return _positions.Values
            .Where(p => owner is null || p.EnergyCommunityId == owner)
            .Where(p => deliveryDate is null || p.DeliveryDate == deliveryDate)
            .Where(p => intervalStart is null || p.IntervalStart == intervalStart)
            .Where(p => type is null || p.Type == type)
            .Where(p => status is null || p.Status == status)
            .OrderBy(p => p.DeliveryDate).ThenBy(p => p.IntervalStart).ThenBy(p => p.CreatedAt).ThenBy(p => p.Id)
            .Select(p => p.ToContract())
            .ToList();
    }

    public PositionDto GetPosition(Caller caller, string id, RequestTrace trace)
    {
        Require(caller, Role.ADMIN, Role.ENERGY_COMMUNITY);
        return FindPosition(caller, id, trace).ToContract();
    }

    public PositionDto UpdatePosition(Caller caller, string id, JsonNode? body, RequestTrace trace)
    {
        Require(caller, Role.ENERGY_COMMUNITY);
        var validation = new Validation();
        var positionId = validation.Id(id, "path:id");
        var json = validation.Object(body);
        decimal? quantity = null, price = null;
        if (json is not null)
        {
            validation.OnlyFields(json, "quantityKwh", "priceExpectationEurPerKwh");
            if (validation.Required(json, "quantityKwh"))
            {
                quantity = validation.Quantity(validation.Number(json, "quantityKwh", "INVALID_QUANTITY"), "/quantityKwh");
            }

            price = validation.Price(validation.Number(json, "priceExpectationEurPerKwh", "INVALID_PRICE"), "/priceExpectationEurPerKwh");
        }

        validation.ThrowIfAny();
        var position = FindPosition(caller, positionId!.Value, trace);
        if (price is not null && position.Type == PositionType.DEMAND)
        {
            // Depends on the stored type, so it can only be checked here; the position stays unchanged.
            throw new ApiError(400, "VALIDATION_FAILED", "At least one field is invalid.",
                [new ErrorDetailDto("/priceExpectationEurPerKwh", "VALIDATION_FAILED", "priceExpectationEurPerKwh is only allowed for an OFFER.")]);
        }

        EnsureMarketAcceptsChanges(_markets[position.DeliveryDate]);
        EnsureOpen(position);
        position.QuantityKwh = quantity!.Value;
        position.PriceExpectationEurPerKwh = price; // missing price: none afterwards
        position.UpdatedAt = Now;
        return position.ToContract();
    }

    public PositionDto CancelPosition(Caller caller, string id, RequestTrace trace)
    {
        Require(caller, Role.ENERGY_COMMUNITY);
        var position = FindPosition(caller, id, trace);
        if (position.Status == PositionStatus.CANCELLED)
        {
            return position.ToContract(); // idempotent: 200 without change
        }

        EnsureMarketAcceptsChanges(_markets[position.DeliveryDate]);
        EnsureOpen(position);
        position.Status = PositionStatus.CANCELLED;
        position.UpdatedAt = Now;
        return position.ToContract();
    }

    private Position FindPosition(Caller caller, string id, RequestTrace trace)
    {
        var validation = new Validation();
        var positionId = validation.Id(id, "path:id");
        validation.ThrowIfAny();
        return FindPosition(caller, positionId!.Value, trace);
    }

    private Position FindPosition(Caller caller, Guid id, RequestTrace trace)
    {
        if (!_positions.TryGetValue(id, out var position))
        {
            throw ApiError.PositionNotFound();
        }

        trace.TargetCommunity = position.EnergyCommunityId;
        if (caller.Role == Role.ENERGY_COMMUNITY && caller.Community!.Id != position.EnergyCommunityId)
        {
            throw ApiError.Forbidden();
        }

        return position;
    }

    private void EnsureMarketAcceptsChanges(Market market)
    {
        if (market.Status != MarketStatus.OPEN || Now >= market.ClosesAt)
        {
            throw ApiError.MarketClosed();
        }
    }

    private static void EnsureOpen(Position position)
    {
        if (position.Status != PositionStatus.OPEN)
        {
            throw new ApiError(409, "POSITION_NOT_MODIFIABLE", "The position is no longer OPEN and can no longer be changed.");
        }
    }

    private static void ValidateInterval(Market market, DateTimeOffset? intervalStart, string field)
    {
        var validation = new Validation();
        if (market.Resolution == Resolution.DAY && intervalStart is not null)
        {
            validation.Add(field, "INVALID_INTERVAL", "intervalStart is not allowed in a DAY market.");
        }
        else if (market.Resolution == Resolution.QUARTER_HOUR)
        {
            var (from, to) = DayRange(market.DeliveryDate);
            if (intervalStart is not { } start || start < from || start >= to)
            {
                validation.Add(field, "INVALID_INTERVAL", "intervalStart is missing or not a quarter hour of the delivery day.");
            }
        }

        validation.ThrowIfAny();
    }

    // ---------------------------------------------------------------- markets and results

    public List<MarketDto> ListMarkets(Caller caller, IQueryCollection query)
    {
        Require(caller, Role.ADMIN, Role.ENERGY_COMMUNITY);
        var validation = new Validation();
        var status = validation.Enum<MarketStatus>(Query(query, "status"), "query:status", "VALIDATION_FAILED");
        validation.ThrowIfAny();
        return _markets.Values.Where(m => status is null || m.Status == status).Select(m => m.ToContract()).ToList();
    }

    public MarketDto GetMarket(Caller caller, string deliveryDate)
    {
        Require(caller, Role.ADMIN, Role.ENERGY_COMMUNITY);
        return FindMarket(deliveryDate).ToContract();
    }

    /// <summary>
    /// OPEN → CLOSED (OPEN positions become CLOSED, or REJECTED for a community that is not ACTIVE),
    /// then settlement: SETTLED (everything stored at once) → 200, or FAILED (nothing stored) → 202.
    /// CLOSED/SETTLED: nothing is computed again. FAILED: a new attempt.
    /// </summary>
    public (int Status, MarketDto Market) CloseMarket(Caller caller, string deliveryDate)
    {
        Require(caller, Role.ADMIN);
        var market = FindMarket(deliveryDate);
        switch (market.Status)
        {
            case MarketStatus.SETTLED:
                return (200, market.ToContract());
            case MarketStatus.CLOSED:
                return (202, market.ToContract());
            case MarketStatus.OPEN:
                market.Status = MarketStatus.CLOSED;
                market.ClosedAt = Now;
                foreach (var position in _positions.Values.Where(p => p.DeliveryDate == market.DeliveryDate && p.Status == PositionStatus.OPEN))
                {
                    var active = _communities.TryGetValue(position.EnergyCommunityId, out var community) && community.Status == CommunityStatus.ACTIVE;
                    position.Status = active ? PositionStatus.CLOSED : PositionStatus.REJECTED;
                    position.RejectionReason = active ? null : "ENERGY_COMMUNITY_NOT_ACTIVE";
                    position.UpdatedAt = Now;
                }

                break;
            case MarketStatus.FAILED:
                market.Status = MarketStatus.CLOSED;
                market.FailureReason = null;
                break;
        }

        var closedView = market.ToContract();
        market.SettlementAttempts++;
        if (market.SettlementAttempts == 1 && _options.FailFirstSettlementOf.Contains(market.DeliveryDate))
        {
            market.Status = MarketStatus.FAILED;
            market.FailureReason = "Simulated settlement failure (Simulator:FailFirstSettlementOf).";
            _logger.LogWarning("Settlement of {DeliveryDate} failed: {Reason}", market.DeliveryDate, market.FailureReason);
            return (202, closedView);
        }

        var positions = _positions.Values.Where(p => p.DeliveryDate == market.DeliveryDate && p.Status == PositionStatus.CLOSED).ToList();
        var outcome = Settlement.Settle(market, positions, _options.Reserve.CapacityKwh, Now, Guid.NewGuid);

        // Atomic: allocations, trades, result and position status change together.
        market.Allocations = [.. outcome.Allocations];
        market.Trades = [.. outcome.Trades];
        market.Result = outcome.Result;
        market.SettledAt = outcome.Result.SettledAt;
        market.Status = MarketStatus.SETTLED;
        foreach (var position in positions)
        {
            position.Status = PositionStatus.PROCESSED;
            position.UpdatedAt = Now;
        }

        _logger.LogInformation("Market {DeliveryDate} settled: purchased {Purchased} kWh, sold {Sold} kWh, margin {Margin} EUR",
            market.DeliveryDate, outcome.Result.TotalPurchasedKwh, outcome.Result.TotalSoldKwh, outcome.Result.MarginEur);
        return (200, market.ToContract());
    }

    public MarketResultDto GetResult(Caller caller, string deliveryDate)
    {
        Require(caller, Role.ADMIN);
        var market = FindMarket(deliveryDate);
        return market.Status == MarketStatus.SETTLED ? market.Result! : throw ApiError.MarketNotSettled();
    }

    public List<AllocationDto> ListAllocations(Caller caller, string deliveryDate, IQueryCollection query, RequestTrace trace)
    {
        Require(caller, Role.ADMIN, Role.ENERGY_COMMUNITY);
        var validation = new Validation();
        var date = validation.Date(deliveryDate, "path:deliveryDate");
        var communityId = validation.Id(Query(query, "energyCommunityId"), "query:energyCommunityId");
        var intervalStart = validation.Interval(Query(query, "intervalStart"), "query:intervalStart");
        validation.ThrowIfAny();
        var market = _markets.TryGetValue(date!.Value, out var m) ? m : throw ApiError.MarketNotFound();
        var owner = OwnFilter(caller, communityId, trace);
        return market.Status != MarketStatus.SETTLED
            ? throw ApiError.MarketNotSettled()
            : market.Allocations
                .Where(a => owner is null || a.EnergyCommunityId == owner)
                .Where(a => intervalStart is null || a.IntervalStart == intervalStart)
                .ToList();
    }

    public List<TradeDto> ListTrades(Caller caller, string deliveryDate, IQueryCollection query, RequestTrace trace)
    {
        Require(caller, Role.ADMIN, Role.ENERGY_COMMUNITY);
        var validation = new Validation();
        var date = validation.Date(deliveryDate, "path:deliveryDate");
        var communityId = validation.Id(Query(query, "energyCommunityId"), "query:energyCommunityId");
        var direction = validation.Enum<TradeDirection>(Query(query, "direction"), "query:direction", "VALIDATION_FAILED");
        var intervalStart = validation.Interval(Query(query, "intervalStart"), "query:intervalStart");
        var positionId = validation.Id(Query(query, "positionId"), "query:positionId");
        validation.ThrowIfAny();
        var market = _markets.TryGetValue(date!.Value, out var m) ? m : throw ApiError.MarketNotFound();
        var owner = OwnFilter(caller, communityId, trace);
        return market.Status != MarketStatus.SETTLED
            ? throw ApiError.MarketNotSettled()
            : market.Trades
                .Where(t => owner is null || t.EnergyCommunityId == owner)
                .Where(t => direction is null || t.Direction == direction)
                .Where(t => intervalStart is null || t.IntervalStart == intervalStart)
                .Where(t => positionId is null || t.PositionId == positionId)
                .ToList();
    }

    private Market FindMarket(string deliveryDate)
    {
        var validation = new Validation();
        var date = validation.Date(deliveryDate, "path:deliveryDate");
        validation.ThrowIfAny();
        return _markets.TryGetValue(date!.Value, out var market) ? market : throw ApiError.MarketNotFound();
    }

    /// <summary>Communities always see only their own data; a foreign filter is 403 (contract "Mandantentrennung").</summary>
    private static Guid? OwnFilter(Caller caller, Guid? requested, RequestTrace trace)
    {
        if (requested is { } id)
        {
            trace.TargetCommunity = id;
        }

        if (caller.Role == Role.ADMIN)
        {
            return requested;
        }

        if (requested is { } other && other != caller.Community!.Id)
        {
            throw ApiError.Forbidden("energyCommunityId does not belong to the authenticated energy community.");
        }

        return caller.Community!.Id;
    }

    // ---------------------------------------------------------------- idempotency

    private sealed record StoredResponse(string Content, int Status, object Body, DateTimeOffset KeepUntil);

    private static Guid? ParseIdempotencyKey(string? header, bool required)
    {
        if (string.IsNullOrEmpty(header))
        {
            return required
                ? throw new ApiError(400, "VALIDATION_FAILED", "At least one field is invalid.",
                    [new ErrorDetailDto("header:Idempotency-Key", "VALIDATION_FAILED", "Idempotency-Key is required and must be a UUID.")])
                : null;
        }

        var validation = new Validation();
        var key = validation.Id(header, "header:Idempotency-Key");
        if (key is null)
        {
            throw new ApiError(400, "VALIDATION_FAILED", "At least one field is invalid.",
                [new ErrorDetailDto("header:Idempotency-Key", "VALIDATION_FAILED", "Idempotency-Key is required and must be a UUID.")]);
        }

        return key;
    }

    private (int Status, object Body)? Replay(string identity, Guid key, string rawBody)
    {
        if (!_idempotency.TryGetValue((identity, key), out var stored) || stored.KeepUntil < Now)
        {
            return null;
        }

        if (stored.Content != Canonical(rawBody))
        {
            throw new ApiError(409, "IDEMPOTENCY_KEY_REUSED", "The Idempotency-Key was already used with a different request.");
        }

        return stored.Body is ApiError error ? throw error : (stored.Status, stored.Body);
    }

    private void Remember(string identity, Guid? key, string rawBody, int status, object body, TimeSpan? keepFor)
    {
        if (key is { } k)
        {
            // Positions: kept at least until the delivery day is settled; here: for the simulator's lifetime.
            var keepUntil = keepFor is { } span ? Now + span : DateTimeOffset.MaxValue;
            _idempotency[(identity, k)] = new StoredResponse(Canonical(rawBody), status, body, keepUntil);
        }
    }

    /// <summary>"Same content" = equal after JSON parsing: field order, spaces and 120 vs 120.0 do not matter.</summary>
    public static string Canonical(string rawBody)
    {
        JsonNode? node;
        try
        {
            node = JsonNode.Parse(rawBody.Length == 0 ? "null" : rawBody);
        }
        catch (JsonException)
        {
            return "invalid:" + rawBody;
        }

        return Write(node);

        static string Write(JsonNode? n) => n switch
        {
            null => "null",
            JsonObject o => "{" + string.Join(",", o.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => JsonSerializer.Serialize(p.Key) + ":" + Write(p.Value))) + "}",
            JsonArray a => "[" + string.Join(",", a.Select(Write)) + "]",
            JsonValue v when v.GetValueKind() == JsonValueKind.Number && v.TryGetValue<decimal>(out var d) => Decimals.Normalize(d).ToString(System.Globalization.CultureInfo.InvariantCulture),
            _ => n.ToJsonString(),
        };
    }

    // ---------------------------------------------------------------- markets at start

    private void SeedMarkets(DateTimeOffset now)
    {
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, Vienna).DateTime);
        var prices = _options.Prices;
        for (var offset = -_options.Markets.DaysBack; offset <= _options.Markets.DaysAhead; offset++)
        {
            var day = today.AddDays(offset);
            var regular = LocalToUtc(day.AddDays(-1), _options.Markets.ClosesAtLocalTime);
            _markets[day] = new Market
            {
                DeliveryDate = day,
                Resolution = _options.Markets.QuarterHourDates.Contains(day) ? Resolution.QUARTER_HOUR : Resolution.DAY,
                Status = MarketStatus.OPEN,
                Prices = new PriceIndicationDto(day, Decimals.Normalize(prices.BuyEurPerKwh), Decimals.Normalize(prices.SellEurPerKwh), Decimals.Normalize(prices.ReserveEurPerKwh)),
                // Historical market runs: closesAt after the delivery day (contract "Statusübergänge").
                ClosesAt = regular > now ? regular : now + _options.Markets.LateMarketWindow,
            };
        }
    }

    public static (DateTimeOffset From, DateTimeOffset To) DayRange(DateOnly day) =>
        (LocalToUtc(day, TimeOnly.MinValue), LocalToUtc(day.AddDays(1), TimeOnly.MinValue));

    private static DateTimeOffset LocalToUtc(DateOnly day, TimeOnly time)
    {
        var local = day.ToDateTime(time, DateTimeKind.Unspecified);
        return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(local, Vienna), TimeSpan.Zero);
    }

    private static string? Query(IQueryCollection query, string name) =>
        query.TryGetValue(name, out var values) ? values.ToString() : null;
}

/// <summary>Per request: data for the access log of 401/403 answers.</summary>
public sealed class RequestTrace
{
    public string? Identity { get; set; }
    public Guid? TargetCommunity { get; set; }
}

/// <summary>Hashing of API keys (SHA-256, they are long random values) and passwords (PBKDF2).</summary>
public static class Secrets
{
    public static string NewSecret() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static string HashApiKey(string apiKey) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(apiKey)));

    public static string HashPassword(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, 100_000, HashAlgorithmName.SHA256, 32);
        return $"{Convert.ToBase64String(salt)}.{Convert.ToBase64String(hash)}";
    }

    public static bool VerifyPassword(string password, string stored)
    {
        var parts = stored.Split('.');
        var salt = Convert.FromBase64String(parts[0]);
        var expected = Convert.FromBase64String(parts[1]);
        var actual = Rfc2898DeriveBytes.Pbkdf2(password, salt, 100_000, HashAlgorithmName.SHA256, 32);
        return CryptographicOperations.FixedTimeEquals(expected, actual);
    }
}

/// <summary>Rate limit per client on the public endpoints and a lockout after failed logins (429 + Retry-After).</summary>
public sealed class RateLimiter(SimulatorOptions.RateLimitOptions options, TimeProvider clock)
{
    private readonly ConcurrentDictionary<string, (DateTimeOffset WindowStart, int Count)> _windows = new();
    private readonly ConcurrentDictionary<string, (int Failures, DateTimeOffset? LockedUntil)> _logins = new(StringComparer.OrdinalIgnoreCase);

    public void Hit(string client)
    {
        var now = clock.GetUtcNow();
        var window = _windows.AddOrUpdate(client, _ => (now, 1), (_, w) => now - w.WindowStart >= options.Window ? (now, 1) : (w.WindowStart, w.Count + 1));
        if (window.Count > options.PermitLimit)
        {
            throw ApiError.RateLimited(window.WindowStart + options.Window - now);
        }
    }

    public void EnsureNotLockedOut(string email)
    {
        var now = clock.GetUtcNow();
        if (_logins.TryGetValue(email, out var state) && state.LockedUntil is { } until && until > now)
        {
            throw ApiError.RateLimited(until - now);
        }
    }

    public void Failed(string email) =>
        _logins.AddOrUpdate(email, _ => (1, null), (_, s) =>
            s.Failures + 1 >= options.MaxFailedLogins ? (0, clock.GetUtcNow() + options.Lockout) : (s.Failures + 1, s.LockedUntil));

    public void Succeeded(string email) => _logins.TryRemove(email, out _);
}
