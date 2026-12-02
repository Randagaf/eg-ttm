using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using EgTtm.Trader.Contracts;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace EgTtm.Trader;

/// <summary>
/// Runs the trader every <c>Trader:Interval</c>: results are fetched on every tick, the next delivery
/// day is planned from <c>Trader:RunAtLocalTime</c> (Vienna) on, again on later ticks so a changed
/// forecast still corrects the position before close. Failures are logged and retried on the next tick.
/// </summary>
public sealed class TraderScheduler(TraderService trader, IOptions<TraderOptions> options, [FromKeyedServices(TraderClock.Key)] TimeProvider clock, ILogger<TraderScheduler> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.SchedulerEnabled)
        {
            logger.LogInformation("Trader scheduler is off (Trader:SchedulerEnabled); runs only via POST /api/v1/runs.");
            return;
        }

        using var timer = new PeriodicTimer(options.Value.Interval, clock);
        do
        {
            try
            {
                await trader.RunAsync(null, plan: trader.IsPlanningTime(options.Value.RunAtLocalTime), stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Trader run failed; next try in {Interval}", options.Value.Interval);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}

public sealed class TraderStoreHealthCheck(TraderStore store) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) =>
        Task.FromResult(store.CanOpen() ? HealthCheckResult.Healthy("Store usable") : HealthCheckResult.Unhealthy("Store file cannot be opened"));
}

/// <summary>
/// The trader's API v1 (docu/data-contract.md § 6). <c>X-Api-Key</c> per calling service
/// (<c>Trader:Callers</c>): the dashboard reads, the operator starts runs. 401/403 are logged
/// (category <c>EgTtm.Trader.Access</c>) without the key.
/// </summary>
public static class TraderApiEndpoints
{
    private const string RequestIdItem = "trader-request-id";

    public sealed record AllowedCallers(IReadOnlySet<string> Names);

    public static WebApplication MapTraderApi(this WebApplication app)
    {
        var api = app.MapGroup(TraderApi.BasePath).DisableAntiforgery();
        api.AddEndpointFilter(Authenticate);

        api.MapGet("/positions", (HttpContext context, TraderService trader, string? from, string? to) =>
            Day(from) is { } first && Day(to) is { } last && first <= last && last.DayNumber - first.DayNumber <= 366
                ? Results.Json(trader.Describe(first, last))
                : Error(context, 400, TraderApi.Errors.ValidationFailed, "from and to must be days (YYYY-MM-DD), from ≤ to, at most 366 days."))
            .WithMetadata(Allow(TraderApi.Callers.Dashboard, TraderApi.Callers.Operator));

        api.MapGet("/positions/{deliveryDate}", (HttpContext context, TraderService trader, string deliveryDate) =>
            Day(deliveryDate) is not { } day
                ? Error(context, 400, TraderApi.Errors.ValidationFailed, "deliveryDate must be a day (YYYY-MM-DD).")
                : trader.Describe(day) is { } dto ? Results.Json(dto) : Error(context, 404, TraderApi.Errors.NotFound, "The trader has nothing for this delivery day."))
            .WithMetadata(Allow(TraderApi.Callers.Dashboard, TraderApi.Callers.Operator));

        api.MapPost("/runs", async (HttpContext context, TraderService trader, string? deliveryDate, CancellationToken ct) =>
            deliveryDate is not null && Day(deliveryDate) is null
                ? Error(context, 400, TraderApi.Errors.ValidationFailed, "deliveryDate must be a day (YYYY-MM-DD).")
                : Results.Json(await trader.RunAsync(Day(deliveryDate), plan: true, ct)))
            .WithMetadata(Allow(TraderApi.Callers.Operator));
        return app;
    }

    private static AllowedCallers Allow(params string[] callers) => new(callers.ToHashSet(StringComparer.Ordinal));

    private static async ValueTask<object?> Authenticate(EndpointFilterInvocationContext invocation, EndpointFilterDelegate next)
    {
        var context = invocation.HttpContext;
        var sent = context.Request.Headers[TraderApi.RequestIdHeader].ToString();
        var requestId = sent.Length is >= 1 and <= 128 ? sent : Guid.NewGuid().ToString("D");
        context.Items[RequestIdItem] = requestId;
        context.Response.Headers[TraderApi.RequestIdHeader] = requestId;
        var options = context.RequestServices.GetRequiredService<IOptions<TraderOptions>>().Value;
        var logger = context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("EgTtm.Trader.Access");

        var key = context.Request.Headers[TraderApi.ApiKeyHeader].ToString();
        var caller = key.Length == 0 ? null : options.Callers.FirstOrDefault(c => KeyEquals(c.Value, key)).Key;
        var allowed = context.GetEndpoint()?.Metadata.GetMetadata<AllowedCallers>();
        var status = caller is null ? 401 : allowed is null || !allowed.Names.Contains(caller) ? 403 : 0;
        if (status != 0)
        {
            logger.LogWarning("Trader API access denied {Status} request {RequestId} caller {Caller} endpoint {Method} {Path} remote {Remote}",
                status, requestId, caller ?? "(unknown)", context.Request.Method, context.Request.Path.Value, context.Connection.RemoteIpAddress?.ToString() ?? "(unknown)");
            return status == 401
                ? Error(context, 401, TraderApi.Errors.Unauthorized, "API key is missing or unknown.")
                : Error(context, 403, TraderApi.Errors.Forbidden, $"Caller {caller} may not use this endpoint.");
        }

        return await next(invocation);
    }

    private static bool KeyEquals(string configured, string sent) =>
        !string.IsNullOrEmpty(configured)
        && CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(configured)), SHA256.HashData(Encoding.UTF8.GetBytes(sent)));

    private static DateOnly? Day(string? text) =>
        DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? day : null;

    private static IResult Error(HttpContext context, int status, string code, string message) =>
        Results.Json(new ApiErrorDto(code, message, context.Items[RequestIdItem] as string ?? ""), statusCode: status);
}
