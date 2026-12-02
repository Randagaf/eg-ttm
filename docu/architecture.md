# Architecture

Status: the read-only dashboard is built. The trading-platform HTTP client is implemented but disabled by default and tested only against a simulated service; forecast-driven submissions and Cloud-Lab deployment are still gated/planned. Sections marked **planned** are the target design, not built yet. Update this page when a part is built or the design changes. Decisions and their reasons: [decisions.md](decisions.md).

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

## Target components (planned unless marked implemented)

| Component | Responsibility |
|---|---|
| Metering point registry | Master data of metering points: unique ID, type (consumer/producer/prosumer), status, activation/deactivation dates, change history |
| Reading ingestion | Accepts 15-minute readings; validates (known and active metering point, unambiguous interval, kWh); idempotent; flags gaps; versions corrections |
| Aggregation | Quarter-hour and daily sums of consumption and production; recalculates after corrections |
| Forecast client | Fetches the day-ahead forecast from AIT Analytics; defined fallback or traceable error on outage |
| Position service | `E_net = E_prod − E_cons` from the forecast; at most one position per delivery day; change or cancel only before market close |
| Trading client | All authenticated `ENERGY_COMMUNITY` operations in OpenAPI draft 0.3.1 are implemented and tested against WireMock; ADMIN operations, public registration and live connection remain out of scope/planned |
| Dashboard | Web UI: readings, data quality, position, trade result, errors |
| Ops endpoints | Health and readiness, structured logs, metrics |

## Offline dashboard (built, first building block)

A standalone, read-only dashboard that reads our tenant `eg-ttm` via OctoMesh GraphQL and visualises master data, daily balances, key figures and data quality. Not connected to AIT or the trading platforms; runs locally only (no login yet). Plan: [offline-dashboard-plan.md](offline-dashboard-plan.md); operations: [operations.md](operations.md); tests: [testing.md](testing.md). Diagram: [README](../README.md#application-diagrams).

## What exists today

Solution `EG-TTM.slnx` (.NET 11). The RabbitMQ library `EnergyManagementGeneral`, copied from an earlier project, was removed: the dashboard reads OctoMesh directly and needs no message broker.

| Project | State |
|---|---|
| `src/EgDashboard.Core` | domain model and analysis, done (see below) |
| `src/EgDashboard.OctoMesh` | token client (`client_credentials`, cached, one request at a time) and read-only GraphQL client (errors despite HTTP 200, one retry with a new token on 401, `mutation`/`subscription` refused); token endpoint 5xx counts as an outage, and after a failed token request no new attempt for `TokenFailureCooldown`; `AddOctoMesh` binds the `OctoMesh` section and validates it at start-up. `OctoMeshEnergyDataSource` implements `IEnergyDataSource` with the queries in `Queries.cs` (master data, daily sums, day profile, quality counts, values of one metering point), paging with a guard against cursors that do not advance |
| `src/EgDashboard.Web` | Blazor Server dashboard (pages below); OctoMesh client registered (no start without client secret); disabled-by-default trading-platform client in `TradingPlatform/`; read-through layer in `Data/` (see below); stdout logging, `/healthz`, `/readyz`, `/health`, `/metrics` in `Hosting/` ([operations.md](operations.md)) |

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
| `IEnergyDataSource` | read access the app needs; implemented by `EgDashboard.OctoMesh` |

### Dashboard pages (`EgDashboard.Web/Components`)

All pages are interactive on the server (Blazor Server, prerendered), read only through `EnergyDataService`, show where their data came from and show OctoMesh errors as a readable banner with a hint (no stack trace).

| Page | Route | Shows |
|---|---|---|
| Overview | `/?from=&to=` (default: last 30 frozen days) | stat tiles (consumption, production, covered, surplus, D, U, net from actuals; ratios only over allocated days), line chart per day, notes for failed or not allocated days |
| Day profile | `/day?date=` (default: latest frozen day) | tiles and 15-minute chart of one day; marks days that are not frozen yet or not allocated |
| Metering points | `/metering-points` | master data table with filter by type and search |
| Metering point | `/metering-points/{rtId}?date=` | master data, 15-minute chart per register, value counts per quality, gaps with times |
| Data quality | `/quality?from=&to=` (default: last 14 frozen days) | per day: status (complete / estimated / gaps / no data, icon + label), expected/received/missing, L1/L2/L3, registers with gaps |
| Status | `/status` | OctoMesh state (last success/failure), settings without the secret, cache statistics, clear cache (with confirmation) |

Charts (`Components/Charts/LineChart.razor`) are server-rendered SVG without a JS library: 2px lines with gaps for missing values, legend plus direct end labels when they don't collide, crosshair and one tooltip for every series on hover or keyboard focus, and a table view with every value. Colors: categorical slots 1-3 (blue, orange, aqua), fixed per meaning, checked with the dataviz palette validator in light and dark mode; text never uses series colors; status uses icon + label.

### Read-through layer (`EgDashboard.Web/Data`)

| Type | Role |
|---|---|
| `EnergyDataService` | the only entry point for pages; every result says where it came from (`Live`, `Memory`, `Cache`). Date ranges: one query per day, at most `MaxParallelQueries` at a time; a failed day becomes an error entry, the other days still load |
| `SqliteDayCache` | SQLite file (`Data:CachePath`, default `cache/eg-dashboard-cache.db` under the content root); one row per kind and day with the value as JSON and a schema version |
| `ShortTermCache` | in-memory, `Data:ShortCacheDuration` (60 s) for open days, `Data:MasterDataCacheDuration` (5 min) for metering points; concurrent requests share one fetch |
| `OctoMeshStatus`, `DashboardMetrics` | last success/failure of OctoMesh calls; counters `eg_dashboard.cache.hits`, `eg_dashboard.cache.misses`, `eg_dashboard.octomesh.calls` (meter `EgDashboard`) |

**What is cached in SQLite:** a day only once it is frozen (from d+1 at `Data:CutOff`, default 06:00 Vienna) **and** complete: daily balance, day profile and quality counts need the D+1 allocation registers, the values of one metering point must have no gaps. Everything else is read live. The cache can be cleared (status page, `EnergyDataService.ClearCacheAsync`); this is needed after a simulation reset. With `Data:CacheEnabled=false` nothing is stored.

The app's date logic uses its own clock registration (keyed `TimeProvider` `dashboard-clock`), which tests replace; HTTP retries and timeouts use the global `TimeProvider`.

### Hosting and container (`EgDashboard.Web/Hosting`, `Dockerfile`)

- **Start-up:** options are validated at start; a missing client secret ends the app with one critical log line and exit code 1. The effective configuration (without the secret) is logged once the host has started.
- **Logs** only to stdout (JSON lines; simple lines in Development). **Endpoints:** `/healthz`, `/readyz` (cache only, not OctoMesh), `/health`, `/metrics` (OpenTelemetry, OTLP when `OTEL_EXPORTER_OTLP_ENDPOINT` is set). Details: [operations.md](operations.md).
- **Image:** multi-stage build; runtime `aspnet:11.0-resolute-chiseled-extra` (no shell, ICU + tzdata), non-root UID 1654, port 8080, cache volume `/data`, works with a read-only root filesystem. The publish step restores again after copying the sources, otherwise the package with `blazor.web.js` is missing and the pages are not interactive.

## Deployment (planned)

Container image deployed to our team namespace on the cluster `cloud-lab` (presumably `grp-eg-ttm`, to be confirmed). Lab rules are collected in [lab-platform.md](lab-platform.md#kubernetes-cluster-cloud-lab). The manifests in `kind/` already follow the points below except the Ingress and dash0; they run in a local kind cluster ([operations.md](operations.md#run-in-local-kubernetes-kind)) and are the starting point for the lab cluster. For the dashboard this means:

- Cloud-Lab deployment is deferred until the access decision is explicitly recorded. Port-forwarding to localhost may be sufficient for a personal demo; otherwise authentication must be implemented before an Ingress is added. See [handelsplattform-kubernetes-plan.md](handelsplattform-kubernetes-plan.md).
- **Only with a login.** An Ingress is reachable from the internet, and the dashboard shows personal data (15-minute values per metering point).
- Ingress host following the scheme `<gruppe>-<dienst>.machasing.com`, e.g. `eg-ttm-dashboard.machasing.com`; HTTPS comes from the wildcard certificate (no `tls:` block).
- **One replica**, deployment strategy `Recreate`: the SQLite cache lives on a `local-path` PVC (ReadWriteOnce, one node). A 1 GiB PVC mounted at `/data` is plenty.
- `resources.requests`/`limits` set (namespace quota: 4 CPU, 8 GiB RAM, 20 GiB storage, 30 pods); start with requests 100m/256Mi, limits 500m/512Mi.
- `securityContext`: `runAsNonRoot`, UID 1654, `readOnlyRootFilesystem: true` with an `emptyDir` for `/tmp`; no privileges (namespace enforces PodSecurity `baseline`).
- Probes: liveness `/healthz`, readiness `/readyz`.
- Configuration via a ConfigMap (`OctoMesh__*`, `Data__*`), the client secret via a Kubernetes Secret (`OctoMesh__ClientSecret`), created by hand with `kubectl create secret`, never as a file in the repo.
- ASP.NET Core Data Protection keys (used for Blazor circuits and antiforgery) are kept in the container's home directory; the container warns about this at start. With one replica this only means that open browser sessions reconnect after a pod restart; for more replicas the keys must be shared (e.g. on the PVC).
- Logs and metrics go to dash0 via the infra team's setup (stdout and OTLP).
- External endpoints (AIT, trading platform, adapter) are configurable, secrets come from Kubernetes Secrets.
