# Operations: offline dashboard

How to run, configure and observe the dashboard (`src/EgDashboard.Web`). For now it runs **only locally**; Kubernetes follows once authentication is decided (see [offline-dashboard-plan.md](offline-dashboard-plan.md)).

## Run locally

```
dotnet user-secrets set "OctoMesh:ClientSecret" "<secret>" --project src/EgDashboard.Web   # once
dotnet run --project src/EgDashboard.Web                                                    # http://localhost:8080
```

`dotnet run` uses the launch profile: environment `Development` (loads user-secrets, readable log lines), address `http://localhost:8080`. The app listens on localhost only and has **no login**: don't expose it.

## Configuration

`appsettings.json`, overridable by environment variables (`Section__Key`, e.g. `OctoMesh__ClientSecret`). Invalid or missing settings stop the app at start-up with one critical log line and exit code 1.

| Key | Default | Meaning |
|---|---|---|
| `OctoMesh:Tenant` | `eg-ttm` | tenant, bound into every token |
| `OctoMesh:ClientId` | `eg-ttm-api` | service client (`client_credentials`) |
| `OctoMesh:ClientSecret` | — | **secret**: user-secrets locally, environment variable or Kubernetes Secret otherwise; never in a file in the repo |
| `OctoMesh:TokenUrl` | `https://connect.machasing.com/connect/token` | identity service |
| `OctoMesh:AssetsUrl` | `https://assets.machasing.com` | GraphQL at `{AssetsUrl}/tenants/{Tenant}/GraphQL` |
| `OctoMesh:QuarterHourArchiveId` | `ec0000000000000000000a01` | archive with the 15-minute values |
| `OctoMesh:AttemptTimeout` / `TotalTimeout` | `00:00:30` / `00:01:30` | per HTTP attempt / per call incl. retries |
| `OctoMesh:RetryAttempts` / `RetryDelay` | `3` / `00:00:02` | retries for network errors, 5xx, 408, 429 (exponential, jitter) |
| `OctoMesh:TokenRefreshMargin` | `00:01:00` | renew the token this long before it expires |
| `OctoMesh:TokenFailureCooldown` | `00:00:10` | after a failed token request, further requests fail at once for this long instead of each trying again |
| `Data:CacheEnabled` | `true` | keep frozen, complete days in SQLite |
| `Data:CachePath` | `data/eg-dashboard-cache.db` | SQLite file, relative to the content root (`src/EgDashboard.Web` with `dotnet run`), not in git |
| `Data:CutOff` | `06:00` | local time on d+1 from which day d is frozen |
| `Data:ShortCacheDuration` | `00:01:00` | reuse of live data (open days) |
| `Data:MasterDataCacheDuration` | `00:05:00` | reuse of the metering point list |
| `Data:MaxRangeDays` / `MaxParallelQueries` | `92` / `4` | largest date range per request / parallel OctoMesh queries |
| `Logging:Format` | `json` (`simple` in Development) | log format on stdout |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | — | when set, metrics and traces are also exported via OTLP (e.g. dash0) |

## Endpoints

| Path | Purpose | Answer |
|---|---|---|
| `/healthz` | liveness: the process answers | always 200, no checks |
| `/readyz` | readiness: the local cache can be used | 200, or 503 if the SQLite file cannot be opened |
| `/health` | all checks for people | includes `octomesh`: outcome of the **last** call (Degraded after a failure); never calls OctoMesh itself |
| `/metrics` | Prometheus text format | see Metrics |

OctoMesh is deliberately **not** part of readiness: if the identity service or GraphQL is down, the app stays in service and still shows cached days; pages show the error.

## Logs

All logs go to **stdout**, nothing to files or stderr. Default format: one JSON object per line (`Timestamp` in UTC, `LogLevel`, `Category`, `Message`, `State`, `Scopes`), ready for container log collectors. Locally (Development) readable single lines.

Worth knowing:

| Category | When |
|---|---|
| `EgDashboard.Web.Hosting.StartupConfigurationLogger` | at start: tenant, client, URLs, cache path, cut-off (never the secret) |
| `EgDashboard.OctoMesh.AccessTokenProvider` | token issued / rejected (OAuth error code) / identity unreachable |
| `EgDashboard.OctoMesh.GraphQlClient` | failed queries with operation, HTTP status, GraphQL error code |
| `EgDashboard.Web.Data.EnergyDataService` | failed reads; frozen days that stay live because they are incomplete |
| `EgDashboard.Web.Data.SqliteDayCache` | cache opened, cleared, unreadable entries |

Tokens and the client secret are never logged (covered by tests).

## Metrics

OpenTelemetry, resource `service.name = eg-ttm-dashboard`: ASP.NET Core, HttpClient and runtime metrics, plus

| Metric (Prometheus name) | Tags | Meaning |
|---|---|---|
| `eg_dashboard_cache_hits_total` | `kind` | days served from SQLite |
| `eg_dashboard_cache_misses_total` | `kind` | frozen days not in SQLite yet |
| `eg_dashboard_octomesh_calls_total` | `kind`, `outcome` (`success`/`error`) | data requests to OctoMesh |

## Troubleshooting

| Symptom | Cause / fix |
|---|---|
| `Invalid configuration … ClientSecret` at start | secret missing: `dotnet user-secrets set …` (Development) or `OctoMesh__ClientSecret` |
| `Token request rejected: HTTP 400 (invalid_client)` | wrong client id or secret, or tenant |
| `Identity service connect.machasing.com unavailable: HTTP 503` | outage of the identity service (seen on 15.11.2026); cached days still show, retry later |
| `OctoMesh refused …: HTTP 401/403` | client lacks a role (`StreamDataReader`) or tenant mismatch |
| `GraphQL error … ASSET1004` | query does not match the archive; see `docu/data-contract.md` § 5 |
| days without G.03/P.01T, quality "gaps" | D+1 allocation not (yet) written in OctoMesh; those days stay live and are not cached |
| old numbers after a simulation reset | status page → Clear cache (or delete the SQLite file while the app is stopped) |
