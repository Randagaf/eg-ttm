# Data contracts

All interfaces leaving the EG are versioned. The trading-platform API reference is `Infos/HandelsplatformAPI.yaml` (OpenAPI draft 0.3.1); its final production version and host still need confirmation. The AIT forecast API reference is `Infos/openapi-v1.0.yaml` (OpenAPI 3.1, version **1.0.0**, frozen on 27.11.2026); hosts and API keys still need confirmation.

## Common conventions

- Energy in **kWh**, power in **kW**, prices in **EUR/kWh**.
- Timestamps in **UTC** (ISO 8601). Delivery days and deadlines are interpreted in **Europe/Vienna** time.
- Intervals are 15 minutes and must have an unambiguous start, end and timezone. A community day starts at midnight Vienna (22:00 UTC in summer, 23:00 UTC in winter) and has 92, 96 or 100 quarter hours.
- Every message carries a schema version.
- Only aggregated community data leaves the EG, never per-meter data (15-minute load profiles of members are personal data).

## 1. Trade contract (EG ↔ trading platform, IMC)

Shared by all EGs and all three IMC platforms. Schedule: v0.1 end of October, v1.0 early November (by M1). Source: course repo `docs/10-team-handelsplattform.md`, section "Datenvertrag Handel".

**Status: draft implemented as an EG-side client.** `Infos/HandelsplatformAPI.yaml` contains the OpenAPI 3.1.0 draft 0.3.1; the platform hosts and final agreed version still need confirmation. The client follows the authenticated operations available to an `ENERGY_COMMUNITY` role:

- Identity and own community profile: `GET /me`, `GET /energy-communities/{id}`, `PUT /energy-communities/{id}`.
- Markets: `GET /markets`, `GET /markets/{deliveryDate}`.
- Positions: `POST /positions`, filtered `GET /positions`, and `GET`, `PUT`, `DELETE /positions/{id}`.
- Own settlement data: `GET /markets/{deliveryDate}/allocations` and `/trades`, including the contract query filters.

The typed client (`src/EgTtm.TradingPlatform`) is disabled by default and tested against a WireMock fake; every request it sends and every answer of the fake is checked against the OpenAPI file (`OpenApiContract`). It sends `X-API-Key` and `X-Request-Id`, uses decimal JSON numbers and a caller-provided UUID `Idempotency-Key` for position submissions, and sends `intervalStart` as UTC with `Z` on a full quarter hour. Before sending it applies the contract's validation rules (`TradingContractRules`: quantity > 0, ≤ 1,000,000 and at most 3 decimals; prices 0–100 with at most 5 decimals; price expectation only for `OFFER`; profile name 1–120 / description 1–500 characters), so a request the platform would reject with 400 is never sent. It does not retry requests automatically; no live platform service is configured yet.

The EG client intentionally does not implement ADMIN operations, public EG registration, browser login/logout, or unauthenticated health probes. It omits `energyCommunityId` from EG requests and filters because the server derives the caller's community from its credentials. For exact request/response shapes, status codes and error codes, use [the draft](../Infos/HandelsplatformAPI.yaml).

### Objects named in the course material

`EnergyCommunity`, `DailyEnergyPosition`, `PowerPlant`, `DailyMarketResult`, `EnergyPurchase`, `EnergySale`.

### Outgoing: daily position (EG → platform)

One position per EG per delivery day: **either** an offer **or** a demand.

| Field | Meaning |
|---|---|
| message ID | unique per message |
| EG ID | our community |
| delivery day | day d |
| type | `offer` (`E_net > 0`) or `demand` (`E_net < 0`) |
| forecast energy | kWh, from the AIT forecast, not from actuals |
| price indication | optional, not binding |
| created / modified | timestamps |

- `E_net = 0`: no message is sent, the status is still recorded internally.
- Before market close the position can be changed or cancelled as the contract allows. After close it is immutable.

### Incoming: trade result (platform → EG)

| Field | Meaning |
|---|---|
| accepted amount | kWh |
| uncovered / unsold amount | kWh |
| price | EUR/kWh |
| status | as defined in the contract |
| market-close reference | which market close this belongs to |
| error / rejection reason | when rejected |

### Where the assignment's fields are in draft 0.3.1

| Assignment (PDF slide 9) | Contract field |
|---|---|
| EG ID | from the API key (server side); `Position.energyCommunityId`, cross-platform `communityCode` (we use `eg-ttm`) |
| delivery day | `deliveryDate` (`YYYY-MM-DD`, Vienna day) |
| type offer / demand | `type` = `OFFER` / `DEMAND` |
| forecast energy in kWh | `quantityKwh` (> 0, at most 3 decimals) |
| unique message ID | `Idempotency-Key` (UUID per business operation) and the platform's position `id` |
| created / modified | `Position.createdAt` / `updatedAt` |
| accepted amount | `Allocation.allocatedKwh` |
| uncovered / unsold amount | `Allocation.requestedKwh − allocatedKwh` with `reason` (`PARTIALLY_ALLOCATED`, `NOT_ALLOCATED`, `NOT_NEEDED`, `RESERVE_SHORTAGE`) |
| purchase / sale price | `Trade.priceEurPerKwh`, `amountEur`, `direction` (`PLATFORM_BUYS` = we sold, `PLATFORM_SELLS` = we bought) |
| trade status | `Position.status`, `Market.status` |
| market-close reference | `Market.closesAt` / `closedAt` / `settledAt`, `MarketResult.ruleVersion` |
| error / rejection reason | error `code` + `requestId`; `Position.rejectionReason`; `Market.failureReason` |

### Open questions about the trade contract

To clarify with the IMC groups; until then the simulator and the trader follow the interpretation given here.

| Question | Our interpretation until answered |
|---|---|
| How do EGs reach the three platforms (all, or one fixed platform)? Hosts are still open (`servers`) | one configurable platform (`TradingPlatform:BaseUrl`) |
| Does a `CANCELLED` position block a new `POST /positions` for the same day ("genau eine Position")? | only positions that are not `CANCELLED` count, so a type change is cancel + new submit |
| The examples `beispiele_v0.3/gueltig/` and `ungueltig/` named in the contract | not received yet; will become test fixtures |
| Version 1.0 (planned for M1) and the `/v1` path prefix | not published; we follow draft 0.3.1 |
| Is AIT matching part of the platform? (course material, Oct 2026) | no (course page 09: AIT delivers forecasts to the communities, not to the platform; matching is still open there) |
| `DELETE` of an already cancelled position after `closesAt`: 200 (idempotent) or `409 MARKET_CLOSED`? | 200 without change (the simulator does so) |
| What does `close` answer when the settlement fails? Only 200 (`SETTLED`) and 202 (`CLOSED`) are documented | 202 with the market as `CLOSED`; `GET /markets/{deliveryDate}` then shows `FAILED` |
| Top-level `code` of a 400 with one problem: the specific code (e.g. `INVALID_QUANTITY`) or `VALIDATION_FAILED`? | one problem: its specific code; several: `VALIDATION_FAILED`; `details` always per field |
| Unknown query parameters (the contract only forbids unknown body fields) | ignored |
| The check order ("Alle anderen Endpoints: 401 → 429 → 403 …") allows `429` on every endpoint, but only registration and login document a `429` response | the client handles `429` with `Retry-After` on every call; our tests accept an undocumented `429` only on `GET /markets/{deliveryDate}` |

## 2. Analytics interface (EG ↔ AIT)

Two directions (course page 09 "Team Prognose"):

- **AIT → EG, daily totals:** the EG provides **daily totals / daily profile of the community** ("Tagessummen/Tagesprofil"), role-protected, with a dedicated client for AIT. Due at **M2 (20.11.2026)**. After M2, AIT gets our data only through this interface (its read access to the reference tenants ended with M2). **Status: format not agreed with AIT yet** (see the reference below). Decided 11.12. (decision #41): AIT calls the data cache under **`/ait/v1/…`** (its own version, separate from our internal API `/api/v1`) through its own Ingress `https://eg-ttm-ait.machasing.com` (only `/ait/` is forwarded) with a token of our OIDC client `eg-ttm-ait` (`client_credentials`, no roles; checked as in § 5). **Built 12.12. (decision #45): a provisional route with the community's 15-minute values** ([below](#ait-profile-route-v1-provisional-ait--eg)), until the format is agreed with AIT (roadmap WP-10, WP-38, WP-39).
- **EG → AIT, forecast:** the EG fetches the day-ahead forecast for delivery day D. **Status: client built** (11.12., `src/EgTtm.Trader/AitForecast.cs`, tested against a contract-checked fake; decision #44), switched on with `Trader:Forecast=Ait` once AIT gives us a host and our API key; until then the trader uses its simulated forecast (decision #29). The position uses AIT's `netKwh`.

### Forecast API v1.0 (EG → AIT)

Source: `Infos/openapi-v1.0.yaml` ("AIT Prognose-Service – REST-Vertrag", 1.0.0 of 27.11.2026, frozen; later changes only additive). The same contract for **all three** AIT forecast services. Its only `servers` entry is `http://localhost:8080` (devkit): the cluster hosts are not published yet.

- **Authentication:** `Authorization: Bearer <API key>`, **one API key per EG team, bound to exactly one `communityId`**; in the cluster only over HTTPS. The key is a secret (trader's Kubernetes Secret, like the trading API key).
- **Asynchronous:** create a job with `POST /v1/forecasts`, fetch status and result with `GET /v1/forecasts/{requestId}`.
- **Idempotent:** the caller generates `requestId` (UUID). The same `requestId` with the same body returns the existing job (`200`, body as for `GET`); with a different body `409`. Results are persistent and immutable.
- **Time logic:** the delivery day is a local day in Europe/Vienna. For every D the forecast is made as of **D−1 12:00 Vienna**: only readings up to D−2 (`dataUntil ≤ deliveryDay − 2`) and only weather forecasts known then. Past delivery days are allowed (backtest).

| Operation | Request | Answers |
|---|---|---|
| `POST /v1/forecasts` | `{ "requestId": "<uuid>", "communityId": "eg-ttm", "deliveryDay": "YYYY-MM-DD" }`, no other fields (`additionalProperties: false`) | `202` new job: `{ requestId, status: "PENDING", statusUrl }` + header `Location`; `200` same job already exists; `400` invalid JSON, field or date; `401` no or invalid key; `403` `communityId` does not belong to the key; `404` community unknown ("no master data received"); `409` same `requestId`, other body; `422` delivery day not forecastable (more than one day after the service's current date, or earlier than 7 days after the start of the history) |
| `GET /v1/forecasts/{requestId}` | — | `200` job: `{ requestId, communityId, deliveryDay, status, receivedAt, completedAt, result, error }`, `status` = `PENDING` / `DONE` / `FAILED`, `result` set exactly when `DONE`, `error` (problem object) exactly when `FAILED`; `401`; `404` unknown **or another community's** job (no hint which) |

`result` (`ForecastResult`):

| Field | Meaning |
|---|---|
| `consumptionKwh` | Σ consumption (`1-1:1.9.0 G.01`) of the delivery day |
| `productionKwh` | Σ production (`1-1:2.9.0 G.01`) of the delivery day |
| `netKwh` | **surplus (`P.01T`) − shortfall (consumption − `G.03`)**; > 0 offer, < 0 demand. The contract says explicitly: **not** production − consumption (see the open question below) |
| `uncertainty` | optional: `netKwhLower`, `netKwhUpper`, `level` (0 < level < 1) |
| `quality` | required: `backtestMaeNetKwh` (MAE of net in the backtest, `null` exactly when `backtestDays` = 0), `backtestDays` |
| `modelVersion`, `dataUntil`, `weatherSource`, `weatherFallback` | model version; last measurement day used (≤ D−2); e.g. `open-meteo`, `geosphere`, `fallback`; `true` when substitute weather data was used |
| `intervals` | optional (stretch goal): 15-minute slots with `start` (ISO 8601, Vienna with offset), `consumptionKwh`, `productionKwh`, `netKwh` |

Errors are Problem Details (RFC 9457, `application/problem+json`: `type`, `title`, `status`, optional `detail`, `instance`; never input data or secrets). Example `type`s: `…/problems/foreign-community`, `unknown-community`, `request-id-conflict`, `delivery-day-out-of-range`, `insufficient-history`, `invalid-request`, `unauthorized`, `forecast-not-found`.

How the fields map to the assignment (PDF slide 8, R-FC-2): consumption, production and net → `consumptionKwh`, `productionKwh`, `netKwh`; model/forecast version → `modelVersion` (+ `dataUntil`); quality/uncertainty → `quality`, `uncertainty`; creation time → `completedAt`.

### Open questions about the AIT interface

| Question | Our interpretation until answered |
|---|---|
| Which of the three AIT services do we use, under which host, and who issues our API key? | none configured; the trader keeps the simulated forecast |
| `netKwh` = `P.01T` − (consumption − `G.03`) = `G.01T` − consumption (contributed production) differs from the assignment's `E_net = E_prod − E_cons` (slide 6) and from our `PositionPlanner`, which uses measured production `G.01`. Which one is the position? | **decided 11.12. (decision #44): the position uses AIT's `netKwh`**; consumption and production are stored and shown too. The simulated forecast keeps production − consumption. The difference is the rounding of the allocation plus any participation factor below 1 |
| How does AIT get our history and master data (`404` "no master data received")? Through our daily-totals interface (course page 09), a push from us, or something else? | our proposal: AIT reads our provisional profile route (below); master data beyond the community ID we do not hand over (data minimisation). Open with AIT; part of WP-10 |
| `communityId` for us: the tenant name `eg-ttm` (the contract's example uses `eg-lehrende`)? | `eg-ttm` |

### AIT profile route v1 (provisional, AIT → EG)

Built 12.12.2026 (decision #45) so that AIT can read our data before the format is agreed: it follows our proposals below where they are settled on our side, and changes to the agreed format as long as AIT does not use it yet, afterwards only additively.

`GET /ait/v1/community/profile?from=YYYY-MM-DD&to=YYYY-MM-DD` on the data cache; from outside `https://eg-ttm-ait.machasing.com/ait/v1/community/profile` (Ingress on since 12.12., live with the next deploy of `master`; decision #46).

- **Authentication:** `Authorization: Bearer <OctoMesh access token>` of our client `eg-ttm-ait` (token from `https://connect.machasing.com/connect/token`, `client_credentials`, `scope=octo_api`, `acr_values=tenant:eg-ttm`), checked as in § 5. Only the caller `ait`; our own services' keys get `403`.
- **Period:** Vienna days `from` to `to` inclusive, at most **31 days** per request (`DataCacheApi.AitMaxProfileDays`).
- **Content:** community totals only: per quarter hour and register the sum over all metering points. No metering point, no master data. Registers: consumption `1-1:1.9.0 G.01`, production `1-1:2.9.0 G.01`, `1-1:2.9.0 G.03`, `1-1:2.9.0 G.01T`, `1-1:2.9.0 P.01T` (AIT's `netKwh` = `P.01T` − (consumption − `G.03`)). Daily totals are the sum of a day's intervals.
- **Source:** the same read-through as the dashboard: frozen and complete days from the day cache, the others live from OctoMesh.

```json
{ "communityId": "eg-ttm", "from": "2026-11-02", "to": "2026-11-02", "timeZone": "Europe/Vienna",
  "unit": "kWh", "intervalMinutes": 15,
  "registers": ["1-1:1.9.0 G.01", "1-1:2.9.0 G.01", "1-1:2.9.0 G.03", "1-1:2.9.0 G.01T", "1-1:2.9.0 P.01T"],
  "days": [ { "day": "2026-11-02", "final": true, "slots": 96,
              "valueCounts": { "1-1:1.9.0 G.01": 96, "1-1:2.9.0 G.01": 96, "1-1:2.9.0 G.03": 96, "1-1:2.9.0 G.01T": 96, "1-1:2.9.0 P.01T": 96 },
              "intervals": [ { "start": "2026-11-02T00:00:00+01:00", "end": "2026-11-02T00:15:00+01:00",
                               "kwh": { "1-1:1.9.0 G.01": 4.21, "1-1:2.9.0 G.01": 0, "1-1:2.9.0 G.03": 0, "1-1:2.9.0 G.01T": 0, "1-1:2.9.0 P.01T": 0 } },
                             "… 95 more" ],
              "error": null } ] }
```

| Field | Meaning |
|---|---|
| `communityId` | our community (the tenant), the `communityId` of the forecast contract |
| `registers` | the keys of every `kwh` object, in this order |
| `days[]` | every day of the period once, in order |
| `final` | the reporting deadline (06:00 Vienna on the next day) has passed; values arriving later are late corrections. Before that the day may still change |
| `slots` | quarter hours of the day: 96, 92 when summer time starts, 100 when it ends |
| `valueCounts` | per register the quarter hours that have a value; fewer than `slots` = gaps (e.g. the D+1 allocation G.03/G.01T/P.01T missing) |
| `intervals[]` | every quarter hour [`start`, `end`) in Vienna time with offset (ISO 8601, like the forecast contract's `intervals`); `kwh` per register, `null` = no value |
| `error` | set when this day could not be read (fixed text, no internal details); then `intervals` and `valueCounts` are `null` and the other days are still answered |

Errors: `400 VALIDATION_FAILED` (missing or invalid day, `from` after `to`, more than 31 days), `401 UNAUTHORIZED` with `WWW-Authenticate: Bearer`, `403 FORBIDDEN` (not the caller `ait`), `503 UPSTREAM_ERROR` (signing keys unreachable); body `{ code, message, requestId }` as in § 5 (not Problem Details yet: question 5 below). Every answered request leaves one line in the log category `EgTtm.DataCache.Access` (path, period, request ID, caller, days, unreadable days; T40).

### Questions to agree with AIT on the daily totals (roadmap step 3)

To settle with AIT; the provisional route above (decision #45) is changed to the answers. The right column is our proposal; it follows the course example below and what the data cache already computes.

| # | Question | Our proposal |
|---|---|---|
| 1 | Which registers do you need? | consumption `1-1:1.9.0 G.01`, production `1-1:2.9.0 G.01`, `G.01T`, `G.03`, `P.01T` (your `netKwh` needs `P.01T`, consumption and `G.03`); never per metering point |
| 2 | Daily totals, a 96-slot profile, or both? | daily totals per Vienna day; the 15-minute community profile (92/96/100 slots on DST days) as a second route if your model needs it |
| 3 | Period per request, largest range, how far back? | `from`/`to` (Vienna days, inclusive), at most 92 days per request (our `Data:MaxRangeDays`), history from the first day of our tenant's data |
| 4 | Missing and late values: how do you want to see data quality? | per day and register the value count (`expected`/`received`), a quality level (complete, gaps, missing), and whether the day is final (after 06:00 Vienna on d+1) or may still change |
| 5 | Error format? | `application/problem+json` like your forecast contract (`type`, `title`, `status`, `detail`, `instance`), never input data |
| 6 | Authentication and how the secret reaches you | `Authorization: Bearer` with an OctoMesh token of our client `eg-ttm-ait` (`client_credentials`, `scope=octo_api`, `acr_values=tenant:eg-ttm`); the client secret handed over in person in the lab, never by chat, ticket or repo (course page 13) |
| 7 | Address | `https://eg-ttm-ait.machasing.com/ait/v1/…` (only this path is public) |
| 8 | How often and when do you call? | so we can size the rate limit (now 5 requests/s per client IP) and know when our data must be final (your forecast for D uses data up to D−2) |
| 9 | Versioning | path version `/ait/v1`; later changes only additive, like your contract |

### Reference: the course example "Tagessummen" (not a contract)

The course repo has a starting point (`Infos/ExampleProject/beispiele/tagessummen`, Python/FastAPI) that we can mirror; fields, units, error cases and authentication still have to be agreed with AIT.

`GET /tagessummen?von=2026-11-02&bis=2026-11-02` (at most 31 days, header `X-API-Key` as a placeholder for real authentication). Shape of the answer, with the real values of our tenant for that day:

```json
{ "mandant": "eg-ttm", "zeitzone": "Europe/Vienna", "version": "1.0",
  "tage": [ { "datum": "2026-11-02", "viertelstunden": 96,
              "register": { "1-1:1.9.0 G.01":  { "kwh": 497.874, "anzahl_werte": 2400 },
                            "1-1:2.9.0 G.01":  { "kwh": 450.397, "anzahl_werte": 576 },
                            "1-1:2.9.0 G.03":  { "kwh": 122.990, "anzahl_werte": 2400 },
                            "1-1:2.9.0 G.01T": { "kwh": 450.284, "anzahl_werte": 576 },
                            "1-1:2.9.0 P.01T": { "kwh": 327.294, "anzahl_werte": 576 } } } ] }
```

It sums the 15-minute archive per **Vienna** calendar day and register, like our `DailyBalance` (`EgDashboard.Core`) via `OctoMeshEnergyDataSource.GetDailyBalanceAsync`. Still open for M2 according to the course page: real authentication (check the caller's OctoMesh token: issuer, tenant, role, or a pipeline with `requiredRoles`), which registers AIT really needs, daily totals vs. 96-slot profile, handling of missing or late values (data quality), observability.

## 3. OctoMesh adapter (EG → lab platform)

Route base: `https://adapter-<tenant>.machasing.com/<tenant>/<route>`, all `POST` with `Authorization: Bearer <token>` and a JSON body. Token via `client_credentials`, `scope=octo_api`, `acr_values=tenant:<tenant>` (without either: HTTP 401). Available to groups from lab 4b (~04.12.); details: course repo `docs/05-eigene-zaehler.md`.

| Route | Purpose |
|---|---|
| `POST /registerMeteringPoint` | register an own metering point: `{ "meteringPointNumber": "AT009998…" (33 characters, reserved range), "direction": "consumption" \| "production", "displayName": "…" }`, optional `participationFrom`, `participationFactor`. Repeating it creates nothing new (`created: false`) |
| `POST /meterReadings` | report values: `{ "readings": [ { "meteringPointNumber", "direction", "values": [ { "from", "to", "kWh" } ] } ] }`, boundaries on the 15-minute grid in UTC, several meters and slots per call |
| `POST /communityBalance` | preliminary balance, writes nothing, lags about 1 minute: `{ "slots": 4 }`, optionally `"meteringPoints": [ … ]`; role `MeterReporter` or `EnergyCommunityReporting` |

- The result is in the field **`status`** (`ok`, `partial`, `error`), not in the HTTP code: the routes answer 200 even on partial failure.
- Values for a day are accepted only until **D+1 06:00 Vienna**; afterwards the day is rejected with `DAY_FROZEN` (`frozenUntil` names the limit).
- Access: no token → 401; token without the route's role → 403; client of another community → 403; role `MeterReporter` → 200. Manual corrections (`/manualMeteringEntry`) need `EnergyCommunityManagement`.

## 4. OctoMesh GraphQL (read, our own tenant)

The offline dashboard reads tenant `eg-ttm` from `https://assets.machasing.com/tenants/eg-ttm/GraphQL` with the client `eg-ttm-api`. This is OctoMesh's interface, not one we define. The table records what we checked against the tenant on 15.11.2026; the schema may change with platform upgrades (rerun the live tests, see [testing.md](testing.md)).

| Topic | Finding |
|---|---|
| Token | `POST https://connect.machasing.com/connect/token`, form `grant_type=client_credentials`, `client_id`, `client_secret`, `scope=octo_api`, `acr_values=tenant:eg-ttm`; answer `access_token`, `expires_in` (3600 s). Wrong credentials: HTTP 400 with an OAuth `error` (e.g. `invalid_client`). The identity service also answered **HTTP 503** for a short while on 15.11.2026 |
| Queries | under `runtime` with the **singular** field name: `energyCommunityConsumer`, `energyCommunityProducer`, `energyCommunityCustomer`, `basicEnergyOperatingFacility`, `basicEnergyEnergyMeasurement` (the plural fields belong to mutations). Paging with `first`/`after`, `totalCount`, `pageInfo { hasNextPage endCursor }` |
| Associations | need `ckTypeIds`: consumer/producer `parent(ckTypeIds: ["Basic.Energy/OperatingFacility"])`, facility `customer(ckTypeIds: ["EnergyCommunity/Customer"])`, metering point `children(ckTypeIds: ["Basic.Energy/EnergyMeasurement"])` (register anchors with `obisCode`; anchor well-known name `<meteringPointRtId>_<obisCode>`), `periods(ckTypeIds: ["EnergyCommunity/ParticipationPeriod"])` with `timeRange { from to }`. Associations accept `first` |
| Metering point attributes | `meteringPointNumber`, `name`, `state` (`NEW`, `ACTIVE`, `INACTIVE`, `DELETED`), `partitionFactor`, `meteringDataSource` (`EDA`, `SIMULATED`, `SELF_REPORTED`); consumer `energyConsumption`; producer `energyProductionCapacity`, `productionType` (`SOLAR`, `HEP`, `WIND`, …) |
| Archives | `ec…a01` `energy-measurements` (15 min, base), `a02` hourly, `a03` daily (Vienna calendar days), `a04` weekly, `a05` monthly, `a06` yearly. Discover them with `streamData { coverageFor(rtId: "…") { archiveRtId rtWellKnownName isBase bucketSizeMs availableFrom availableTo } }` |
| 15-minute rows (`a01`) | `simple` query, columns `window_start`, `window_end`, `amount.value`, `amount.unit` (`KWh`), `obisCode`, `dataQuality`; row `rtId` = anchor, `timestamp` = slot end |
| Data quality | `L1`/`L2`/`L3` in the time series; the GraphQL enum of the entity spells it `L_1`/`L_2`/`L_3`. Only L1 and L2 may be billed |
| Grouping (`a01`) | `groupingAggregation` with `groupByColumnPaths` (`obisCode`, `window_start`, `dataQuality`) and `columnPaths` `{ attributePath: "amount.value", aggregationType: SUM / COUNT }` → result columns `amountvalue_sum`, `amountvalue_count` |
| Rollups (`a02`–`a06`) | only `Amount.Value` and `DataQuality` are rolled up (`amountvalue_sum`, `amountvalue_max`, `dataquality_max`; see `rollupQueryMetadata(rtId:)`), **per anchor**: there is no `obisCode` column. **Not used by us:** a `simple` query on `a03` ignored the `rtIds` filter, and its sums did not match the 15-minute values (about twice as high for 02.11.2026) |
| Paging of rows | `rows(first, after)` was only stable with a `sortOrder` on a unique key (`window_start` + `rtId`); without it pages overlapped (111 unique rows out of 204 in the test). Fixed in OctoMesh 3.5.77 (lab since 17.11.2026): pages now have a fixed order by time, then `rtId`, and `sortOrder` is optional. We keep sending it |
| Errors | execution errors with HTTP 200 in `errors` (e.g. `ASSET1004 Invalid column paths`); schema validation errors with HTTP 400 and `errors` (e.g. `PROVIDED_NON_NULL_ARGUMENTS`) |
| Rounding | the D+1 allocation rounds down to 0.001 kWh per quarter hour, so G.01T is slightly below G.01 (course page 04): not a gap |
| Data | simulated values have floating-point noise (e.g. `2.2e-16`): we round to 6 decimals. On 15.11.2026 the D+1 allocation (G.03, G.01T, P.01T) was missing for 11.–14.11. although those days were past the cut-off; earlier days were complete |

The queries the dashboard sends are in `src/EgDashboard.OctoMesh/Queries.cs`.

**Security note:** the generic interface is coarse. With this client the schema also offers system types (identity users, clients, secrets queries, …). The dashboard only sends the queries listed above, and its client refuses mutations. For the AIT interface (§ 2) this means: give AIT a curated, role-protected endpoint, never direct GraphQL access.

## 5. Internal API of the data cache (v1)

Between our own services ([architecture.md](architecture.md#internal-apis-version-1)); implemented by the data cache service (`src/EgTtm.DataCache/Api/`), shapes and routes in `src/EgTtm.DataCache.Contracts` (shared by the callers). Base path `/api/v1`, JSON (camelCase), days are Vienna days (`YYYY-MM-DD`), times UTC (RFC 3339), energy in kWh.

**Authentication:** header `X-Api-Key` with the key of the calling service (`InternalApi:Callers:<caller>`, one key per service, at least 24 characters, from a Kubernetes Secret). **AIT** (caller `ait`) instead sends `Authorization: Bearer <OctoMesh access token>` of our client `eg-ttm-ait` (`client_credentials`, `acr_values=tenant:eg-ttm`; decision #41): the data cache checks signature (RS256, keys from the issuer's discovery), issuer, lifetime, optionally audience, then `tenant_id` = `eg-ttm` and the client ID (decision #42). A request with both headers is refused. Missing, unknown or invalid key or token: `401 UNAUTHORIZED` (with `WWW-Authenticate: Bearer` for tokens); a known caller on an endpoint it may not use: `403 FORBIDDEN`; signing keys not reachable: `503 UPSTREAM_ERROR` with `upstreamKind` `Identity`. Rejections are logged (category `EgTtm.DataCache.Access`: status, request ID, caller, reason, endpoint, remote address; never the key or token). `ait` may use none of the endpoints below; its own route is in [§ 2](#ait-profile-route-v1-provisional-ait--eg). The data cache has no user login; the service is only reachable inside the cluster (ClusterIP, no Ingress). `X-Request-Id` (1–128 characters) is taken over or created and returned in the header and in every error body `{ code, message, requestId }`; the dashboard sends its own, so one ID connects both logs.

| Endpoint | Callers | Answer |
|---|---|---|
| `GET /api/v1/community/daily-balances?from=&to=` | dashboard, trader | `DayRangeDto<DailyBalanceDto>`: per day community totals (consumption, production, G.03, G.01T, P.01T, shortfall, net, D, U), `frozen`, `allocated`, the allocation check, register totals with value counts; per day either `data` + `source` (`Live`/`Memory`/`Cache`, `retrievedAt`) or `error` |
| `GET /api/v1/community/day-profile?date=` | dashboard, trader | `DayProfileDto`: every quarter hour of the day (92/96/100) with community totals per register |
| `GET /api/v1/community/quality?from=&to=` | dashboard | `DayRangeDto<DayQualityDto>`: expected/received/missing values per register and quality level |
| `GET /api/v1/metering-points` | **dashboard only** | master data of all metering points (personal data) |
| `GET /api/v1/metering-points/{rtId}/values?date=` | **dashboard only** | 15-minute values per register of one metering point, with gaps (personal data); `404 NOT_FOUND` for an unknown rtId |
| `GET /api/v1/status` | **dashboard only** | `DataCacheStatusDto` for the status page: `octoMeshReachable` (null before the first call), `lastSuccess` / `lastFailure` (time, operation, error kind, message), tenant, client ID, GraphQL and token URL, cache statistics (enabled, path, entries, bytes, oldest, newest), cut-off, time zone, latest frozen day. Never the client secret |
| `POST /api/v1/cache/clear` | **dashboard only** | empties the day cache (needed after a simulation reset); `CacheClearedDto` with the number of removed entries; logged with caller and request ID |

Errors: `400 VALIDATION_FAILED` (missing or invalid day, range end before start, more than `Data:MaxRangeDays` days), `502 UPSTREAM_ERROR` when OctoMesh fails for a single-value request, with `upstreamKind` in the error body (`Unreachable`, `Authentication`, `Authorization`, `Http`, `GraphQl`, `InvalidResponse`, …: the kind of OctoMesh failure, so the dashboard can show the right hint; ranges report failed days per day in `error`). Changes that break callers need a new version (`/api/v2`).

## 6. Internal API of the trader (v1)

Implemented in `src/EgTtm.Trader` (`TraderHost.cs`), shapes in `src/EgTtm.Trader.Contracts`. Base path `/api/v1`, JSON, header `X-Api-Key` per calling service (`Trader:Callers:dashboard`, `Trader:Callers:operator`, at least 24 characters), 401/403 logged (category `EgTtm.Trader.Access`) without the key, `X-Request-Id` passed through, error body `{ code, message, requestId }`.

| Endpoint | Callers | Answer |
|---|---|---|
| `GET /api/v1/positions?from=&to=` | dashboard, operator | delivery days with stored state (at most 366 days) |
| `GET /api/v1/positions/{deliveryDate}` | dashboard, operator | one `DeliveryDayDto`; `404 NOT_FOUND` when the trader has nothing for the day |
| `POST /api/v1/runs?deliveryDate=` | **operator only** | plans the day (default: the next delivery day) and fetches the results of all unfinished days → `RunResultDto`; `409 PLATFORM_NOT_CONFIGURED` when no trading platform is configured (nothing planned or sent) |

`DeliveryDayDto`: `status` (`NO_MARKET`, `FORECAST_UNAVAILABLE`, `ZERO_POSITION`, `PENDING_SUBMISSION`, `SUBMITTED`, `TOO_LATE`, `CLOSED`, `SETTLED`, `REJECTED`, `MARKET_FAILED`, `ERROR`) with `statusReason`; `forecast` (`source` `AIT` or `SIMULATED`, `version` = model version, `productionKwh`, `consumptionKwh`, `basedOn` = last day of data (AIT: `dataUntil`), `retrievedAt`, `netKwh` (AIT's net, used for the position), `ait` (`requestId`, `backtestMaeNetKwh`, `backtestDays`, `netKwhLower`, `netKwhUpper`, `uncertaintyLevel`, `weatherSource`, `weatherFallback`), `fallbackReason` (why the simulated forecast stood in for AIT)); `netKwh`, `positionType`, `quantityKwh`; `platform` (position ID, idempotency key, platform status, rejection reason); `market` (status, `closesAt`, `closedAt`, `settledAt`, `failureReason`); `settlement` (requested, allocated, not allocated kWh, reason, amount, trades with direction, price, amount); `lastError` (code, message, request ID); `history` (every step with time).
