# Decisions

Decisions with their reasons, newest last. The decisions taken before implementation are also in [offline-dashboard-plan.md](offline-dashboard-plan.md#decisions-2026-11-15); this log adds the ones made while building. When a decision changes, add a new entry that replaces the old one instead of editing history.

| # | Date | Decision | Why | Alternatives |
|---|---|---|---|---|
| 1 | 2026-11-15 | First building block: a standalone, **read-only offline dashboard** for tenant `eg-ttm` | course task "Daten analysieren und visualisieren" and "Schnittstelle der EGs (OctoMesh GraphQL)"; its domain and OctoMesh code are reused by the full EG service | start with the full service |
| 2 | 2026-11-15 | **Live read-through** with a SQLite cache for days that no longer change | always current data, still usable when OctoMesh is down | sync job into a local DB; static report export |
| 3 | 2026-11-15 | **Blazor Server**, one process/container, SQLite file | C# only, one deployable; SQLite is enough for one instance | API + JS page; PostgreSQL; CronJob sync |
| 4 | 2026-11-15 | **No login, local only, no Kubernetes deployment yet** | the system-wide authentication is not decided; per-meter values are personal data, an Ingress would be public | shared password; OIDC; Ingress basic auth |
| 5 | 2026-11-15 | Keep the client `eg-ttm-api` with its write role; the dashboard refuses non-query GraphQL itself | the write role is needed by later parts of the EG service | ask for a read-only client |
| 6 | 2026-11-15 | Remove the RabbitMQ library `EnergyManagementGeneral` | copied from an earlier project, not needed for a read-only app | build on it |
| 7 | 2026-11-15 | **.NET 11**, xUnit v3 on Microsoft.Testing.Platform, central package versions, warnings as errors | current SDK installed by the team; strict builds catch mistakes early | .NET 9 (first plan) |
| 8 | 2026-11-15 | Solution in the **`.slnx`** format | the SDK 11 tooling wrote the old `.sln` format incorrectly (projects went missing); `.slnx` is the default since .NET 10 and is supported by current Rider | hand-edited `.sln` |
| 9 | 2026-11-15 | Read **only the raw 15-minute archive** `ec…a01`, one grouping query per day | the rollup archives (`a02`–`a06`) ignored the anchor filter and their sums did not match the raw values | daily rollup `a03` for ranges |
| 10 | 2026-11-15 | Cache a day only when it is **frozen and complete** (allocation present / no gaps) | the tenant had days past the cut-off without D+1 allocation; caching them would freeze an incomplete state | cache every frozen day |
| 11 | 2026-11-15 | OctoMesh is **not part of readiness** | an identity or GraphQL outage must not take the app out of service; cached days stay visible | readiness = token obtainable (as in the course example) |
| 12 | 2026-11-15 | Token endpoint 5xx = outage (not "bad credentials"); failed token requests are not repeated for 10 s | a real 503 from `connect.machasing.com` showed a misleading message, and pages with many days waited for many failing token requests | retry every request |
| 13 | 2026-11-15 | The app's date logic uses a **keyed clock** (`dashboard-clock`) | tests need fake time without stalling Polly's retry delays, which take the global `TimeProvider` | one global fake clock |
| 14 | 2026-11-15 | Charts as **server-rendered SVG** in Razor components, palette from the dataviz guide (validated) | no JS library, testable with bUnit, accessible (tooltip on keyboard focus, table view) | Chart.js / ApexCharts |
| 15 | 2026-11-15 | Logs **only to stdout**, JSON lines (simple lines in Development) | course requirement; container log collectors (dash0 later) read stdout | log files; OTLP logs |
| 16 | 2026-11-15 | Container: `aspnet:11.0-resolute-chiseled-extra`, non-root UID 1654, read-only root filesystem works | minimal image without shell; "extra" brings ICU and tzdata for Europe/Vienna | full Debian image |
| 17 | 2026-11-15 | Docker build: `dotnet publish` **restores again** after copying the sources | a restore that only saw the `.csproj` files left out the package with `blazor.web.js`; the published pages were not interactive | `publish --no-restore` |
| 18 | 2026-11-15 | Browser tests with **Playwright and the installed Edge**, opt-in | only a real browser proves the interactive connection; no browser download needed | Selenium; no browser tests |
| 19 | 2026-11-15 | Merged `feature/offline-dashboard` directly with `--no-ff` instead of a GitLab merge request | on request; the GitLab CLI is not installed and the branch was already pushed | merge request in the web UI |
| 20 | 2026-11-15 | Local Kubernetes rehearsal with **kind**: manifests in `kind/` (kustomize), namespace with the lab quota and PodSecurity, PVC, `Recreate`, access only via `kubectl port-forward`, secret created by hand | try the deployment (limits, probes, read-only root fs, PVC) before the lab cluster without exposing the login-less dashboard; same approach as the course example `beispiele/tagessummen` | minikube / Docker Desktop Kubernetes; Ingress or NodePort in kind; Helm chart |
| 21 | 2026-11-15 | Default SQLite cache folder is **`cache/`** (was `data/`) | Windows and Git ignore case, so the ignore rule for `data/` also hid the source folder `Data/`: its classes were never committed and a fresh clone did not build | ignore only `*.db` files; rename the source folder |
