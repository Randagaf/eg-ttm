# Operations: offline dashboard

How to run, configure and observe the dashboard (`src/EgDashboard.Web`): locally, as a container, in a local kind cluster and in the FH cluster `cloud-lab` (reached with `kubectl port-forward`, no Ingress while the login is off; [decisions.md](decisions.md) #26). Deployment requirements: [architecture.md](architecture.md#deployment-planned). Tests: [testing.md](testing.md).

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

The manifests are split into a base and one overlay per cluster (kustomize):

| File | What it is |
|---|---|
| `deploy/kind/cluster.yaml` | kind cluster with one node (`kind create cluster --name eg-ttm --config deploy/kind/cluster.yaml`) |
| `deploy/kind/kustomization.yaml` | namespace + `deploy/base` into namespace `grp-eg-ttm`, image `eg-ttm-dashboard:local`: `kubectl apply -k deploy/kind` |
| `deploy/kind/namespace.yaml` | namespace `grp-eg-ttm` with the lab cluster's quota and PodSecurity labels (`enforce: baseline`, `warn: restricted`); only for kind, the lab namespace already exists |
| `deploy/base/configmap.yaml` | the non-secret settings as environment variables (`OctoMesh__*`, `Data__CachePath=/data/…`, `DataProtection__KeysPath=/data/keys`) |
| `deploy/base/pvc.yaml` | 1 GiB `ReadWriteOnce` volume for the SQLite cache, default StorageClass (`standard` in kind, `local-path` in the lab) |
| `deploy/base/deployment.yaml` | one replica, strategy `Recreate`, image set by the overlay (`IfNotPresent`), UID 1654, read-only root filesystem with `emptyDir` `/tmp`, no capabilities, no service account token; requests 100m/256Mi, limits 500m/512Mi; startup and liveness probe `/healthz`, readiness `/readyz` |
| `deploy/base/service.yaml` | `ClusterIP` `eg-ttm-dashboard`, port 80 → 8080 |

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

## Deploy to cloud-lab

The FH cluster `cloud-lab` (rules: [lab-platform.md](lab-platform.md#kubernetes-cluster-cloud-lab)). Overlay `deploy/cloud-lab`: `deploy/base` into namespace `grp-eg-ttm`, image from `ghcr.io` with the pull secret `ghcr-pull`, **no Ingress** (the dashboard has no active login yet, so it is reached with `kubectl port-forward` only; AAA rule, [decisions.md](decisions.md) #26). Done by a team member with their own kubeconfig; nothing here needs or stores a secret in the repo.

You need: the personal kubeconfig from the infra team saved as `~/.kube/cloud-lab` (never commit or share it), FH VPN or eduroam, Docker, and a GitHub account with access to the image repository.

**1 Image to ghcr.io** (until the infra CI/CD template, [decisions.md](decisions.md) #27). Use a GitHub token (classic) with `write:packages`; type it at the prompt:

```
docker login ghcr.io -u <github-user>
docker build -f src/EgDashboard.Web/Dockerfile -t ghcr.io/<owner>/eg-ttm-dashboard:<tag> .
docker push ghcr.io/<owner>/eg-ttm-dashboard:<tag>
```

Use a new tag per version (e.g. `0.1.0`, or the short commit hash), never `latest`. The package stays **private**. Then set `newName` and `newTag` under `images:` in `deploy/cloud-lab/kustomization.yaml` to the pushed image and commit that change.

**2 Connect to the cluster:**

```
# PowerShell
$env:KUBECONFIG = "$HOME\.kube\cloud-lab"
# Git Bash
export KUBECONFIG=~/.kube/cloud-lab

kubectl config view --minify -o jsonpath='{..namespace}'   # our namespace, expected grp-eg-ttm
kubectl auth can-i create deployments -n grp-eg-ttm        # yes
```

If the namespace is not `grp-eg-ttm`, change `namespace:` in `deploy/cloud-lab/kustomization.yaml` (and in this page and [lab-platform.md](lab-platform.md)).

**3 Secrets** (by hand, once; running the commands again replaces them). The pull secret uses a GitHub token with **only** `read:packages`:

```
# PowerShell
$s = Read-Host -AsSecureString "client secret"
$env:OctoMesh__ClientSecret = [System.Net.NetworkCredential]::new('', $s).Password
kubectl -n grp-eg-ttm create secret generic eg-ttm-dashboard --from-literal=OctoMesh__ClientSecret="$env:OctoMesh__ClientSecret" --dry-run=client -o yaml | kubectl apply -f -
$t = Read-Host -AsSecureString "ghcr read token"
$env:GHCR_TOKEN = [System.Net.NetworkCredential]::new('', $t).Password
kubectl -n grp-eg-ttm create secret docker-registry ghcr-pull --docker-server=ghcr.io --docker-username=<github-user> --docker-password="$env:GHCR_TOKEN" --dry-run=client -o yaml | kubectl apply -f -

# Git Bash
read -rs -p "client secret: " OctoMesh__ClientSecret && export OctoMesh__ClientSecret
kubectl -n grp-eg-ttm create secret generic eg-ttm-dashboard --from-literal=OctoMesh__ClientSecret="$OctoMesh__ClientSecret" --dry-run=client -o yaml | kubectl apply -f -
read -rs -p "ghcr read token: " GHCR_TOKEN && export GHCR_TOKEN
kubectl -n grp-eg-ttm create secret docker-registry ghcr-pull --docker-server=ghcr.io --docker-username=<github-user> --docker-password="$GHCR_TOKEN" --dry-run=client -o yaml | kubectl apply -f -
```

**4 Deploy and open:**

```
kubectl apply -k deploy/cloud-lab
kubectl -n grp-eg-ttm rollout status deploy/eg-ttm-dashboard
kubectl -n grp-eg-ttm port-forward svc/eg-ttm-dashboard 8080:80     # http://localhost:8080
```

`kubectl kustomize deploy/cloud-lab` shows what will be applied. Watch it with `k9s --readonly` (pod, events, logs; don't open `:secrets` on a shared screen). **Check:** pod `1/1 Running`, `curl http://localhost:8080/readyz` gives 200 through the port-forward, the overview page shows data, `kubectl -n grp-eg-ttm get pvc` shows `Bound`.

**Update:** push a new tag, change `newTag`, `kubectl apply -k deploy/cloud-lab` (strategy `Recreate`: short downtime). **Remove:** `kubectl delete -k deploy/cloud-lab` (also deletes the PVC and so the cache; it fills again from OctoMesh). The Secrets stay until deleted by hand.

| Symptom | Cause / fix |
|---|---|
| `Unable to connect to the server` | VPN / eduroam missing, or `KUBECONFIG` not set in this shell |
| `forbidden … in the namespace` | wrong namespace name, see step 2 |
| `ErrImagePull` / `ImagePullBackOff`, `unauthorized` | `ghcr-pull` missing, wrong user/token, or the token lacks `read:packages`; `newName` must match the pushed image exactly (lower case) |
| `exceeded quota` | the namespace quota (4 CPU, 8 GiB, 20 GiB, 30 pods) is used up by other pods of the group |
| `CreateContainerConfigError` / `The ClientSecret field is required` | Secret `eg-ttm-dashboard` missing or empty: step 3, then `kubectl -n grp-eg-ttm rollout restart deploy/eg-ttm-dashboard` |
| PVC `Pending` | `local-path` binds when the pod is scheduled (`WaitForFirstConsumer`); check the pod's events |

## Switch on the login

The dashboard logs people in with **OctoMesh Identity (OIDC)**, as the infra AAA rule asks; it is **off** until the infra team issues an OIDC client for us (groups cannot create one). With the login on, every page, `/health` and `/metrics` need a logged-in user of tenant `eg-ttm`; only the probes `/healthz` and `/readyz` stay open. Only then may the dashboard get an Ingress.

What we need from the infra team: a client ID and secret (authorisation code flow with PKCE, confidential client), redirect URI `https://eg-ttm-dashboard.machasing.com/signin-oidc`, post-logout redirect URI `https://eg-ttm-dashboard.machasing.com/signout-callback-oidc`, scopes `openid profile`, login bound to tenant `eg-ttm` (`acr_values=tenant:eg-ttm`).

In cloud-lab:

1. Put the client ID into `deploy/cloud-lab/login/kustomization.yaml` (`Authentication__ClientId`; not a secret).
2. Create the Secret with the client secret (hidden prompt as in [Deploy to cloud-lab](#deploy-to-cloud-lab)): `kubectl -n grp-eg-ttm create secret generic eg-ttm-dashboard-oidc --from-literal=Authentication__ClientSecret="$env:OIDC_SECRET" --dry-run=client -o yaml | kubectl apply -f -` (Git Bash: `"$OIDC_SECRET"`).
3. Add `components: [login]` to `deploy/cloud-lab/kustomization.yaml` and `kubectl apply -k deploy/cloud-lab`. The component switches the login on and adds the Ingress `eg-ttm-dashboard.machasing.com` (class `nginx`, `force-ssl-redirect`, no `tls:` block).
4. Check from outside the FH VPN: `https://eg-ttm-dashboard.machasing.com/` redirects to `connect.machasing.com`, `http://…` redirects to `https://…`, `/healthz` answers without login, `/metrics` does not.

Locally: `dotnet user-secrets set "Authentication:ClientSecret" "<secret>" --project src/EgDashboard.Web`, then run with `Authentication__Enabled=true` and `Authentication__ClientId=<id>` (only if the client also allows `http://localhost:8080/signin-oidc`).

`Authentication:Enabled` is read once at start-up; the app refuses to start if the final configuration says otherwise than at registration, so the login can never end up silently off.

## Trader

`src/EgTtm.Trader` ([architecture.md](architecture.md#daily-flow-of-the-trader)): every `Trader:Interval` it fetches the results of unfinished delivery days and, from `Trader:RunAtLocalTime` (Vienna) on, plans the next delivery day: forecast (simulated: actuals of the same weekday one week earlier from the data cache API), `E_net`, at most one position on the trading platform, corrections only before `closesAt`. Every step is stored with its reason in the SQLite file `Trader:StorePath` (one state per day plus an append-only history).

**All three locally** (Git Bash; keys are local throw-away values, at least 24 characters):

```
dotnet run --project tools/TradingPlatformSimulator                       # :5080
InternalApi__Callers__trader=local-trader-key-0123456789abcdef \
TraderApi__BaseUrl=http://localhost:8090 TraderApi__ApiKey=local-dashboard-key-0123456789ab \
  dotnet run --project src/EgDashboard.Web                                 # :8080, also the data cache API
DataCache__ApiKey=local-trader-key-0123456789abcdef TradingPlatform__ApiKey=dev-eg-ttm-api-key \
Trader__Callers__operator=local-operator-key-0123456789abc Trader__Callers__dashboard=local-dashboard-key-0123456789ab \
  dotnet run --project src/EgTtm.Trader                                    # :8090
curl -X POST -H "X-Api-Key: local-operator-key-0123456789abc" http://localhost:8090/api/v1/runs
curl -X POST -H "X-API-Key: dev-admin-api-key" http://localhost:5080/markets/<day>/close    # settle in the simulator
curl -X POST -H "X-Api-Key: local-operator-key-0123456789abc" "http://localhost:8090/api/v1/runs?deliveryDate=<day>"
```

| Key | Default | Meaning |
|---|---|---|
| `Trader:StorePath` | `cache/eg-ttm-trader.db` | SQLite file (relative to the content root; `/data/…` on a PVC in Kubernetes) |
| `Trader:RunAtLocalTime` | `09:00` | from this Vienna time on, runs plan the next delivery day |
| `Trader:Interval` | `00:15:00` | scheduler interval (≥ 10 s) |
| `Trader:SchedulerEnabled` | `true` | `false`: runs only via `POST /api/v1/runs` |
| `Trader:Forecast` / `SimulatedForecastLagDays` | `Simulated` / `7` | forecast source until the AIT contract exists (decision #29) |
| `Trader:Callers:dashboard` / `operator` | — | **secret**: keys of the callers of the trader API |
| `DataCache:BaseUrl` / `ApiKey` / `RequestTimeout` | `http://localhost:8080` / — / `00:00:30` | data cache API; the key is **secret** (the data cache's key for caller `trader`) |
| `TradingPlatform:*` | off | trading platform client (`Enabled`, `BaseUrl`, `ApiKey` **secret**, `RequestTimeout`); Development: the local simulator |
| `Logging:Format` | `json` (`simple` in Development) | log format on stdout |

Endpoints: `/healthz`, `/readyz` (store usable), `/metrics`, the API in [data-contract.md § 6](data-contract.md#6-internal-api-of-the-trader-v1). Logs: category `EgTtm.Trader.TraderService` (every step per delivery day with status), `EgTtm.Trader.Access` (refused API calls), `EgTtm.TradingPlatform.TradingPlatformClient` (failed platform calls with request ID). Missing or invalid settings stop the start with one critical log line (exit code 1).

## Local trading platform simulator

`tools/TradingPlatformSimulator` is a trading platform for development and tests that implements the **whole** shared trade contract (`Infos/HandelsplatformAPI.yaml`, draft 0.3.1): login and logout with Bearer tokens, `/me`, registration and the admin's community management (status, credentials, delete), positions, markets, market close with settlement, result, allocations, trades and `/health/*`. It keeps everything in memory: a restart starts again with the configured markets and communities. Never deploy it behind a public Ingress (dev credentials, no persistence).

```
dotnet run --project tools/TradingPlatformSimulator        # http://localhost:5080 (environment Development)
```

Dev accounts (only in `tools/TradingPlatformSimulator/appsettings.Development.json`, obviously fake values): admin `admin@simulator.local` with API key `dev-admin-api-key`; community `eg-ttm` (ID `3f6c1c8e-5b1f-4c37-a8b1-1c6d9b9d2a10`) with API key `dev-eg-ttm-api-key`; a second community `eg-other` with `dev-eg-other-api-key`. Example (Git Bash):

```
curl -H "X-API-Key: dev-eg-ttm-api-key" "http://localhost:5080/markets?status=OPEN"
curl -X POST -H "X-API-Key: dev-eg-ttm-api-key" -H "Idempotency-Key: $(uuidgen)" -H "Content-Type: application/json" \
     -d '{"deliveryDate":"<an open day>","type":"OFFER","quantityKwh":42.5}' http://localhost:5080/positions
curl -X POST -H "X-API-Key: dev-admin-api-key" http://localhost:5080/markets/<day>/close     # settle the day
```

How it behaves (all from the contract, details and tests in [testing.md](testing.md)):

- **Markets** are created at start, as the contract expects the operator to do outside the API: one `DAY` market per day from today − `DaysBack` to today + `DaysAhead` (Vienna). `closesAt` is the day before delivery at `ClosesAtLocalTime` (Vienna); if that is already past at start (historical market runs), start + `LateMarketWindow`. Days in `QuarterHourDates` are `QUARTER_HOUR` markets.
- **Settlement** when the admin calls `POST /markets/{d}/close`: OPEN positions become CLOSED (REJECTED for a community that is not ACTIVE), then the reference rule of group 1 with fixed prices: pro rata on oversupply (rounded down to 0.001 kWh, the rest by `createdAt`), demands covered from offers and the reserve plant, every amount rounded commercially per trade; result, allocations and trades are stored in one step (`SETTLED`, answer 200). A day in `FailFirstSettlementOf` fails at the first attempt (`FAILED`, answer 202, poll `GET /markets/{d}`); calling close again retries.
- **Rules:** the contract's check order (401 → 429 → 403 → idempotency → 400 → 404 → 403 own resource → 409), idempotency per identity (same key and same JSON content: the stored answer, also after `closesAt`; other content: `409 IDEMPOTENCY_KEY_REUSED`), one position per community, day and interval, `MARKET_CLOSED` from `closesAt`, tenant separation (a community sees only its own data, foreign IDs 403), `X-Request-Id` and `Api-Version` on every answer, API keys and passwords stored only as hashes, rate limit and lockout after failed logins on the public endpoints (`429` with `Retry-After`).
- **Access log:** every 401 and 403 is logged (category `TradingPlatformSimulator.Access`) with request ID, time, identity, endpoint and target community, never with credentials.

| Key (section `Simulator`) | Default | Meaning |
|---|---|---|
| `Admin:Email` / `Password` / `ApiKey` | — | the operator's account (Development only) |
| `Communities:n:Id`, `Email`, `CommunityCode`, `Name`, `Status`, `ApiKey`, `Password` | — | communities known at start (the API can register more) |
| `Markets:DaysBack` / `DaysAhead` | `7` / `3` | which delivery days get a market |
| `Markets:ClosesAtLocalTime` / `LateMarketWindow` | `12:00` / `01:00:00` | `closesAt` rule, see above |
| `Markets:QuarterHourDates:n` | — | days with `QUARTER_HOUR` markets |
| `Prices:BuyEurPerKwh` / `SellEurPerKwh` / `ReserveEurPerKwh` | `0.10` / `0.14` / `0.20` | fixed prices (reference example of the contract) |
| `Reserve:CapacityKwh` | — (enough) | reserve capacity per interval; less gives `PARTIAL` / `UNAVAILABLE` and `RESERVE_SHORTAGE` |
| `RateLimit:PermitLimit` / `Window` / `MaxFailedLogins` / `Lockout` | `20` / `00:01:00` / `5` / `00:01:00` | limits of login and registration |
| `TokenLifetime` | `01:00:00` | validity of Bearer tokens (`expiresIn`) |
| `FailFirstSettlementOf:n` | — | days whose first settlement fails |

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
| `Authentication:Enabled` | `false` | login via OctoMesh Identity (OIDC); read at start-up ([Switch on the login](#switch-on-the-login)) |
| `Authentication:Authority` | `https://connect.machasing.com` | OIDC issuer (discovery document); HTTPS required |
| `Authentication:Tenant` | `eg-ttm` | sent as `acr_values=tenant:<tenant>` |
| `Authentication:ClientId` | — | OIDC client from the infra team; required when the login is on |
| `Authentication:ClientSecret` | — | **secret**: user-secrets locally, Kubernetes Secret `eg-ttm-dashboard-oidc`; required when the login is on |
| `Authentication:Scopes` | `openid profile` | requested scopes |
| `DataProtection:KeysPath` | — (in Kubernetes `/data/keys`) | folder for the keys of the login cookie and Blazor circuits; on the volume they survive pod restarts |
| `InternalApi:Callers:dashboard` / `InternalApi:Callers:trader` | — (no caller: every API request 401) | **secret**: key of each service that calls the internal API `/api/v1` (at least 24 characters, each different); Kubernetes Secret or user-secrets, never in a repo file. Generate e.g. with `openssl rand -base64 32` |
| `TraderApi:BaseUrl` | — (page "Trading" says: no trader connected) | trader service, e.g. `http://localhost:8090` or the trader's Kubernetes service |
| `TraderApi:ApiKey` | — | **secret**: the trader's key for caller `dashboard` (at least 24 characters; required when `BaseUrl` is set) |
| `TraderApi:RequestTimeout` | `00:00:15` | timeout of the trader API |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | — | when set, metrics and traces are also exported via OTLP (e.g. dash0) |

The dashboard no longer contains the trading-platform client: it is the library `src/EgTtm.TradingPlatform`, which the trader service will host ([architecture.md](architecture.md#target-design-three-services)). Its settings (section `TradingPlatform`: `Enabled` default `false`, `BaseUrl` HTTPS except loopback, `ApiKey` **secret**, `RequestTimeout` default `00:00:30`, at most five minutes) are validated at start-up of the hosting service; the API key comes from user-secrets or a Kubernetes Secret and is never logged. The client does not retry by itself; a caller that retries a position submission must reuse the same `Idempotency-Key`.

## Endpoints

| Path | Purpose | Answer |
|---|---|---|
| `/healthz` | liveness: the process answers | always 200, no checks; no login needed |
| `/readyz` | readiness: the local cache can be used | 200, or 503 if the SQLite file cannot be opened; no login needed |
| `/health` | all checks for people | includes `octomesh`: outcome of the **last** call (Degraded after a failure); never calls OctoMesh itself |
| `/metrics` | Prometheus text format | see Metrics |
| `/api/v1/...` | internal API of the data cache for the trader and the dashboard ([data-contract.md § 5](data-contract.md#5-internal-api-of-the-data-cache-v1)) | needs `X-Api-Key` of a caller allowed on the endpoint; 401/403 otherwise |
| `/signin-oidc`, `/signout-callback-oidc` | OIDC callbacks | only with the login on |
| `POST /logout` | ends the session here and at OctoMesh Identity | only with the login on (button in the header) |

With the login on, every path except `/healthz` and `/readyz` redirects to OctoMesh Identity when nobody is logged in (pages, `/health` and `/metrics` included).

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
| `EgDashboard.Web.Trading.TraderClient` | trader API refused or not reachable, with the request ID |
| `EgDashboard.Web.Api.Access` | every rejected internal API request (401/403) with request ID, caller, endpoint and remote address, never the key: evidence for the security test "foreign access is rejected and logged" |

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
