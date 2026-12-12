# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Repository state

The app is written in **C# / .NET 11** (`net11.0`), developed in **JetBrains Rider**. Target design (02.12.2026): **three services** (data cache, trader, dashboard; `docu/architecture.md`), built step by step along `docu/roadmap.md`. All three are built and deploy together (kind rehearsed; cloud-lab via `kubectl port-forward`, only the AIT path `/ait/` of the data cache public via Ingress); no real trading platform yet: in kind the trader trades with the simulator as a sidecar, in cloud-lab it plans nothing until an IMC host exists; the OIDC login is built but off until we create our own OIDC client in the Studio (allowed since 11.12., course page 13). M1 role concept still open; the M2 AIT interface exists as a provisional 15-minute profile route (format to agree with AIT, client `eg-ttm-ait` still to create); next deadline **15.01.2027**: AIT integration, market connection, SbD planning and measures, STRIDE per module, ASVS Level 1 check plan (`docu/lab-platform.md`, work packages WP-33 to WP-37 in `docu/roadmap.md`).

| Path | What it is |
|---|---|
| `EG-TTM.slnx` | Solution at the repo root (XML `.slnx` format) |
| `global.json` | Pins SDK 11.0.100 (roll forward to later feature bands) and switches `dotnet test` to Microsoft.Testing.Platform |
| `Directory.Build.props` | Shared settings for all projects: `net11.0`, nullable, implicit usings, **warnings as errors** |
| `Directory.Packages.props` | Central package versions. Projects reference packages **without** a version |
| `src/EgDashboard.Core/` | Domain model and analysis of the community, no I/O |
| `src/EgDashboard.OctoMesh/` | Read-only OctoMesh client (token, GraphQL) |
| `src/EgDashboard.Web/` | Blazor Server dashboard (web UI): reads the data cache and trader APIs over HTTP (`IDashboardData`, `DataCacheClient`), no OctoMesh access |
| `src/EgTtm.DataCache/` | Data cache service: the only OctoMesh reader; read-through layer with SQLite day cache (`Data/`) and the internal API v1 (`Api/`: keys of our services, OctoMesh tokens of AIT) |
| `src/EgTtm.DataCache.Contracts/` | Routes, callers and JSON shapes of the data cache's internal API v1 (`/api/v1`, per-caller `X-Api-Key`) and of the AIT route (`/ait/v1/community/profile`, OctoMesh token of `eg-ttm-ait`) |
| `src/EgTtm.Hosting/` | Shared hosting of all services: stdout logging, OpenTelemetry, `/healthz` `/readyz` `/health` `/metrics`, start with a critical log on invalid configuration |
| `src/EgTtm.Trader/` | Trader service: forecast (AIT contract v1.0 with simulated fallback, or simulated), E_net, at most one position per delivery day on the trading platform, results; SQLite store with history; API `/api/v1` (per-caller keys) |
| `src/EgTtm.Trader.Contracts/` | Routes, callers, status values and JSON shapes of the trader API v1 |
| `src/EgTtm.TradingPlatform/` | Client library of the shared trade contract (draft 0.3.1, `ENERGY_COMMUNITY` role), for the trader service |
| `tests/Directory.Build.props` | Shared test settings: xUnit v3 (test projects are executables), code coverage, `using Xunit` |
| `tests/EgDashboard.Core.Tests/` | Unit tests for Core |
| `tests/EgDashboard.OctoMesh.Tests/` | Unit tests for the OctoMesh client; reference responses in `Fixtures/` |
| `tests/EgDashboard.Web.Tests/` | Unit tests for the Web project: bUnit component and page tests (pages read the real read-through service through `LocalDashboardData`), trader client |
| `tests/EgTtm.DataCache.Tests/` | Unit tests for the data cache: read-through service, short-term and SQLite cache, OctoMesh status |
| `tests/Shared/DataSupport/` | Test doubles of the read-through layer (`FakeEnergyDataSource`, `ServiceHarness`, samples), linked as source into the DataCache and Web tests |
| `tests/EgTtm.TradingPlatform.Tests/` | Unit tests for the trading client against `FakeTradingPlatform` (WireMock.Net); tests of the contract checker |
| `tools/TradingPlatformSimulator/` | Local, stateful trading platform implementing the whole trade contract (in memory, dev credentials; in Kubernetes only as the trader's sidecar on `127.0.0.1`, never behind a Service or Ingress) |
| `tests/TradingPlatformSimulator.Tests/` | Simulator tests: settlement golden tests and invariants, every documented status of every operation, contract rules, our trading client against it |
| `tests/EgTtm.Trader.Tests/` | Trader: PositionPlanner, and the service against the simulator (mandatory scenarios, retries, API) and against `FakeAit` (AIT forecast, contract-checked) |
| `tests/Shared/TradingContract/` | `OpenApiContract`: checks requests/responses against `Infos/HandelsplatformAPI.yaml`, or another OpenAPI file such as the AIT contract `Infos/openapi-v1.0.yaml` (linked as source into test projects, not a project) |
| `tests/EgDashboard.IntegrationTests/` | Data cache (`DataCacheFactory`) and dashboard (`DashboardFactory`, talks to an in-memory data cache) via `WebApplicationFactory` against `FakeOctoMesh` (WireMock.Net); process tests of the built data cache; opt-in `Live/` and `E2E/` (Playwright + Edge) tests |
| `src/EgTtm.DataCache/Dockerfile`, `src/EgDashboard.Web/Dockerfile`, `src/EgTtm.Trader/Dockerfile`, `tools/TradingPlatformSimulator/Dockerfile` | Container images of the three services and the simulator (build context = repo root) |
| `.dockerignore` | Keeps `Infos/` (credential files), tests, docs and caches out of the image build |
| `deploy/` | Kubernetes manifests (kustomize): `base/` (per service `data-cache-*`, `dashboard-*`, `trader-*`: ConfigMap, PVC, Deployment, Service), component `components/trading-simulator` (simulator as the trader's sidecar on `127.0.0.1`), overlays `kind/` (local cluster config, namespace with lab quota, local images, simulator component) and `cloud-lab/` (FH cluster, images from `ghcr.io/randagaf` pushed by CI, the deploy scripts set the tag; pull secret; optional component `cloud-lab/login` = OIDC login + Ingress, off until an OIDC client exists; component `cloud-lab/ait` = Ingress `eg-ttm-ait.machasing.com` for the data cache's `/ait/` path only, on since 12.12. (infra OK: an OctoMesh service token counts as the login), `401` until the client `eg-ttm-ait` exists); no Secret in Git |
| `deploy/dash0/eg-ttm-dashboard.json` | Our dash0 dashboard "EG TTM: services" (Perses JSON, imported by hand in the dash0 UI, not applied by kustomize; `docu/operations.md#our-dash0-dashboard`) |
| `.github/workflows/ci.yml` | GitHub Actions: build, `dotnet test` and the container smoke test on every push; on `master` also push the images to `ghcr.io/randagaf`. No deploy: the cluster is reachable from the FH VPN only (`docu/operations.md#images-from-ci`) |
| `scripts/container-smoke-test.sh` | Builds all four images and checks them together (non-root, read-only, health, dashboard → data cache and trader, trader → data cache and simulator, JSON logs, no secret) |
| `scripts/deploy-cloud-lab.sh`, `scripts/deploy-cloud-lab.ps1` | Deploy the three services to cloud-lab from a team member's machine inside the FH network (own kubeconfig): tag = latest `master` on GitHub or the one given, render `deploy/cloud-lab` with it, check access and the Secrets' names, ask, apply, wait for the rollout; `--dry-run` / `-DryRun` without cluster access. Same behaviour in both, keep them in step |
| `.gitattributes` | `*.sh` keep LF line endings |
| `docu/` | Project documentation, see Documentation |
| `Infos/` | Course material: PDFs in German (extract with `pdftotext -layout <file> -`) and the course repo as a submodule. Also material the team adds: `HandelsplatformAPI.yaml` (trade API, OpenAPI draft 0.3.1), `openapi-v1.0.yaml` (AIT forecast API, OpenAPI 1.0.0, frozen 27.11.), `13-eigener-oidc-client.pdf` (course page 13 as PDF), `dash0-fuer-gruppen.pdf` (infra guide to dash0), `service-katalog.pdf` (infra services and AAA rules), `k9s.pdf`, `dfd_scetch.png` (DFD sketch), lab notes per date (`27112026/`) |
| `.claude/settings.json` | Shared Claude Code settings; denies access to the credential files (see Credentials) |

Changes must build and test with the plain .NET CLI (Rider uses the same SDK), not only inside the IDE. This needs the **.NET 11 SDK, x64** (`dotnet --list-sdks`, installed in `C:\Program Files\dotnet`). An x86 SDK under `Program Files (x86)` is not the one to use.

```
dotnet build
dotnet test                                          # all tests (Microsoft.Testing.Platform)
dotnet test --filter-class "*<TestClass>"            # one test class
dotnet test --filter-method "*<TestMethod>"          # one test
EG_LIVE_TESTS=1 dotnet test --filter-trait "Category=Live"   # read-only tests against eg-ttm (opt-in)
EG_E2E_TESTS=1 dotnet test --filter-trait "Category=E2E"     # browser tests with headless Edge (opt-in)
dotnet run --project src/EgTtm.DataCache             # data cache on http://localhost:8081 (keys: docu/operations.md#run-locally)
dotnet run --project src/EgDashboard.Web             # dashboard on http://localhost:8080 (reads the data cache)
dotnet run --project tools/TradingPlatformSimulator  # trading platform simulator on http://localhost:5080 (docu/operations.md)
dotnet run --project src/EgTtm.Trader                # trader on http://localhost:8090 (keys: docu/operations.md#trader)
bash scripts/container-smoke-test.sh                 # build + check all container images together (needs Docker)
kubectl apply -k deploy/kind                         # deploy into a local kind cluster (steps in README)
bash scripts/deploy-cloud-lab.sh [--dry-run] [tag]   # deploy into the FH cluster, FH VPN on (steps in docu/operations.md)
```

The client secret and the internal API keys live in .NET user-secrets (`UserSecretsId` `eg-ttm-dashboard`, shared by data cache and dashboard; the trader has `eg-ttm-trader`). **Never run `dotnet user-secrets list`** or print the configuration: that would show the secret. Integration tests use the environment `Testing` (`DataCacheFactory`, `DashboardFactory`), which loads no user-secrets; only the opt-in live tests use the real configuration.

**Never replace the global `TimeProvider` in tests of the app**: Polly takes it from DI, so retry delays would wait forever on a fake clock (the tests hang). Replace only the keyed clocks (`DataCacheServiceCollectionExtensions.ClockKey`, `DashboardDataServiceCollectionExtensions.ClockKey`, the trader's and the simulator's), as `DataCacheFactory` and `DashboardFactory` do. `FakeOctoMesh` (WireMock.Net) stands in for identity and GraphQL in integration tests.

Test conventions: one test project per `src` project (`tests/<Project>.Tests`) plus `tests/EgDashboard.IntegrationTests`. Create a test project only together with its first tests: under Microsoft.Testing.Platform a test project without tests fails `dotnet test` (exit code 8). Use `TestContext.Current.CancellationToken` for async calls in tests (xUnit v3 analyzers require it).

OctoMesh pitfalls we hit (details in `docu/data-contract.md` § 4): query fields are singular (`energyCommunityConsumer`), associations need `ckTypeIds`, row paging used to need a `sortOrder` on `window_start` + `rtId` (fixed order since OctoMesh 3.5.77, we keep sending it), the rollup archives are unreliable (use `ec…a01`), validation errors come as HTTP 400 with `errors`.

Blazor/UI pitfalls: inside Razor code blocks `<text>` is a Razor keyword, so wrap SVG `<text>` in a `<g>`; string component parameters need `@` (`Message="@_message"`); bUnit 2 uses `BunitContext` and `Render<T>()` (`Xunit.TestContext` must be qualified there). Charts follow the dataviz skill (palette validated with `node .../validate_palette.js`); check the rendered pages with headless Edge screenshots (`msedge --headless=new --screenshot=...`).

Docker pitfall: don't `dotnet publish --no-restore` after a restore that only saw the `.csproj` files. The SDK adds `Microsoft.AspNetCore.App.Internal.Assets` (which carries `blazor.web.js`) only when it sees `.razor` files; without it the published page renders but is not interactive. bUnit and HTTP tests don't notice this; the smoke test's asset check and the E2E browser tests do.

Package pitfalls on .NET 11: use `Microsoft.*` packages in version 11.x, and don't reference packages the SDK already provides (`NU1510` fails the build because warnings are errors). `dotnet sln add` also adds referenced projects since SDK 10: use `--include-references false` when they are already in the solution. NuGet audit warnings (`NU1901`–`NU1904`) are errors too, and a cached local restore skips the audit: check with `dotnet restore --force` (CI always restores fresh); fix a vulnerable transitive package with a `PackageVersion` under "Security pins" in `Directory.Packages.props` (transitive pinning is on).

When projects are added or removed, update the table above in the same change.

The shared Rider config under `.idea/.idea.EG-TTM/.idea/` is committed on purpose; Rider's own `.gitignore` in that folder keeps per-user files (`workspace.xml` etc.) out. Don't commit `*.DotSettings.user` or other per-user IDE files.

## Git workflow

- **Every change goes on a feature branch** (`feature/<topic>`), never directly on `master`, and is committed **step by step**: one commit per logical step, each building and passing `dotnet test`, with the matching docs in the same commit.
- Merge into `master` via a pull request on GitHub (`github.com/Randagaf/eg-ttm`, remote `hub`; the FH GitLab remote `origin` is the old home). CI runs on every push, and the images of every new `master` are pushed to `ghcr.io` (`.github/workflows/ci.yml`); deploying to cloud-lab is a manual step (`scripts/deploy-cloud-lab.*`), done only when asked. Push and open pull requests only when asked.
- Stage files by path; don't commit stray files in the repo root (downloaded tools, crash dumps) or changes inside the `Infos/ExampleProject` submodule.

## Documentation

- `README.md` (repo root) is the human-readable overview. Keep it short and current.
- `docu/operations.md` is the operations page of the dashboard (run, configuration keys, endpoints, logs, metrics, troubleshooting): update it when a setting, endpoint, log or metric changes.
- `docu/testing.md` (how to test, opt-in tests, pitfalls), `docu/decisions.md` (decision log: add an entry for every decision with its reason), `docu/lab-platform.md` (tenant, data situation, cluster rules, infra AAA rules, course timeline and lab tasks for humans), `docu/security.md` (data flow diagram, STRIDE threat model, OWASP review checklist), `docu/roadmap.md` (preliminary planning: work packages, dependencies, acceptance; update after every lab), `docu/requirements.md` (traceability matrix of every given requirement: source, implementation, test, status; update it in the same change), `docu/architecture.md`, `docu/data-contract.md`, `docu/offline-dashboard-plan.md`.
- **All other documentation goes in `docu/`**: architecture, operations/deployment, API and data contracts, data model, decisions. Don't create doc files anywhere else.
- **Keep docs up to date in the same change as the code.** When a change affects behaviour, interfaces, the data contract, the data model, deployment or commands, update the matching file in `docu/` (and the README or this file if they are affected). Remove documentation that no longer applies instead of leaving it stale.
- `Infos/` is read-only course material. Don't edit it or add to it. **Never modify, update, stage or commit anything in `Infos/ExampleProject`** (the submodule); the user's local changes there stay as they are and are not mentioned in reports.

The course repo (github.com/fhgerald/vsct-lab-studierende) is checked out as a git submodule at `Infos/ExampleProject`. Updating it (`git submodule update --init` / `--remote`) is the user's job, never Claude's. It's German Markdown and can be read directly. Most relevant for us: `docs/08-team-energiegemeinschaft.md` (our assignment and milestones), `docs/10-team-handelsplattform.md` § "Datenvertrag Handel" (shared trade data contract), `docs/05-eigene-zaehler.md` (adapter routes), `docs/06-stammdaten-import.md` with `scripts/import-stammdaten.py` and `templates/stammdaten/*.csv` (master data import), `docs/11-fallen-und-hilfe.md` (known pitfalls), `docs/13-eigener-oidc-client.md` (creating our own OIDC client in the Studio). Read-only like the rest of `Infos/`. Its pages are drafts, so check for updates before relying on details.

## Credentials — important

`Infos/lese-*.txt` contain plaintext initial passwords for the shared read-only lab accounts. The course rules say these must not go into repos, chats or AI conversations. Never copy, quote or log their contents, and never add credentials anywhere else in the repo. Secrets belong in Kubernetes Secrets or env config, never in source (this is also a grading requirement).

## Project: Energiegemeinschaft (energy community)

Semester project for "Verteilte Systeme und Cloud-Technologien" (FH, WS 2026/27, IIR/Cybersecurity track). Each team builds and operates **one energy community (EG)** that:

1. manages its own metering points (Zaehlpunkte) and members,
2. imports and validates 15-minute meter readings,
3. aggregates consumption and production (quarter-hour and daily values),
4. fetches a day-ahead forecast from the **AIT Analytics service**,
5. derives the day-ahead position and reports it to a **trading platform (built by the IMC groups)**,
6. receives the trade result and shows everything in a web dashboard.

### System boundary (enforced by design)

Smart Meter Simulator → **EG** ↔ Analytics (AIT) and ↔ Trading platform (IMC).
- Smart meters talk **only** to their own EG. Analytics and trading receive **only agreed aggregated data**, never per-meter data (data minimisation).
- Access to another EG's data must be **rejected and logged**. This is a mandatory security test.
- Interfaces must be authenticated, encrypted and versioned. Use restrictive service accounts.

### Core domain rules

- Day-ahead position for delivery day d: `E_net = E_prod − E_cons` from the **forecast**, not from actual readings. Positive means an offer, negative means a demand, 0 means no trade message (status still recorded). **At most one position per EG per delivery day.**
- Before market close, the position can be changed or cancelled as the data contract allows. After close, trades are immutable. Corrected actuals update history and deviation analysis, never a closed trade.
- Reading validation: only known and **active** metering points are accepted. Intervals (start/end/timezone) must be unambiguous. Energy is in kWh, power in kW. **Idempotent ingestion**, so duplicates are aggregated once. Gaps are flagged and lower data quality (shown in the dashboard). Corrections are versioned and trigger recalculation. Simulated, estimated and valid values must stay distinguishable.
- Metering point master data: globally unique ID, EG assignment, type (consumer/producer/prosumer), position, technical status, activation and deactivation dates, change history.
- Outgoing trade message: EG ID, delivery day, type (offer/demand), forecast kWh, unique message ID, created and modified timestamps. Incoming result: accepted amount, uncovered or unsold amount, price, status, market-close reference, error or rejection reason.
- Trade formats come from a shared data contract (v0.1 end of Oct, v1.0 early Nov) agreed with the IMC groups. Follow it exactly.

### Mandatory test scenarios

New metering point, unknown metering point ID, duplicate reading, reading gap, forecast surplus (exactly one offer), forecast deficit (exactly one demand), zero position, Analytics outage (defined fallback or traceable error), correction before close, correction after close, trade rejection. Validation needs automated tests with valid **and** invalid reference datasets.

### Technical minimums

Containerised app deployed to Kubernetes, persistent storage, documented API, health and readiness endpoints, structured logs and metrics, configurable external endpoints, versioned data contracts, automated tests. The final acceptance is an end-to-end demo: create metering points → import readings → compute position → fetch forecast → report offer/demand → show trade result in the dashboard → errors are traceable.

## Lab platform (OctoMesh on cluster "cloud-lab")

- The lab runs on **OctoMesh** (Identity/OIDC, Asset Repository with GraphQL, Communication Controller with pipelines and adapters, Refinery Studio, MCP server). Storage: MongoDB (master data, one DB per tenant), CrateDB (time series), RabbitMQ. **Using OctoMesh is optional.** The shared data contract is mandatory. Docs: docs.meshmakers.cloud
- **Our tenant is `eg-ttm`** (team TTM): EC app `energy-community.machasing.com/eg-ttm`, Studio `studio.machasing.com/eg-ttm`, GraphQL `assets.machasing.com/tenants/eg-ttm/GraphQL` (playground `…/graphql/playground`), token `connect.machasing.com/connect/token`. Service client `eg-ttm-api` (`client_credentials`, `scope=octo_api`, `acr_values=tenant:eg-ttm`) with roles `StreamDataReader`, `EnergyCommunityReporting`, `EnergyCommunityManagement`. The client ID is not secret. The client secret is, and never goes into the repo.
- Our preset is `landwirtschaft` (25 consumers, 6 × PV 30 kWp, all simulated). On 15.11.2026 the D+1 allocation was missing for 11.–14.11. and `connect.machasing.com` briefly answered 503. The platform runs and catches up the allocation; our job is to detect gaps and inconsistencies (incl. Σ G.03 ≠ Σ (G.01T − P.01T)), show them and report them to the course staff (course page 08 "Zuständigkeiten"). Details and the cluster rules from the infra onboarding (kubeconfig, ingress host scheme, public ingress, `local-path` PVCs, PodSecurity `baseline`): `docu/lab-platform.md`.
- Each EG is its own tenant, a child of `energy-community-management`. Lab tenants for reference: `eg-lehrende` (surplus, preset pv-dorf) and `eg-urstein` (buyer, legacy). EC app: `energy-community.machasing.com/<tenant>`. Adapter: `adapter-<tenant>.machasing.com/<tenant>/<route>`.
- Adapter API: token via `client_credentials`, scope `octo_api`, `acr_values tenant:<tenant>` (missing scope or tenant gives 401). Routes for the `MeterReporter` role: `POST /registerMeteringPoint`, `POST /meterReadings` (values `{from, to, kWh}` in UTC), `POST /communityBalance` (preliminary, writes nothing, about 1 min lag). `/manualMeteringEntry` needs `EnergyCommunityManagement`.
- Own meter numbers: 33 characters in the reserved range `AT009998...`, direction `consumption` or `production`.
- Schedules: simulation 04:30 UTC (previous day), distribution 20:00 UTC. Reporting deadline is 06:00 Vienna time on the following day. Values for days past the deadline are rejected.
- OBIS registers: `1-1:1.9.0 G.01` consumption measured, `1-1:2.9.0 G.01` production measured, `G.01T` production contributed, `G.03` used within the community, `P.01T` surplus. Utilisation = G.03 / G.01T; coverage = G.03 / consumption G.01. The EC app's "Verbrauch" tile shows G.03, not total consumption.
- Team Kubernetes namespace `grp-<gruppe>`: quota 4 CPU, 8 GB RAM, 20 GB storage, 30 pods, 1 LoadBalancer. **Every pod needs `resources.limits`.** An Ingress without its own `tls:` block gets HTTPS automatically. Only port 443 is reachable from the FH network, but an Ingress is reachable **from the internet**: nothing without a login goes behind one (infra AAA rule: login via OctoMesh Identity OIDC, only health checks exempt; details in `docu/lab-platform.md`).
