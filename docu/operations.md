# Operations: offline dashboard

How to run, configure and observe the dashboard (`src/EgDashboard.Web`). For now it runs **only locally** (also in a local kind cluster); the lab Kubernetes cluster follows once authentication is decided (see [offline-dashboard-plan.md](offline-dashboard-plan.md) and the deployment requirements in [architecture.md](architecture.md#deployment-planned)). Tests: [testing.md](testing.md).

## Prerequisites

| Tool | For | Check |
|---|---|---|
| .NET 11 SDK, **x64** | build, test, run | `dotnet --list-sdks` shows `11.0.1xx` under `C:\Program Files\dotnet` (an x86 SDK under `Program Files (x86)` is the wrong one) |
| Docker | container image, smoke test | `docker version` |
| Microsoft Edge | browser tests (Playwright uses the installed Edge) | — |
| JetBrains Rider (current version) | IDE; opens the `.slnx` solution | — |
| Node.js (optional) | only to re-validate the chart palette with the dataviz validator | `node --version` |
| Client secret of `eg-ttm-api` | reading real data | handed out by the course staff; store it with user-secrets (below) |

Install commands, kind/kubectl and the list of NuGet packages: [README § Prerequisites](../README.md#prerequisites).

## Run locally

```
dotnet user-secrets set "OctoMesh:ClientSecret" "<secret>" --project src/EgDashboard.Web   # once
dotnet run --project src/EgDashboard.Web                                                    # http://localhost:8080
```

`dotnet run` uses the launch profile: environment `Development` (loads user-secrets, readable log lines), address `http://localhost:8080`. The app listens on localhost only and has **no login**: don't expose it.

## Run as a container (local)

```
docker build -f src/EgDashboard.Web/Dockerfile -t eg-ttm-dashboard:local .
```

The secret is never in the image. Set it in your own shell (it stays out of the command line and the shell history if you type it at a prompt), then pass the variable by name:

```
# PowerShell (5.1 and 7; -MaskInput exists only in 7 and 5.1 would echo the secret)
$s = Read-Host -AsSecureString "client secret"
$env:OctoMesh__ClientSecret = [System.Net.NetworkCredential]::new('', $s).Password
# Git Bash
read -rs -p "client secret: " OctoMesh__ClientSecret && export OctoMesh__ClientSecret

docker run --rm -p 127.0.0.1:8080:8080 -e OctoMesh__ClientSecret -v eg-ttm-dashboard-data:/data eg-ttm-dashboard:local
```

Then open http://localhost:8080. `-p 127.0.0.1:8080:8080` publishes the port on the local machine only (the dashboard has no login). The named volume `eg-ttm-dashboard-data` keeps the day cache between runs; leave `-v …` out for a throw-away cache.

The image (`src/EgDashboard.Web/Dockerfile`): multi-stage build with the .NET 11 SDK; runtime `mcr.microsoft.com/dotnet/aspnet:11.0-resolute-chiseled-extra` (Ubuntu chiseled: no shell, no package manager; "extra" brings ICU and tzdata for Europe/Vienna); runs as non-root UID 1654; port 8080; JSON logs on stdout; cache at `/data` (volume). It also works with a read-only root filesystem (`--read-only --tmpfs /tmp`), as Kubernetes will run it. `.dockerignore` keeps `Infos/` (course material and credential files), tests, docs and local caches out of the build context.

At start the container logs two Data Protection warnings (keys stored in the container, not encrypted). They are harmless locally: the keys only protect Blazor circuits and antiforgery tokens, and a restarted container just means the browser reconnects. See the deployment notes in [architecture.md](architecture.md#deployment-planned) for Kubernetes.

**Check the image** without real credentials: `bash scripts/container-smoke-test.sh` (what it checks: [testing.md](testing.md#opt-in-tests)). After rebuilding the image, stop a running old container first and reload the browser page (Ctrl+F5).

## Run in local Kubernetes (kind)

A rehearsal of the later deployment in a Kubernetes cluster running in Docker on your own machine. Step-by-step commands: [README](../README.md#run-in-local-kubernetes-kind). Extra tool: [kind](https://kind.sigs.k8s.io/) (`kind version`; tried with v0.33.0, node image Kubernetes v1.37).

| File in `kind/` | What it is |
|---|---|
| `cluster.yaml` | kind cluster with one node (`kind create cluster --name eg-ttm --config kind/cluster.yaml`) |
| `kustomization.yaml` | applies everything below into namespace `grp-eg-ttm`: `kubectl apply -k kind/` |
| `namespace.yaml` | namespace `grp-eg-ttm` with the lab cluster's quota and PodSecurity labels (`enforce: baseline`, `warn: restricted`); only for kind, the lab namespace already exists |
| `configmap.yaml` | the non-secret settings as environment variables (`OctoMesh__*`, `Data__CachePath=/data/…`) |
| `pvc.yaml` | 1 GiB `ReadWriteOnce` volume for the SQLite cache, default StorageClass (`standard` in kind, `local-path` in the lab) |
| `deployment.yaml` | one replica, strategy `Recreate`, image `eg-ttm-dashboard:local` (`IfNotPresent`), UID 1654, read-only root filesystem with `emptyDir` `/tmp`, no capabilities, no service account token; requests 100m/256Mi, limits 500m/512Mi; startup and liveness probe `/healthz`, readiness `/readyz` |
| `service.yaml` | `ClusterIP` `eg-ttm-dashboard`, port 80 → 8080 |

- **Secret:** `eg-ttm-dashboard` with the key `OctoMesh__ClientSecret`, created by hand with `kubectl create secret generic …` and never stored as a file. Without it the pod stays in `CreateContainerConfigError`; create it and the pod starts by itself.
- **Image:** there is no registry; `kind load docker-image eg-ttm-dashboard:local --name eg-ttm` copies the local image onto the node. After a rebuild: load again, then `kubectl rollout restart deploy/eg-ttm-dashboard`.
- **Access:** no Ingress and no NodePort (no login yet). `kubectl port-forward svc/eg-ttm-dashboard 8080:80` listens on `localhost` only.
- The pod meets PodSecurity `restricted`, so applying gives no warnings. The cache survives pod restarts (PVC) but not `kind delete cluster`.

| Symptom | Cause / fix |
|---|---|
| `CreateContainerConfigError`, `secret "eg-ttm-dashboard" not found` | create the secret (in namespace `grp-eg-ttm`) |
| `CrashLoopBackOff`, log `The ClientSecret field is required` | the secret exists but is empty. Typical in PowerShell: `"$OctoMesh__ClientSecret"` is an unset PowerShell variable, the environment variable is `"$env:OctoMesh__ClientSecret"`. Create the secret again (the README's command replaces it), then `kubectl rollout restart deploy/eg-ttm-dashboard` |
| `secrets "eg-ttm-dashboard" already exists` | plain `kubectl create secret` does not overwrite; use the README's form with `--dry-run=client -o yaml \| kubectl apply -f -` |
| PowerShell prompt shows `-MaskInput client secret:` and the typed secret is visible | Windows PowerShell 5.1 has no `-MaskInput`; use `Read-Host -AsSecureString` as shown above |
| `ErrImagePull` / `ImagePullBackOff` for `eg-ttm-dashboard:local` | image not loaded into this cluster: `kind load docker-image …` (with `--name eg-ttm`) |
| `exceeded quota` / `must specify limits` | every container needs `resources.limits`, as in the lab cluster |
| `kind` not found right after installing it | open a new terminal (winget changes `PATH` only for new shells) |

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
| `Data:CachePath` | `cache/eg-dashboard-cache.db` | SQLite file, relative to the content root (`src/EgDashboard.Web` with `dotnet run`), not in git |
| `Data:CutOff` | `06:00` | local time on d+1 from which day d is frozen |
| `Data:ShortCacheDuration` | `00:01:00` | reuse of live data (open days) |
| `Data:MasterDataCacheDuration` | `00:05:00` | reuse of the metering point list |
| `Data:MaxRangeDays` / `MaxParallelQueries` | `92` / `4` | largest date range per request / parallel OctoMesh queries |
| `Logging:Format` | `json` (`simple` in Development) | log format on stdout |
| `TradingPlatform:Enabled` | `false` | register an active trading-platform client; no position is submitted automatically |
| `TradingPlatform:BaseUrl` | — | API base URL; HTTPS is required except for loopback HTTP in local tests |
| `TradingPlatform:ApiKey` | — | **secret**: user-secrets locally, environment variable or Kubernetes Secret; never in a repo file |
| `TradingPlatform:RequestTimeout` | `00:00:30` | request timeout (greater than zero, at most five minutes) |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | — | when set, metrics and traces are also exported via OTLP (e.g. dash0) |

The trading client is currently exercised only by automated tests against WireMock. It performs no background requests. It implements the authenticated `ENERGY_COMMUNITY` operations from `Infos/HandelsplatformAPI.yaml` (draft 0.3.1): identity and own-profile read/update, market listing/details, position submission/list/read/update/cancel, allocations and trades. ADMIN operations, public registration, browser login/logout and unauthenticated health checks are not part of this machine client. To call it from application code, set `TradingPlatform:Enabled=true` and provide a confirmed API host and key. For local secret storage use `dotnet user-secrets set "TradingPlatform:ApiKey" "<key>" --project src/EgDashboard.Web`; never run `dotnet user-secrets list` or print the configuration. The API key must be supplied through a Kubernetes Secret if enabled in Kubernetes. API errors are surfaced as `TradingPlatformException` with status, code, request ID, details and any `Retry-After` header. Automatic retries are intentionally not configured; callers must retain and reuse the same `Idempotency-Key` if they explicitly retry a position submission.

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
| `EgDashboard.Web.TradingPlatform.TradingPlatformClient` | failed trading API calls with operation, HTTP status, error code and request ID |
| `EgDashboard.Web.Data.EnergyDataService` | failed reads; frozen days that stay live because they are incomplete |
| `EgDashboard.Web.Data.SqliteDayCache` | cache opened, cleared, unreadable entries |

Tokens, OctoMesh client secret and trading-platform API key are never logged.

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
| `GraphQL error … ASSET1004` | query does not match the archive; see [data-contract.md § 4](data-contract.md#4-octomesh-graphql-read-our-own-tenant) |
| days without G.03/P.01T, quality "gaps" | D+1 allocation not (yet) written in OctoMesh; those days stay live and are not cached |
| page loads but no button, filter or chart hover reacts | `_framework/blazor.web.js` is not served (HTTP 404), so the interactive connection never starts. Happened with an image built with `publish --no-restore` (fixed in the Dockerfile); `scripts/container-smoke-test.sh` checks it |
| `dotnet`: SDK 11 not found, or tests fail to start | the `dotnet` on PATH has no x64 SDK 11; see Prerequisites |
| Rider does not open `EG-TTM.slnx` | update Rider (the `.slnx` format needs a current version) |
| old numbers after a simulation reset | status page → Clear cache (or delete the SQLite file while the app is stopped) |
