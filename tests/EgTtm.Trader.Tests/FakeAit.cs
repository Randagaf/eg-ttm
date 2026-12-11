using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using EgTtm.TradingContract;

namespace EgTtm.Trader.Tests;

/// <summary>
/// A stateful stand-in for an AIT forecast service, following contract v1.0 (<c>Infos/openapi-v1.0.yaml</c>):
/// API key bound to <c>eg-ttm</c> (401/403), unknown community (404), delivery day out of range (422),
/// idempotent <c>POST</c> (200 with the job, 409 with another body), jobs that stay <c>PENDING</c> for
/// some polls and end <c>DONE</c> or <c>FAILED</c>, outage. Every request and answer is checked against
/// the contract; <see cref="Violations"/> must stay empty.
/// </summary>
public sealed class FakeAit(TraderWorld world)
{
    public const string ApiKey = "world-ait-key-of-eg-ttm-0123";
    public const string BaseUrl = "https://ait.test";

    private static readonly OpenApiContract Contract = OpenApiContract.Load(OpenApiContract.RepositoryFile("Infos/openapi-v1.0.yaml"));

    private readonly Lock _lock = new();

    public Dictionary<Guid, Job> Jobs { get; } = [];

    public List<string> Violations { get; } = [];

    /// <summary>Every call as "METHOD path → status".</summary>
    public List<string> Calls { get; } = [];

    public List<string?> Authorizations { get; } = [];

    /// <summary>The service cannot be reached at all.</summary>
    public bool Down { get; set; }

    /// <summary>The service answers every request with this status (e.g. 503).</summary>
    public HttpStatusCode? Status { get; set; }

    /// <summary>No master data of eg-ttm yet: <c>POST</c> gives 404 unknown-community.</summary>
    public bool KnowsCommunity { get; set; } = true;

    /// <summary>Delivery days after this one are 422 (default: one day after "today" in Vienna).</summary>
    public DateOnly? LastForecastableDay { get; set; }

    /// <summary>New jobs answer <c>PENDING</c> to this many status requests before they finish.</summary>
    public int PendingPolls { get; set; }

    /// <summary>New jobs end <c>FAILED</c> (insufficient history).</summary>
    public bool FailJobs { get; set; }

    public decimal ConsumptionKwh { get; set; } = 400m;
    public decimal ProductionKwh { get; set; } = 500m;
    public decimal NetKwh { get; set; } = 80m;
    public int DataUntilDaysBefore { get; set; } = 2;
    public string ModelVersion { get; set; } = "baseline-dow-1.0.0";

    public int Posts => Calls.Count(c => c.StartsWith("POST", StringComparison.Ordinal));

    public HttpMessageHandler Handler() => new AitHandler(this);

    public sealed class Job
    {
        public required Guid RequestId { get; init; }
        public required string Body { get; init; }
        public required string CommunityId { get; init; }
        public required DateOnly DeliveryDay { get; init; }
        public required DateTimeOffset ReceivedAt { get; init; }
        public int PendingPolls { get; set; }
        public required bool Fails { get; init; }
        public DateTimeOffset? CompletedAt { get; set; }

        public string State => PendingPolls > 0 ? "PENDING" : Fails ? "FAILED" : "DONE";
    }

    private (HttpStatusCode Status, string? Body, string ContentType, string? Location) Answer(HttpRequestMessage request, string? body)
    {
        var path = request.RequestUri!.AbsolutePath;
        if (Status is { } forced)
        {
            return Problem(forced, "service-unavailable", "Dienst nicht verfügbar", path);
        }

        if (request.Headers.Authorization is not { Scheme: "Bearer" } auth || auth.Parameter != ApiKey)
        {
            return Problem(HttpStatusCode.Unauthorized, "unauthorized", "Nicht authentifiziert", path);
        }

        if (request.Method == HttpMethod.Post && path == "/v1/forecasts")
        {
            var json = JsonNode.Parse(body!)!;
            var requestId = Guid.Parse(json["requestId"]!.GetValue<string>());
            var communityId = json["communityId"]!.GetValue<string>();
            var day = DateOnly.Parse(json["deliveryDay"]!.GetValue<string>(), CultureInfo.InvariantCulture);
            if (communityId != "eg-ttm")
            {
                return Problem(HttpStatusCode.Forbidden, "foreign-community", "Gemeinschaft passt nicht zum API-Key", path);
            }

            if (!KnowsCommunity)
            {
                return Problem(HttpStatusCode.NotFound, "unknown-community", "Gemeinschaft unbekannt", path);
            }

            var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(world.Clock.GetUtcNow(), TraderService.Vienna).DateTime);
            if (day > (LastForecastableDay ?? today.AddDays(1)))
            {
                return Problem((HttpStatusCode)422, "delivery-day-out-of-range", "Liefertag nicht prognostizierbar", path, "Liefertag liegt mehr als einen Tag in der Zukunft.");
            }

            if (Jobs.TryGetValue(requestId, out var existing))
            {
                return existing.Body == Canonical(json)
                    ? (HttpStatusCode.OK, View(existing), "application/json", null)
                    : Problem(HttpStatusCode.Conflict, "request-id-conflict", "requestId bereits mit anderer Nutzlast verwendet", $"/v1/forecasts/{requestId:D}");
            }

            var job = new Job
            {
                RequestId = requestId, Body = Canonical(json), CommunityId = communityId, DeliveryDay = day,
                ReceivedAt = world.Clock.GetUtcNow(), PendingPolls = PendingPolls, Fails = FailJobs,
            };
            Jobs[requestId] = job;
            var accepted = new JsonObject { ["requestId"] = requestId.ToString("D"), ["status"] = "PENDING", ["statusUrl"] = $"/v1/forecasts/{requestId:D}" };
            return (HttpStatusCode.Accepted, accepted.ToJsonString(), "application/json", $"/v1/forecasts/{requestId:D}");
        }

        if (request.Method == HttpMethod.Get && path.StartsWith("/v1/forecasts/", StringComparison.Ordinal)
            && Guid.TryParse(path["/v1/forecasts/".Length..], out var id) && Jobs.TryGetValue(id, out var found))
        {
            if (found.PendingPolls > 0)
            {
                found.PendingPolls--;
            }

            return (HttpStatusCode.OK, View(found), "application/json", null);
        }

        return Problem(HttpStatusCode.NotFound, "forecast-not-found", "Auftrag nicht gefunden", path);
    }

    private string View(Job job)
    {
        var state = job.State;
        if (state != "PENDING")
        {
            job.CompletedAt ??= world.Clock.GetUtcNow();
        }

        var view = new JsonObject
        {
            ["requestId"] = job.RequestId.ToString("D"),
            ["communityId"] = job.CommunityId,
            ["deliveryDay"] = Iso(job.DeliveryDay),
            ["status"] = state,
            ["receivedAt"] = job.ReceivedAt.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
            ["completedAt"] = job.CompletedAt?.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
            ["result"] = state != "DONE" ? null : new JsonObject
            {
                ["consumptionKwh"] = ConsumptionKwh,
                ["productionKwh"] = ProductionKwh,
                ["netKwh"] = NetKwh,
                ["uncertainty"] = new JsonObject { ["netKwhLower"] = NetKwh - 40m, ["netKwhUpper"] = NetKwh + 40m, ["level"] = 0.8m },
                ["quality"] = new JsonObject { ["backtestMaeNetKwh"] = 28.4m, ["backtestDays"] = 56 },
                ["modelVersion"] = ModelVersion,
                ["dataUntil"] = Iso(job.DeliveryDay.AddDays(-DataUntilDaysBefore)),
                ["weatherSource"] = "open-meteo",
                ["weatherFallback"] = false,
            },
            ["error"] = state != "FAILED" ? null : new JsonObject
            {
                ["type"] = "https://ait.fh-salzburg.ac.at/problems/insufficient-history",
                ["title"] = "Zu wenig Historie und kein Ersatzpfad verfügbar",
                ["status"] = 422,
                ["instance"] = $"/v1/forecasts/{job.RequestId:D}",
            },
        };
        return view.ToJsonString();
    }

    private static (HttpStatusCode, string?, string, string?) Problem(HttpStatusCode status, string type, string title, string instance, string? detail = null)
    {
        var problem = new JsonObject
        {
            ["type"] = $"https://ait.fh-salzburg.ac.at/problems/{type}",
            ["title"] = title,
            ["status"] = (int)status,
            ["instance"] = instance,
        };
        if (detail is not null)
        {
            problem["detail"] = detail;
        }

        return (status, problem.ToJsonString(), "application/problem+json", null);
    }

    private static string Canonical(JsonNode json) => json.ToJsonString();

    private static string Iso(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private sealed class AitHandler(FakeAit ait) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            lock (ait._lock)
            {
                ait.Authorizations.Add(request.Headers.Authorization?.ToString());
                if (ait.Down)
                {
                    ait.Calls.Add($"{request.Method} {request.RequestUri!.AbsolutePath} → down");
                    throw new HttpRequestException("connection refused (simulated)");
                }

                var pathAndQuery = request.RequestUri!.PathAndQuery;
                var headers = request.Headers.ToDictionary(h => h.Key, h => string.Join(",", h.Value), StringComparer.OrdinalIgnoreCase);
                ait.Violations.AddRange(Contract.CheckRequest(request.Method.Method, pathAndQuery, headers, body));

                var (status, answer, contentType, location) = ait.Answer(request, body);
                ait.Calls.Add($"{request.Method} {request.RequestUri.AbsolutePath} → {(int)status}");
                var responseHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                var response = new HttpResponseMessage(status);
                if (answer is not null)
                {
                    response.Content = new StringContent(answer, Encoding.UTF8, contentType);
                }

                if (location is not null)
                {
                    response.Headers.Location = new Uri(location, UriKind.Relative);
                    responseHeaders["Location"] = location;
                }

                if (ait.Status is null)
                {
                    // A forced outage status (e.g. 503) is not part of the contract: only real answers are checked.
                    ait.Violations.AddRange(Contract.CheckResponse(request.Method.Method, pathAndQuery, (int)status, responseHeaders, answer));
                }
                return response;
            }
        }
    }
}
