# Energy Community (Energiegemeinschaft) — eg-ttm

Semester project for the course *Verteilte Systeme und Cloud-Technologien* (FH, winter semester 2026/27).

We build and run our own **energy community**. It manages its metering points and meter readings, works out how much energy it will have spare or need the next day, uses a forecast service, and reports that amount to a trading platform.

> **Status (02.12.2026):** the three services of the target design are built and deploy together to Kubernetes (kind rehearsed; FH cluster with port-forward, login prepared): the **data cache** (the only OctoMesh reader), the read-only **dashboard** and the **trader** (forecast simulated until an AIT service is connected, at most one position per day, trade contract draft 0.3.1). The AIT forecast contract v1.0 has arrived (11.12.); its client is next. There is no real trading platform yet: in kind the trader trades with our contract simulator as a sidecar; in the FH cluster it plans nothing until an IMC host exists. Next steps in [docu/roadmap.md](docu/roadmap.md). See [Application diagrams](#application-diagrams).

## Contents

- [What the application does](#what-the-application-does)
  - [How the daily position is calculated](#how-the-daily-position-is-calculated)
- [Application diagrams](#application-diagrams)
  - [Now: three services (built)](#now-three-services-built)
  - [Final application: three services](#final-application-three-services)
- [Technology](#technology)
- [Prerequisites](#prerequisites)
  - [Tools](#tools)
  - [NuGet packages](#nuget-packages)
- [Getting started](#getting-started)
  - [Run in local Kubernetes (kind)](#run-in-local-kubernetes-kind)
- [Documentation](#documentation)
- [Useful links](#useful-links)
- [Security](#security)

## What the application does

**Inside the community**
- manage members and metering points (consumers, producers, prosumers)
- import 15-minute meter readings and check them for errors
- add up consumption and production per quarter-hour and per day
- show everything in a web dashboard

**With external systems**
- get a forecast for the next day from the **AIT Analytics service**
- report one **offer** (surplus) or one **demand** (deficit) per day to the **trading platform** (built by the IMC groups)
- receive the trade result (amount, price, status) and show it

```
Smart meters ──readings──▶  Energy Community  ──aggregated profiles──▶  Analytics (AIT)
                            (this project)   ◀──────forecast──────────
                                             ──daily position────────▶  Trading platform (IMC)
                                             ◀──trade result──────────
```

Smart meters only talk to our community. The external services only get the agreed **totals for the whole community**, never data from individual meters.

### How the daily position is calculated

For the next delivery day: `net = forecast production − forecast consumption`

| Result   | Action                          |
|----------|---------------------------------|
| positive | report an offer                 |
| negative | report a demand                 |
| zero     | report nothing (status is kept) |

There is at most one position per day. It can be changed until the market closes. After that the trade is final. If meter readings are corrected later, the history updates, but the closed trade stays as it is.

## Application diagrams

Our community is the tenant **`eg-ttm`** on the lab platform OctoMesh. Our own services will run in our Kubernetes namespace (presumably `grp-eg-ttm`).

### Now: three services (built)

The **data cache** is the only service that reads OctoMesh: it reads the data of our community from GraphQL, works out daily balances, key figures and data quality, keeps days that can no longer change in SQLite and serves everything over its internal API v1 (per-caller keys). The **trader** gets community totals from it, makes a simulated forecast (same weekday last week, until the AIT contract), works out `E_net` and reports at most one position per delivery day to a trading platform, then fetches the result. The **dashboard** is the read-only web UI on top of both; it has no OctoMesh or trading access of its own. All run locally (`dotnet run`, `docker run`, kind) and in the FH cluster, there reached only with `kubectl port-forward`: the dashboard has no active login yet, so it gets no public Ingress. Details: [docu/architecture.md](docu/architecture.md).

```mermaid
flowchart LR
    U["Browser<br/>(same machine)"] -->|"http://localhost:8080"| UI
    subgraph DASH["Dashboard (Blazor Server, .NET 11)"]
        UI["pages: overview, day profile,<br/>metering points, data quality,<br/>trading, status"]
    end
    subgraph DC["Data cache (.NET 11)"]
        API["API v1<br/>X-Api-Key per caller"]
        SVC["Analysis<br/>daily balance, coverage,<br/>surplus, gaps"]
        OC["OctoMesh client<br/>token + GraphQL (read-only)"]
        CACHE[("SQLite cache<br/>frozen days")]
    end
    subgraph TR["Trader pod"]
        TRADER["Trader (.NET 11)<br/>forecast, E_net,<br/>one position per day"]
        TDB[("SQLite store<br/>+ history")]
        TPS["Trading platform simulator<br/>127.0.0.1 only (kind)"]
    end
    subgraph OM["OctoMesh lab platform, tenant eg-ttm"]
        ID["Identity<br/>connect.machasing.com"]
        GQL["GraphQL API<br/>master data + 15-min archives"]
        SIM["Simulation and<br/>allocation D+1"]
    end
    UI -->|"HTTP, key of caller dashboard"| API
    UI -->|"positions, results"| TRADER
    TRADER -->|"community totals,<br/>key of caller trader"| API
    TRADER --- TDB
    TRADER -->|"contract 0.3.1"| TPS
    API --> SVC
    SVC --> CACHE
    SVC --> OC
    OC -->|"client_credentials"| ID
    OC -->|"queries"| GQL
    SIM --> GQL
    DASH -->|"logs on stdout"| LOG["terminal / kubectl logs"]
    DC -->|"logs on stdout"| LOG
    TR -->|"logs on stdout"| LOG
```

### Final application: three services

The target at the end of the semester (milestones M3 to M5), decided on 02.12.2026. The EG becomes three services in our namespace (built above); what is still missing is the AIT forecast, a real trading platform, the login, own meters and billing. Details, internal APIs and the daily flow: [docu/architecture.md](docu/architecture.md#target-design-three-services).

```mermaid
flowchart LR
    U["Browser"] -->|"HTTPS, login (OIDC)"| DASH
    subgraph OM["OctoMesh lab platform, tenant eg-ttm"]
        GQL["GraphQL API<br/>master data, readings, allocation D+1"]
        ADP["Adapter routes<br/>own meters"]
        ID["Identity (OIDC)"]
    end
    subgraph NS["Kubernetes namespace grp-eg-ttm"]
        DASH["Dashboard<br/>web UI"]
        CACHE["Data cache<br/>only OctoMesh reader,<br/>aggregation, quality,<br/>daily totals API, billing"]
        TRADER["Trader<br/>forecast, E_net,<br/>one position per day"]
        CDB[("PVC")]
        TDB[("PVC")]
    end
    AIT["Forecast service (AIT)"]
    IMC["Trading platform (IMC)"]
    OBS["dash0"]

    DASH -->|"community data,<br/>per-meter values"| CACHE
    DASH -->|"position, trade result"| TRADER
    TRADER -->|"community totals only"| CACHE
    CACHE --> GQL
    CACHE --> ADP
    CACHE --- CDB
    TRADER --- TDB
    AIT -->|"daily totals (M2)"| CACHE
    TRADER <-->|"forecast job / result<br/>(contract v1.0)"| AIT
    TRADER <-->|"position / market, allocation, trades<br/>(contract 0.3.1)"| IMC
    ID -.-> DASH
    NS -->|"stdout, OTLP"| OBS
```

## Technology

- **C# / .NET 11**, developed in **JetBrains Rider**
- **Blazor Server** dashboard, **SQLite** cache, **OpenTelemetry** metrics, logs as JSON on stdout
- tests: xUnit v3, bUnit, WireMock.Net, Playwright
- shipped as containers (Ubuntu chiseled, non-root), deployed to **Kubernetes** (FH cluster "cloud-lab", kustomize; port-forward until the login is on)
- lab platform: **OctoMesh**. Using it in our app is optional, but the shared data contract is mandatory.

## Prerequisites

### Tools

Only Git and the .NET 11 SDK are needed to build, test and run the dashboard. Everything else is for a specific task. The install commands are for Windows (`winget`); on other systems use the linked download pages.

| Tool | Needed for | Install | Check |
|---|---|---|---|
| Git | cloning the repo | `winget install Git.Git` (includes Git Bash) | `git --version` |
| [.NET 11 SDK](https://dotnet.microsoft.com/download/dotnet/11.0), **x64** | build, test, run | `winget install Microsoft.DotNet.SDK.11` | `dotnet --list-sdks` shows `11.0.1xx` under `C:\Program Files\dotnet` (an x86 SDK under `Program Files (x86)` is the wrong one) |
| Internet access to nuget.org | first build (package download) | — | `dotnet restore` succeeds |
| Client secret of `eg-ttm-api` | reading real data from OctoMesh (not needed for `dotnet test`) | handed out by the course staff; store it with user-secrets, see [Getting started](#getting-started) | — |
| [JetBrains Rider](https://www.jetbrains.com/rider/) (current version) | IDE (optional; everything also works with the CLI) | JetBrains Toolbox | opens `EG-TTM.slnx` |
| Microsoft Edge | browser tests (`Category=E2E`) only | preinstalled on Windows | — |
| [Docker Desktop](https://www.docker.com/products/docker-desktop/) | container images, smoke test, kind | `winget install Docker.DockerDesktop` | `docker version` |
| Git Bash | `scripts/container-smoke-test.sh`, `scripts/deploy-cloud-lab.sh` (or its PowerShell twin `.ps1`) | comes with Git | `bash --version` |
| [kind](https://kind.sigs.k8s.io/) and kubectl | local Kubernetes (kind); kubectl also for the cloud-lab deploy (with FH VPN and your own kubeconfig) | `winget install Kubernetes.kind`; kubectl comes with Docker Desktop | `kind version`, `kubectl version --client` |
| Node.js | optional, only to re-validate the chart palette | `winget install OpenJS.NodeJS.LTS` | `node --version` |

Clone with the course repository (submodule `Infos/ExampleProject`, read-only reference material):

```
git clone --recurse-submodules https://github.com/Randagaf/eg-ttm.git
```

The SDK version is pinned in [`global.json`](global.json) (11.0.100, later 11.0.x feature bands are accepted). ASP.NET Core and Blazor come with the SDK as shared frameworks, not as NuGet packages.

### NuGet packages

You don't install the packages by hand. `dotnet restore` downloads them from nuget.org, and `dotnet build`, `dotnet test`, `dotnet run` and Rider run the restore automatically:

```
dotnet restore          # download all packages of the solution
dotnet list package     # show the packages per project (add --outdated for newer versions)
```

The versions are managed centrally in [`Directory.Packages.props`](Directory.Packages.props); the `.csproj` files reference packages **without** a version. To add a package, add a `<PackageVersion Include="…" Version="…" />` line there and a `<PackageReference Include="…" />` in the project (or use Rider's NuGet window). Use `Microsoft.*` packages in version 11.x, and don't add packages the SDK already provides: warnings are errors, so `NU1510` fails the build.

**App**

| Package | Version | Project | Purpose |
|---|---|---|---|
| Microsoft.Extensions.Http | 11.0.0 | EgDashboard.OctoMesh, EgTtm.TradingPlatform | `HttpClient` factory for token and GraphQL calls |
| Microsoft.Extensions.Http.Resilience | 11.0.0 | EgDashboard.OctoMesh | retries and timeouts (Polly) |
| Microsoft.Extensions.Options.DataAnnotations | 11.0.0 | EgDashboard.OctoMesh, EgTtm.TradingPlatform | validates the configuration at start-up |
| Microsoft.AspNetCore.Authentication.OpenIdConnect | 11.0.0 | EgDashboard.Web | login via OctoMesh Identity (OIDC), off by default |
| Microsoft.Data.Sqlite | 11.0.0 | EgTtm.DataCache, EgTtm.Trader | SQLite cache of frozen days; the trader's store |
| OpenTelemetry.Extensions.Hosting | 1.21.0 | EgTtm.Hosting | OpenTelemetry setup (shared by all services) |
| OpenTelemetry.Instrumentation.AspNetCore | 1.21.0 | EgTtm.Hosting | request metrics |
| OpenTelemetry.Instrumentation.Http | 1.21.0 | EgTtm.Hosting | outgoing HTTP metrics |
| OpenTelemetry.Instrumentation.Runtime | 1.21.0 | EgTtm.Hosting | .NET runtime metrics |
| OpenTelemetry.Exporter.Prometheus.AspNetCore | 1.21.0-beta.1 | EgTtm.Hosting | `/metrics` endpoint |
| OpenTelemetry.Exporter.OpenTelemetryProtocol | 1.21.0 | EgTtm.Hosting | optional OTLP export |

`EgDashboard.Core` and the `*.Contracts` projects have no package dependencies.

**Security pin** (transitive package raised to a patched version; transitive pinning is on): Microsoft.Bcl.Cryptography 11.0.1, comes with the OIDC login via Microsoft.IdentityModel.Tokens, whose 10.0.2 has CVE-2026-128145.

**Tests**

| Package | Version | Project | Purpose |
|---|---|---|---|
| xunit.v3 | 4.0.3 | all test projects | test framework |
| xunit.runner.visualstudio | 4.0.1 | all test projects | test discovery in Rider / Visual Studio |
| Microsoft.Testing.Extensions.CodeCoverage | 18.12.0 | all test projects | code coverage |
| Microsoft.Extensions.Diagnostics.Testing | 11.0.0 | all test projects except Core | fake logger and metric collector |
| Microsoft.Extensions.TimeProvider.Testing | 11.0.0 | OctoMesh, Web, DataCache, Trader, Integration, simulator tests | fake clock |
| bunit | 2.15.2 | EgDashboard.Web.Tests | Blazor component and page tests |
| Microsoft.AspNetCore.Mvc.Testing | 11.0.0 | IntegrationTests, Trader, simulator tests | whole service in memory (`WebApplicationFactory`) |
| WireMock.Net | 2.31.0 | IntegrationTests, TradingPlatform.Tests | fake OctoMesh (identity, GraphQL, OIDC discovery), fake trading platform |
| JsonSchema.Net | 7.4.0 | TradingPlatform.Tests, simulator tests | validates requests and responses against the trade contract (JSON Schema 2020-12) |
| YamlDotNet | 18.1.0 | TradingPlatform.Tests, simulator tests | reads the OpenAPI file of the trade contract |
| Microsoft.Playwright | 1.64.1 | EgDashboard.IntegrationTests | browser tests; uses the installed Edge, so no `playwright install` is needed |

## Getting started

The data cache reads our tenant `eg-ttm` with the service client `eg-ttm-api` (both in its `appsettings.json`). It needs the client's **secret**, which never goes into the repo. The dashboard reads only the data cache and needs a key for that. Store both once on your machine with .NET user-secrets (kept in your user profile, outside the repo; both projects share one store). The key is any local value of at least 24 characters, e.g. from `openssl rand -base64 32`:

```
dotnet user-secrets set "OctoMesh:ClientSecret" "<secret>" --project src/EgTtm.DataCache
dotnet user-secrets set "InternalApi:Callers:dashboard" "<local key>" --project src/EgTtm.DataCache
dotnet user-secrets set "DataCache:ApiKey" "<same local key>" --project src/EgDashboard.Web
```

Without the secret the data cache stops at start-up with `The ClientSecret field is required`; without the key the dashboard stops with `DataCache:ApiKey`. Days that can no longer change are kept in a local SQLite file (`src/EgTtm.DataCache/cache/`, not in git); delete it or use the status page to start fresh.

Build, test and run from the repo root:

```
dotnet build
dotnet test                                  # unit and integration tests, no access to OctoMesh
dotnet run --project src/EgTtm.DataCache     # data cache on http://localhost:8081
dotnet run --project src/EgDashboard.Web     # dashboard on http://localhost:8080 (second terminal)
```

As containers, with the trader and the trading platform simulator, and all settings: [docu/operations.md](docu/operations.md). `bash scripts/container-smoke-test.sh` checks both images without real credentials.

Read-only live tests against the real tenant run only on request (they use the OctoMesh secret from user-secrets):

PowerShell:

```powershell
$env:EG_LIVE_TESTS = "1"
dotnet test --project tests/EgDashboard.IntegrationTests --filter-trait "Category=Live"
```

Bash / Git Bash:

```bash
EG_LIVE_TESTS=1 dotnet test --project tests/EgDashboard.IntegrationTests --filter-trait "Category=Live"
```

Without the variable the live tests only show up as skipped. In PowerShell it stays set for the rest of the session (`Remove-Item Env:EG_LIVE_TESTS` to switch it off). Browser tests work the same way with `EG_E2E_TESTS` and `Category=E2E` (they need Microsoft Edge). All kinds of tests: [docu/testing.md](docu/testing.md).

On GitHub, every push to any branch builds, tests and runs the container smoke test; every new `master` is then pushed to `ghcr.io` ([`.github/workflows/ci.yml`](.github/workflows/ci.yml), [docu/testing.md](docu/testing.md#continuous-integration)). Deploying to cloud-lab is a manual step from the FH VPN (below).

Pages: overview (daily totals, key figures), day profile, metering points, data quality, trading (forecast, position and result per delivery day, from the trader), status. Health, metrics, logs and all settings: [docu/operations.md](docu/operations.md).

### Run in local Kubernetes (kind)

[kind](https://kind.sigs.k8s.io/) runs a Kubernetes cluster inside Docker on your machine. The manifests are in [`deploy/`](deploy/): `deploy/base` (per service a ConfigMap, a 1 GiB PVC, a Deployment and a ClusterIP Service: `eg-ttm-data-cache`, `eg-ttm-dashboard`, `eg-ttm-trader`) and the overlay [`deploy/kind`](deploy/kind/) (cluster config, namespace `grp-eg-ttm` with the same quota and pod security as the lab cluster, local images, the trading platform simulator as a sidecar of the trader). There is no Ingress: the dashboard has no login, so you reach it through `kubectl port-forward` on `localhost` only.

You need Docker, [kind](https://kind.sigs.k8s.io/docs/user/quick-start/#installation) (`winget install Kubernetes.kind`) and kubectl (comes with Docker Desktop). From the repo root:

```
# 1 cluster (1–2 minutes)
kind create cluster --name eg-ttm --config deploy/kind/cluster.yaml

# 2 build the images and load them into the cluster (no registry needed)
docker build -f src/EgTtm.DataCache/Dockerfile -t eg-ttm-data-cache:local .
docker build -f src/EgDashboard.Web/Dockerfile -t eg-ttm-dashboard:local .
docker build -f src/EgTtm.Trader/Dockerfile -t eg-ttm-trader:local .
docker build -f tools/TradingPlatformSimulator/Dockerfile -t eg-ttm-trading-simulator:local .
kind load docker-image eg-ttm-data-cache:local eg-ttm-dashboard:local eg-ttm-trader:local eg-ttm-trading-simulator:local --name eg-ttm

# 3 namespace
kubectl apply -f deploy/kind/namespace.yaml
kubectl config set-context --current --namespace=grp-eg-ttm
```

Then create the three secrets by hand (never as files in the repo): the data cache gets the OctoMesh secret, every service gets the keys of the services it calls or that call it (which key goes where: [docu/operations.md](docu/operations.md#run-in-local-kubernetes-kind)). Type the client secret at the hidden prompt; the keys are generated and never shown. The commands differ per shell; running them again replaces existing secrets:

```
# PowerShell (5.1 and 7; note $env: — a plain $OctoMesh__ClientSecret is an empty PowerShell variable)
$s = Read-Host -AsSecureString "client secret"
$env:OctoMesh__ClientSecret = [System.Net.NetworkCredential]::new('', $s).Password
function New-Key { $b = New-Object byte[] 32; [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($b); [Convert]::ToBase64String($b) }
$env:DASHBOARD_KEY = New-Key; $env:TRADER_KEY = New-Key; $env:DASHBOARD_TRADER_KEY = New-Key; $env:OPERATOR_KEY = New-Key
kubectl create secret generic eg-ttm-data-cache --from-literal=OctoMesh__ClientSecret="$env:OctoMesh__ClientSecret" --from-literal=InternalApi__Callers__dashboard="$env:DASHBOARD_KEY" --from-literal=InternalApi__Callers__trader="$env:TRADER_KEY" --dry-run=client -o yaml | kubectl apply -f -
kubectl create secret generic eg-ttm-dashboard --from-literal=DataCache__ApiKey="$env:DASHBOARD_KEY" --from-literal=TraderApi__ApiKey="$env:DASHBOARD_TRADER_KEY" --dry-run=client -o yaml | kubectl apply -f -
kubectl create secret generic eg-ttm-trader --from-literal=DataCache__ApiKey="$env:TRADER_KEY" --from-literal=Trader__Callers__dashboard="$env:DASHBOARD_TRADER_KEY" --from-literal=Trader__Callers__operator="$env:OPERATOR_KEY" --dry-run=client -o yaml | kubectl apply -f -

# Git Bash
read -rs -p "client secret: " OctoMesh__ClientSecret && export OctoMesh__ClientSecret
DASHBOARD_KEY="$(openssl rand -base64 32)" TRADER_KEY="$(openssl rand -base64 32)"
DASHBOARD_TRADER_KEY="$(openssl rand -base64 32)" OPERATOR_KEY="$(openssl rand -base64 32)"
kubectl create secret generic eg-ttm-data-cache --from-literal=OctoMesh__ClientSecret="$OctoMesh__ClientSecret" --from-literal=InternalApi__Callers__dashboard="$DASHBOARD_KEY" --from-literal=InternalApi__Callers__trader="$TRADER_KEY" --dry-run=client -o yaml | kubectl apply -f -
kubectl create secret generic eg-ttm-dashboard --from-literal=DataCache__ApiKey="$DASHBOARD_KEY" --from-literal=TraderApi__ApiKey="$DASHBOARD_TRADER_KEY" --dry-run=client -o yaml | kubectl apply -f -
kubectl create secret generic eg-ttm-trader --from-literal=DataCache__ApiKey="$TRADER_KEY" --from-literal=Trader__Callers__dashboard="$DASHBOARD_TRADER_KEY" --from-literal=Trader__Callers__operator="$OPERATOR_KEY" --dry-run=client -o yaml | kubectl apply -f -
```

`OPERATOR_KEY` stays in this shell: you need it to start a trader run by hand ([demo](docu/operations.md#trader-in-kubernetes)).

```
# 4 everything else, wait until all are ready (the trader pod has two containers: 2/2)
kubectl apply -k deploy/kind
kubectl rollout status deploy/eg-ttm-data-cache
kubectl rollout status deploy/eg-ttm-dashboard
kubectl rollout status deploy/eg-ttm-trader

# 5 open http://localhost:8080
kubectl port-forward svc/eg-ttm-dashboard 8080:80
```

If the data cache crashes with `The ClientSecret field is required`, its secret is empty: create it again as above, then `kubectl rollout restart deploy/eg-ttm-data-cache`. After rebuilding an image, repeat `kind load …` and run `kubectl rollout restart deploy/<name>`. If a pod does not get ready: `kubectl describe pod -l app=<name>` and `kubectl logs deploy/<name>` (`<name>` = `eg-ttm-data-cache`, `eg-ttm-dashboard` or `eg-ttm-trader`). Remove everything with `kind delete cluster --name eg-ttm`. More in [docu/operations.md](docu/operations.md#run-in-local-kubernetes-kind).

### Run in the FH cluster (cloud-lab)

Overlay [`deploy/cloud-lab`](deploy/cloud-lab/): the three services with images from `ghcr.io` (private packages, pushed by CI for every `master`), **deployed by hand** from the FH VPN with `bash scripts/deploy-cloud-lab.sh` or `scripts\deploy-cloud-lab.ps1` and your own kubeconfig (the cluster is not reachable from GitHub), Secrets created by hand, reached with `kubectl port-forward` until the login is switched on; the only Ingress is `eg-ttm-ait.machasing.com` for AIT's path `/ait/` of the data cache (OctoMesh token required), no trading platform yet (the trader plans nothing until an IMC host and key exist). Steps: [docu/operations.md](docu/operations.md#deploy-to-cloud-lab).

## Documentation

All further documentation is in [`docu/`](docu/):

| Page | Content |
|---|---|
| [architecture.md](docu/architecture.md) | system context, target design (three services), what is built (projects, domain model, pages, cache), deployment |
| [security.md](docu/security.md) | data classification, data flow diagram, STRIDE threat model, OWASP review checklist |
| [operations.md](docu/operations.md) | prerequisites, run locally / as containers / in kind / in cloud-lab, configuration keys per service, endpoints, logs, metrics, troubleshooting |
| [testing.md](docu/testing.md) | test projects, opt-in live / browser / container tests, test doubles, pitfalls |
| [data-contract.md](docu/data-contract.md) | trade API draft, AIT forecast API v1.0 and daily-totals interface, OctoMesh adapter and GraphQL as we found it |
| [lab-platform.md](docu/lab-platform.md) | our tenant and its data, schedules, cluster rules, course timeline |
| [requirements.md](docu/requirements.md) | every requirement we were given (assignment, course, trade contract, infra rules) with implementation, test and status |
| [decisions.md](docu/decisions.md) | decisions and their reasons |
| [offline-dashboard-plan.md](docu/offline-dashboard-plan.md) | the plan of the offline dashboard and its steps |
| [roadmap.md](docu/roadmap.md) | preliminary planning: work packages until M3, M4 and M5 with dependencies and acceptance |

The original course material (slides and handouts, in German) is in [`Infos/`](Infos/).

## Useful links

- Course repository (team pages, schedule, data contract): https://github.com/fhgerald/vsct-lab-studierende
- OctoMesh tutorials: https://docs.meshmakers.cloud
- Our community in the EC app: https://energy-community.machasing.com/eg-ttm
- Refinery Studio: https://studio.machasing.com/eg-ttm
- GraphQL playground: https://assets.machasing.com/tenants/eg-ttm/graphql/playground

## Security

Never commit passwords, tokens, client secrets or kubeconfig files. They belong in user-secrets, environment variables or Kubernetes Secrets. Each community may only access its own data. The dashboard has no login yet and shows per-meter data, so it must only be reachable on your own machine (`localhost` / `-p 127.0.0.1:…`); the data cache and the trader are never published at all (only our own services call them, each with its own key), and the trading platform simulator listens on `127.0.0.1` inside the trader pod only.
