# Plan: offline dashboard for our energy community

Status: **built and merged into `master` (15.11.2026)**, steps 1–10 done; login and Kubernetes deployment (steps 11–12) are deferred. The work happened on `feature/offline-dashboard`, one commit per step (see [Steps](#steps)). What was actually built is described in [architecture.md](architecture.md); decisions made while building are in [decisions.md](decisions.md).

## Goal

A small, read-only web app that reads the data of our energy community (tenant `eg-ttm`) from **OctoMesh GraphQL**, analyses it and shows it in a dashboard. It covers the current course task "Daten analysieren und visualisieren" and "Schnittstelle der EGs (OctoMesh GraphQL)".

"Offline" means **standalone**: the app is not connected to the forecast service (AIT) or the trading platforms (IMC) and writes nothing to OctoMesh. It only reads. It is the first building block of the full EG service (see the diagrams in the [README](../README.md)), and its domain and OctoMesh code is meant to be reused there, for example for the "Tagessummen" interface for AIT.

**In scope**
- read master data: customers, facilities, metering points (consumer/producer), register anchors
- read 15-minute values and daily sums per OBIS register
- analyse: daily balance, key figures (coverage ratio D, surplus ratio U, net position from actuals), data quality and gaps
- visualise in a Blazor Server dashboard
- logs to stdout, health/readiness endpoints, metrics
- unit and integration tests for all code
- container image, **run locally** (`docker run`)

**Out of scope for now**
- **Dashboard login.** How authentication works in the whole system is not decided yet. Until then the app only runs locally and is not reachable from other machines.
- **Kubernetes deployment.** It comes as the last step, once authentication is decided: the app must not be reachable through a public Ingress without a login.
- Later steps of the full EG service: forecast, day-ahead position, trading, writing readings or master data, member billing. Setting up the simulated community itself ("Aufsetzen einer simulierten Energiegemeinschaft") happens in the Studio (`EnergyCommunity/SimulationSettings`, master data import script), not in this app. The dashboard shows the effect.

## Decisions (2026-11-15)

| Topic | Decision | Alternatives considered |
|---|---|---|
| Data access | **Live read-through**: every page asks OctoMesh. Days that can no longer change are kept in a local cache (see below) | sync job into a local DB; static report export |
| Platform | **.NET 11** (`net11.0`, SDK 11.0.100), xUnit v3 on Microsoft.Testing.Platform | .NET 9 (first plan) |
| UI | **Blazor Server** (C# only, one project) | ASP.NET API + static JS page; Razor Pages |
| Process and storage layout | **one process / container**: web UI + OctoMesh client + **SQLite cache file** (local volume now, 1 GiB PVC later in Kubernetes) | separate PostgreSQL; CronJob sync + web |
| OctoMesh access | own tenant `eg-ttm`, client `eg-ttm-api` (`client_credentials`) | — |
| Existing code | `EnergyManagementGeneral` (RabbitMQ) was copied from another project and is not needed for a read-only app. **Removed** in step 2 | keep and build on it |
| Tests | xUnit; WireMock.Net as a fake OctoMesh; `WebApplicationFactory` for the app; bUnit for Razor components; Playwright with the installed Edge for browser tests (added after a container bug, see [decisions.md](decisions.md)) | — |
| Where it runs | **locally only**: `dotnet run` or `docker run`, bound to `localhost` | Kubernetes now (deferred) |
| Dashboard login | **none for now**, out of scope until the system-wide authentication is decided | shared password; OIDC with OctoMesh users; Ingress basic auth |
| Container registry | **none for now**, the image is built and run locally | infra CI/CD template; GitLab registry; GHCR |

### How "live read-through" and the SQLite cache fit together

The OctoMesh docs state that a day becomes final after its cut-off: the allocation for day d runs after **d+1 06:00 Europe/Vienna** (`CommunitySettings.AllocationCutOffTime`), and values for that day are rejected after it (`DAY_FROZEN`). So:

- **Frozen and complete days** (now ≥ d+1 06:00 Vienna **and** the allocation registers G.03/G.01T/P.01T are present): the first request goes to OctoMesh, and the result is stored in SQLite and reused.
- **Frozen but incomplete days** stay live. The spike on 15.11.2026 showed days long past the cut-off without allocation values (12.11., 14.11.), while earlier days have them. Caching such a day would freeze an incomplete state.
- **Open days** (today, and yesterday before 06:00): always read live, with a short in-memory cache (default 60 s) only so that one page view doesn't fetch the same data twice.
- The cache can be **cleared** from the status page and via configuration. This is needed after a simulation reset (`SimulationResetRequest`), which recomputes history. If the cache is disabled, the app is purely live.

With `Data:CacheEnabled=false` the app keeps no data at all and needs no volume. The rest of the design stays the same.

## Architecture

Now: the app runs on a team member's machine, either with `dotnet run` or as a local container.

```mermaid
flowchart LR
    B["Browser<br/>(same machine)"] -->|"http://localhost:8080"| UI
    subgraph P["Local process or container eg-dashboard"]
        UI["Blazor pages"] --> S["EnergyDataService<br/>(analysis, read-through)"]
        S --> C[("SQLite cache<br/>frozen days, local volume")]
        S --> O["OctoMesh client<br/>token + GraphQL"]
        H["/healthz /readyz /metrics"]
    end
    O -->|"client_credentials<br/>scope octo_api, tenant:eg-ttm"| ID["Identity<br/>connect.machasing.com"]
    O -->|"GraphQL, queries only"| G["assets.machasing.com/<br/>tenants/eg-ttm/GraphQL"]
    P -->|"JSON logs on stdout"| L["terminal / docker logs"]
```

Later (last step, after authentication is decided): the same image as a pod in `grp-eg-ttm`, with a login in front, an Ingress, the cache on a PVC, the secret from a Kubernetes Secret and logs collected by dash0.

### Projects

| Project | Content |
|---|---|
| `src/EgDashboard.Core` | domain model (metering point, register, interval, daily balance, data quality), Vienna day boundaries (92/96/100 slots on DST days), frozen-day rule, key figures, gap detection. No I/O |
| `src/EgDashboard.OctoMesh` | token client (`client_credentials`, cached until shortly before expiry), GraphQL client (paging, `errors` despite HTTP 200, only queries allowed), typed queries and mapping to Core |
| `src/EgDashboard.Web` | Blazor Server host, `EnergyDataService`, SQLite cache, pages, health/metrics, configuration |
| `tests/EgDashboard.Core.Tests` | unit tests |
| `tests/EgDashboard.OctoMesh.Tests` | unit tests with recorded reference responses (valid and invalid) |
| `tests/EgDashboard.Web.Tests` | bUnit component tests, cache tests |
| `tests/EgDashboard.IntegrationTests` | whole app via `WebApplicationFactory` against a fake OctoMesh (WireMock.Net); optional live tests |

### Request flow

```mermaid
sequenceDiagram
    participant U as Browser
    participant W as Blazor page
    participant S as EnergyDataService
    participant C as SQLite cache
    participant O as OctoMesh client
    participant G as OctoMesh GraphQL
    U->>W: open "Overview" for 01.11.–14.11.
    W->>S: daily balances(range)
    S->>C: frozen days in range?
    C-->>S: 01.11.–12.11. cached
    S->>O: 13.11.–14.11. (missing or open)
    O->>G: groupingAggregation (Bearer token)
    G-->>O: HTTP 200, data or errors
    O-->>S: values or OctoMeshException
    S->>C: store 13.11. (now frozen)
    S-->>W: balances + data quality + "live / cached" flag
    W-->>U: tiles, charts, warnings
```

### OctoMesh queries

All read-only. Type and field names follow the OctoMesh tutorials ([Accessing data](https://docs.meshmakers.cloud/docs/tutorials/accessingData), [Understanding energy data](https://docs.meshmakers.cloud/docs/tutorials/energyData)). They were **checked against tenant `eg-ttm` in step 4** (details in [data-contract.md](data-contract.md#4-octomesh-graphql-read-our-own-tenant)).

| Need | Query |
|---|---|
| Master data and register anchors | `runtime { energyCommunityConsumer / energyCommunityProducer(first, after) { … parent(ckTypeIds: ["Basic.Energy/OperatingFacility"]) { … customer(ckTypeIds: ["EnergyCommunity/Customer"]) } children(ckTypeIds: ["Basic.Energy/EnergyMeasurement"]) { rtId obisCode } } }` |
| Daily sums | one `groupingAggregation` per day on `ec…a01`, grouped by `obisCode` → `amountvalue_sum`, `amountvalue_count`. A date range is one query per day (frozen, complete days come from the cache). The rollup archives are **not** used (see data-contract.md) |
| Day profile (96 slots) | the same, grouped by `window_start` and `obisCode` |
| Values of one metering point | `simple` query with `rtIds: [anchors]`, columns `window_start`, `amount.value`, `obisCode`, `dataQuality`, **sorted by `window_start` + `rtId`** (paging is unstable without it), pages of 1000 rows |
| Data quality | grouping by `obisCode` + `dataQuality` with `COUNT`; expected count = slots of the day × anchors of **active** metering points |
| Provisional balance for today (optional) | adapter `POST https://adapter-eg-ttm.machasing.com/eg-ttm/communityBalance` (role `EnergyCommunityReporting`) |

Rules taken from the course pages and tutorials: always request attributes explicitly and always set `first`; always check `errors` (HTTP 200); time ranges aligned to the 15-minute grid and to Vienna midnight; quality `L1`/`L2`/`L3`.

### Dashboard pages

| Page | Shows |
|---|---|
| Overview | date range (default: last 30 frozen days); tiles: consumption (`1.9.0 G.01`), production (`2.9.0 G.01`), covered in the community (`G.03`), surplus (`P.01T`), coverage ratio D, surplus ratio U, net = Σ P.01T − Σ (consumption − G.03) (ratios and net only over allocated days); daily chart of consumption, production and covered |
| Day profile | one day as 15-minute curves: consumption, production, covered; DST days handled; notes for days that are not frozen or not allocated |
| Metering points | table of all metering points (number, name, type, facility, customer, size, partition factor, state, data source, registers) with type filter and search; detail view per metering point with the 15-minute values per register, counts per quality and gaps |
| Data quality | per day: status badge, expected vs received values, L1/L2/L3 counts, registers with gaps |
| Status | OctoMesh state with last success and last failure (no token), settings without the secret, cache entries/size/age, "clear cache" with confirmation |

Each page shows whether its data is **live or from the cache**, and shows a readable error instead of a stack trace when OctoMesh is not reachable.

## Cross-cutting concerns

- **Configuration:** `appsettings.json` plus environment variables (`OctoMesh__Tenant`, `OctoMesh__ClientId`, `OctoMesh__ClientSecret`, URLs, archive IDs, time zone, cache settings), validated at start-up. Locally, the client secret comes from `dotnet user-secrets` (for `dotnet run`) or from an environment variable of your shell, passed to `docker run -e OctoMesh__ClientSecret`. Later in Kubernetes it comes from a Secret. Never from a file in the repo or in the image.
- **Logging:** only to **stdout**: JSON console formatter in the container, simple console locally. No log files. Never log tokens or secrets. Every OctoMesh error is logged with operation, HTTP status, GraphQL error code and trace ID.
- **Health:** `/healthz` (process is alive), `/readyz` (configuration complete, SQLite usable). OctoMesh reachability is **not** part of readiness, so an identity outage does not take the pod out of the Service and cached days stay visible. OctoMesh status is shown on the status page and as a metric.
- **Metrics:** OpenTelemetry (ASP.NET Core, HttpClient, runtime) and custom counters (OctoMesh requests/errors, cache hits/misses). OTLP export is switched on via `OTEL_EXPORTER_OTLP_ENDPOINT` once the infra team provides dash0. A `/metrics` endpoint is included for local checks.
- **Resilience:** timeouts and retries for transient HTTP errors (`Microsoft.Extensions.Http.Resilience`), at most one concurrent token request, and after a failed token request no new attempt for 10 s.
- **Time:** `TimeProvider` is injected everywhere, so tests can set "now"; the app's date logic uses its own keyed clock so that a fake clock in tests does not stall HTTP retries. The Vienna time zone comes from the IANA ID `Europe/Vienna`, and the container image includes tzdata.

## Security

- 15-minute values per metering point are **personal data**. The dashboard has no login yet, so it **must only be reachable from the local machine**. It listens on `localhost` with `dotnet run`, and the container port is published only on `127.0.0.1` (`docker run -p 127.0.0.1:8080:8080`). No Ingress and no deployment until a login exists.
- **Read-only by design:** the client `eg-ttm-api` also has `EnergyCommunityManagement` (write), which later parts of the EG service will need. The dashboard itself only reads, so its GraphQL client refuses any document that is not a query.
- The tenant is fixed by configuration and bound into the token (`acr_values=tenant:eg-ttm`). Requests for another tenant are not possible from the UI.
- Container: non-root, read-only root filesystem, no privileges (namespace enforces PodSecurity `baseline`).

## Testing strategy

Every step comes with its tests. `dotnet test` runs everything except the opt-in live and browser tests. How to run each kind: [testing.md](testing.md).

| Level | What | Tools |
|---|---|---|
| Unit | Vienna day boundaries incl. 29.03.2026 (92 slots) and 25.10.2026 (100 slots); frozen-day rule around 06:00; key figures incl. division by zero; gap detection; GraphQL response parsing with **valid and invalid reference responses** (errors with HTTP 200, `data: null`, missing cells, unknown OBIS code, paging); token caching and refresh; required token parameters (`scope`, `acr_values`); "only queries" guard | xUnit |
| Component | KPI tiles, tables, chart data, error and "cached" banners | bUnit |
| Integration | whole app against a fake identity + GraphQL server: pages render with data; second request for a frozen day does not call OctoMesh, today's does; OctoMesh outage → readable error and log entry, `/readyz` stays green; logs appear on stdout as JSON and contain no secret; cache clear | `WebApplicationFactory`, WireMock.Net, SQLite temp file |
| Process | the built app as its own process: stdout only JSON, nothing on stderr, no secret, exit code 1 without secret | `Process` + xUnit |
| Browser (opt-in) | clicks and hover in a real browser: date presets, previous day, type filter, chart tooltip | Playwright with headless Edge, trait `Category=E2E` |
| Container | image builds, starts as non-root with a read-only root filesystem, `/healthz`, `/readyz`, all page scripts load, JSON logs, no secret | `scripts/container-smoke-test.sh` |
| Live (opt-in) | read master data and one day from `eg-ttm` | xUnit, trait `Category=Live`, skipped unless switched on |

Coverage is measured with `Microsoft.Testing.Extensions.CodeCoverage` (`dotnet test --coverage`). Target: at least 80 % line coverage for `Core` and `OctoMesh`. Reached (15.11.2026): Core 100 %, OctoMesh 98.4 %, Web 87.6 %.

## Steps

Each step ends with `dotnet build` and `dotnet test` green and is committed on `feature/offline-dashboard`. Documentation is updated in the same commit.

| # | Step | Result |
|---|---|---|
| 1 ✅ | Plan and application diagrams | this page, diagrams in the README |
| 2 ✅ | Restructure the repo: remove `EnergyManagementGeneral`, new solution `EG-TTM.slnx` with `src/` and `tests/`, `global.json` (SDK 11, Microsoft.Testing.Platform), `Directory.Build.props` (nullable, warnings as errors), central package versions | app starts, smoke test green. Test projects are created together with their first tests |
| 3 ✅ | Core: domain model, Vienna days, frozen rule, key figures, gaps | unit tests |
| 4 ✅ | OctoMesh: token and GraphQL client; **spike against `eg-ttm`** to confirm type names, archive IDs and column names; reference responses | unit tests, opt-in live tests |
| 5 ✅ | Queries and mapping: master data, daily sums, day profile, metering point values, data quality | unit tests on reference responses, live test |
| 6 ✅ | `EnergyDataService` with read-through and SQLite cache | unit + integration tests (fake OctoMesh with WireMock.Net) |
| 7 ✅ | Web host: configuration validation, stdout logging, health/readiness, metrics | integration tests, process test of the real app (stdout JSON, exit code) |
| 8 ✅ | Dashboard pages and charts | bUnit component and page tests, HTTP page tests against the fake OctoMesh |
| 9 ✅ | Dockerfile, `.dockerignore`, container smoke test, "run locally" doc | image runs locally on `127.0.0.1:8080`; `scripts/container-smoke-test.sh` passes |
| 10 ✅ | Merge into `master` | merged on 15.11.2026 with a merge commit (`598e4ec`), directly instead of a GitLab merge request (see decisions.md #19). Afterwards fixed: the container image served the pages without `blazor.web.js` (not interactive); browser tests and an asset check in the smoke test were added |

Deferred until authentication is decided (then planned again in detail):

| # | Step | Result |
|---|---|---|
| 11 | Dashboard login, as decided for the whole system | integration tests |
| 12 | Push the image to a registry; Kubernetes manifests (ConfigMap, PVC, Deployment with limits and probes, Service, Ingress) and operations doc | deployed in `grp-eg-ttm` |

Tasks that need you (because they involve your credentials):
- step 4 ✅: store the client secret locally with `dotnet user-secrets set "OctoMesh:ClientSecret" "<secret>" --project src/EgDashboard.Web` (stored outside the repo), so the live test and `dotnet run` work
- step 9 ✅: to run the container against the real tenant, set `OctoMesh__ClientSecret` in your own shell and pass it with `docker run -e OctoMesh__ClientSecret …` (no value on the command line)

## Open questions

1. **Before deployment (deferred):** how authentication works in the system; which registry the image goes to; is our namespace `grp-eg-ttm` and the host `eg-ttm-dashboard.machasing.com`? Requirements for the deployment are collected in [architecture.md](architecture.md#deployment-planned).
2. **Missing D+1 allocation:** the tenant had no allocation values for 11.–14.11.2026 although those days were past the cut-off. Ask the course staff if it persists (the dashboard shows those days as "gaps").
