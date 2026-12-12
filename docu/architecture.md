# Architecture

Status (02.12.2026): the read-only dashboard is built; the trading-platform HTTP client is implemented, disabled by default and tested only against simulated services. The **target design** (three services, below) is decided; forecast, trader and the split into services are being built step by step ([roadmap.md](roadmap.md)). Sections marked **planned** are not built yet. Update this page when a part is built or the design changes. Decisions and their reasons: [decisions.md](decisions.md).

## System context

```
Smart Meter Simulator ──readings──▶  Energy Community (EG, this project)  ──aggregated profiles──▶  Analytics (AIT)
                                                                          ◀──────forecast──────────
                                                                          ──daily position────────▶  Trading platform (IMC)
                                                                          ◀──trade result──────────
```

- Smart meters talk **only** to our EG.
- Analytics and trading receive **only aggregated community data**, never per-meter data (data minimisation).
- Requests for another EG's data are rejected and logged.
- All external interfaces are authenticated, encrypted (HTTPS) and versioned. Message formats are described in [data-contract.md](data-contract.md).

## Target design: three services

Decided on 02.12.2026 ([decisions.md](decisions.md) #24), following the team's DFD sketch ([security.md](security.md#data-flow-diagram)). The EG consists of **three services** in our namespace. Each owns its data; they talk over small versioned HTTP APIs. Requirements and their status: [requirements.md](requirements.md).

```mermaid
flowchart LR
    USER(["Member / operator<br/>(browser)"])
    subgraph OM["OctoMesh lab platform, tenant eg-ttm"]
        ID["Identity (OIDC)"]
        GQL["GraphQL API"]
        ADP["Adapter routes"]
    end
    subgraph NS["Kubernetes namespace grp-eg-ttm"]
        DASH["Dashboard<br/>EgDashboard.Web"]
        CACHE["Data cache<br/>EgTtm.DataCache"]
        CDB[("SQLite<br/>PVC data-cache")]
        TRADER["Trader<br/>EgTtm.Trader"]
        TDB[("SQLite<br/>PVC trader")]
    end
    AIT["Forecast service (AIT)"]
    IMC["Trading platform (IMC)"]

    USER -->|"HTTPS, OIDC login"| DASH
    DASH -->|"/api/v1 (key: dashboard)"| CACHE
    DASH -->|"/api/v1 (key: dashboard)"| TRADER
    CACHE -->|"GraphQL, client_credentials"| GQL
    CACHE -->|"own meters (lab 4b)"| ADP
    CACHE <--> CDB
    TRADER -->|"community totals only<br/>(key: trader)"| CACHE
    TRADER <--> TDB
    TRADER -->|"forecast job for day d<br/>(v1.0, Bearer key)"| AIT
    AIT -->|"forecast day d"| TRADER
    TRADER -->|"position, X-API-Key"| IMC
    IMC -->|"market, allocation, trades"| TRADER
    AIT -->|"daily totals API (M2)"| CACHE
    DASH -.->|"login"| ID
```

### Responsibilities

| Service | Project | Owns | Does | Does not |
|---|---|---|---|---|
| **Data cache** | `src/EgTtm.DataCache` | SQLite cache of frozen days; later billing data | the **only** reader of OctoMesh; daily balances, day profiles, data quality, per-meter values; own meters and readings via the adapter (lab 4b); the role-protected daily-totals interface for AIT (M2); member billing (M3/M4, needs per-member data, so it stays here) | send anything to trading; hand per-meter data to anyone but the dashboard |
| **Trader** | `src/EgTtm.Trader` | SQLite: positions per delivery day, idempotency keys, forecasts used, market status, allocations, trades, error log | fetches community totals from the data cache, the forecast (AIT contract v1.0; simulated until an AIT service is connected), computes `E_net`, submits **at most one position per delivery day**, changes it before `closesAt`, collects the result after settlement | read OctoMesh; see per-meter data |
| **Dashboard** | `src/EgDashboard.Web` | nothing persistent (Data Protection keys only) | web UI with OIDC login: community data from the data cache, position and trade result from the trader | call OctoMesh, AIT or the trading platform |

Why three: the trader handles only aggregates, so per-meter (personal) data never reaches the process that talks to other organisations; a crash or bug in the trader cannot take the dashboard down; each service has its own Kubernetes resources and secrets (the trading API key is only in the trader pod, the OctoMesh secret only in the data cache pod). The price: two internal APIs with authentication, three images and deployments.

### Internal APIs (version 1)

All under `/api/v1`, JSON, `X-Request-Id` passed through and logged. **Data cache API: built** (`src/EgTtm.DataCache/Api/DataCacheApiEndpoints.cs`; contract in [data-contract.md § 5](data-contract.md#5-internal-api-of-the-data-cache-v1)); **trader API: built** ([§ 6](data-contract.md#6-internal-api-of-the-trader-v1)). Authentication: header `X-Api-Key`, **one key per calling service** (Kubernetes Secret), mapped to a caller name; allowed callers per endpoint. A missing or unknown key gives `401`, a known caller on an endpoint it may not use gives `403`; both are logged with request ID, caller, endpoint and remote address (mandatory security test, [requirements.md](requirements.md) R-SE-1). Error body as in the trade contract: `{ code, message, requestId }`. Reason for keys instead of OctoMesh tokens: no per-service OIDC clients yet ([decisions.md](decisions.md) #25). The exception is **AIT** (caller `ait` of the data cache): it is not our service and authenticates with an OctoMesh access token of our client `eg-ttm-ait`, checked locally against the issuer's keys (decisions #41, #42).

| Service | Endpoint | Allowed callers | Content |
|---|---|---|---|
| Data cache | `GET /api/v1/community/daily-balances?from=&to=` | dashboard, trader | community totals per Vienna day: consumption, production, G.03, G.01T, P.01T, D, U, completeness |
| Data cache | `GET /api/v1/community/day-profile?date=` | dashboard, trader | community totals per 15-minute slot |
| Data cache | `GET /api/v1/community/quality?from=&to=` | dashboard | quality per day (L1/L2/L3, gaps) |
| Data cache | `GET /api/v1/metering-points`, `GET /api/v1/metering-points/{id}/values?date=` | **dashboard only** | master data and per-meter values (personal data) |
| Data cache | `GET /api/v1/status`, `POST /api/v1/cache/clear` | **dashboard only** | the data cache's state for the status page (OctoMesh last success/failure, settings without the secret, cache statistics, calendar); clear the day cache |
| Data cache | `GET /ait/v1/community/profile?from=&to=` (AIT path, M2) | **AIT only** (OctoMesh token of `eg-ttm-ait`) | the community's 15-minute values per register for at most 31 days, community totals only; provisional until the format is agreed with AIT (decision #45; the AIT forecast contract v1.0 covers only the other direction; [data-contract.md](data-contract.md#ait-profile-route-v1-provisional-ait--eg)) |
| Trader | `GET /api/v1/positions?from=&to=`, `GET /api/v1/positions/{deliveryDate}` | dashboard | position per delivery day: forecast (source, version), `E_net`, type, kWh, status, platform IDs, allocation, trades, price, rejection/error reason, timestamps |
| Trader | `POST /api/v1/runs` (`deliveryDate` optional) | operator | run the daily job now (demo, recovery) |

### Daily flow of the trader

Times: simulation of day d−1 at 04:30 UTC, day d−1 frozen from d 06:00 Vienna; `closesAt` is set per market by the platform (example in the contract: d−1 12:00 Vienna). The trader runs at a configurable time before `closesAt` (`Trader:RunAt`) and on `POST /api/v1/runs`.

The flow below uses the AIT forecast API v1.0 ([data-contract.md § 2](data-contract.md#forecast-api-v10-eg--ait)), **built** (decision #44) and switched on with `Trader:Forecast=Ait` once AIT gives us a host and key; until then the trader takes the simulated forecast from the data cache (actuals of d − 7, decision #29). The `requestId` of a delivery day is stored before the first `POST`, every later run sends the same one (idempotent), a `DONE` result is checked and kept, and the position uses its `netKwh`. AIT does not get our history from the trader; it reads it through our daily-totals interface (M2). AIT forecasts as of d−1 12:00 Vienna with data up to d−2.

```mermaid
sequenceDiagram
    autonumber
    participant T as Trader
    participant C as Data cache
    participant A as AIT forecast
    participant P as Trading platform
    participant D as Dashboard
    T->>P: GET /markets?status=OPEN
    P-->>T: market d (resolution DAY, closesAt)
    T->>A: POST /v1/forecasts (requestId, communityId, deliveryDay d)
    A-->>T: 202 PENDING (statusUrl)
    T->>A: GET /v1/forecasts/{requestId} (until DONE or FAILED)
    A-->>T: consumptionKwh, productionKwh, netKwh, modelVersion, quality
    Note over T: E_net from the forecast, rounded to 0.001 kWh<br/>> 0 OFFER, < 0 DEMAND, 0 no message
    T->>T: store plan + Idempotency-Key (before sending)
    T->>P: POST /positions (Idempotency-Key)
    P-->>T: 201 position OPEN
    Note over T,P: before closesAt: new forecast → PUT /positions/{id}
    P->>P: market close, settlement
    T->>P: GET /markets/d (until SETTLED or FAILED)
    T->>P: GET /markets/d/allocations, /trades
    P-->>T: allocated kWh, price, amount
    D->>T: GET /api/v1/positions
    T-->>D: position and result for the page "Trading"
```

### Error behaviour

| Case | Behaviour |
|---|---|
| AIT down or no forecast for d | job `FAILED`, still `PENDING` after `Ait:PollTimeout`, 5xx/timeout, `404 unknown-community`, `422 delivery-day-out-of-range`, `401`/`403` (wrong key or community, plus an error log) and an implausible result all count as "no forecast", with the reason stored. Fallback (`Ait:Fallback=Simulated`, default): **simulated forecast** from the same weekday one week earlier, stored with source `SIMULATED` and `fallbackReason`, shown as a warning; the next run asks AIT again (same `requestId`, a new one after `FAILED`, `404` of the job, `409` or a refused result) and corrects the position before close. Without fallback, or if the actuals are missing too: no position, status `FORECAST_UNAVAILABLE` with the reason (shown in the dashboard). A stored `DONE` result is never replaced by the fallback |
| `E_net` rounds to 0 kWh | no message, status `ZERO_POSITION` |
| platform 5xx or timeout on `POST /positions` | retry later with the **same** `Idempotency-Key` |
| `429` | wait `Retry-After` seconds |
| other 4xx | no retry; status `ERROR` with code, message and request ID |
| `409 POSITION_ALREADY_EXISTS` | read the own position (`GET /positions?deliveryDate=`) and continue with `PUT` |
| new forecast before `closesAt` (correction before close) | `PUT /positions/{id}` with the new amount (`PUT` cannot change the type); type change (offer ↔ demand) = `DELETE` + new `POST`. Whether a `CANCELLED` position blocks a new one is not specified in draft 0.3.1: open question to the IMC groups ([data-contract.md](data-contract.md#open-questions-about-the-trade-contract)) |
| after `closesAt` / `409 MARKET_CLOSED` / `POSITION_NOT_MODIFIABLE` (correction after close) | the position is not changed; corrected actuals only go into history and deviation analysis |
| position `REJECTED` (e.g. `ENERGY_COMMUNITY_NOT_ACTIVE`) | status and `rejectionReason` stored and shown |
| market `FAILED` | status and `failureReason` stored; the trader keeps polling (the platform admin retries) |
| data cache down | no position for now, error status; the next run retries |
| no trading platform configured (cloud-lab until an IMC host exists) | the scheduler plans and sends nothing and says so once in the log; `POST /api/v1/runs` answers `409 PLATFORM_NOT_CONFIGURED`; `/health` shows `trading-platform` Degraded; readiness stays green ([decisions.md](decisions.md) #35) |

### Migration path from the single app

Each step keeps the system working ([roadmap.md](roadmap.md)):

1. Trading client becomes a library (`src/EgTtm.TradingPlatform`). **Done.**
2. The data cache API is added to the web app, which then contained the data cache logic. **Done.**
3. The trader is built as its own service against that API and the local trading simulator. **Done.**
4. The dashboard gets the page "Trading" (reads the trader). **Done.**
5. The data cache moves into its own service; the dashboard then reads only through the API. **Done** (02.12.2026, [decisions.md](decisions.md) #34).
6. Kubernetes manifests for all three services. **Done** (02.12.2026, rehearsed in kind with the simulator as the trader's sidecar; cloud-lab by the team).

## Offline dashboard (built, first building block)

The first building block was a standalone, read-only dashboard that read our tenant `eg-ttm` via OctoMesh GraphQL and visualised master data, daily balances, key figures and data quality (plan: [offline-dashboard-plan.md](offline-dashboard-plan.md)). Since step 5 of the migration path it is two services: the **data cache** reads OctoMesh and serves the API v1, the **dashboard** is the web UI on top of it. Neither is connected to AIT or a real trading platform yet; the dashboard has no active login, so it is reached with port-forward only. Operations: [operations.md](operations.md); tests: [testing.md](testing.md). Diagram: [README](../README.md#application-diagrams).

## What exists today

Solution `EG-TTM.slnx` (.NET 11). The RabbitMQ library `EnergyManagementGeneral`, copied from an earlier project, was removed: the data cache reads OctoMesh directly and needs no message broker.

| Project | State |
|---|---|
| `src/EgDashboard.Core` | domain model and analysis, done (see below) |
| `src/EgDashboard.OctoMesh` | token client (`client_credentials`, cached, one request at a time) and read-only GraphQL client (errors despite HTTP 200, one retry with a new token on 401, `mutation`/`subscription` refused); token endpoint 5xx counts as an outage, and after a failed token request no new attempt for `TokenFailureCooldown`; `AddOctoMesh` binds the `OctoMesh` section and validates it at start-up. `OctoMeshEnergyDataSource` implements `IEnergyDataSource` with the queries in `Queries.cs` (master data, daily sums, day profile, quality counts, values of one metering point), paging with a guard against cursors that do not advance |
| `src/EgTtm.DataCache` | the data cache service: OctoMesh client registered (no start without client secret); read-through layer in `Data/` (see below); the API v1 in `Api/`; health checks `cache` (readiness) and `octomesh` |
| `src/EgDashboard.Web` | Blazor Server dashboard (pages below), no OctoMesh client: data from the data cache API (`Data/DashboardData.cs`: `IDashboardData`, `DataCacheClient`), trader API client in `Trading/` (page "Trading"); login and health check `data-cache` in `Hosting/` |
| `src/EgTtm.Hosting` | hosting shared by all services: stdout logging, OpenTelemetry (`AddServiceTelemetry`), `/healthz`, `/readyz`, `/health`, `/metrics` (`MapOperationsEndpoints`), start that ends with one critical log line on invalid configuration (`RunServiceAsync`) ([operations.md](operations.md)) |
| `src/EgTtm.TradingPlatform` | typed client for all authenticated `ENERGY_COMMUNITY` operations of trade contract draft 0.3.1 (`/me`, own profile, markets, positions, allocations, trades); `X-API-Key`, `X-Request-Id`, caller-supplied `Idempotency-Key`, decimal JSON, structured errors (`TradingPlatformException` with code, request ID, `Retry-After`), no automatic retries; `AddTradingPlatform` binds and validates section `TradingPlatform` (off by default) |
| `src/EgTtm.DataCache.Contracts` | routes, caller names and JSON shapes of the data cache API v1, shared by the API and its callers |
| `src/EgTtm.Trader.Contracts` | routes, callers, status values and JSON shapes of the trader API v1 |
| `tools/TradingPlatformSimulator` | local trading platform with the whole contract, in memory (`Platform`: state and every operation behind one gate in the contract's check order; `Settlement`: reference rule of group 1 as a pure function; markets seeded at start); for development and the trader's tests; in Kubernetes only as the trader's sidecar on `127.0.0.1` (component `deploy/components/trading-simulator`, kind only by default), never behind a Service or Ingress ([operations.md](operations.md#local-trading-platform-simulator)) |
| `src/EgTtm.Trader` | the trader service (built; deployed with `deploy/base/trader-*.yaml`): `TraderService` (daily flow, error behaviour above), `PositionPlanner` (E_net, offer/demand/zero, which action on the platform), `SimulatedForecastSource` (actuals of d − 7 via the data cache API), `TraderStore` (SQLite: state per delivery day as JSON + append-only history), `TraderScheduler` (interval, planning from `RunAtLocalTime`; nothing without a configured platform), API with per-caller keys, health checks `store` (readiness) and `trading-platform` |

### Domain model (`EgDashboard.Core`)

| Type | Meaning |
|---|---|
| `CommunityCalendar` | community days in Europe/Vienna as UTC ranges (92/96/100 slots), slot starts, **frozen rule**: day d is final from d+1 at the cut-off (default 06:00 local) |
| `ObisCodes` | the registers `1-1:1.9.0 G.01`, `1-1:2.9.0 G.01`, `G.02`, `G.03`, `G.01T`, `P.01T` with labels |
| `MeteringPoint`, `RegisterAnchor` | master data of a consumer/producer and its anchor per register (`Basic.Energy/EnergyMeasurement`) |
| `DailyBalance`, `BalanceSummary` | community totals per register and day; shortfall = consumption − G.03, net = P.01T − shortfall (offer/demand/zero), coverage ratio D = G.03 / consumption, surplus ratio U = P.01T / G.01T. Ratios over several days come from the sums |
| `DayProfile` | all 15-minute slots of a day with community totals per register |
| `DataQuality`, `RegisterQuality`, `DayQuality`, `GapFinder` | L1/L2/L3 counts against expected values (slots × anchors of active metering points), level complete / estimated / gaps / no data, missing slots merged into gaps |
| `MeteringPointDay`, `RegisterSeries` | the values of one metering point on one day per register, one value per slot (duplicates count once), with gaps |
| `AllocationConsistency`, `AllocationCheck` | consistency of the D+1 allocation per day and quarter hour: Σ G.03 = Σ (G.01T − P.01T), tolerance 0.001 kWh × anchors per quarter hour (the allocation rounds down per anchor); text for the report to the course staff (tenant, day, registers, quarter hours in Vienna time, no secrets) |
| `IEnergyDataSource` | read access the app needs; implemented by `EgDashboard.OctoMesh` |

### Dashboard pages (`EgDashboard.Web/Components`)

All pages are interactive on the server (Blazor Server, prerendered), read only through `IDashboardData` (the data cache API), show where their data came from (`Live`, `Memory`, `Cache`, as the data cache reports it) and show errors of the data cache or of OctoMesh behind it as a readable banner with a hint (no stack trace).

| Page | Route | Shows |
|---|---|---|
| Overview | `/?from=&to=` (default: last 30 frozen days) | stat tiles (consumption, production, covered, surplus, D, U, net from actuals; ratios only over allocated days), line chart per day, notes for failed or not allocated days |
| Day profile | `/day?date=` (default: latest frozen day) | tiles and 15-minute chart of one day; marks days that are not frozen yet or not allocated; for frozen, allocated days the allocation check with the deviating quarter hours and a report text for the course staff |
| Metering points | `/metering-points` | master data table with filter by type and search |
| Metering point | `/metering-points/{rtId}?date=` | master data, 15-minute chart per register, value counts per quality, gaps with times |
| Data quality | `/quality?from=&to=` (default: last 14 frozen days) | per day: status (complete / estimated / gaps / no data, icon + label), expected/received/missing, L1/L2/L3, registers with gaps, allocation check per frozen day (consistent / Δ kWh, linked to the day page); tile with the number of inconsistent days |
| Trading | `/trading?from=&to=` (default: 13 days up to the next delivery day) | per delivery day from the trader API: status (icon + label), forecast with its source (banner while it is `SIMULATED`), E_net, offer/demand, platform and market status with close time, allocation, trades with price and amount, rejection reason, last error with request ID, history; tiles: next delivery day, settled days, kWh and EUR sold/bought, days needing attention. Without `TraderApi:BaseUrl` it says that no trader is connected |
| Status | `/status` | the data cache's state from `GET /api/v1/status`: OctoMesh (last success/failure), its settings without the secret, cache statistics; clear cache (`POST /api/v1/cache/clear`, with confirmation) |

Charts (`Components/Charts/LineChart.razor`) are server-rendered SVG without a JS library: 2px lines with gaps for missing values, legend plus direct end labels when they don't collide, crosshair and one tooltip for every series on hover or keyboard focus, and a table view with every value. Colors: categorical slots 1-3 (blue, orange, aqua), fixed per meaning, checked with the dataviz palette validator in light and dark mode; text never uses series colors; status uses icon + label.

### Read-through layer (`EgTtm.DataCache/Data`)

| Type | Role |
|---|---|
| `EnergyDataService` | the only entry point for the API endpoints; every result says where it came from (`Live`, `Memory`, `Cache`). Date ranges: one query per day, at most `MaxParallelQueries` at a time; a failed day becomes an error entry, the other days still load |
| `SqliteDayCache` | SQLite file (`Data:CachePath`, default `cache/eg-ttm-data-cache.db` under the content root, `/data/eg-ttm-data-cache.db` in containers); one row per kind and day with the value as JSON and a schema version |
| `ShortTermCache` | in-memory, `Data:ShortCacheDuration` (60 s) for open days, `Data:MasterDataCacheDuration` (5 min) for metering points; concurrent requests share one fetch |
| `OctoMeshStatus`, `DataCacheMetrics` | last success/failure of OctoMesh calls; counters `eg_ttm.data_cache.cache.hits`, `eg_ttm.data_cache.cache.misses`, `eg_ttm.data_cache.octomesh.calls` (meter `EgTtm.DataCache`) |

**What is cached in SQLite:** a day only once it is frozen (from d+1 at `Data:CutOff`, default 06:00 Vienna) **and** complete: daily balance, day profile and quality counts need the D+1 allocation registers, the values of one metering point must have no gaps. Everything else is read live. The cache can be cleared (dashboard status page → `POST /api/v1/cache/clear` → `EnergyDataService.ClearCacheAsync`); this is needed after a simulation reset. With `Data:CacheEnabled=false` nothing is stored.

The date logic uses its own clock registrations (keyed `TimeProvider` `data-cache-clock` in the data cache, `dashboard-clock` for the dashboard's calendar), which tests replace; HTTP retries and timeouts use the global `TimeProvider`.

**The dashboard's side** (`EgDashboard.Web/Data/DashboardData.cs`): `DataCacheClient` calls the API with the key of caller `dashboard` and an `X-Request-Id`, and maps the JSON back to the `EgDashboard.Core` types, so the pages work with the same domain model as before the split. Errors become a `DataUnavailableException` with a kind for the banner: not reachable / timeout (`DataCacheUnreachable`), 401/403 (`DataCacheRefused`), 502 with the `upstreamKind` of the OctoMesh error (`OctoMeshUnreachable`, `…Authentication`, `…Authorization`, `…Query`). The outcome of the last call shows in `/health` (`data-cache`), never in readiness.

### Hosting and containers (`EgTtm.Hosting`, `EgDashboard.Web/Hosting`, Dockerfiles)

- **Start-up:** options are validated at start; a missing client secret (data cache) or data cache key (dashboard) ends the service with one critical log line and exit code 1. The effective configuration (without secrets and keys) is logged once the host has started.
- **Login** (`Hosting/DashboardAuthentication.cs`): cookie + OpenID Connect (code flow with PKCE) against OctoMesh Identity, `acr_values=tenant:eg-ttm`, fallback policy "authenticated user" with only `/healthz` and `/readyz` anonymous, `X-Forwarded-Proto` from the Ingress, `POST /logout`. Off by default (`Authentication:Enabled`); the schemes are only registered when it is on. Data Protection keys go to `DataProtection:KeysPath` (on the PVC in Kubernetes).
- **Logs** only to stdout (JSON lines; simple lines in Development). **Endpoints:** `/healthz`, `/readyz` (data cache: cache only, not OctoMesh; dashboard: no checks, so a data cache outage never takes it out), `/health`, `/metrics` (OpenTelemetry, OTLP when `OTEL_EXPORTER_OTLP_ENDPOINT` is set); the same code in every service (`EgTtm.Hosting`). Details: [operations.md](operations.md).
- **Images** (`src/EgTtm.DataCache/Dockerfile`, `src/EgDashboard.Web/Dockerfile`): multi-stage build; runtime `aspnet:11.0-resolute-chiseled-extra` (no shell, ICU + tzdata), non-root UID 1654, port 8080, volume `/data` (data cache: day cache; dashboard: Data Protection keys), works with a read-only root filesystem. The dashboard's publish step restores again after copying the sources, otherwise the package with `blazor.web.js` is missing and the pages are not interactive.

## Deployment (planned)

Container image deployed to our team namespace on the cluster `cloud-lab` (presumably `grp-eg-ttm`, to be confirmed). Lab rules are collected in [lab-platform.md](lab-platform.md#kubernetes-cluster-cloud-lab). The manifests in `deploy/` (base + overlays `kind` and `cloud-lab`) deploy the three services and follow the points below except the Ingress. Steps: [operations.md](operations.md#deploy-to-cloud-lab). This means:

- **Access now:** Services of type `ClusterIP`; the dashboard is reached with `kubectl port-forward` ([decisions.md](decisions.md) #26). The trader never gets an Ingress, and neither does the data cache's internal API: only our own services (and the operator via port-forward) call them, each with its own key. The one exception is AIT's path `/ait/` of the data cache, public through the Ingress `eg-ttm-ait.machasing.com` with an OctoMesh token of `eg-ttm-ait` (decisions #43, #46). The OIDC login is prepared but switched off until we have created our OIDC client in the Studio (possible since 11.12., course page 13; [operations.md](operations.md#switch-on-the-login)); only then the dashboard gets an Ingress.
- **Only with a login.** An Ingress is reachable from the internet, and the dashboard shows personal data (15-minute values per metering point).
- Ingress host following the scheme `<gruppe>-<dienst>.machasing.com`, e.g. `eg-ttm-dashboard.machasing.com`; HTTPS comes from the wildcard certificate (no `tls:` block).
- **One replica** per service, deployment strategy `Recreate`: the SQLite cache (data cache), the Data Protection keys (dashboard) and the store with the history (trader) live on `local-path` PVCs (ReadWriteOnce, one node). A 1 GiB PVC mounted at `/data` each is plenty. For the trader one replica is also a rule: two would plan the same delivery day twice.
- `resources.requests`/`limits` set (namespace quota: 4 CPU, 8 GiB RAM, 20 GiB storage, 30 pods); each service starts with requests 100m/256Mi, limits 500m/512Mi (all three: limits 1.5 CPU / 1.5 GiB, 3 GiB storage; quota check in [operations.md](operations.md#deploy-to-cloud-lab)).
- `securityContext`: `runAsNonRoot`, UID 1654, `readOnlyRootFilesystem: true` with an `emptyDir` for `/tmp`; no privileges (namespace enforces PodSecurity `baseline`).
- Probes: liveness `/healthz`, readiness `/readyz`.
- Configuration via one ConfigMap per service (data cache: `OctoMesh__*`, `Data__*`; dashboard: `DataCache__*`, `TraderApi__BaseUrl`, `DataProtection__KeysPath`; trader: `DataCache__BaseUrl`, `Trader__*`, later `TradingPlatform__Enabled`/`BaseUrl`), secrets via one Kubernetes Secret per service, created by hand with `kubectl create secret`, never as a file in the repo: `eg-ttm-data-cache` (`OctoMesh__ClientSecret`, `InternalApi__Callers__*`), `eg-ttm-dashboard` (`DataCache__ApiKey`, `TraderApi__ApiKey`), `eg-ttm-trader` (`DataCache__ApiKey`, `Trader__Callers__*`, later `TradingPlatform__ApiKey`). The OctoMesh secret is only in the data cache pod, the trading API key only in the trader pod.
- The trading platform simulator is never deployed on its own: the optional component `deploy/components/trading-simulator` adds it as a second container to the trader pod, listening on `127.0.0.1:5080` only, and points the trader at it over loopback (so the trader's "HTTPS except loopback" rule holds and nothing outside the pod can reach the simulator's dev accounts; [decisions.md](decisions.md) #35).
- ASP.NET Core Data Protection keys (login cookie, Blazor circuits, antiforgery) are stored on the PVC (`DataProtection__KeysPath=/data/keys`), so a pod restart does not log users out; they are not encrypted at rest (the container warns about it), which is accepted like the cache itself ([security.md](security.md#threat-model-stride) T14).
- Logs, pod metrics and traces go to dash0 without anything in our manifests: the cluster collects stdout and injects an OpenTelemetry agent, which also sets `OTEL_EXPORTER_OTLP_ENDPOINT` (we never set it ourselves; [operations.md](operations.md#dash0-cloud-lab)).
- External endpoints (AIT, trading platform, adapter) are configurable, secrets come from Kubernetes Secrets.
