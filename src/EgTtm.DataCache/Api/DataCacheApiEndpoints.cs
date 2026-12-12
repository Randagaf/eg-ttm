using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using EgDashboard.Core;
using EgDashboard.OctoMesh;
using EgTtm.DataCache.Data;
using EgTtm.DataCache.Contracts;
using Microsoft.Extensions.Options;

namespace EgTtm.DataCache.Api;

/// <summary>
/// Section <c>InternalApi</c>: one key per calling service (<c>InternalApi:Callers:trader</c> = key).
/// Keys are secrets (Kubernetes Secret, user-secrets), never in a repo file. Without callers every
/// request is rejected (deny by default).
/// </summary>
public sealed class InternalApiOptions : IValidatableObject
{
    public const string SectionName = "InternalApi";
    public const int MinimumKeyLength = 24;

    public Dictionary<string, string> Callers { get; set; } = new(StringComparer.Ordinal);

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        foreach (var (name, key) in Callers)
        {
            if (name is not (DataCacheApi.Callers.Dashboard or DataCacheApi.Callers.Trader))
            {
                yield return new ValidationResult($"InternalApi:Callers:{name} is not a known caller (dashboard, trader).");
            }
            else if (string.IsNullOrEmpty(key) || key.Length < MinimumKeyLength)
            {
                yield return new ValidationResult($"InternalApi:Callers:{name} needs a key of at least {MinimumKeyLength} characters.");
            }
        }

        if (Callers.Values.Where(k => !string.IsNullOrEmpty(k)).GroupBy(k => k, StringComparer.Ordinal).Any(g => g.Count() > 1))
        {
            yield return new ValidationResult("InternalApi: every caller needs its own key.");
        }
    }
}

/// <summary>
/// The data cache's internal API v1 (docu/data-contract.md § 5), hosted by today's web app until the
/// data cache becomes its own service. Authentication: <c>X-Api-Key</c> per calling service, or an
/// OctoMesh access token (<c>Authorization: Bearer</c>) for the token callers (<see cref="OctoMeshTokens"/>,
/// AIT); each endpoint lists its allowed callers. A missing or unknown key or token is 401, a known
/// caller on a forbidden endpoint 403; both are logged with request ID, caller, reason, endpoint and
/// remote address, never the key or token (mandatory security test "foreign access is rejected and
/// logged"). The OIDC login of the dashboard does not apply here.
/// </summary>
public static class DataCacheApiEndpoints
{
    private const string CallerItem = "internal-api-caller";
    private const string RequestIdItem = "internal-api-request-id";

    public static IServiceCollection AddDataCacheApi(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<InternalApiOptions>()
            .Bind(configuration.GetSection(InternalApiOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddOctoMeshTokens(configuration);
        return services;
    }

    public static WebApplication MapDataCacheApi(this WebApplication app)
    {
        var api = app.MapGroup(DataCacheApi.BasePath)
            .AllowAnonymous() // no OIDC login: callers are services with their own key
            .DisableAntiforgery();
        api.AddEndpointFilter(Authenticate);

        api.MapGet("/community/daily-balances", DailyBalances).WithMetadata(Allow(DataCacheApi.Callers.Dashboard, DataCacheApi.Callers.Trader));
        api.MapGet("/community/day-profile", DayProfile).WithMetadata(Allow(DataCacheApi.Callers.Dashboard, DataCacheApi.Callers.Trader));
        api.MapGet("/community/quality", Quality).WithMetadata(Allow(DataCacheApi.Callers.Dashboard));
        api.MapGet("/metering-points", MeteringPoints).WithMetadata(Allow(DataCacheApi.Callers.Dashboard));
        api.MapGet("/metering-points/{rtId}/values", MeteringPointValues).WithMetadata(Allow(DataCacheApi.Callers.Dashboard));
        api.MapGet("/status", Status).WithMetadata(Allow(DataCacheApi.Callers.Dashboard));
        api.MapPost("/cache/clear", ClearCache).WithMetadata(Allow(DataCacheApi.Callers.Dashboard));

        // The interface for AIT: same authentication, its own path (the only one behind the AIT
        // Ingress) and only the caller "ait". Community totals only, never per-meter data.
        var ait = app.MapGroup(DataCacheApi.AitBasePath)
            .AllowAnonymous()
            .DisableAntiforgery();
        ait.AddEndpointFilter(Authenticate);
        ait.MapGet("/community/profile", AitProfile).WithMetadata(Allow(DataCacheApi.Callers.Ait));
        return app;
    }

    /// <summary>The registers AIT gets: measured consumption and production and the allocation (its <c>netKwh</c> needs P.01T and G.03).</summary>
    private static readonly IReadOnlyList<string> AitRegisters =
    [
        ObisCodes.ConsumptionMeasured, ObisCodes.ProductionMeasured, ObisCodes.Covered, ObisCodes.ProductionContributed, ObisCodes.Surplus,
    ];

    /// <summary>Callers allowed on an endpoint.</summary>
    public sealed record AllowedCallers(IReadOnlySet<string> Names);

    private static AllowedCallers Allow(params string[] callers) => new(callers.ToHashSet(StringComparer.Ordinal));

    // ---------------------------------------------------------------- authentication

    private static async ValueTask<object?> Authenticate(EndpointFilterInvocationContext invocation, EndpointFilterDelegate next)
    {
        var context = invocation.HttpContext;
        var requestId = RequestId(context);
        context.Items[RequestIdItem] = requestId;
        context.Response.Headers[DataCacheApi.RequestIdHeader] = requestId;
        var options = context.RequestServices.GetRequiredService<IOptions<InternalApiOptions>>().Value;
        var logger = context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("EgTtm.DataCache.Access");

        var key = context.Request.Headers[DataCacheApi.ApiKeyHeader].ToString();
        var sentToken = context.Request.Headers.Authorization.Count > 0;
        string? caller;
        string reason;
        if (key.Length > 0 && sentToken)
        {
            (caller, reason) = (null, "both an API key and an Authorization header");
        }
        else if (sentToken)
        {
            context.Response.Headers.WWWAuthenticate = "Bearer";
            var tokens = context.RequestServices.GetRequiredService<IOptions<OctoMeshTokenOptions>>().Value;
            var outcome = await OctoMeshTokens.AuthenticateAsync(context, tokens);
            if (outcome.Unavailable)
            {
                logger.LogError("Internal API token check impossible, request {RequestId} endpoint {Method} {Path}: {Reason}",
                    requestId, context.Request.Method, context.Request.Path.Value, outcome.Reason);
                return Error(503, DataCacheApi.Errors.UpstreamError, "The token cannot be checked right now.", requestId, "Identity");
            }

            (caller, reason) = (outcome.Caller, outcome.Reason);
        }
        else
        {
            caller = key.Length == 0 ? null : options.Callers.FirstOrDefault(c => KeyEquals(c.Value, key)).Key;
            reason = key.Length == 0 ? "no API key or token" : "API key";
        }

        if (caller is null)
        {
            Denied(logger, 401, requestId, "(unknown)", reason, context);
            return Error(401, DataCacheApi.Errors.Unauthorized, "API key or token is missing or not accepted.", requestId);
        }

        var allowed = context.GetEndpoint()?.Metadata.GetMetadata<AllowedCallers>();
        if (allowed is null || !allowed.Names.Contains(caller))
        {
            Denied(logger, 403, requestId, caller, reason, context);
            return Error(403, DataCacheApi.Errors.Forbidden, $"Caller {caller} may not use this endpoint.", requestId);
        }

        context.Items[CallerItem] = caller;
        return await next(invocation);
    }

    private static bool KeyEquals(string configured, string sent) =>
        !string.IsNullOrEmpty(configured)
        && CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(configured)), SHA256.HashData(Encoding.UTF8.GetBytes(sent)));

    private static void Denied(ILogger logger, int status, string requestId, string caller, string reason, HttpContext context) =>
        logger.LogWarning(
            "Internal API access denied {Status} request {RequestId} caller {Caller} ({Reason}) endpoint {Method} {Path} remote {Remote}",
            status, requestId, caller, reason, context.Request.Method, context.Request.Path.Value, context.Connection.RemoteIpAddress?.ToString() ?? "(unknown)");

    private static string RequestId(HttpContext context)
    {
        if (context.Items[RequestIdItem] is string known)
        {
            return known;
        }

        var sent = context.Request.Headers[DataCacheApi.RequestIdHeader].ToString();
        return sent.Length is >= 1 and <= 128 ? sent : Guid.NewGuid().ToString("D");
    }

    private static IResult Error(int status, string code, string message, string requestId, string? upstreamKind = null) =>
        Results.Json(new ApiErrorDto(code, message, requestId, upstreamKind), statusCode: status);

    // ---------------------------------------------------------------- endpoints

    private static async Task<IResult> DailyBalances(HttpContext context, EnergyDataService data, string? from, string? to, CancellationToken ct)
    {
        if (ParseRange(from, to, context) is not { } range)
        {
            return Invalid(context, "from and to must be days in the format YYYY-MM-DD.");
        }

        try
        {
            var days = await data.GetDailyBalancesAsync(range.First, range.Last, ct);
            return Results.Json(Range(range, data, days, b => ToDto(b, data.IsFrozen(b.Day))));
        }
        catch (ArgumentException ex)
        {
            return Invalid(context, ex.Message);
        }
        catch (OctoMeshException ex)
        {
            return Upstream(context, ex);
        }
    }

    private static async Task<IResult> Quality(HttpContext context, EnergyDataService data, string? from, string? to, CancellationToken ct)
    {
        if (ParseRange(from, to, context) is not { } range)
        {
            return Invalid(context, "from and to must be days in the format YYYY-MM-DD.");
        }

        try
        {
            var days = await data.GetDayQualitiesAsync(range.First, range.Last, ct);
            return Results.Json(Range(range, data, days, ToDto));
        }
        catch (ArgumentException ex)
        {
            return Invalid(context, ex.Message);
        }
        catch (OctoMeshException ex)
        {
            return Upstream(context, ex);
        }
    }

    private static async Task<IResult> DayProfile(HttpContext context, EnergyDataService data, string? date, CancellationToken ct)
    {
        if (ParseDay(date) is not { } day)
        {
            return Invalid(context, "date must be a day in the format YYYY-MM-DD.");
        }

        try
        {
            var profile = await data.GetDayProfileAsync(day, ct);
            return Results.Json(new DayProfileDto(day, data.Calendar.TimeZone.Id, data.IsFrozen(day), Source(profile),
                profile.Value.Slots.Select(s => new ProfileSlotDto(s.StartUtc, s.KwhByRegister)).ToList()));
        }
        catch (OctoMeshException ex)
        {
            return Upstream(context, ex);
        }
    }

    private static async Task<IResult> MeteringPoints(HttpContext context, EnergyDataService data, CancellationToken ct)
    {
        try
        {
            var points = await data.GetMeteringPointsAsync(ct);
            return Results.Json(points.Value.Select(ToDto).ToList());
        }
        catch (OctoMeshException ex)
        {
            return Upstream(context, ex);
        }
    }

    private static async Task<IResult> MeteringPointValues(HttpContext context, EnergyDataService data, string rtId, string? date, CancellationToken ct)
    {
        if (ParseDay(date) is not { } day)
        {
            return Invalid(context, "date must be a day in the format YYYY-MM-DD.");
        }

        try
        {
            var result = await data.GetMeteringPointDayAsync(rtId, day, ct);
            if (result is null)
            {
                return Error(404, DataCacheApi.Errors.NotFound, "Unknown metering point.", RequestId(context));
            }

            var d = result.Value;
            return Results.Json(new MeteringPointDayDto(ToDto(d.Point), d.Day, d.Slots, Source(result),
                d.Registers.Select(r => new RegisterSeriesDto(
                    r.ObisCode,
                    r.TotalKwh,
                    r.Values.Select(v => new MeterValueDto(v.StartUtc, v.Kwh, v.Quality.ToString())).ToList(),
                    r.Gaps.Select(g => new GapDto(g.StartUtc, g.EndUtc, g.Slots)).ToList())).ToList()));
        }
        catch (OctoMeshException ex)
        {
            return Upstream(context, ex);
        }
    }

    private static async Task<IResult> Status(EnergyDataService data, OctoMeshStatus octoMesh, IOptions<OctoMeshOptions> octoOptions, IOptions<DataOptions> dataOptions, CancellationToken ct)
    {
        var o = octoOptions.Value;
        var stats = await data.GetCacheStatisticsAsync(ct);
        return Results.Json(new DataCacheStatusDto(
            octoMesh.Reachable,
            Call(octoMesh.LastSuccess),
            Call(octoMesh.LastFailure),
            o.Tenant,
            o.ClientId,
            o.GraphQlUrl.ToString(),
            o.TokenUrl.ToString(),
            new CacheStatisticsDto(stats.Enabled, stats.Path, stats.Entries, stats.PayloadBytes, stats.Oldest, stats.Newest),
            dataOptions.Value.CutOff.ToString("HH:mm", CultureInfo.InvariantCulture),
            data.Calendar.TimeZone.Id,
            data.LatestFrozenDay));
    }

    private static async Task<IResult> ClearCache(EnergyDataService data, ILoggerFactory loggers, HttpContext context, CancellationToken ct)
    {
        var removed = await data.ClearCacheAsync(ct);
        loggers.CreateLogger("EgTtm.DataCache.Access").LogInformation("Cache cleared by {Caller} (request {RequestId}): {Removed} entries",
            context.Items[CallerItem], RequestId(context), removed);
        return Results.Json(new CacheClearedDto(removed));
    }

    /// <summary>
    /// The community's 15-minute values for AIT (decision #45). A day that cannot be read gets a fixed
    /// error text, never the OctoMesh message (internal details stay inside). Every answered request
    /// leaves one access log line (T40: what AIT read and when).
    /// </summary>
    private static async Task<IResult> AitProfile(HttpContext context, EnergyDataService data, IOptions<OctoMeshOptions> octoOptions, ILoggerFactory loggers, string? from, string? to, CancellationToken ct)
    {
        if (ParseRange(from, to, context) is not { } range)
        {
            return Invalid(context, "from and to must be days in the format YYYY-MM-DD.");
        }

        var days = range.Last.DayNumber - range.First.DayNumber + 1;
        if (days < 1 || days > DataCacheApi.AitMaxProfileDays)
        {
            return Invalid(context, $"from must not be after to, and the period has at most {DataCacheApi.AitMaxProfileDays} days.");
        }

        var profiles = await data.GetDayProfilesAsync(range.First, range.Last, ct);
        var zone = data.Calendar.TimeZone;
        var result = profiles.Select(d => d.Data is not { } profile
            ? new AitProfileDayDto(d.Day, data.IsFrozen(d.Day), data.Calendar.Day(d.Day).Slots, null, null, "The data of this day cannot be read right now.")
            : new AitProfileDayDto(
                d.Day,
                data.IsFrozen(d.Day),
                profile.Value.Slots.Count,
                AitRegisters.ToDictionary(r => r, r => profile.Value.Slots.Count(s => s.KwhByRegister.ContainsKey(r))),
                profile.Value.Slots.Select(s => new AitIntervalDto(
                    TimeZoneInfo.ConvertTime(s.StartUtc, zone),
                    TimeZoneInfo.ConvertTime(s.StartUtc + UtcRange.SlotLength, zone),
                    AitRegisters.ToDictionary(r => r, r => s.KwhByRegister.TryGetValue(r, out var kwh) ? kwh : (decimal?)null))).ToList(),
                null)).ToList();

        loggers.CreateLogger("EgTtm.DataCache.Access").LogInformation(
            "AIT read {Path} {From}..{To} request {RequestId} caller {Caller}: {Days} days, {Failed} not readable",
            context.Request.Path.Value, range.First.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), range.Last.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), RequestId(context), context.Items[CallerItem], result.Count, result.Count(d => d.Error is not null));

        return Results.Json(new AitProfileDto(octoOptions.Value.Tenant, range.First, range.Last, zone.Id, "kWh", (int)UtcRange.SlotLength.TotalMinutes, AitRegisters, result));
    }

    private static OctoMeshCallDto? Call(OctoMeshCallInfo? call) =>
        call is null ? null : new OctoMeshCallDto(call.At, call.Operation, call.ErrorKind?.ToString(), call.Message);

    // ---------------------------------------------------------------- mapping

    private static DayRangeDto<TDto> Range<T, TDto>((DateOnly First, DateOnly Last) range, EnergyDataService data, IReadOnlyList<DayResult<T>> days, Func<T, TDto> map) =>
        new(range.First, range.Last, data.Calendar.TimeZone.Id,
            days.Select(d => new DayResultDto<TDto>(d.Day, d.Data is { } v ? map(v.Value) : default, d.Data is { } s ? Source(s) : null, d.Error)).ToList());

    private static DailyBalanceDto ToDto(DailyBalance b, bool frozen)
    {
        var check = AllocationConsistency.Check(b);
        return new DailyBalanceDto(
            b.Day, b.Slots, frozen, b.IsAllocated, b.Consumption, b.Production, b.Covered, b.Contributed, b.Surplus, b.Shortfall, b.Net,
            b.IsAllocated ? b.CoverageRatio : null, b.IsAllocated ? b.SurplusRatio : null,
            new AllocationCheckDto(check.Checked, check.IsConsistent, check.DifferenceKwh, check.ToleranceKwh),
            b.Registers.Values.OrderBy(r => r.ObisCode, StringComparer.Ordinal).Select(r => new RegisterTotalDto(r.ObisCode, r.Kwh, r.ValueCount)).ToList());
    }

    private static DayQualityDto ToDto(DayQuality q) =>
        new(q.Day, q.Slots, q.Level.ToString(), q.Expected, q.Received, q.Missing,
            q.Registers.Select(r => new RegisterQualityDto(r.ObisCode, r.Expected, r.Received, r.Missing,
                r.ReceivedByQuality.ToDictionary(kv => kv.Key.ToString(), kv => kv.Value))).ToList());

    private static MeteringPointDto ToDto(MeteringPoint p) =>
        new(p.RtId, p.Number, p.Name, p.Kind.ToString(), p.FacilityName, p.CustomerNumber, p.ProductionType, p.CapacityKwp,
            p.YearlyConsumptionKwh, p.PartitionFactorPercent, p.State, p.DataSource, p.IsActive, p.Anchors.Select(a => a.ObisCode).ToList());

    private static SourceDto Source<T>(Sourced<T> sourced) => new(sourced.Origin.ToString(), sourced.RetrievedAt);

    private static DateOnly? ParseDay(string? text) =>
        DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? day : null;

    private static (DateOnly First, DateOnly Last)? ParseRange(string? from, string? to, HttpContext _) =>
        ParseDay(from) is { } first && ParseDay(to) is { } last ? (first, last) : null;

    private static IResult Invalid(HttpContext context, string message) =>
        Error(400, DataCacheApi.Errors.ValidationFailed, message, RequestId(context));

    private static IResult Upstream(HttpContext context, OctoMeshException ex) =>
        Error(502, DataCacheApi.Errors.UpstreamError, ex.Message, RequestId(context), ex.Kind.ToString());
}
