# Testing

How the code is tested, how to run each kind of test, and the pitfalls we ran into. All tests use **xUnit v3** on **Microsoft.Testing.Platform** (switched on in `global.json`).

## Test projects

| Project | Tests | Main tools |
|---|---|---|
| `tests/EgDashboard.Core.Tests` | domain model: Vienna days (92/96/100 slots), frozen rule around 06:00, key figures incl. division by zero, gaps, data quality, metering point days, allocation consistency (rounding tolerance, day and quarter hours, report text) | xUnit |
| `tests/EgDashboard.OctoMesh.Tests` | token provider (parameters, caching, renewal, cooldown after failures, 5xx = outage, nothing secret in logs), GraphQL client (errors with HTTP 200 and 400, 401 retry, mutations refused), data source mapping and paging | xUnit, `FakeTimeProvider`, `FakeLogger`, reference responses in `Fixtures/` |
| `tests/EgDashboard.Web.Tests` | trading page (`TradingPageTests`: no trader, result and prices, rejection, zero position, errors, outage) and `TraderClient` (key, refusal, options); Razor components (line chart incl. tooltip on keyboard focus, filters, badges, error banner per problem kind) and pages | xUnit, bUnit 2, `LocalDashboardData` over `FakeEnergyDataSource` / `ServiceHarness` |
| `tests/EgTtm.DataCache.Tests` | SQLite day cache, short-term cache, read-through service (what is cached when, incomplete frozen days stay live, partial failures in ranges), OctoMesh status | xUnit, `FakeEnergyDataSource`, `ServiceHarness`, `TempCache` |
| `tests/EgTtm.TradingPlatform.Tests` | trading client: every supported operation with methods, paths, query filters, headers, decimals and idempotency key; structured errors, `Retry-After`, timeout; options validation (off by default, HTTPS, API key) | xUnit, WireMock.Net (`FakeTradingPlatform`) |
| `tests/TradingPlatformSimulator.Tests` | the simulator: settlement against the contract's examples (20.11.: margin 4.80 EUR; oversupply 75/45 kWh), rounding rest, reserve shortage, quarter hours and all nine invariants on 300 random markets; **every documented status of every operation** (only 500 and 503 of `/health/ready` cannot be provoked) with every answer checked by `OpenApiContract`; rules (idempotency, check order, details per field, REJECTED at close, FAILED and retry, intervals, new credentials, access log, tenant separation); our trading client through a whole market day | xUnit, `WebApplicationFactory`, `FakeTimeProvider` (keyed clock `simulator-clock`), `SimulatorFactory`, `Api` |
| `tests/EgTtm.Trader.Tests` | `PositionPlanner` (rounding, zero, actions); the trader **against the simulator**: the mandatory scenarios forecast surplus / deficit, zero position, analytics outage, correction before close (update, type change, drop to zero), correction after close, trade rejection; settlement; a lost answer retried with the same key (booked once); no market; too late; trader API callers; without a configured platform (`NoTradingPlatformTests`: 409, one warning, `/health` Degraded, still ready); the AIT forecast (`AitForecastTests`: netKwh decides, pending → fallback → correction with the same `requestId`, `FAILED` → new job, every outage kind with and without fallback, implausible results refused, a `DONE` result kept, key never logged, unsafe settings stop the start) | xUnit, `TraderWorld` (simulator + trader in memory, one fake clock, data cache stub, handler that loses answers), `FakeAit` (stateful AIT forecast service, every request and answer checked against `Infos/openapi-v1.0.yaml`) |
| `tests/EgDashboard.IntegrationTests` | data cache and dashboard together: startup and configuration of each (no start without client secret or data cache key, the dashboard has no OctoMesh client), the API v1 (caller matrix, status and cache clearing for the dashboard only), read-through chain over HTTP to a fake OctoMesh, operations endpoints, pages as HTML read through the data cache API, the built data cache as a separate process (stdout JSON, exit code), opt-in live and browser tests | `WebApplicationFactory`, WireMock.Net (`FakeOctoMesh`), Playwright |

Reference responses (valid **and** invalid) live in `tests/EgDashboard.OctoMesh.Tests/Fixtures/`. They are modelled on real answers from tenant `eg-ttm` (15.11.2026), including float noise, numeric strings, missing cells, paging and GraphQL errors.

## Running tests

```
dotnet test                                      # everything that needs no network, browser or Docker
dotnet test --filter-class "*EnergyDataServiceTests"
dotnet test --filter-method "*Frozen_complete_day*"
dotnet test --coverage                           # with code coverage (Microsoft.Testing.Extensions.CodeCoverage)
```

### Opt-in tests

They show up as **skipped** in a normal run. Switch them on with an environment variable. The commands below are Bash syntax. In PowerShell, set the variable on its own line first, then run the command without the prefix:

```powershell
$env:EG_LIVE_TESTS = "1"     # or $env:EG_E2E_TESTS = "1"; stays set for the session
dotnet test --project tests/EgDashboard.IntegrationTests --filter-trait "Category=Live"
```

| Kind | Command | Needs |
|---|---|---|
| Live (read-only against tenant `eg-ttm`) | `EG_LIVE_TESTS=1 dotnet test --project tests/EgDashboard.IntegrationTests --filter-trait "Category=Live"` | the client secret in user-secrets, network access to OctoMesh |
| Browser (E2E) | `EG_E2E_TESTS=1 dotnet test --project tests/EgDashboard.IntegrationTests --filter-trait "Category=E2E"` | Microsoft Edge (Playwright uses the installed Edge, no browser download) |
| Container | `bash scripts/container-smoke-test.sh` | Docker |

- **Live tests** check token and master data, the archive set, the mutation guard and a real day (allocation invariant Σ G.03 = Σ (G.01T − P.01T), day profile adds up to the daily sum). Run them after OctoMesh upgrades (planned 20.–23.11. and around 11.12.).
- **Trading-platform tests** run as part of `dotnet test`; they use a local WireMock server and do not contact an actual platform or require an API key.
- **Browser tests** start the dashboard on Kestrel (its data cache in memory against the fake OctoMesh) and click through it in headless Edge: date presets, previous day, type filter, chart tooltip. They are the only tests that need a working interactive Blazor connection.
- **Container smoke test** builds the data cache, dashboard, trader and simulator images, runs them on their own Docker network (dummy secret and keys, unreachable OctoMesh; the simulator in the trader's network namespace, like the sidecar) and checks: non-root user, read-only root filesystem, `/healthz` and `/readyz` of dashboard and trader, the status page shows the data cache's settings, calendar and cache file `/data/eg-ttm-data-cache.db` (dashboard → data cache API and keys), one trader run reaches the simulator (market) and the data cache (defined outcome `FORECAST_UNAVAILABLE` "No actuals …" without OctoMesh), the dashboard's trading page shows it, every script/stylesheet of the page loads (incl. `blazor.web.js`), JSON-only logs on stdout of all four, nothing on stderr, no secret or key in the logs, the start-up configuration lines.

## Continuous integration

GitHub Actions, [`.github/workflows/ci.yml`](../.github/workflows/ci.yml), runs on **every push to every branch** of `github.com/Randagaf/eg-ttm` (and by hand under **Actions → CI → Run workflow**). Two jobs run in parallel on `ubuntu-latest`:

| Job | What | Needs |
|---|---|---|
| Build and test | `dotnet restore`, `dotnet build -c Release` (warnings are errors), `dotnet test -c Release`; the SDK comes from `global.json` | nothing: Live and E2E tests stay skipped (no `EG_LIVE_TESTS`/`EG_E2E_TESTS`) |
| Container smoke test | `scripts/container-smoke-test.sh` with the tag `ci-<short sha>` | Docker of the runner; dummy keys only |

Neither job uses a secret. A newer push to the same branch cancels the older run. The tests run on Linux in CI and mostly on Windows locally: path separators, case-sensitive file names and time zone IDs (`Europe/Vienna` works on both) are the usual differences. On `master` the same workflow then pushes the images to `ghcr.io` ([operations.md](operations.md#images-from-ci)); deploying them is a manual step with `scripts/deploy-cloud-lab.*` (the cluster is reachable from the FH VPN only). The deploy scripts have no automated tests: check a change with `--dry-run` / `-DryRun` in both shells (the output must be identical) and a deploy to cloud-lab.

## Test doubles

| Double | Where | Stands in for |
|---|---|---|
| `FakeOctoMesh` | IntegrationTests | identity (token endpoint, discovery document and RS256 signing key at the real paths) and GraphQL of tenant `eg-ttm`, built with WireMock.Net; answers per operation name (`DaySums`, `DayProfile`, …); can fail tokens (503) or queries (GraphQL errors); `AccessToken(...)` issues signed access tokens like a `client_credentials` client (tenant, client, issuer, audience, expiry, foreign key or unsigned as needed) |
| `OpenApiContract` (`tests/Shared/TradingContract`, linked as source) | TradingPlatform.Tests, the simulator tests, Trader.Tests (AIT contract `Infos/openapi-v1.0.yaml` via `Load(RepositoryFile(...))`: responses as `$ref`, `application/problem+json`) | the trade contract itself: checks a request (path, method, path/query/header parameters, credentials, body) or a response (status documented for the operation, documented headers incl. `Api-Version` and `Retry-After`, body schema, `requestId` = `X-Request-Id`) against `Infos/HandelsplatformAPI.yaml`; JSON Schema 2020-12 with formats, plus the contract keyword `x-maxDecimals`. Its own tests use valid and invalid samples and check that every one of the 100+ examples in the contract matches its schema |
| `SimulatorFactory`, `Api` | TradingPlatformSimulator.Tests | the simulator in memory with a fake clock ("now" = 02.12.2026 10:00 UTC), four communities (ACTIVE, ACTIVE, PENDING, SUSPENDED); `Api` sends raw requests, checks every answer with `OpenApiContract` and records which (operation, status) pairs were seen |
| `FakeTradingPlatform` | TradingPlatform.Tests | static, contract-conform answers for all authenticated `ENERGY_COMMUNITY` operations of draft 0.3.1 with consistent scenarios (open day 28.11., settled day 20.11. with allocation and trade, quarter-hour day 21.11., errors per date, 409 `MARKET_CLOSED` for 29.11.); checks the API key (else 401) and `Idempotency-Key` on `POST /positions` (else 400), echoes the client's `X-Request-Id` in header and error body. `ContractViolations()` checks every exchange with `OpenApiContract`; each client test ends with it |
| `DataCacheApiTests`, `DataCacheStatusApiTests` (with `FakeOctoMeshFactory`) | IntegrationTests | the internal API v1: caller matrix (aggregates for trader and dashboard, per-meter data, quality, status and cache clearing only for the dashboard), 401/403 logged without the key, validation, request ID, 502 on an OctoMesh outage, start refused for weak or unknown caller keys |
| `DataCacheTokenTests`, `OctoMeshTokenOptionsTests` | IntegrationTests | OctoMesh tokens on the API v1 (AIT): a valid token of `eg-ttm-ait` is the caller `ait` (403 on every `/api/v1` endpoint); expired, foreign tenant, other client, wrong issuer, foreign key, unsigned and malformed tokens 401, logged with the reason and never the token; key and token together refused; audience check; 503 when the keys are unreachable; keys fetched once; start refused for unsafe token settings |
| `AitProfileTests` | IntegrationTests | AIT route `/ait/v1/community/profile` (decision #45): with a token of `eg-ttm-ait` every quarter hour of every Vienna day (96/92/100, offsets on clock-change days), `null` for missing values, value counts, `final`; period limit 31 days and invalid periods 400 without an OctoMesh query; our service keys 403 and logged; no token 401; no per-meter query or field; a day OctoMesh cannot deliver is marked without internal details; one access log line per read |
| `FakeIdentity`, `LoginEnabledFactory` | IntegrationTests | OctoMesh Identity's discovery document (WireMock) and the app with the login on; `LoginTests` check the redirect (client, `acr_values`, PKCE, https behind the Ingress), anonymous probes, login for `/health` and `/metrics`, and that a missing client secret stops the start |
| `DataCacheFactory` / `FakeOctoMeshFactory` | IntegrationTests | the data cache in environment `Testing` (no user-secrets), temp cache, keys for callers `dashboard` and `trader`, fake clock `data-cache-clock` ("now" = 15.11.2026 10:00 UTC); `FakeOctoMeshFactory` adds the WireMock OctoMesh |
| `DashboardFactory` | IntegrationTests | the dashboard in environment `Testing` with its own `FakeOctoMeshFactory` as data cache: `DataCache:BaseUrl` points at a fake host whose HTTP handler is the in-memory data cache server, so pages go through the real API, key check included; fake clock `dashboard-clock` |
| `FakeEnergyDataSource`, `ServiceHarness`, `TempCache` (`tests/Shared/DataSupport`, linked as source) | DataCache.Tests, Web.Tests | OctoMesh behind `IEnergyDataSource`, counts calls, can fail per day or leave days without allocation; the read-through service with a temp SQLite file |
| `LocalDashboardData` | Web.Tests | the dashboard's `IDashboardData` over the real `EnergyDataService` without HTTP, mapping OctoMesh errors to the dashboard's problem kinds as the data cache API does; lets the bUnit page tests keep their fine-grained scenarios |
| `StubHandler`, `StaticTokenProvider`, `FakeGraphQlClient` | OctoMesh.Tests | HTTP, token and GraphQL layers |

## Coverage (15.11.2026)

Line coverage per production project (best value over the test projects): Core 100 %, OctoMesh 98.4 %, Web 87.6 % (then still with the read-through layer that is now in the data cache). Target from the plan: at least 80 % for Core and OctoMesh.

## Pitfalls we hit

| Pitfall | What to do |
|---|---|
| A test project without tests fails `dotnet test` (exit code 8 under Microsoft.Testing.Platform) | create a test project together with its first tests |
| `JsonSchema.Net` 8+ pulls `Humanizer.Core` 3, WireMock.Net needs 2.14.1 (`NU1608`, an error here) | stay on `JsonSchema.Net` 7.4.0 while WireMock is in the same project |
| A custom JSON Schema keyword fails with `JsonTypeInfo metadata … was not provided` or `must implement IWeaklyTypedJsonConverter` | register it with a source-generated `JsonSerializerContext` and derive the converter from `WeaklyTypedJsonConverter<T>` (see `MaxDecimalsKeyword`) |
| Two web apps in one test project both have a global `Program` | use `WebApplicationFactory<T>` with another type of each app (`TraderService`, `TradingPlatformSimulator.Platform`, `EnergyDataService` for the data cache, `DataCacheClient` for the dashboard) and never name `Program` |
| A process test of a referenced web app reads the wrong `appsettings.json`: every referenced app copies its own into the test's `bin` folder, and the last one wins | start the built app with `--contentRoot <its project folder>` (`StdoutLoggingProcessTests`) |
| A Razor test project that references a second web project fails with conflicting static web assets | the data cache has no static files: `StaticWebAssetsEnabled=false` in its project |
| A `const` in a nested test factory with the same name as one in the base factory hides it silently, so two "dashboard keys" disagree | reuse the base factory's constants (`DataCacheFactory.DashboardKey`) instead of declaring new ones |
| `kubectl create secret … --dry-run=client -o yaml \| kubectl apply -f -` keeps keys that are no longer in the command (seen after the split: the dashboard Secret still had `OctoMesh__ClientSecret`) | `kubectl delete secret <name>` first when keys are removed |
| The simulator creates its markets at start; a test that moves the clock first gets "late" markets | start it before moving the clock (`TraderWorld` resolves `Platform` in its constructor) |
| WireMock's `localhost` URL: on Windows the first connection tries IPv6 and takes about a second, so short client timeouts fail at random | use `127.0.0.1` (as `FakeTradingPlatform.Url` does) and give only the timeout test a short timeout |
| Settings from `WebApplicationFactory.ConfigureAppConfiguration` are not visible while `Program` registers its services | for switches read at registration (`Authentication:Enabled`) use `builder.UseSetting(...)`, as `LoginEnabledFactory` does |
| Replacing the global `TimeProvider` with a fake clock makes tests **hang**: Polly's retry delays wait on fake time | replace only the keyed clocks (`DataCacheServiceCollectionExtensions.ClockKey`, `DashboardDataServiceCollectionExtensions.ClockKey`), as `DataCacheFactory` and `DashboardFactory` do |
| Paging test data that always says `hasNextPage: true` loops forever | the data source aborts when the cursor does not advance; use proper page sequences in tests |
| A connection to a closed port takes about 2 s on Windows; pages with 30 days then wait for 30 token attempts | token failures are not repeated for `TokenFailureCooldown`; use the fake OctoMesh in page tests |
| bUnit and HTTP tests don't notice a missing `blazor.web.js` | browser tests and the smoke test's asset check do |
| xUnit v3 analyzers require `TestContext.Current.CancellationToken` for async calls | pass it everywhere; in bUnit test classes qualify it as `Xunit.TestContext` |
| `producer \| grep -q pattern` in a bash script with `set -o pipefail` fails at random (or hides a finding in `if`): `grep -q` stops at the first match, the producer (`docker logs`, `echo "$big"`) gets SIGPIPE, and the pipe counts as failed. Seen in the smoke test once the logs got longer | read into a variable and use a here-string: `grep -q pattern <<<"$var"` |
| Git Bash rewrites `/tmp`, `/data` and `/dev/null` into Windows paths | `MSYS_NO_PATHCONV=1` in scripts; don't use `curl -o /dev/null` there |
