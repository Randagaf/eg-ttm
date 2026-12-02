using EgTtm.TradingContract;

namespace TradingPlatformSimulator.Tests;

/// <summary>
/// Every operation of the contract with every status code it documents, each answer checked against
/// the contract. Only 500 (internal error) and 503 of /health/ready cannot be provoked from outside.
/// </summary>
public sealed class ContractCoverageTests : IDisposable
{
    private readonly SimulatorFactory _factory = new();
    private readonly Api _api;

    public ContractCoverageTests() => _api = _factory.Api();

    public void Dispose() => _factory.Dispose();

    private const string Admin = SimulatorFactory.AdminKey;
    private const string Ttm = SimulatorFactory.TtmKey;
    private const string Other = SimulatorFactory.OtherKey;
    private const string Suspended = SimulatorFactory.SuspendedKey;
    private static readonly string TtmId = SimulatorFactory.TtmId.ToString();
    private static readonly string OtherId = SimulatorFactory.OtherId.ToString();
    private const string Open = "2026-12-03";
    private const string Missing = "2027-01-15";

    private static string Key() => Guid.NewGuid().ToString("D");

    [Fact]
    public async Task Every_documented_status_of_every_operation_is_answered_as_the_contract_says()
    {
        var a = _api;

        // Operations / health
        await Expect(200, a.Send("GET", "/health/live"));
        await Expect(200, a.Send("GET", "/health/ready"));

        // Authentication
        var login = await Expect(200, a.Send("POST", "/auth/login", body: new { email = SimulatorFactory.TtmEmail, password = SimulatorFactory.TtmPassword }));
        var token = login.Text("token");
        await Expect(400, a.Send("POST", "/auth/login", body: new { email = "not-an-email", password = "x" }), "VALIDATION_FAILED");
        await Expect(401, a.Send("POST", "/auth/login", body: new { email = SimulatorFactory.TtmEmail, password = "wrong" }), "INVALID_CREDENTIALS");
        await Expect(200, a.Send("GET", "/me", bearer: token));
        await Expect(204, a.Send("POST", "/auth/logout", bearer: token));
        await Expect(401, a.Send("GET", "/me", bearer: token), "UNAUTHORIZED"); // logged out: token invalid at once
        await Expect(401, a.Send("POST", "/auth/logout"), "UNAUTHORIZED");
        await Expect(403, a.Send("POST", "/auth/logout", Suspended), "ENERGY_COMMUNITY_NOT_ACTIVE");
        await Expect(401, a.Send("GET", "/me"), "UNAUTHORIZED");
        await Expect(403, a.Send("GET", "/me", Suspended), "ENERGY_COMMUNITY_NOT_ACTIVE");
        await Expect(200, a.Send("GET", "/me", Admin));

        // Registration (public) and the admin's community management
        var registered = await Expect(201, a.Send("POST", "/energy-communities", body: new { email = "neu@eg.test", communityCode = "eg-neu", name = "Neu" }, idempotencyKey: Key()));
        Assert.Equal("PENDING", registered.Text("status"));
        var newId = registered.Text("id");
        await Expect(400, a.Send("POST", "/energy-communities", body: new { email = "x@eg.test", communityCode = "EG_BAD", name = "x" }), "VALIDATION_FAILED");
        await Expect(409, a.Send("POST", "/energy-communities", body: new { email = "neu@eg.test", communityCode = "eg-neu2", name = "x" }), "EMAIL_ALREADY_REGISTERED");
        await Expect(409, a.Send("POST", "/energy-communities", body: new { email = "neu3@eg.test", communityCode = "eg-neu", name = "x" }), "COMMUNITY_CODE_ALREADY_REGISTERED");

        await Expect(200, a.Send("GET", "/energy-communities?status=PENDING", Admin));
        await Expect(400, a.Send("GET", "/energy-communities?status=GONE", Admin), "VALIDATION_FAILED");
        await Expect(401, a.Send("GET", "/energy-communities"), "UNAUTHORIZED");
        await Expect(403, a.Send("GET", "/energy-communities", Ttm), "FORBIDDEN");

        await Expect(200, a.Send("GET", $"/energy-communities/{TtmId}", Ttm));
        await Expect(400, a.Send("GET", "/energy-communities/not-a-uuid", Ttm), "INVALID_ID");
        await Expect(401, a.Send("GET", $"/energy-communities/{TtmId}"), "UNAUTHORIZED");
        await Expect(403, a.Send("GET", $"/energy-communities/{OtherId}", Ttm), "FORBIDDEN");
        await Expect(404, a.Send("GET", $"/energy-communities/{Guid.NewGuid()}", Admin), "ENERGY_COMMUNITY_NOT_FOUND");

        await Expect(200, a.Send("PUT", $"/energy-communities/{TtmId}", Ttm, new { description = "Simulated" }));
        await Expect(400, a.Send("PUT", $"/energy-communities/{TtmId}", Ttm, new { status = "ACTIVE" }), "VALIDATION_FAILED");
        await Expect(401, a.Send("PUT", $"/energy-communities/{TtmId}", body: new { name = "x" }), "UNAUTHORIZED");
        await Expect(403, a.Send("PUT", $"/energy-communities/{OtherId}", Ttm, new { name = "x" }), "FORBIDDEN");
        await Expect(404, a.Send("PUT", $"/energy-communities/{Guid.NewGuid()}", Admin, new { name = "x" }), "ENERGY_COMMUNITY_NOT_FOUND");

        await Expect(201, a.Send("POST", $"/energy-communities/{newId}/credentials", Admin));
        await Expect(400, a.Send("POST", "/energy-communities/x/credentials", Admin), "INVALID_ID");
        await Expect(401, a.Send("POST", $"/energy-communities/{newId}/credentials"), "UNAUTHORIZED");
        await Expect(403, a.Send("POST", $"/energy-communities/{newId}/credentials", Ttm), "FORBIDDEN");
        await Expect(404, a.Send("POST", $"/energy-communities/{Guid.NewGuid()}/credentials", Admin), "ENERGY_COMMUNITY_NOT_FOUND");

        await Expect(200, a.Send("PUT", $"/energy-communities/{newId}/status", Admin, new { status = "ACTIVE" }));
        await Expect(400, a.Send("PUT", $"/energy-communities/{newId}/status", Admin, new { status = "DELETED" }), "VALIDATION_FAILED");
        await Expect(401, a.Send("PUT", $"/energy-communities/{newId}/status", body: new { status = "ACTIVE" }), "UNAUTHORIZED");
        await Expect(403, a.Send("PUT", $"/energy-communities/{newId}/status", Ttm, new { status = "ACTIVE" }), "FORBIDDEN");
        await Expect(404, a.Send("PUT", $"/energy-communities/{Guid.NewGuid()}/status", Admin, new { status = "ACTIVE" }), "ENERGY_COMMUNITY_NOT_FOUND");
        await Expect(409, a.Send("PUT", $"/energy-communities/{newId}/status", Admin, new { status = "PENDING" }), "INVALID_STATUS_TRANSITION");

        // Markets
        await Expect(200, a.Send("GET", "/markets?status=OPEN", Ttm));
        await Expect(400, a.Send("GET", "/markets?status=DONE", Ttm), "VALIDATION_FAILED");
        await Expect(401, a.Send("GET", "/markets"), "UNAUTHORIZED");
        await Expect(403, a.Send("GET", "/markets", Suspended), "ENERGY_COMMUNITY_NOT_ACTIVE");
        await Expect(200, a.Send("GET", $"/markets/{Open}", Ttm));
        await Expect(400, a.Send("GET", "/markets/03.12.2026", Ttm), "INVALID_DELIVERY_DATE");
        await Expect(401, a.Send("GET", $"/markets/{Open}"), "UNAUTHORIZED");
        await Expect(403, a.Send("GET", $"/markets/{Open}", Suspended), "ENERGY_COMMUNITY_NOT_ACTIVE");
        await Expect(404, a.Send("GET", $"/markets/{Missing}", Ttm), "MARKET_NOT_FOUND");

        // Positions
        var offer = await Expect(201, a.Send("POST", "/positions", Ttm, new { deliveryDate = Open, type = "OFFER", quantityKwh = 120, priceExpectationEurPerKwh = 0.09 }, Key()));
        var offerId = offer.Text("id");
        await Expect(201, a.Send("POST", "/positions", Other, new { deliveryDate = Open, type = "DEMAND", quantityKwh = 170 }, Key()));
        await Expect(400, a.Send("POST", "/positions", Ttm, new { deliveryDate = Open, type = "OFFER", quantityKwh = 1.2345 }, Key()), "INVALID_QUANTITY");
        await Expect(400, a.Send("POST", "/positions", Ttm, new { deliveryDate = Open, type = "OFFER", quantityKwh = 1 }), "VALIDATION_FAILED"); // no Idempotency-Key
        await Expect(401, a.Send("POST", "/positions", body: new { deliveryDate = Open, type = "OFFER", quantityKwh = 1 }, idempotencyKey: Key()), "UNAUTHORIZED");
        await Expect(403, a.Send("POST", "/positions", Admin, new { deliveryDate = Open, type = "OFFER", quantityKwh = 1 }, Key()), "FORBIDDEN");
        await Expect(404, a.Send("POST", "/positions", Ttm, new { deliveryDate = Missing, type = "OFFER", quantityKwh = 1 }, Key()), "MARKET_NOT_FOUND");
        await Expect(409, a.Send("POST", "/positions", Ttm, new { deliveryDate = Open, type = "DEMAND", quantityKwh = 1 }, Key()), "POSITION_ALREADY_EXISTS");

        await Expect(200, a.Send("GET", $"/positions?deliveryDate={Open}&type=OFFER&status=OPEN", Ttm));
        await Expect(400, a.Send("GET", "/positions?deliveryDate=gestern", Ttm), "INVALID_DELIVERY_DATE");
        await Expect(401, a.Send("GET", "/positions"), "UNAUTHORIZED");
        await Expect(403, a.Send("GET", $"/positions?energyCommunityId={OtherId}", Ttm), "FORBIDDEN");

        await Expect(200, a.Send("GET", $"/positions/{offerId}", Ttm));
        await Expect(400, a.Send("GET", "/positions/1", Ttm), "INVALID_ID");
        await Expect(401, a.Send("GET", $"/positions/{offerId}"), "UNAUTHORIZED");
        await Expect(403, a.Send("GET", $"/positions/{offerId}", Other), "FORBIDDEN");
        await Expect(404, a.Send("GET", $"/positions/{Guid.NewGuid()}", Ttm), "POSITION_NOT_FOUND");

        await Expect(200, a.Send("PUT", $"/positions/{offerId}", Ttm, new { quantityKwh = 100, priceExpectationEurPerKwh = 0.08 }));
        await Expect(400, a.Send("PUT", $"/positions/{offerId}", Ttm, new { quantityKwh = -1 }), "INVALID_QUANTITY");
        await Expect(401, a.Send("PUT", $"/positions/{offerId}", body: new { quantityKwh = 1 }), "UNAUTHORIZED");
        await Expect(403, a.Send("PUT", $"/positions/{offerId}", Other, new { quantityKwh = 1 }), "FORBIDDEN");
        await Expect(404, a.Send("PUT", $"/positions/{Guid.NewGuid()}", Ttm, new { quantityKwh = 1 }), "POSITION_NOT_FOUND");

        var spare = (await Expect(201, a.Send("POST", "/positions", Ttm, new { deliveryDate = "2026-12-04", type = "DEMAND", quantityKwh = 5 }, Key()))).Text("id");
        await Expect(200, a.Send("DELETE", $"/positions/{spare}", Ttm));
        await Expect(200, a.Send("DELETE", $"/positions/{spare}", Ttm)); // already cancelled: 200 without change
        await Expect(409, a.Send("PUT", $"/positions/{spare}", Ttm, new { quantityKwh = 1 }), "POSITION_NOT_MODIFIABLE");
        await Expect(400, a.Send("DELETE", "/positions/x", Ttm), "INVALID_ID");
        await Expect(401, a.Send("DELETE", $"/positions/{offerId}"), "UNAUTHORIZED");
        await Expect(403, a.Send("DELETE", $"/positions/{offerId}", Other), "FORBIDDEN");
        await Expect(404, a.Send("DELETE", $"/positions/{Guid.NewGuid()}", Ttm), "POSITION_NOT_FOUND");

        // Results before settlement, close, results after settlement
        await Expect(409, a.Send("GET", $"/markets/{Open}/allocations", Ttm), "MARKET_NOT_SETTLED");
        await Expect(409, a.Send("GET", $"/markets/{Open}/trades", Ttm), "MARKET_NOT_SETTLED");
        await Expect(409, a.Send("GET", $"/markets/{Open}/result", Admin), "MARKET_NOT_SETTLED");

        _factory.Clock.Advance(TimeSpan.FromHours(2)); // past closesAt of 03.12. (02.12. 11:00 UTC)
        await Expect(409, a.Send("PUT", $"/positions/{offerId}", Ttm, new { quantityKwh = 90 }), "MARKET_CLOSED");
        await Expect(409, a.Send("DELETE", $"/positions/{offerId}", Ttm), "MARKET_CLOSED");
        await Expect(409, a.Send("POST", "/positions", Ttm, new { deliveryDate = Open, type = "OFFER", quantityKwh = 1 }, Key()), "MARKET_CLOSED");

        var closed = await Expect(200, a.Send("POST", $"/markets/{Open}/close", Admin));
        Assert.Equal("SETTLED", closed.Text("status"));
        await Expect(200, a.Send("POST", $"/markets/{Open}/close", Admin)); // idempotent
        await Expect(202, a.Send("POST", "/markets/2026-12-04/close", Admin)); // first settlement fails
        Assert.Equal("FAILED", (await a.Send("GET", "/markets/2026-12-04", Admin)).Text("status"));
        await Expect(400, a.Send("POST", "/markets/x/close", Admin), "INVALID_DELIVERY_DATE");
        await Expect(401, a.Send("POST", $"/markets/{Open}/close"), "UNAUTHORIZED");
        await Expect(403, a.Send("POST", $"/markets/{Open}/close", Ttm), "FORBIDDEN");
        await Expect(404, a.Send("POST", $"/markets/{Missing}/close", Admin), "MARKET_NOT_FOUND");

        await Expect(200, a.Send("GET", $"/markets/{Open}/result", Admin));
        await Expect(400, a.Send("GET", "/markets/x/result", Admin), "INVALID_DELIVERY_DATE");
        await Expect(401, a.Send("GET", $"/markets/{Open}/result"), "UNAUTHORIZED");
        await Expect(403, a.Send("GET", $"/markets/{Open}/result", Ttm), "FORBIDDEN");
        await Expect(404, a.Send("GET", $"/markets/{Missing}/result", Admin), "MARKET_NOT_FOUND");

        foreach (var list in new[] { "allocations", "trades" })
        {
            await Expect(200, a.Send("GET", $"/markets/{Open}/{list}", Ttm));
            await Expect(400, a.Send("GET", $"/markets/{Open}/{list}?energyCommunityId=nope", Ttm), "INVALID_ID");
            await Expect(401, a.Send("GET", $"/markets/{Open}/{list}"), "UNAUTHORIZED");
            await Expect(403, a.Send("GET", $"/markets/{Open}/{list}?energyCommunityId={OtherId}", Ttm), "FORBIDDEN");
            await Expect(404, a.Send("GET", $"/markets/{Missing}/{list}", Ttm), "MARKET_NOT_FOUND");
        }

        // Delete a community: in use, then a fresh one
        await Expect(409, a.Send("DELETE", $"/energy-communities/{TtmId}", Admin), "ENERGY_COMMUNITY_IN_USE");
        await Expect(204, a.Send("DELETE", $"/energy-communities/{newId}", Admin));
        await Expect(400, a.Send("DELETE", "/energy-communities/x", Admin), "INVALID_ID");
        await Expect(401, a.Send("DELETE", $"/energy-communities/{newId}"), "UNAUTHORIZED");
        await Expect(403, a.Send("DELETE", $"/energy-communities/{OtherId}", Ttm), "FORBIDDEN");
        await Expect(404, a.Send("DELETE", $"/energy-communities/{newId}", Admin), "ENERGY_COMMUNITY_NOT_FOUND");

        // Rate limit and lockout on the public endpoints (429 + Retry-After)
        for (var i = 0; i < 3; i++)
        {
            await a.Send("POST", "/auth/login", body: new { email = SimulatorFactory.AdminEmail, password = "wrong" });
        }

        var locked = await Expect(429, a.Send("POST", "/auth/login", body: new { email = SimulatorFactory.AdminEmail, password = SimulatorFactory.AdminPassword }), "RATE_LIMITED");
        Assert.True(int.Parse(locked.Headers["Retry-After"]) >= 1);
        await Expect(403, LoginPending(), "ENERGY_COMMUNITY_NOT_ACTIVE");
        await ProvokeRegistrationRateLimit();

        // Every documented status was seen, except what cannot be provoked from outside.
        var missing = OpenApiContract.Default.Operations()
            .SelectMany(o => OpenApiContract.Default.DocumentedStatuses(o.Method, o.Path).Select(s => (o.Method, o.Path, Status: s)))
            .Where(x => x.Status != 500 && !(x.Path == "/health/ready" && x.Status == 503))
            .Where(x => !a.Seen.Contains(x))
            .ToList();
        Assert.True(missing.Count == 0, "not covered: " + string.Join(", ", missing));
        a.AssertContractKept();
    }

    private async Task<Answer> LoginPending()
    {
        // A community that is not ACTIVE gets 403 at login (after correct credentials).
        var credentials = await _api.Send("POST", $"/energy-communities/{SimulatorFactory.PendingId}/credentials", Admin);
        return await _api.Send("POST", "/auth/login", body: new { email = "eg-pending@simulator.test", password = credentials.Text("password") });
    }

    private async Task ProvokeRegistrationRateLimit()
    {
        Answer? answer = null;
        for (var i = 0; i < 1001 && answer?.Status != 429; i++)
        {
            answer = await _api.Send("POST", "/energy-communities", body: new { email = "x" });
        }

        Assert.Equal(429, answer!.Status);
        Assert.True(answer.Headers.ContainsKey("Retry-After"));
    }

    private static async Task<Answer> Expect(int status, Task<Answer> call, string? code = null)
    {
        var answer = await call;
        Assert.True(answer.Status == status, $"expected {status} {code}, got {answer.Status} {answer.Body?.ToJsonString()}");
        if (code is not null)
        {
            Assert.Equal(code, answer.Code);
        }

        return answer;
    }

}
