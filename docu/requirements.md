# Requirements traceability

Every requirement we were given, where it comes from, and how we meet it (implementation and test) or what is still open. **Update this page in the same change as the code or doc that affects a row.** Status values: **done** (built and tested), **partial**, **open**, **n/a** (not our job, with the reason). First version 02.12.2026.

Sources:

| Key | Source |
|---|---|
| PDF | `Infos/VSYS_EG_WS26.pdf`, assignment "Semesterprojekt Energiegemeinschaften" (slide number) |
| C08, C03, C04, C10 | course repo `Infos/ExampleProject/docs/08-team-energiegemeinschaft.md`, `03-…-fachlich.md`, `04-daten-und-simulation.md`, `10-team-handelsplattform.md` (checked against the state of 11.12.2026, commit `f33b111`) |
| API | trade contract `Infos/HandelsplatformAPI.yaml`, OpenAPI 3.1, draft **0.3.1** (section of the description) |
| AIT | forecast contract `Infos/openapi-v1.0.yaml`, OpenAPI 3.1, version **1.0.0** (27.11.2026, frozen) |
| INF | infra onboarding and service catalogue (26.11.2026), summarised in [lab-platform.md](lab-platform.md) |
| C13 | course repo `docs/13-eigener-oidc-client.md` (11.12.2026, also `Infos/13-eigener-oidc-client.pdf`) and the matching change of `docs/02-zugang.md` |
| T15 | tasks due 15.01.2027, received 11.12.2026 (numbered 1–6 in [lab-platform.md](lab-platform.md#tasks-until-15012027-received-11122026)) |
| LAB | tasks from the lab of 27.11.2026 ([lab-platform.md](lab-platform.md#tasks-from-the-lab-of-27112026-until-the-next-lab)) |

## 1. Scope and system boundary

| ID | Requirement | Source | Status | Implementation / test or next step |
|---|---|---|---|---|
| R-SB-1 | Smart meters talk only to their own EG; analytics and trading get no access to single meters | PDF 3, 16 | partial | meters report to OctoMesh in our tenant; the trader sends only community totals (planned trader service, [architecture.md](architecture.md#target-design-three-services)) |
| R-SB-2 | Analytics and trading receive **only the agreed aggregated data** (data minimisation) | PDF 11, 16 | partial | data cache API gives the trader community totals only, per-meter endpoints are dashboard-only (`Per_meter_data_is_only_for_the_dashboard_and_a_trader_attempt_is_logged`); the trader sends the platform only the community position (`TraderService`, tests against the simulator); AIT: the forecast request v1.0 carries only `requestId`, `communityId`, `deliveryDay` (no data); AIT gets only the community's 15-minute totals per register from `/ait/v1/community/profile`, no metering point and no master data (`No_per_meter_data_is_read_or_returned`, provisional format, decision #45) |
| R-SB-3 | Not our job: market pricing, allocation between communities, cluster operation, analytics model, trading of single members | PDF 16 | n/a | done by IMC, infra team, AIT |

## 2. Metering points and readings

| ID | Requirement | Source | Status | Implementation / test or next step |
|---|---|---|---|---|
| R-MP-1 | Master data: globally unique ID, EG assignment, type (consumer/producer/prosumer), position, technical status, activation/deactivation date, change history | PDF 4 | partial | read and shown from OctoMesh (`MeteringPoint`, page `/metering-points`); change history not shown yet |
| R-MP-2 | Management functions: create, show, change, check assignment, deactivate, trace history | PDF 4, 10 | open | dashboard is read-only today; own meters via adapter `registerMeteringPoint` (lab 4b); management UI is a roadmap item |
| R-MP-3 | Own metering points in the reserved range `AT009998…` (33 characters), e.g. a battery as two meters | C08 (lab 4b), C03 | open | lab 4b, adapter routes in [data-contract.md § 3](data-contract.md#3-octomesh-adapter-eg--lab-platform) |
| R-MP-4 | Optional: own **simulated** metering points (e.g. more PV): created in the EC app, data source `Simulated` and status `Active` set in the Studio, participation period created per GraphQL mutation; values from the next simulation run | C04 (23.11.2026) | open (optional) | manual steps, summary in [lab-platform.md](lab-platform.md#own-simulated-metering-points); the dashboard itself never writes (decision #5) |
| R-RD-1 | Readings accepted only for known and **active** metering points | PDF 5, 13 | partial | enforced by the OctoMesh adapter for simulated and adapter readings; our own test with invalid reference data still open |
| R-RD-2 | Intervals (start, end, time zone) unambiguous; energy in kWh, power in kW | PDF 5 | partial | Vienna days as UTC ranges with 92/96/100 slots (`CommunityCalendar`, `CommunityCalendarTests`) |
| R-RD-3 | Idempotent ingestion: a duplicate reading is aggregated once | PDF 5, 12, 13 | partial | `MeteringPointDay` counts one value per slot (`MeteringPointDayTests`); ingestion itself is OctoMesh's |
| R-RD-4 | Gaps are flagged, lower data quality and are visible in the dashboard | PDF 5, 13 | done | `GapFinder`, `DataQuality`, page `/quality` (`GapFinderTests`, `DataQualityTests`, page tests) |
| R-RD-5 | Corrections stay traceable (versioned) and trigger recalculation | PDF 5, 12 | partial | frozen-day rule: open days are re-read, frozen days cached; versioned history of corrections open |
| R-RD-6 | Simulated, estimated and valid values are distinguishable | PDF 5 | done | quality levels L1/L2/L3 per register (`DataQuality`), shown per day and per metering point |
| R-RD-8 | **Our job** (not the platform's): detect gaps and inconsistencies of the D+1 allocation (missing days, missing quarter hours, Σ `G.03` ≠ Σ (`G.01T` − `P.01T`)), show them in the dashboard and report them to the course staff (day, tenant, register, anchor, never a token); the platform catches up missing days, we never run the allocation | C08 "Zuständigkeiten" (17.11.2026) | done | missing days and quarter hours: `DataQuality`, `GapFinder`, page `/quality`; Σ `G.03` = Σ (`G.01T` − `P.01T`) per day and quarter hour: `AllocationConsistency` (`AllocationConsistencyTests`), shown on `/quality` and `/day` with a report text for the course staff (page tests); reporting itself is done by a team member; the allocation rounds down to 0.001 kWh per quarter hour, so `G.01T` slightly below `G.01` is not an error |
| R-RD-7 | Automated validation with valid **and** invalid reference datasets | PDF 5 | partial | reference responses in `tests/EgDashboard.OctoMesh.Tests/Fixtures`; invalid reading datasets open (with own meters, lab 4b) |

## 3. Aggregation, forecast, position

| ID | Requirement | Source | Status | Implementation / test or next step |
|---|---|---|---|---|
| R-AG-1 | Quarter-hour and daily sums of consumption and production; basis for analytics and review | PDF 6 | done | `DailyBalance`, `DayProfile` (Core tests) |
| R-AG-2 | Daily balance from the D+1 allocation (lab 4a) | C08 | done | `DailyBalance` from G.03, G.01T, P.01T |
| R-AG-3 | Coverage ratio D and surplus ratio U | C03, C08 | done | `BalanceSummary` (`DailyBalanceTests`) |
| R-FC-1 | Forecast request: EG ID, period and time zone, aggregated load and production profiles, optional context | PDF 8; AIT | partial | contract v1.0: `POST /v1/forecasts` with `requestId`, `communityId`, `deliveryDay` (Vienna day), polling `GET /v1/forecasts/{requestId}`: client built (`AitForecastSource`, decision #44), every request and answer checked against `Infos/openapi-v1.0.yaml` (`AitForecastTests`); open: AIT host and our API key (live use), the profiles reach AIT through our provisional route `/ait/v1/community/profile` (15-minute values, decision #45, `AitProfileTests`; format still to agree, WP-10) |
| R-FC-2 | Forecast answer used: consumption, production, net energy, model/forecast version, quality/uncertainty | PDF 8; AIT | done | `consumptionKwh`, `productionKwh`, `netKwh` (used for the position), `modelVersion`, `dataUntil`, `quality` (backtest MAE, days), `uncertainty`, weather source stored per delivery day and shown on the page "Trading" (`AitForecastTests`, `TradingPageTests`); the result is checked before use (own job, day, `dataUntil` ≤ D−2, plausible totals) |
| R-FC-3 | Analytics outage: defined fallback or traceable error | PDF 13 | done | AIT down, `5xx`, `401`/`403`, unknown community, `422`, job `FAILED` or still pending, implausible result: with `Ait:Fallback=Simulated` the simulated forecast with the reason (`fallbackReason`, warning on the page), without fallback status `FORECAST_UNAVAILABLE` with the reason and no position (`AitForecastTests`, `Analytics_outage_gives_a_traceable_status_and_no_position`); an open position stays |
| R-PO-1 | `E_net,d = E_prod,d − E_cons,d` from the **forecast**, not from actuals | PDF 6, 7 | done | `PositionPlanner.Plan` on the forecast; with AIT `E_net` = AIT's `netKwh` (= contributed production − consumption; decision #44), with the simulated forecast production − consumption (actuals of d − 7, marked `SIMULATED`); `PositionPlannerTests`, `AitForecastTests` |
| R-PO-2 | Positive → offer, negative → demand, 0 → no trade message, status still traceable | PDF 6, 13 | done | rounded to 0.001 kWh; status `ZERO_POSITION` with history; tests `MandatoryScenarioTests` (trader against the simulator) |
| R-PO-3 | At most one position per EG and delivery day | PDF 6; API "Allgemeine Konventionen" | done | one state per delivery day in the trader store; repeated runs send nothing new; `POSITION_ALREADY_EXISTS` → adopt the existing position (`Forecast_surplus_reports_exactly_one_offer`) |
| R-PO-4 | Before market close: change or cancel as the contract allows; after close the trade is immutable | PDF 7, 13 | done | before `closesAt`: `PUT` (quantity), cancel + new (type change), cancel (now 0); afterwards nothing is sent, the note goes into the history (`Correction_before_close…`, `Correction_after_close…`) |
| R-PO-5 | Corrected actuals update history and deviation analysis, never a closed trade | PDF 7, 13; C08 M4 | open | deviation position vs. actuals (M4) |
| R-PO-6 | Daily position from the AIT forecast to the trading platform (test market) | C08 M3; T15 (1, 2) | open | M3, see [roadmap.md](roadmap.md) |

## 4. Trading platform (contract draft 0.3.1)

Duties of **our EG as a client**. The complete contract (also the platform side) is implemented by the local simulator so that our client is tested against the real rules.

| ID | Requirement | Source | Status | Implementation / test or next step |
|---|---|---|---|---|
| R-TP-1 | Outgoing message: EG ID, delivery day, type offer/demand, forecast kWh, unique message ID, created/modified time | PDF 9 | done | trader sends `TradingPositionRequest` (EG from the API key, `Idempotency-Key` as message ID); platform `id`, `createdAt`/`updatedAt` stored ([data-contract.md](data-contract.md#where-the-assignments-fields-are-in-draft-031)) |
| R-TP-2 | Incoming result: accepted amount, uncovered/unsold amount, price, status, market-close reference, error or rejection reason | PDF 9 | done | stored by the trader per delivery day (`After_settlement_allocation_and_trades_are_stored`) and shown on the page `/trading` (allocated of requested kWh, unsold/uncovered, trades with price and amount, market status and close time, rejection reason, last error with request ID; `TradingPageTests`) |
| R-TP-3 | Follow the shared contract exactly; test version 1.0 with reference data | PDF 9; C10; T15 (2) | partial | client per draft 0.3.1; `OpenApiContract` checks requests and responses against the OpenAPI file (`OpenApiContractTests`, all 100+ examples of the draft validate); every client test checks all exchanges with it; reference examples `beispiele_v0.3/` still to be obtained; v1.0 not published yet |
| R-TP-4 | JSON UTF-8, camelCase, UUIDs, `deliveryDate` = Vienna day, RFC 3339 times, kWh max. 3 / EUR/kWh max. 5 decimals, decimal types | API "Allgemeine Konventionen", "Validierung" | done (client) | `decimal` everywhere; `TradingContractRules` refuses what the contract forbids before sending (`Positions_the_contract_forbids_are_not_sent`); every request checked with `OpenApiContract`. Rounding of forecast values: trader (planned) |
| R-TP-5 | Authentication with `X-API-Key`; API key is a secret | API "Allgemeine Konventionen", securitySchemes | done | `TradingPlatformClient` header; key only from user-secrets / Secret (never logged; `TradingPlatformClientTests`) |
| R-TP-6 | `POST /positions` with a UUID `Idempotency-Key`, reused unchanged on retries; retry only after 5xx | API "Idempotenz und Wiederholungen" | done | key and body stored before sending (`PENDING_SUBMISSION`), resent unchanged after 5xx, timeout, lost answer or 429, never after other 4xx (`A_lost_answer_is_retried_with_the_same_key_and_books_only_once`) |
| R-TP-7 | Send `X-Request-Id` (1–128 characters), keep the platform's request ID for errors | API "Request-ID und Protokollierung" | done | client sends a UUID, `TradingPlatformException.RequestId` |
| R-TP-8 | Ignore unknown response fields | API "Versionierung" | done | tolerant deserialisation (`TradingPlatformClientTests`) |
| R-TP-9 | Find open markets with `GET /markets?status=OPEN`; submit only while `OPEN` and before `closesAt` | API "Marktanlage", "Statusübergänge" | done | trader reads `GET /markets/{d}` for the next delivery day; no market: `NO_MARKET`; after `closesAt` without position: `TOO_LATE` |
| R-TP-10 | `intervalStart` only for `QUARTER_HOUR` markets, UTC on a full quarter hour with `Z` | API "Zeitliche Auflösung", schema `IntervalStart` | done (client) | `Sends_interval_start_in_utc_with_z_for_quarter_hour_markets`, off-quarter values are not sent |
| R-TP-11 | `priceExpectationEurPerKwh` optional, only for `OFFER`, not a minimum price | API "Handelslogik", schema `PositionRequest` | done | client omits it for `DEMAND` (`TradingPlatformClientTests`) |
| R-TP-12 | Results (`/allocations`, `/trades`) only after `SETTLED`; `409 MARKET_NOT_SETTLED` means wait | API "Statusübergänge" | done | trader asks for results only when the market is `SETTLED`; `CLOSED`/`FAILED` are kept and polled |
| R-TP-13 | Handle rate limits: `429` with `Retry-After` | API "Mandantentrennung" | done | 429 counts as transient: nothing is booked, the request is repeated with the same key on a later run (interval ≥ Retry-After in practice); the wait time is in `lastError` |
| R-TP-14 | Trade rejection: status and cause are stored and shown | PDF 13 | done | stored: status `REJECTED` + `rejectionReason` (`Trade_rejection_stores_status_and_reason`); shown on `/trading` (`Shows_rejection_reason_zero_position_and_errors_with_request_id`) |
| R-TP-15 | Simulate the platform exchange locally (lab task) | LAB 3 | done | `tools/TradingPlatformSimulator`: whole contract, stateful, settlement by the reference rule of group 1 ([operations.md](operations.md#local-trading-platform-simulator)); `TradingPlatformSimulator.Tests` cover every documented status of every operation and our client through a market day |

## 5. Security

| ID | Requirement | Source | Status | Implementation / test or next step |
|---|---|---|---|---|
| R-SE-1 | **Mandatory test:** access to another EG's data is rejected and logged | PDF 11 | partial | data cache API: unknown callers 401, callers outside the endpoint's list 403, both logged without the key (`DataCacheApiTests`); OctoMesh tokens for AIT: foreign tenant, other client, wrong issuer or key, expired 401 and logged with the reason, never the token (`DataCacheTokenTests`); AIT route: only the caller `ait`, our service keys 403 and logged (`Our_own_services_may_not_use_the_AIT_route`); still open: the access matrix test protocol (C08 M3) |
| R-SE-2 | Interfaces authenticated, encrypted, versioned | PDF 11, 12 | partial | OctoMesh via HTTPS + `client_credentials`; trading HTTPS + API key; internal APIs of data cache and trader with per-caller keys, versioned `/api/v1` (built; inside the cluster plain HTTP, T8) |
| R-SE-3 | Secrets outside source code; restrictive service accounts | PDF 11, 12; INF | partial | user-secrets / Kubernetes Secrets, **one Secret per service**: the OctoMesh secret only in the data cache (`eg-ttm-data-cache`), the dashboard holds only its keys for data cache and trader, the trader its own keys and later the trading API key (decisions #34, #35); `automountServiceAccountToken: false`; the OctoMesh client can also write (decision #5: the app refuses mutations) |
| R-SE-4 | Document roles, trust boundaries and allowed data flows (DFD, threat model) | PDF 11; C08; LAB 2 | done | [security.md](security.md): data classification, DFD with trust boundaries in three levels (context, services and operations, one per service), STRIDE table T1–T56 (incl. AIT interface, AIT forecast client and our OIDC clients), STRIDE overview per module, OWASP checklist, ASVS 5.0 Level 1 check plan; role concept see R-SE-7 |
| R-SE-5 | Integrity through validation, idempotency, audit history | PDF 11 | partial | trader: contract rules before sending, idempotency keys stored before sending, append-only history per delivery day; ingestion side open |
| R-SE-6 | 15-minute load profiles are personal data (data classification) | C08 | done | treated as personal in [security.md](security.md); dashboard only behind login once it has an Ingress |
| R-SE-7 | Role concept in the tenant (persons, services, clients) | C08 M1 | open | to be written with the security board |
| R-SE-8 | Security audit of another community (assignment from the course staff) | C08 M4 | open | M4 |
| R-SE-9 | Finalised Secure-by-Design (SbD) project planning | T15 (3) | open | roadmap WP-34 |
| R-SE-10 | SbD measures integrated | T15 (4) | partial | built: per-caller keys with 401/403 logging, idempotency, secrets never logged, container hardening, CI secrets only on `master` ([security.md](security.md#threat-model-stride)); planned ones: WP-35 |
| R-SE-11 | Threat model incl. a STRIDE overview of the modules and the derived measures | T15 (5); LAB 2 | done | DFD per service, STRIDE table T1–T56 and the [STRIDE overview per module](security.md#stride-overview-per-module) (data cache, AIT daily-totals interface, dashboard, trader, AIT forecast client, trading client, simulator, CI/CD, OIDC clients): every threat with decision, measure and status; planned measures listed with their work package for WP-34 |
| R-SE-12 | Completed planning of the ASVS Level 1 checks | T15 (6) | partial | [security.md](security.md#asvs-50-level-1-check-plan): all 70 Level 1 requirements of OWASP ASVS 5.0.0 with scope per service, check (test, manual, review), status (26 met, 18 partly, 7 open, 19 N/A) and date; the ASVS version is still to be confirmed with the course staff; gaps go to WP-34/WP-35 |

## 6. Dashboard

| ID | Requirement | Source | Status | Implementation / test or next step |
|---|---|---|---|---|
| R-DB-1 | Operations view: active/inactive metering points, current consumption and production, gaps and quality, last import time, technical errors | PDF 10 | partial | pages `/`, `/metering-points`, `/quality`, `/status`; "last import time" open |
| R-DB-2 | Domain view: day and quarter-hour profiles, consumption vs. production | PDF 10 | done | pages `/` and `/day` |
| R-DB-3 | Forecast for the next delivery day, offer or demand, trade result and price | PDF 10 | done | page `/trading`: forecast (source, production, consumption), E_net, offer/demand, platform and market status, allocation, trades with price, errors and history per delivery day; tile for the next delivery day |
| R-DB-4 | Usable web UI for metering point management, data quality, profiles, forecasts and trade results | PDF 10 | partial | data quality, profiles, forecasts and trade results: done; metering point management: see R-MP-2 |

## 7. Technical minimums and operations

| ID | Requirement | Source | Status | Implementation / test or next step |
|---|---|---|---|---|
| R-TE-1 | Documented API or data products; versioned data contracts | PDF 12 | partial | [data-contract.md](data-contract.md): trade contract 0.3.1, data cache API v1 (§ 5, `/api/v1`, shapes in `EgTtm.DataCache.Contracts`), AIT forecast contract v1.0 (§ 2); daily-totals contract for AIT open |
| R-TE-2 | Persistent storage | PDF 12 | done | SQLite day cache of the data cache on a PVC (`deploy/base/data-cache-pvc.yaml`), the dashboard's keys and the trader's store with its history on their own PVCs (`deploy/base/*-pvc.yaml`) |
| R-TE-3 | Containerised app deployed on Kubernetes | PDF 12; LAB 1 | partial | images of the three services (and the simulator), kind rehearsal (all Ready; a position from real data settled through the simulator sidecar), `scripts/container-smoke-test.sh`, overlay `deploy/cloud-lab` with steps ([operations.md](operations.md#deploy-to-cloud-lab)); running in cloud-lab to be confirmed |
| R-TE-4 | Health and readiness endpoints | PDF 12 | done | `/healthz`, `/readyz` in every service (shared `EgTtm.Hosting`; `OperationsEndpointTests`, `DashboardStartupTests`) |
| R-TE-5 | Structured logs and metrics | PDF 12 | done | JSON on stdout, `/metrics`, OTLP (`StdoutLoggingProcessTests`, `OperationsEndpointTests`) |
| R-TE-6 | Configurable external endpoints | PDF 12 | done | `OctoMesh:*`, `TradingPlatform:*`, `DataCache:BaseUrl`, `TraderApi:BaseUrl` ([operations.md](operations.md#configuration)) |
| R-TE-7 | Automated tests | PDF 12 | done | [testing.md](testing.md); run by GitHub Actions on every push (`.github/workflows/ci.yml`, [testing.md](testing.md#continuous-integration)) |
| R-TE-8 | Architecture and operations documentation, data model and example data | PDF 15 | partial | [architecture.md](architecture.md), [operations.md](operations.md); data model doc and example data partial |

## 8. Lab platform and infra rules

| ID | Requirement | Source | Status | Implementation / test or next step |
|---|---|---|---|---|
| R-IN-1 | Nothing public without a login: every Ingress needs a login via OctoMesh Identity (OIDC); only health checks exempt | INF (AAA) | partial | dashboard: no Ingress yet (access via `kubectl port-forward`); AIT path `/ait/` of the data cache public via Ingress `eg-ttm-ait` with an OctoMesh service token, which the infra team counts as the login (12.12., decision #46); OIDC login built and tested (`LoginTests`: only `/healthz`, `/readyz` anonymous), off until we create our OIDC client (possible since 11.12., R-IN-13); Ingress only in the optional component `deploy/cloud-lab/login` |
| R-IN-2 | Service to service: tokens from OctoMesh Identity (`client_credentials`); every person and service has its own access | INF (AAA) | partial | OctoMesh access per `client_credentials`; internal APIs use one key per caller until per-service OIDC clients exist ([decisions.md](decisions.md)) |
| R-IN-3 | Least privilege: Kubernetes rights only in our namespace; OctoMesh roles via the lab group, never Tenant/SecretManagement; UserManagement (granted 11.12.) only for our own OIDC clients | INF (AAA); C13 | done | no extra roles requested; no RoleBindings; UserManagement used only as in R-IN-13 |
| R-IN-4 | Every pod has `resources.limits`; quota 4 CPU / 8 GiB / 20 GiB / 30 pods | INF | done | `deploy/base/*-deployment.yaml` and the simulator sidecar; the kind namespace mirrors the quota; our total in [operations.md](operations.md#deploy-to-cloud-lab) (limits 1.75 CPU / 1.75 GiB, 3 GiB) |
| R-IN-5 | PodSecurity `baseline` (enforced), `restricted` warned; no privileged, hostPath, hostNetwork | INF | done | non-root, read-only root fs, no capabilities, seccomp `RuntimeDefault` |
| R-IN-6 | Ingress host `<gruppe>-<dienst>.machasing.com`, no `tls:` block | INF | partial | `deploy/cloud-lab/login/ingress.yaml`: `eg-ttm-dashboard.machasing.com`, class `nginx`, `force-ssl-redirect`, no `tls:`; applied together with the login |
| R-IN-7 | Community data only via the OctoMesh API; OctoMesh databases off limits | INF | done | GraphQL only |
| R-IN-8 | Own application data in our namespace; backup is our job | INF | partial | SQLite on PVC; backup/restore proof due M5 (infra drills 29.01.) |
| R-IN-9 | Observability via dash0: logs on stdout/stderr, traces through the agent the cluster injects; don't set `OTEL_EXPORTER_OTLP_ENDPOINT` ourselves; service name with the group as prefix; no secrets or personal data in logs | INF (dash0 guide 07.12.2026) | partial | JSON logs on stdout; service names `eg-ttm-*` set in code; the manifests don't set the endpoint; no secrets in logs (tested); own dashboard `deploy/dash0/eg-ttm-dashboard.json` (requests, latency against the load-test limit, refused calls, outgoing calls, OctoMesh, logs, runtime; [operations.md](operations.md#our-dash0-dashboard)); checks in dash0 after the first cloud-lab deploy (WP-24) |
| R-IN-10 | Load test: 200 calls in 60 s, p95 ≤ 2 s | INF (15.01.) | open | roadmap |
| R-IN-11 | Values for a day are accepted until D+1 06:00 Vienna (`DAY_FROZEN`) | C08; lab-platform | done (read side) | `CommunityCalendar` frozen rule; adapter writes in lab 4b |
| R-IN-13 | Own OIDC client for the web app: client ID starts with the tenant, only our own clients changed (never `octo-…`, `energy-community-app`, `octo-pipeline-sa-…`, `eg-ttm-api`), no changes to users, groups or roles, only needed roles, client secret only in a Kubernetes Secret, unused clients deleted; the app sends `acr_values=tenant:<tenant>` | C13 | partial | the dashboard sends `acr_values=tenant:eg-ttm` (`Authentication:Tenant`, `LoginTests`); the secret comes only from the Secret `eg-ttm-dashboard-oidc`; field values in [operations.md](operations.md#switch-on-the-login); the client itself is not created yet (WP-18) |
| R-IN-12 | CI/CD via the infra template: GitHub Actions, images on `ghcr.io`, deploy into our namespace with one ServiceAccount per group, its token as a secret in GitHub | INF (11.12.; corrected 12.12.) | partial | `.github/workflows/ci.yml`: tests on every push, images to `ghcr.io/randagaf` of every `master` (decision #39). The deploy part of the catalogue does not exist (infra team 12.12.: cluster reachable from the FH VPN only, no ServiceAccount, deploy locally with the kubeconfig): `scripts/deploy-cloud-lab.sh` / `.ps1` (decision #47, [operations.md](operations.md#deploy-to-cloud-lab)); the infra template itself was declined (our workflow covers it); first deploy with the script still open |

## 9. Mandatory test scenarios (PDF slide 13)

| Scenario | Expected | Status | Test |
|---|---|---|---|
| New metering point | master data validated and stored uniquely | open | lab 4b (`registerMeteringPoint`, repeat gives `created: false`) |
| Unknown metering point ID | reading rejected with a traceable error | open | lab 4b (adapter answer `status`) |
| Duplicate reading | aggregated once | partial | `MeteringPointDayTests` (one value per slot); ingestion test lab 4b |
| Reading gap | data quality drops, dashboard shows the gap | done | `GapFinderTests`, `DataQualityTests`, quality page tests |
| Forecast surplus | exactly one offer | done | `Forecast_surplus_reports_exactly_one_offer` |
| Forecast deficit | exactly one demand | done | `Forecast_deficit_reports_exactly_one_demand` |
| Zero position | no trade message, status traceable | done | `Zero_position_sends_nothing_and_keeps_the_status` |
| Analytics outage | defined fallback or traceable error | done | `Analytics_outage_gives_a_traceable_status_and_no_position` |
| Correction before close | position updated as the contract allows | done | `Correction_before_close_updates_the_one_position`, type change and drop to zero |
| Correction after close | actuals versioned, trade unchanged | partial | trade unchanged: `Correction_after_close_leaves_the_trade_unchanged`; versioned actuals: open (ingestion) |
| Trade rejection | status and cause stored and shown | done | `Trade_rejection_stores_status_and_reason` (trader), `Shows_rejection_reason_zero_position_and_errors_with_request_id` (page) |

## 10. Final acceptance (PDF slide 15)

End-to-end demo: create metering points → import readings → compute position → fetch forecast → report offer/demand → trade result in the dashboard → errors are technically traceable. Status: **open**; plan in [roadmap.md](roadmap.md).

## Open questions about the sources

- The trade contract refers to example files `beispiele_v0.3/gueltig/` and `ungueltig/` that we don't have yet: ask the IMC groups; they become test fixtures.
- Course repo checked against its state of 11.12.2026 (commit `f33b111`); no trade contract v1.0 there yet. The AIT forecast contract v1.0 came as a file (`Infos/openapi-v1.0.yaml`), not through the course repo.
