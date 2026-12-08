using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using TradingPlatformSimulator;

// Local trading platform for development and tests: implements the whole shared trade contract
// (Infos/HandelsplatformAPI.yaml, draft 0.3.1) in memory. Not a production service and not for
// a public Ingress: it has dev credentials and no persistence.
var builder = WebApplication.CreateBuilder(args);
builder.Services.AddOptions<SimulatorOptions>().Bind(builder.Configuration.GetSection(SimulatorOptions.SectionName));
builder.Services.TryAddKeyedSingletonClock();
builder.Services.AddSingleton<Platform>();
builder.Services.ConfigureHttpJsonOptions(options => Json.Configure(options.SerializerOptions));

var app = builder.Build();
var platform = app.Services.GetRequiredService<Platform>();
var accessLog = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("TradingPlatformSimulator.Access");

// Request ID and contract version on every answer (contract "Request-ID und Protokollierung", "Versionierung").
app.Use(async (context, next) =>
{
    var sent = context.Request.Headers["X-Request-Id"].ToString();
    var requestId = sent.Length is >= 1 and <= 128 ? sent : Guid.NewGuid().ToString("D");
    context.Items[nameof(RequestTrace)] = new RequestTrace();
    context.Items["RequestId"] = requestId;
    context.Response.OnStarting(() =>
    {
        context.Response.Headers["X-Request-Id"] = requestId;
        context.Response.Headers["Api-Version"] = platform.ApiVersion;
        return Task.CompletedTask;
    });
    await next(context);

    // Every 401 and 403 is logged with request ID, time, identity, endpoint and target community; never credentials.
    if (context.Response.StatusCode is 401 or 403)
    {
        var trace = (RequestTrace)context.Items[nameof(RequestTrace)]!;
        accessLog.LogWarning(
            "Access denied {Status} request {RequestId} at {Time:O} identity {Identity} endpoint {Method} {Path} target community {Target}",
            context.Response.StatusCode, requestId, platform.Now, trace.Identity ?? "(none)", context.Request.Method, context.Request.Path, trace.TargetCommunity);
    }
});

app.MapGet("/health/live", () => Results.Json(new HealthDto("UP", new Dictionary<string, string>()), Json.Options));
app.MapGet("/health/ready", () => Results.Json(new HealthDto("UP", new Dictionary<string, string> { ["database"] = "UP" }), Json.Options));

app.MapPost("/auth/login", (HttpContext c, CancellationToken _) => Handle(c, (_, body, _) => Ok(platform.Login(Remote(c), body)), authenticate: false));
app.MapPost("/auth/logout", (HttpContext c, CancellationToken _) => Handle(c, (caller, _, _) => { platform.Logout(caller!); return Results.StatusCode(204); }));
app.MapGet("/me", (HttpContext c, CancellationToken _) => Handle(c, (caller, _, _) => Ok(Platform.Me(caller!))));

app.MapPost("/energy-communities", (HttpContext c, CancellationToken _) => Handle(c, (_, body, raw) =>
    Answer(platform.Register(Remote(c), Header(c, "Idempotency-Key"), body, raw)), authenticate: false));
app.MapGet("/energy-communities", (HttpContext c, CancellationToken _) => Handle(c, (caller, _, _) => Ok(platform.ListCommunities(caller!, c.Request.Query))));
app.MapGet("/energy-communities/{id}", (HttpContext c, string id) => Handle(c, (caller, _, _) => Ok(platform.GetCommunity(caller!, id, Trace(c)))));
app.MapPut("/energy-communities/{id}", (HttpContext c, string id) => Handle(c, (caller, body, _) => Ok(platform.UpdateCommunity(caller!, id, body, Trace(c)))));
app.MapDelete("/energy-communities/{id}", (HttpContext c, string id) => Handle(c, (caller, _, _) => { platform.DeleteCommunity(caller!, id, Trace(c)); return Results.StatusCode(204); }));
app.MapPost("/energy-communities/{id}/credentials", (HttpContext c, string id) => Handle(c, (caller, _, _) =>
    Results.Json(platform.IssueCredentials(caller!, id, Trace(c)), Json.Options, statusCode: 201)));
app.MapPut("/energy-communities/{id}/status", (HttpContext c, string id) => Handle(c, (caller, body, _) => Ok(platform.ChangeStatus(caller!, id, body, Trace(c)))));

app.MapPost("/positions", (HttpContext c, CancellationToken _) => Handle(c, (caller, body, raw) =>
    Answer(platform.SubmitPosition(caller!, Header(c, "Idempotency-Key"), body, raw, Trace(c)))));
app.MapGet("/positions", (HttpContext c, CancellationToken _) => Handle(c, (caller, _, _) => Ok(platform.ListPositions(caller!, c.Request.Query, Trace(c)))));
app.MapGet("/positions/{id}", (HttpContext c, string id) => Handle(c, (caller, _, _) => Ok(platform.GetPosition(caller!, id, Trace(c)))));
app.MapPut("/positions/{id}", (HttpContext c, string id) => Handle(c, (caller, body, _) => Ok(platform.UpdatePosition(caller!, id, body, Trace(c)))));
app.MapDelete("/positions/{id}", (HttpContext c, string id) => Handle(c, (caller, _, _) => Ok(platform.CancelPosition(caller!, id, Trace(c)))));

app.MapGet("/markets", (HttpContext c, CancellationToken _) => Handle(c, (caller, _, _) => Ok(platform.ListMarkets(caller!, c.Request.Query))));
app.MapGet("/markets/{deliveryDate}", (HttpContext c, string deliveryDate) => Handle(c, (caller, _, _) => Ok(platform.GetMarket(caller!, deliveryDate))));
app.MapPost("/markets/{deliveryDate}/close", (HttpContext c, string deliveryDate) => Handle(c, (caller, _, _) =>
{
    var (status, market) = platform.CloseMarket(caller!, deliveryDate);
    return Results.Json(market, Json.Options, statusCode: status);
}));
app.MapGet("/markets/{deliveryDate}/result", (HttpContext c, string deliveryDate) => Handle(c, (caller, _, _) => Ok(platform.GetResult(caller!, deliveryDate))));
app.MapGet("/markets/{deliveryDate}/allocations", (HttpContext c, string deliveryDate) => Handle(c, (caller, _, _) =>
    Ok(platform.ListAllocations(caller!, deliveryDate, c.Request.Query, Trace(c)))));
app.MapGet("/markets/{deliveryDate}/trades", (HttpContext c, string deliveryDate) => Handle(c, (caller, _, _) =>
    Ok(platform.ListTrades(caller!, deliveryDate, c.Request.Query, Trace(c)))));

app.Run();
return;

// One request: read the body, authenticate (unless public), run the operation behind the platform's
// gate, and turn contract errors into the contract's error body.
async Task<IResult> Handle(HttpContext context, Func<Caller?, JsonNode?, string, IResult> operation, bool authenticate = true)
{
    var requestId = (string)context.Items["RequestId"]!;
    try
    {
        var raw = await new StreamReader(context.Request.Body).ReadToEndAsync(context.RequestAborted);
        return await platform.Run(() =>
        {
            Caller? caller = null;
            if (authenticate)
            {
                caller = platform.Authenticate(context.Request);
                Trace(context).Identity = caller.Identity;
            }

            JsonNode? body = null;
            if (raw.Length > 0)
            {
                try
                {
                    body = JsonNode.Parse(raw);
                }
                catch (JsonException)
                {
                    throw new ApiError(400, "VALIDATION_FAILED", "At least one field is invalid.", [new ErrorDetailDto("/", "VALIDATION_FAILED", "The body is not valid JSON.")]);
                }
            }

            return operation(caller, body, raw);
        }, context.RequestAborted);
    }
    catch (ApiError error)
    {
        if (error.RetryAfter is { } retryAfter)
        {
            context.Response.Headers.RetryAfter = retryAfter;
        }

        return Results.Json(new ErrorDto(error.Code, error.Message, requestId, error.Details), Json.Options, statusCode: error.Status);
    }
#pragma warning disable CA1031 // every unexpected failure becomes the contract's 500 answer
    catch (Exception exception) when (exception is not OperationCanceledException)
    {
        app.Logger.LogError(exception, "Request {RequestId} failed", requestId);
        return Results.Json(new ErrorDto("INTERNAL_ERROR", "Internal error.", requestId, null), Json.Options, statusCode: 500);
    }
#pragma warning restore CA1031
}

static IResult Ok(object value) => Results.Json(value, Json.Options);

static IResult Answer((int Status, object Body) answer) => answer.Body is ApiError error
    ? throw error
    : Results.Json(answer.Body, Json.Options, statusCode: answer.Status);

static RequestTrace Trace(HttpContext context) => (RequestTrace)context.Items[nameof(RequestTrace)]!;

static string? Header(HttpContext context, string name) =>
    context.Request.Headers.TryGetValue(name, out var values) ? values.ToString() : null;

static string Remote(HttpContext context) => context.Connection.RemoteIpAddress?.ToString() ?? "unknown";

/// <summary>Entry point; public for <c>WebApplicationFactory&lt;Program&gt;</c> in the simulator tests.</summary>
public partial class Program;

namespace TradingPlatformSimulator
{
    public static class Json
    {
        public static readonly JsonSerializerOptions Options = Configure(new JsonSerializerOptions(JsonSerializerDefaults.Web));

        public static JsonSerializerOptions Configure(JsonSerializerOptions options)
        {
            options.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
            options.DefaultIgnoreCondition = JsonIgnoreCondition.Never;
            options.Converters.Add(new UtcTimestampConverter());
            return options;
        }

        /// <summary>RFC 3339 in UTC with "Z" (contract "Zeitstempel", pattern of intervalStart).</summary>
        private sealed class UtcTimestampConverter : JsonConverter<DateTimeOffset>
        {
            public override DateTimeOffset Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
                reader.GetDateTimeOffset();

            public override void Write(Utf8JsonWriter writer, DateTimeOffset value, JsonSerializerOptions options) =>
                writer.WriteStringValue(value.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture));
        }
    }

    public static class ClockRegistration
    {
        /// <summary>The simulator's own clock (keyed), replaced in tests to move past closesAt.</summary>
        public static IServiceCollection TryAddKeyedSingletonClock(this IServiceCollection services)
        {
            services.AddKeyedSingleton(Platform.ClockKey, TimeProvider.System);
            return services;
        }
    }
}
