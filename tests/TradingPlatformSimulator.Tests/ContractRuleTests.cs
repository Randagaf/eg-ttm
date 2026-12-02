using Microsoft.Extensions.Logging;

namespace TradingPlatformSimulator.Tests;

/// <summary>The contract's rules beyond single status codes: idempotency, check order, state changes, tenant separation.</summary>
public sealed class ContractRuleTests : IDisposable
{
    private readonly SimulatorFactory _factory = new();
    private readonly Api _api;

    public ContractRuleTests() => _api = _factory.Api();

    public void Dispose()
    {
        _api.AssertContractKept();
        _factory.Dispose();
    }

    private const string Admin = SimulatorFactory.AdminKey;
    private const string Ttm = SimulatorFactory.TtmKey;
    private const string Other = SimulatorFactory.OtherKey;
    private const string Open = "2026-12-03";

    [Fact]
    public async Task Same_key_and_same_content_returns_the_first_answer_without_a_second_position()
    {
        var key = Guid.NewGuid().ToString("D");
        var first = await _api.Send("POST", "/positions", Ttm, rawBody: """{"deliveryDate":"2026-12-03","type":"OFFER","quantityKwh":120}""", idempotencyKey: key);
        // Field order, spaces and 120 vs 120.0 do not matter.
        var again = await _api.Send("POST", "/positions", Ttm, rawBody: """{ "quantityKwh": 120.0, "type":"OFFER", "deliveryDate":"2026-12-03" }""", idempotencyKey: key);
        var list = await _api.Send("GET", $"/positions?deliveryDate={Open}", Ttm);

        Assert.Equal((201, 201), (first.Status, again.Status));
        Assert.Equal(first.Body!.ToJsonString(), again.Body!.ToJsonString());
        Assert.Single(list.Body!.AsArray());
    }

    [Fact]
    public async Task Same_key_with_other_content_is_rejected_and_stores_nothing()
    {
        var key = Guid.NewGuid().ToString("D");
        await _api.Send("POST", "/positions", Ttm, new { deliveryDate = Open, type = "OFFER", quantityKwh = 10 }, key);

        var reused = await _api.Send("POST", "/positions", Ttm, new { deliveryDate = Open, type = "OFFER", quantityKwh = 11 }, key);
        var list = await _api.Send("GET", $"/positions?deliveryDate={Open}", Ttm);

        Assert.Equal((409, "IDEMPOTENCY_KEY_REUSED"), (reused.Status, reused.Code));
        Assert.Equal(10m, list.Body!.AsArray().Single()!["quantityKwh"]!.GetValue<decimal>());
    }

    [Fact]
    public async Task A_stored_answer_is_repeated_even_after_closes_at()
    {
        var key = Guid.NewGuid().ToString("D");
        var body = new { deliveryDate = Open, type = "OFFER", quantityKwh = 10 };
        var first = await _api.Send("POST", "/positions", Ttm, body, key);
        _factory.Clock.Advance(TimeSpan.FromHours(2));

        var repeated = await _api.Send("POST", "/positions", Ttm, body, key);
        var fresh = await _api.Send("POST", "/positions", Ttm, body, Guid.NewGuid().ToString("D"));

        Assert.Equal((201, first.Body!.ToJsonString()), (repeated.Status, repeated.Body!.ToJsonString()));
        Assert.Equal("MARKET_CLOSED", fresh.Code);
    }

    [Fact]
    public async Task Idempotency_keys_belong_to_one_identity()
    {
        var key = Guid.NewGuid().ToString("D");
        var mine = await _api.Send("POST", "/positions", Ttm, new { deliveryDate = Open, type = "OFFER", quantityKwh = 10 }, key);
        var theirs = await _api.Send("POST", "/positions", Other, new { deliveryDate = Open, type = "OFFER", quantityKwh = 10 }, key);

        Assert.Equal((201, 201), (mine.Status, theirs.Status));
        Assert.NotEqual(mine.Text("id"), theirs.Text("id"));
    }

    [Fact]
    public async Task Checks_run_in_the_contract_order()
    {
        // 401 before 400: no credentials and an invalid body.
        Assert.Equal(401, (await _api.Send("POST", "/positions", body: new { quantityKwh = -1 }, idempotencyKey: "x")).Status);
        // 403 (role) before idempotency and 400: the admin submits garbage without a key.
        Assert.Equal("FORBIDDEN", (await _api.Send("POST", "/positions", Admin, new { quantityKwh = -1 })).Code);
        // Idempotency before 400: no key, invalid body → the key is reported.
        var noKey = await _api.Send("POST", "/positions", Ttm, new { quantityKwh = -1 });
        Assert.Equal("header:Idempotency-Key", noKey.Body!["details"]![0]!["field"]!.GetValue<string>());
        // 400 before 404: invalid quantity for a day without market.
        Assert.Equal("INVALID_QUANTITY", (await _api.Send("POST", "/positions", Ttm, new { deliveryDate = "2027-01-01", type = "OFFER", quantityKwh = 0 }, Guid.NewGuid().ToString("D"))).Code);
        // 404 before 403 (own resource): a foreign community id for a day without market.
        Assert.Equal("MARKET_NOT_FOUND", (await _api.Send("POST", "/positions", Ttm,
            new { energyCommunityId = SimulatorFactory.OtherId, deliveryDate = "2027-01-01", type = "OFFER", quantityKwh = 1 }, Guid.NewGuid().ToString("D"))).Code);
        // 403 (own resource) before 409.
        Assert.Equal("FORBIDDEN", (await _api.Send("POST", "/positions", Ttm,
            new { energyCommunityId = SimulatorFactory.OtherId, deliveryDate = Open, type = "OFFER", quantityKwh = 1 }, Guid.NewGuid().ToString("D"))).Code);
    }

    [Fact]
    public async Task Several_validation_problems_are_listed_per_field()
    {
        var answer = await _api.Send("POST", "/positions", Ttm,
            new { deliveryDate = "03.12.2026", type = "BUY", quantityKwh = 0, comment = "x" }, Guid.NewGuid().ToString("D"));

        Assert.Equal((400, "VALIDATION_FAILED"), (answer.Status, answer.Code));
        var fields = answer.Body!["details"]!.AsArray().Select(d => (d!["field"]!.GetValue<string>(), d["code"]!.GetValue<string>())).ToList();
        Assert.Contains(("/comment", "VALIDATION_FAILED"), fields);
        Assert.Contains(("/deliveryDate", "INVALID_DELIVERY_DATE"), fields);
        Assert.Contains(("/type", "INVALID_POSITION_TYPE"), fields);
        Assert.Contains(("/quantityKwh", "INVALID_QUANTITY"), fields);
    }

    [Fact]
    public async Task Price_expectation_only_for_offers_and_put_replaces_it()
    {
        var demand = await _api.Send("POST", "/positions", Ttm, new { deliveryDate = Open, type = "DEMAND", quantityKwh = 5, priceExpectationEurPerKwh = 0.1 }, Guid.NewGuid().ToString("D"));
        Assert.Equal("VALIDATION_FAILED", demand.Code);

        var offer = await _api.Send("POST", "/positions", Ttm, new { deliveryDate = Open, type = "OFFER", quantityKwh = 5, priceExpectationEurPerKwh = 0.1 }, Guid.NewGuid().ToString("D"));
        var updated = await _api.Send("PUT", $"/positions/{offer.Text("id")}", Ttm, new { quantityKwh = 6 });

        Assert.Equal(6m, updated.Body!["quantityKwh"]!.GetValue<decimal>());
        Assert.Null(updated.Body!["priceExpectationEurPerKwh"]); // missing in PUT: none afterwards

        var otherDemand = await _api.Send("POST", "/positions", Other, new { deliveryDate = Open, type = "DEMAND", quantityKwh = 5 }, Guid.NewGuid().ToString("D"));
        var priced = await _api.Send("PUT", $"/positions/{otherDemand.Text("id")}", Other, new { quantityKwh = 5, priceExpectationEurPerKwh = 0.1 });
        Assert.Equal("VALIDATION_FAILED", priced.Code);
        Assert.Null((await _api.Send("GET", $"/positions/{otherDemand.Text("id")}", Other)).Body!["priceExpectationEurPerKwh"]);
    }

    [Fact]
    public async Task A_cancelled_position_can_be_replaced_by_a_new_one()
    {
        var first = await _api.Send("POST", "/positions", Ttm, new { deliveryDate = Open, type = "OFFER", quantityKwh = 5 }, Guid.NewGuid().ToString("D"));
        await _api.Send("DELETE", $"/positions/{first.Text("id")}", Ttm);

        var second = await _api.Send("POST", "/positions", Ttm, new { deliveryDate = Open, type = "DEMAND", quantityKwh = 5 }, Guid.NewGuid().ToString("D"));

        Assert.Equal(201, second.Status); // interpretation of draft 0.3.1, see docu/data-contract.md
    }

    [Fact]
    public async Task At_market_close_positions_of_a_community_that_is_not_active_are_rejected()
    {
        var offer = await _api.Send("POST", "/positions", Ttm, new { deliveryDate = Open, type = "OFFER", quantityKwh = 30 }, Guid.NewGuid().ToString("D"));
        var demand = await _api.Send("POST", "/positions", Other, new { deliveryDate = Open, type = "DEMAND", quantityKwh = 20 }, Guid.NewGuid().ToString("D"));
        await _api.Send("PUT", $"/energy-communities/{SimulatorFactory.OtherId}/status", Admin, new { status = "SUSPENDED" });

        await _api.Send("POST", $"/markets/{Open}/close", Admin);

        var rejected = await _api.Send("GET", $"/positions/{demand.Text("id")}", Admin);
        var processed = await _api.Send("GET", $"/positions/{offer.Text("id")}", Ttm);
        var allocation = (await _api.Send("GET", $"/markets/{Open}/allocations", Ttm)).Body!.AsArray().Single()!;
        Assert.Equal(("REJECTED", "ENERGY_COMMUNITY_NOT_ACTIVE"), (rejected.Text("status"), rejected.Text("rejectionReason")));
        Assert.Equal("PROCESSED", processed.Text("status"));
        Assert.Equal(("NOT_NEEDED", 0m), (allocation["reason"]!.GetValue<string>(), allocation["allocatedKwh"]!.GetValue<decimal>()));
        Assert.Empty((await _api.Send("GET", $"/markets/{Open}/trades", Ttm)).Body!.AsArray());
    }

    [Fact]
    public async Task A_failed_settlement_keeps_positions_closed_and_close_tries_again()
    {
        const string day = "2026-12-04";
        await _api.Send("POST", "/positions", Ttm, new { deliveryDate = day, type = "OFFER", quantityKwh = 30 }, Guid.NewGuid().ToString("D"));
        await _api.Send("POST", "/positions", Other, new { deliveryDate = day, type = "DEMAND", quantityKwh = 40 }, Guid.NewGuid().ToString("D"));

        var first = await _api.Send("POST", $"/markets/{day}/close", Admin);
        var failed = await _api.Send("GET", $"/markets/{day}", Admin);
        var stillClosed = await _api.Send("GET", $"/positions?deliveryDate={day}", Ttm);
        var notSettled = await _api.Send("GET", $"/markets/{day}/trades", Ttm);
        var retry = await _api.Send("POST", $"/markets/{day}/close", Admin);
        var result = await _api.Send("GET", $"/markets/{day}/result", Admin);

        Assert.Equal(202, first.Status);
        Assert.Equal("FAILED", failed.Text("status"));
        Assert.False(string.IsNullOrEmpty(failed.Text("failureReason")));
        Assert.Equal("CLOSED", stillClosed.Body!.AsArray().Single()!["status"]!.GetValue<string>());
        Assert.Equal("MARKET_NOT_SETTLED", notSettled.Code);
        Assert.Equal((200, "SETTLED"), (retry.Status, retry.Text("status")));
        Assert.Equal(10m, result.Body!["reserve"]!["dispatchedKwh"]!.GetValue<decimal>());
    }

    [Fact]
    public async Task Quarter_hour_markets_need_an_interval_of_the_delivery_day()
    {
        const string day = "2026-12-05"; // 00:00 Vienna = 04.12. 23:00 UTC
        var key = () => Guid.NewGuid().ToString("D");

        Assert.Equal("INVALID_INTERVAL", (await _api.Send("POST", "/positions", Ttm, new { deliveryDate = day, type = "OFFER", quantityKwh = 1 }, key())).Code);
        Assert.Equal("INVALID_INTERVAL", (await _api.Send("POST", "/positions", Ttm, new { deliveryDate = day, intervalStart = "2026-12-05T23:00:00Z", type = "OFFER", quantityKwh = 1 }, key())).Code);
        Assert.Equal("INVALID_INTERVAL", (await _api.Send("POST", "/positions", Ttm, new { deliveryDate = day, intervalStart = "2026-12-05T10:10:00Z", type = "OFFER", quantityKwh = 1 }, key())).Code);
        Assert.Equal("INVALID_INTERVAL", (await _api.Send("POST", "/positions", Ttm, new { deliveryDate = Open, intervalStart = "2026-12-03T10:00:00Z", type = "OFFER", quantityKwh = 1 }, key())).Code);
        var first = await _api.Send("POST", "/positions", Ttm, new { deliveryDate = day, intervalStart = "2026-12-04T23:00:00Z", type = "OFFER", quantityKwh = 1 }, key());
        var second = await _api.Send("POST", "/positions", Ttm, new { deliveryDate = day, intervalStart = "2026-12-04T23:15:00Z", type = "OFFER", quantityKwh = 1 }, key());

        Assert.Equal((201, 201), (first.Status, second.Status)); // one position per interval
        Assert.Equal("2026-12-04T23:00:00Z", first.Text("intervalStart"));
    }

    [Fact]
    public async Task New_credentials_replace_the_old_api_key_and_tokens()
    {
        var login = await _api.Send("POST", "/auth/login", body: new { email = SimulatorFactory.TtmEmail, password = SimulatorFactory.TtmPassword });
        var credentials = await _api.Send("POST", $"/energy-communities/{SimulatorFactory.TtmId}/credentials", Admin);

        Assert.Equal(401, (await _api.Send("GET", "/me", Ttm)).Status);
        Assert.Equal(401, (await _api.Send("GET", "/me", bearer: login.Text("token"))).Status);
        Assert.Equal(200, (await _api.Send("GET", "/me", credentials.Text("apiKey"))).Status);
    }

    [Fact]
    public async Task Rejected_access_is_logged_without_credentials()
    {
        await _api.Send("GET", $"/positions?energyCommunityId={SimulatorFactory.OtherId}", Ttm);
        await _api.Send("GET", "/me", "not-a-key");

        var denied = _factory.Logs.GetSnapshot().Where(r => r.Category == "TradingPlatformSimulator.Access").ToList();
        Assert.Equal(2, denied.Count);
        Assert.All(denied, r => Assert.Equal(LogLevel.Warning, r.Level));
        Assert.Contains(denied, r => r.Message.Contains("403", StringComparison.Ordinal) && r.Message.Contains(SimulatorFactory.OtherId.ToString(), StringComparison.Ordinal)
                                     && r.Message.Contains($"community:{SimulatorFactory.TtmId}", StringComparison.Ordinal));
        Assert.All(_factory.Logs.GetSnapshot(), r => Assert.DoesNotContain(Ttm, r.Message, StringComparison.Ordinal));
        Assert.All(_factory.Logs.GetSnapshot(), r => Assert.DoesNotContain("not-a-key", r.Message, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Communities_see_only_their_own_settlement_data_and_the_admin_sees_all()
    {
        await _api.Send("POST", "/positions", Ttm, new { deliveryDate = Open, type = "OFFER", quantityKwh = 30 }, Guid.NewGuid().ToString("D"));
        await _api.Send("POST", "/positions", Other, new { deliveryDate = Open, type = "DEMAND", quantityKwh = 20 }, Guid.NewGuid().ToString("D"));
        await _api.Send("POST", $"/markets/{Open}/close", Admin);

        var own = (await _api.Send("GET", $"/markets/{Open}/trades", Ttm)).Body!.AsArray();
        var all = (await _api.Send("GET", $"/markets/{Open}/trades", Admin)).Body!.AsArray();

        Assert.All(own, t => Assert.Equal(SimulatorFactory.TtmId.ToString(), t!["energyCommunityId"]!.GetValue<string>()));
        Assert.Equal(2, all.Count);
    }
}
