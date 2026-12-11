using System.ComponentModel.DataAnnotations;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace EgTtm.Trader;

/// <summary>
/// Section <c>Ait</c>: the AIT forecast service (contract v1.0, <c>Infos/openapi-v1.0.yaml</c>), used when
/// <c>Trader:Forecast</c> is <c>Ait</c>. The API key is bound to our community and is a secret
/// (Kubernetes Secret <c>eg-ttm-trader</c>, user-secrets), never in a repo file.
/// </summary>
public sealed class AitForecastOptions
{
    public const string SectionName = "Ait";
    public const string FallbackSimulated = "Simulated";
    public const string FallbackNone = "None";

    public Uri? BaseUrl { get; set; }

    /// <summary>Secret: sent as <c>Authorization: Bearer</c>.</summary>
    public string? ApiKey { get; set; }

    /// <summary>Our community as AIT knows it (the API key is bound to it).</summary>
    public string CommunityId { get; set; } = "eg-ttm";

    public TimeSpan RequestTimeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Wait between two status requests while the job is <c>PENDING</c>.</summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>How long one run waits for a <c>PENDING</c> job; afterwards the next run asks again.</summary>
    public TimeSpan PollTimeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary><c>Simulated</c>: use the simulated forecast while AIT has none (marked as fallback); <c>None</c>: no forecast, no position.</summary>
    public string Fallback { get; set; } = FallbackSimulated;

    /// <summary>Consumption or production above this per day is not plausible for our community: the result is refused.</summary>
    public decimal PlausibleMaxKwh { get; set; } = 100_000m;
}

/// <summary>Checks <see cref="AitForecastOptions"/> only when the trader uses AIT.</summary>
public sealed class AitForecastOptionsValidation(IOptions<TraderOptions> trader) : IValidateOptions<AitForecastOptions>
{
    public ValidateOptionsResult Validate(string? name, AitForecastOptions options)
    {
        if (!string.Equals(trader.Value.Forecast, TraderOptions.ForecastAit, StringComparison.Ordinal))
        {
            return ValidateOptionsResult.Skip;
        }

        var errors = new List<string>();
        if (options.BaseUrl is not { IsAbsoluteUri: true } url
            || !(url.Scheme == Uri.UriSchemeHttps || (url.Scheme == Uri.UriSchemeHttp && url.IsLoopback)))
        {
            errors.Add("Ait:BaseUrl must be an https URL (http only on loopback).");
        }

        if (string.IsNullOrWhiteSpace(options.ApiKey))
        {
            errors.Add("Ait:ApiKey is required (secret: our community's key from AIT).");
        }

        if (string.IsNullOrWhiteSpace(options.CommunityId))
        {
            errors.Add("Ait:CommunityId is required.");
        }

        if (options.RequestTimeout <= TimeSpan.Zero || options.RequestTimeout > TimeSpan.FromMinutes(5))
        {
            errors.Add("Ait:RequestTimeout must be between 0 and 5 minutes.");
        }

        if (options.PollInterval <= TimeSpan.Zero || options.PollTimeout < TimeSpan.Zero || options.PollTimeout > TimeSpan.FromMinutes(5))
        {
            errors.Add("Ait:PollInterval must be positive and Ait:PollTimeout between 0 and 5 minutes.");
        }

        if (options.Fallback is not (AitForecastOptions.FallbackSimulated or AitForecastOptions.FallbackNone))
        {
            errors.Add("Ait:Fallback must be Simulated or None.");
        }

        if (options.PlausibleMaxKwh <= 0)
        {
            errors.Add("Ait:PlausibleMaxKwh must be positive.");
        }

        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }
}

// ---------------------------------------------------------------- contract shapes (v1.0)

public sealed record AitForecastRequest(Guid RequestId, string CommunityId, DateOnly DeliveryDay);

public sealed record AitJob(
    Guid RequestId,
    string CommunityId,
    DateOnly DeliveryDay,
    string Status,
    DateTimeOffset ReceivedAt,
    DateTimeOffset? CompletedAt,
    AitResult? Result,
    AitProblem? Error);

public sealed record AitResult(
    decimal ConsumptionKwh,
    decimal ProductionKwh,
    decimal NetKwh,
    AitUncertainty? Uncertainty,
    AitQuality Quality,
    string ModelVersion,
    DateOnly DataUntil,
    string WeatherSource,
    bool WeatherFallback);

public sealed record AitUncertainty(decimal NetKwhLower, decimal NetKwhUpper, decimal Level);

public sealed record AitQuality(decimal? BacktestMaeNetKwh, int BacktestDays);

/// <summary>RFC 9457 problem details as AIT sends them (never input data or secrets).</summary>
public sealed record AitProblem(string? Type, string? Title, int? Status, string? Detail, string? Instance)
{
    public override string ToString() =>
        $"{Title ?? "no title"}{(Detail is null ? "" : $": {Detail}")} ({Type?.Split('/')[^1] ?? "no type"})";
}

/// <summary>One answer of AIT: the HTTP status and, depending on it, the job or the problem.</summary>
public sealed record AitAnswer(HttpStatusCode Status, AitJob? Job, AitProblem? Problem);

public sealed class AitUnreachableException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>HTTP client of the AIT forecast contract v1.0: <c>POST /v1/forecasts</c>, <c>GET /v1/forecasts/{requestId}</c>.</summary>
public sealed class AitForecastClient(HttpClient http, IOptions<AitForecastOptions> options)
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public Task<AitAnswer> CreateAsync(AitForecastRequest request, CancellationToken cancellationToken) =>
        SendAsync(HttpMethod.Post, "v1/forecasts", JsonContent.Create(request, options: Json), cancellationToken);

    public Task<AitAnswer> GetAsync(Guid requestId, CancellationToken cancellationToken) =>
        SendAsync(HttpMethod.Get, $"v1/forecasts/{requestId:D}", null, cancellationToken);

    private async Task<AitAnswer> SendAsync(HttpMethod method, string path, HttpContent? content, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, path) { Content = content };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", options.Value.ApiKey);
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.Accept.ParseAdd("application/problem+json");
        try
        {
            using var response = await http.SendAsync(request, cancellationToken);
            var text = await response.Content.ReadAsStringAsync(cancellationToken);
            var status = response.StatusCode;
            if (status is HttpStatusCode.OK && text.Length > 0)
            {
                return new AitAnswer(status, JsonSerializer.Deserialize<AitJob>(text, Json), null);
            }

            if (status is HttpStatusCode.Accepted)
            {
                // ForecastAccepted { requestId, status: PENDING, statusUrl }: the job exists, its state comes with GET.
                return new AitAnswer(status, null, null);
            }

            return new AitAnswer(status, null, TryProblem(text));
        }
        catch (HttpRequestException ex)
        {
            throw new AitUnreachableException(ex.Message, ex);
        }
        catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new AitUnreachableException("timeout", ex);
        }
        catch (JsonException ex)
        {
            throw new AitUnreachableException($"answer is not valid JSON of the contract ({ex.Message})", ex);
        }
    }

    private static AitProblem? TryProblem(string text)
    {
        try
        {
            return text.Length == 0 ? null : JsonSerializer.Deserialize<AitProblem>(text, Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>The AIT job of one delivery day as the trader stored it (requestId before sending, result once DONE).</summary>
public sealed record AitForecastRecord(DateOnly DeliveryDay, Guid RequestId, string Status, AitJob? Job, string? Reason, DateTimeOffset UpdatedAt)
{
    public const string New = "NEW";
    public const string Pending = "PENDING";
    public const string Done = "DONE";
}

/// <summary>
/// Forecast from the AIT service (decision #44). Per delivery day one <c>requestId</c>, stored before
/// the first <c>POST</c>, so every later run asks for the same job (idempotent: <c>200</c> with the job);
/// a <c>FAILED</c> or refused job gets a new <c>requestId</c> for the next run. A <c>DONE</c> result is
/// immutable: it is checked (community, day, <c>dataUntil</c> ≤ D−2, plausible totals), stored and
/// reused without asking AIT again. Every other outcome is a <see cref="ForecastUnavailableException"/>
/// with a reason that ends up in the day's status and history.
/// </summary>
public sealed partial class AitForecastSource(
    AitForecastClient client,
    TraderStore store,
    IOptions<AitForecastOptions> options,
    [FromKeyedServices(TraderClock.Key)] TimeProvider clock,
    ILogger<AitForecastSource> logger) : IForecastSource
{
    public const string SourceName = "AIT";

    public async Task<Forecast> GetAsync(DateOnly deliveryDate, CancellationToken cancellationToken)
    {
        var settings = options.Value;
        var known = store.GetAitForecast(deliveryDate);
        if (known is { Status: AitForecastRecord.Done, Job.Result: not null })
        {
            return ToForecast(known.Job);
        }

        var requestId = known?.RequestId ?? Guid.NewGuid();
        if (known is null)
        {
            Remember(deliveryDate, requestId, AitForecastRecord.New, null, "created");
        }

        var day = Iso(deliveryDate);
        AitJob? job;
        try
        {
            var created = await client.CreateAsync(new AitForecastRequest(requestId, settings.CommunityId, deliveryDate), cancellationToken);
            job = created.Status switch
            {
                HttpStatusCode.Accepted => null,
                HttpStatusCode.OK => created.Job,
                _ => throw Refused(deliveryDate, requestId, created),
            };
            if (created.Status == HttpStatusCode.Accepted)
            {
                LogCreated(logger, requestId, day);
            }

            var waited = Stopwatch.StartNew();
            while (job is null || job.Status == AitForecastRecord.Pending)
            {
                if (job is not null)
                {
                    if (waited.Elapsed >= settings.PollTimeout)
                    {
                        Remember(deliveryDate, requestId, AitForecastRecord.Pending, job, "pending");
                        throw new ForecastUnavailableException(
                            $"AIT forecast {requestId:D} is still pending after {settings.PollTimeout.TotalSeconds:0.#} s; the next run asks again.");
                    }

                    await Task.Delay(settings.PollInterval, cancellationToken);
                }

                var polled = await client.GetAsync(requestId, cancellationToken);
                job = polled.Status == HttpStatusCode.OK && polled.Job is not null
                    ? polled.Job
                    : throw Refused(deliveryDate, requestId, polled);
            }
        }
        catch (AitUnreachableException ex)
        {
            LogUnreachable(logger, day, ex.Message);
            throw new ForecastUnavailableException($"AIT forecast service not reachable: {ex.Message}.", ex);
        }

        if (job.Status != AitForecastRecord.Done)
        {
            // FAILED is final for this requestId: the next run starts a new job.
            var reason = job.Error?.ToString() ?? "no reason given";
            Remember(deliveryDate, Guid.NewGuid(), AitForecastRecord.New, null, $"job {requestId:D} {job.Status}: {reason}");
            LogFailed(logger, requestId, day, reason);
            throw new ForecastUnavailableException($"AIT forecast failed: {reason}.");
        }

        if (Implausible(job, requestId, deliveryDate, settings) is { } problem)
        {
            Remember(deliveryDate, Guid.NewGuid(), AitForecastRecord.New, null, $"job {requestId:D} refused: {problem}");
            LogRefusedResult(logger, requestId, day, problem);
            throw new ForecastUnavailableException($"AIT forecast refused: {problem}.");
        }

        Remember(deliveryDate, requestId, AitForecastRecord.Done, job, "done");
        LogDone(logger, requestId, day, job.Result!.ModelVersion, job.Result.NetKwh);
        return ToForecast(job);
    }

    /// <summary>Why a DONE result is not used, or null. Protects the position against a broken or forged answer (T21).</summary>
    public static string? Implausible(AitJob job, Guid requestId, DateOnly deliveryDate, AitForecastOptions settings)
    {
        if (job.RequestId != requestId || !string.Equals(job.CommunityId, settings.CommunityId, StringComparison.Ordinal) || job.DeliveryDay != deliveryDate)
        {
            return $"the answer is for {job.CommunityId} {Iso(job.DeliveryDay)} ({job.RequestId:D}), not ours";
        }

        if (job.Result is not { } r)
        {
            return "DONE without a result";
        }

        if (string.IsNullOrWhiteSpace(r.ModelVersion))
        {
            return "no model version";
        }

        if (r.DataUntil > deliveryDate.AddDays(-2))
        {
            return $"dataUntil {Iso(r.DataUntil)} is later than D−2";
        }

        if (r.ConsumptionKwh < 0 || r.ProductionKwh < 0 || r.ConsumptionKwh > settings.PlausibleMaxKwh || r.ProductionKwh > settings.PlausibleMaxKwh)
        {
            return $"consumption {r.ConsumptionKwh} kWh or production {r.ProductionKwh} kWh out of range";
        }

        // netKwh = contributed production (≤ production) − consumption, so it lies in [−consumption, production].
        var tolerance = Math.Max(1m, 0.01m * (r.ConsumptionKwh + r.ProductionKwh));
        if (r.NetKwh < -r.ConsumptionKwh - tolerance || r.NetKwh > r.ProductionKwh + tolerance)
        {
            return $"netKwh {r.NetKwh} is outside [−consumption, production]";
        }

        return null;
    }

    private ForecastUnavailableException Refused(DateOnly deliveryDate, Guid requestId, AitAnswer answer)
    {
        var problem = answer.Problem?.ToString() ?? "no problem details";
        var status = (int)answer.Status;
        string message;
        switch (answer.Status)
        {
            case HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden:
                LogKeyRefused(logger, status, Iso(deliveryDate), problem);
                message = $"AIT refused our API key (HTTP {status}): {problem}";
                break;
            case HttpStatusCode.Conflict:
                // Same requestId with another body (e.g. Ait:CommunityId changed): use a new one next time.
                Remember(deliveryDate, Guid.NewGuid(), AitForecastRecord.New, null, $"job {requestId:D} conflict: {problem}");
                message = $"AIT reports a requestId conflict (HTTP 409); the next run uses a new requestId";
                break;
            case HttpStatusCode.NotFound when answer.Problem?.Type?.EndsWith("/unknown-community", StringComparison.Ordinal) == true:
                message = $"AIT does not know community {options.Value.CommunityId} yet (no master data received)";
                break;
            case HttpStatusCode.NotFound:
                // GET of our own job: lost on AIT's side; a new job next time.
                Remember(deliveryDate, Guid.NewGuid(), AitForecastRecord.New, null, $"job {requestId:D} not found: {problem}");
                message = $"AIT does not know job {requestId:D} (HTTP 404); the next run starts a new one";
                break;
            case (HttpStatusCode)422:
                message = $"AIT cannot forecast {Iso(deliveryDate)} (HTTP 422): {problem}";
                break;
            case HttpStatusCode.BadRequest:
                LogBadRequest(logger, Iso(deliveryDate), problem);
                message = $"AIT refused our request as invalid (HTTP 400): {problem}";
                break;
            default:
                LogUnreachable(logger, Iso(deliveryDate), $"HTTP {status}");
                message = $"AIT forecast service answered HTTP {status}";
                break;
        }

        return new ForecastUnavailableException(message + ".");
    }

    private void Remember(DateOnly day, Guid requestId, string status, AitJob? job, string reason) =>
        store.SaveAitForecast(new AitForecastRecord(day, requestId, status, job, reason, clock.GetUtcNow()));

    private Forecast ToForecast(AitJob job)
    {
        var r = job.Result!;
        return new Forecast(job.DeliveryDay, SourceName, r.ModelVersion, r.ProductionKwh, r.ConsumptionKwh, r.DataUntil, job.CompletedAt ?? clock.GetUtcNow())
        {
            NetKwh = r.NetKwh,
            Ait = new AitForecastDetails(job.RequestId, r.Quality.BacktestMaeNetKwh, r.Quality.BacktestDays,
                r.Uncertainty?.NetKwhLower, r.Uncertainty?.NetKwhUpper, r.Uncertainty?.Level, r.WeatherSource, r.WeatherFallback),
        };
    }

    private static string Iso(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    [LoggerMessage(Level = LogLevel.Information, Message = "AIT forecast job {RequestId} created for {DeliveryDay}")]
    private static partial void LogCreated(ILogger logger, Guid requestId, string deliveryDay);

    [LoggerMessage(Level = LogLevel.Information, Message = "AIT forecast job {RequestId} for {DeliveryDay} done: model {ModelVersion}, net {NetKwh} kWh")]
    private static partial void LogDone(ILogger logger, Guid requestId, string deliveryDay, string modelVersion, decimal netKwh);

    [LoggerMessage(Level = LogLevel.Warning, Message = "AIT forecast job {RequestId} for {DeliveryDay} failed: {Reason}")]
    private static partial void LogFailed(ILogger logger, Guid requestId, string deliveryDay, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "AIT forecast job {RequestId} for {DeliveryDay} refused: {Reason}")]
    private static partial void LogRefusedResult(ILogger logger, Guid requestId, string deliveryDay, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "AIT forecast service not reachable for {DeliveryDay}: {Reason}")]
    private static partial void LogUnreachable(ILogger logger, string deliveryDay, string reason);

    [LoggerMessage(Level = LogLevel.Error, Message = "AIT refused our API key with HTTP {Status} for {DeliveryDay}: {Problem}; check Ait:ApiKey and Ait:CommunityId")]
    private static partial void LogKeyRefused(ILogger logger, int status, string deliveryDay, string problem);

    [LoggerMessage(Level = LogLevel.Error, Message = "AIT refused our forecast request for {DeliveryDay} as invalid: {Problem}")]
    private static partial void LogBadRequest(ILogger logger, string deliveryDay, string problem);
}

/// <summary>
/// AIT first; while AIT has no usable forecast, the simulated one (decision #44), marked with the
/// reason, or none when <c>Ait:Fallback</c> is <c>None</c>.
/// </summary>
public sealed partial class FallbackForecastSource(
    AitForecastSource ait,
    SimulatedForecastSource simulated,
    IOptions<AitForecastOptions> options,
    ILogger<FallbackForecastSource> logger) : IForecastSource
{
    public async Task<Forecast> GetAsync(DateOnly deliveryDate, CancellationToken cancellationToken)
    {
        try
        {
            return await ait.GetAsync(deliveryDate, cancellationToken);
        }
        catch (ForecastUnavailableException ex) when (options.Value.Fallback == AitForecastOptions.FallbackSimulated)
        {
            LogFallback(logger, deliveryDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), ex.Message);
            try
            {
                return await simulated.GetAsync(deliveryDate, cancellationToken) with { FallbackReason = ex.Message };
            }
            catch (ForecastUnavailableException fallback)
            {
                throw new ForecastUnavailableException($"{ex.Message} Fallback: {fallback.Message}", ex);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "No AIT forecast for {DeliveryDay}, using the simulated forecast: {Reason}")]
    private static partial void LogFallback(ILogger logger, string deliveryDay, string reason);
}
