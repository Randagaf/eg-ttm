# Security: data flow, threat model, review

Status (03.12.2026, extended 11.12.2026): DFD (in three levels) and STRIDE threat model for the **target design** (three services, [architecture.md](architecture.md#target-design-three-services)); task from the lab of 27.11.2026 ([lab-platform.md](lab-platform.md#tasks-from-the-lab-of-27112026-until-the-next-lab)). Added 11.12. for the tasks due 15.01.2027: the flows of the AIT interface, the AIT forecast client and our two OIDC clients (T36–T56), the [STRIDE overview per module](#stride-overview-per-module) with its derived measures (task 5, WP-36) and the [ASVS 5.0 Level 1 check plan](#asvs-50-level-1-check-plan) (task 6, WP-37). Rules from the infra team that apply to every group (login, least privilege, accounting): [lab-platform.md](lab-platform.md#infra-services-and-aaa-rules-service-catalogue-26112026). Requirements and their status: [requirements.md](requirements.md#5-security). Update this page when an element, a flow or a control changes.

## Data classification

| Class | Data | Where it may go |
|---|---|---|
| **Personal** | 15-minute values per metering point, master data of members (names, addresses as display names), billing per member | OctoMesh, data cache, dashboard (after login). Never to the trader, AIT or the trading platforms |
| **Community aggregate** | community totals per day or 15-minute slot, forecast, position, trades | data cache, trader, dashboard, AIT, trading platform (only what the contract asks for) |
| **Secret** | OctoMesh client secret, trading API key, internal API keys, OIDC client secret, registry pull token, kubeconfig | Kubernetes Secrets in our namespace, user-secrets locally; never in Git, images, logs, screenshots or chats |
| **Operational** | logs, metrics, request IDs | stdout, `/metrics`, dash0 |

## Data flow diagram

From the team's hand sketch `Infos/dfd_scetch.png`, extended with the flows of the target design (user login, trader → dashboard, secrets) and split into levels: the main diagram shows the three services, the level-2 diagrams look inside one service each.

| Level | Diagram | Shows |
|---|---|---|
| 0 | [Context](#level-0-context) | the energy community as **one** process P0 and everything it talks to |
| 1 | [Services](#level-1-services-main-diagram) (main diagram) | P0 split into the services P1–P3 and their stores; all data flows of the application |
| 1 | [Operations](#level-1-operations) | how the namespace is run: Secrets, `kubectl`, images, logs, other namespaces |
| 2 | [P1 Data cache](#level-2-p1-data-cache), [P2 Dashboard](#level-2-p2-dashboard), [P3 Trader](#level-2-p3-trader) | the parts inside one service |

Notation in all diagrams: rectangle = external entity (**E**), rounded box = process (**P**), cylinder = data store (**DS**), arrow = data flow (**F**) in the direction the data moves, dotted arrow = planned or unwanted flow, labelled frame = trust boundary (**TB**). On level 2 the parts of Pn are numbered **Pn.k** and flows that stay inside Pn **fn.k** (lowercase). A flow that crosses the edge of a process keeps its level-1 ID on every level, so the threat model below names it once. Elements of all levels: [Elements](#elements).

### Level 0: context

```mermaid
flowchart LR
    E1["E1 User<br/>(member / operator, browser)"]
    E5["E5 Team member<br/>with kubeconfig"]
    subgraph TB1["TB1 Internet / public Ingress"]
        ING["Ingress<br/>(only with login)"]
    end
    subgraph TB2["TB2 OctoMesh lab platform"]
        E2["E2 OctoMesh<br/>tenant eg-ttm"]
        E6["E6 OctoMesh Identity"]
    end
    subgraph TB3["TB3 Cluster cloud-lab"]
        subgraph TB4["TB4 Namespace grp-eg-ttm"]
            P0("P0 Energy community EG-TTM")
        end
        OTHER["Other namespaces<br/>(other teams)"]
    end
    subgraph TB5["TB5 Other organisations"]
        E3["E3 Trading platforms<br/>(IMC)"]
        E4["E4 Forecasting<br/>(AIT)"]
    end

    E1 -->|"F1 request, login"| ING
    ING -->|"F1"| P0
    P0 -->|"F2 pages incl. per-meter values"| E1
    P0 -.->|"F3 user login<br/>F19 service token"| E6
    E2 -->|"F4 master data, readings"| P0
    P0 -.->|"F5 own meters (lab 4b)"| E2
    P0 -->|"F10 position"| E3
    E3 -->|"F11 market, result"| P0
    P0 -.->|"F12 forecast job<br/>(delivery day only)"| E4
    E4 -.->|"F13 forecast<br/>F14 daily totals request"| P0
    E5 -->|"F17 operate"| P0
    OTHER -.->|"F18 unwanted calls"| P0
```

What leaves TB4 towards other organisations (F10, F12, the answer to F14) is **community aggregate** only; personal data goes only to the logged-in user (F2) and otherwise stays between OctoMesh and our namespace (F4, F5).

### Level 1: services (main diagram)

P0 split into its three services. The operations flows F16–F18 are in the [operations view](#level-1-operations).

```mermaid
flowchart LR
    E1["E1 User<br/>(member / operator, browser)"]
    subgraph TB1["TB1 Internet / public Ingress"]
        ING["Ingress<br/>(only with login)"]
    end
    subgraph TB2["TB2 OctoMesh lab platform"]
        E2["E2 OctoMesh<br/>tenant eg-ttm<br/>(GraphQL, adapter)"]
        E6["E6 OctoMesh Identity<br/>(OIDC, tokens)"]
    end
    subgraph TB3["TB3 Cluster cloud-lab (no NetworkPolicy between namespaces)"]
        subgraph TB4["TB4 Namespace grp-eg-ttm"]
            P1("P1 Data cache")
            DS1[("DS1 Cache DB<br/>PVC")]
            P2("P2 Dashboard")
            P3("P3 Trader")
            DS2[("DS2 Trader DB<br/>PVC")]
        end
    end
    subgraph TB5["TB5 Other organisations"]
        E3["E3 Trading platforms<br/>(IMC)"]
        E4["E4 Forecasting<br/>(AIT)"]
    end

    E1 -->|"F1 HTTPS request, OIDC login"| ING
    ING -->|"F1"| P2
    P2 -->|"F2 pages incl. per-meter values"| E1
    P2 -.->|"F3 OIDC code flow"| E6
    P1 <-->|"F19 client_credentials token"| E6
    E2 -->|"F4 master data, 15-min readings<br/>GraphQL"| P1
    P1 -.->|"F5 own meters / readings (lab 4b)"| E2
    P1 <-->|"F6"| DS1
    P1 -->|"F7 community data + per-meter values<br/>(key: dashboard)"| P2
    P1 -->|"F8 community totals only<br/>(key: trader)"| P3
    P3 <-->|"F9"| DS2
    P3 -->|"F10 position, X-API-Key"| E3
    E3 -->|"F11 market, allocations, trades"| P3
    P3 -.->|"F12 forecast job<br/>(delivery day only)"| E4
    E4 -.->|"F13 forecast"| P3
    E4 -.->|"F14 daily totals request (M2)<br/>Ingress eg-ttm-ait, only /ait/"| P1
    P3 -->|"F15 position, trade result<br/>(key: dashboard)"| P2
```

### Level 1: operations

The same namespace seen from the people and platform services that run it. These flows carry secrets, images and logs rather than energy data.

```mermaid
flowchart LR
    E5["E5 Team member<br/>with kubeconfig"]
    subgraph TB3["TB3 Cluster cloud-lab (no NetworkPolicy between namespaces)"]
        E7["E7 Kubernetes API server<br/>(FH IT)"]
        subgraph TB4["TB4 Namespace grp-eg-ttm"]
            DS3[("DS3 Kubernetes<br/>Secrets")]
            P1("P1 Data cache")
            P2("P2 Dashboard")
            P3("P3 Trader")
        end
        OTHER["Other namespaces<br/>(other teams)"]
    end
    subgraph TB5["TB5 Other organisations"]
        E8["E8 Image registry<br/>ghcr.io (private)"]
        E9["E9 Observability<br/>dash0"]
        E10["E10 CI/CD<br/>GitHub Actions"]
    end

    E5 -->|"F17 kubectl / k9s, deploy script<br/>(personal kubeconfig, FH VPN)"| E7
    E7 -->|"F17 apply manifests,<br/>create / read Secrets"| DS3
    E7 -->|"F17 port-forward, logs,<br/>POST /api/v1/runs (key: operator)"| TB4
    DS3 -->|"F16 env vars at pod start<br/>(one Secret per service)"| P1
    DS3 -->|"F16"| P2
    DS3 -->|"F16"| P3
    E8 -->|"F20 images (pull secret)"| TB4
    E10 -->|"F22 push images<br/>(GITHUB_TOKEN, master only)"| E8
    TB4 -.->|"F21 logs, metrics, traces<br/>(stdout, injected OTel agent)"| E9
    OTHER -.->|"F18 unwanted: direct calls<br/>to our Services"| P1
    OTHER -.->|"F18"| P2
    OTHER -.->|"F18"| P3
```

### Level 2: P1 Data cache

```mermaid
flowchart LR
    P2["P2 Dashboard"]
    P3["P3 Trader"]
    E4["E4 Forecasting<br/>(AIT)"]
    E2["E2 OctoMesh<br/>tenant eg-ttm"]
    E6["E6 OctoMesh Identity"]
    DS1[("DS1 Cache DB<br/>SQLite day cache, PVC")]
    subgraph P1["P1 Data cache (pod)"]
        P11("P1.1 Internal API v1<br/>X-Api-Key, callers per endpoint")
        P15("P1.5 AIT interface<br/>(planned, M2)")
        P12("P1.2 Read-through service<br/>frozen-day rule, totals, quality")
        DS4[("DS4 Short-term cache<br/>memory")]
        P13("P1.3 OctoMesh client<br/>token, GraphQL, read-only guard")
        P14("P1.4 Adapter writer<br/>(planned, lab 4b)")
    end

    P11 -->|"F7 community data + per-meter values<br/>(key: dashboard)"| P2
    P11 -->|"F8 community totals only<br/>(key: trader)"| P3
    E4 -.->|"F14 daily totals request"| P15
    P12 -->|"f1.1 results for the allowed endpoint"| P11
    P12 -.->|"f1.2 community totals only"| P15
    P12 <-->|"F6 frozen complete days"| DS1
    P12 <-->|"f1.3 open days, master data"| DS4
    P13 -->|"f1.4 rows (at most 4 parallel queries)"| P12
    E2 -->|"F4 master data, readings"| P13
    P13 <-->|"F19 client_credentials token"| E6
    P14 -.->|"F5 own meters / readings"| E2
```

| ID | Part | Notes |
|---|---|---|
| P1.1 | internal API v1 (`Api/DataCacheApiEndpoints.cs`) | missing or unknown key 401, known caller on a forbidden endpoint 403, both logged (T6, T7); per-meter and status endpoints for `dashboard` only |
| P1.2 | read-through service (`Data/EnergyDataService.cs`) | per day: frozen and complete → DS1, otherwise OctoMesh through DS4; computes community totals and data quality |
| P1.3 | OctoMesh client (`EgDashboard.OctoMesh`) | holds the OctoMesh client secret; token cooldown; refuses `mutation`/`subscription` (T11) |
| P1.4 | adapter writer | planned for lab 4b: registers own meters and sends readings |
| P1.5 | AIT interface (`/ait/v1`) | M2 catch-up (decision #41): the token check for our client `eg-ttm-ait` (no roles) is built (decision #42, `DataCacheTokenTests`), the group `/ait/v1` admits only the caller `ait`; provisional route `/ait/v1/community/profile` with the community's 15-minute values (decision #45, `AitProfileTests`; format still to agree, WP-10); public only through the Ingress `eg-ttm-ait.machasing.com` with the path prefix `/ait/` (component `deploy/cloud-lab/ait`, on since 12.12. after the infra OK, decision #46) (T25, T36–T40) |

### Level 2: P2 Dashboard

```mermaid
flowchart LR
    E1["E1 User<br/>(browser)"]
    ING["Ingress (TB1)"]
    E6["E6 OctoMesh Identity"]
    P1["P1 Data cache"]
    P3["P3 Trader"]
    DS5[("DS5 Data Protection keys<br/>PVC")]
    subgraph P2["P2 Dashboard (pod)"]
        P21("P2.1 Authentication<br/>OIDC, cookie, login required")
        P22("P2.2 Pages<br/>Blazor Server")
        P23("P2.3 Data cache client")
        P24("P2.4 Trader client")
    end

    E1 -->|"F1"| ING
    ING -->|"F1 HTTPS request"| P21
    P21 -.->|"F3 OIDC code flow"| E6
    P21 <-->|"f2.1 cookie and antiforgery keys"| DS5
    P21 -->|"f2.2 authenticated request"| P22
    P22 -->|"F2 pages incl. per-meter values"| E1
    P1 -->|"F7 community data + per-meter values"| P23
    P23 -->|"f2.3 balances, profiles, quality, meters, status"| P22
    P3 -->|"F15 position, trade result"| P24
    P24 -->|"f2.4 positions per delivery day"| P22
```

| ID | Part | Notes |
|---|---|---|
| P2.1 | authentication (`Hosting/DashboardAuthentication.cs`) | off until we create our OIDC client (possible since 11.12., course page 13); then every endpoint except the probes needs a login (T1, T3); no Ingress without it |
| P2.2 | pages (`Components/Pages/`) | overview, day profile, quality, metering points (personal data), status, trading; HTML-encoded output, antiforgery (T4) |
| P2.3 | data cache client (`Data/DashboardData.cs`) | key `dashboard`; also sends "clear cache" from the status page |
| P2.4 | trader client (`Trading/TraderClient.cs`) | key `dashboard`; read only |

### Level 2: P3 Trader

In kind, E3 is the trading platform simulator as the trader's sidecar on `127.0.0.1` ([decisions.md](decisions.md) #35); in cloud-lab there is no E3 until an IMC host exists.

```mermaid
flowchart LR
    E5["E5 Team member<br/>(port-forward)"]
    P1["P1 Data cache"]
    P2["P2 Dashboard"]
    E3["E3 Trading platforms<br/>(IMC)"]
    E4["E4 Forecasting<br/>(AIT)"]
    DS2[("DS2 Trader DB<br/>SQLite, PVC")]
    subgraph P3["P3 Trader (pod)"]
        P36("P3.6 Trader API v1<br/>X-Api-Key, callers per endpoint")
        P31("P3.1 Scheduler<br/>Trader:RunAt")
        P32("P3.2 Daily job<br/>per delivery day")
        P33("P3.3 Forecast source<br/>simulated, later AIT v1.0")
        P34("P3.4 Position planner<br/>E_net, type, quantity")
        P35("P3.5 Trading client<br/>contract 0.3.1")
    end

    E5 -->|"F17 POST /api/v1/runs<br/>(key: operator)"| P36
    P36 -->|"f3.1 run now"| P31
    P31 -->|"f3.2 delivery day"| P32
    P1 -->|"F8 community totals"| P33
    P33 -.->|"F12 forecast job<br/>(delivery day only)"| E4
    E4 -.->|"F13 forecast"| P33
    P33 -->|"f3.3 forecast (source, version)"| P32
    P32 <-->|"f3.4 forecast → planned position"| P34
    P32 <-->|"F9 plan, Idempotency-Key,<br/>status history"| DS2
    P32 <-->|"f3.5 position, platform answers"| P35
    P35 -->|"F10 position, X-API-Key,<br/>Idempotency-Key"| E3
    E3 -->|"F11 market, allocations, trades"| P35
    DS2 -->|"F9 positions"| P36
    P36 -->|"F15 position, trade result<br/>(key: dashboard)"| P2
```

| ID | Part | Notes |
|---|---|---|
| P3.1 | scheduler (`TraderHost.cs`) | runs the job at `Trader:RunAt` before `closesAt`; plans nothing without a configured platform |
| P3.2 | daily job (`TraderService.cs`) | stores plan and `Idempotency-Key` before sending (T18); polls until `SETTLED` or `FAILED` |
| P3.3 | forecast source (`Forecast.cs`) | `SIMULATED` from the data cache (decision #29) until the AIT client is built (contract v1.0 received, WP-33); F12/F13 planned: F12 carries only `requestId`, `communityId`, `deliveryDay`, with the AIT API key as Bearer token |
| P3.4 | position planner (`PositionPlanner.cs`) | pure calculation, no I/O |
| P3.5 | trading client (`EgTtm.TradingPlatform`) | holds the trading API key (never logged, T17); retries only after 5xx with the same key (T22) |
| P3.6 | trader API v1 (`TraderHost.cs`) | `dashboard` reads, `operator` starts runs; 401/403 logged (T6) |

### Elements

| ID | Element | Notes |
|---|---|---|
| E1 | user | members and operators; today only team members via `kubectl port-forward`, later via Ingress + OIDC |
| E2 | OctoMesh tenant `eg-ttm` | source of master data and readings; target of own meters (adapter) |
| E3 | trading platforms (IMC) | contract draft 0.3.1, API key per platform |
| E4 | AIT forecasting | forecast contract v1.0 (`Infos/openapi-v1.0.yaml`): one API key per EG, bound to our `communityId`, HTTPS in the cluster; another community's job answers `404`; host and key not issued yet. Daily-totals format (F14) not agreed |
| E5 | team member with kubeconfig | personal kubeconfig, rights in our namespace only; can read Secrets; the API is reachable from the FH VPN only. Deploys with `scripts/deploy-cloud-lab.*` (F17; decision #47) |
| E6 | OctoMesh Identity | issues service tokens (`client_credentials`, F19) and user logins (OIDC, F3) |
| E7 | Kubernetes API server | run by FH IT; checks kubeconfigs, tunnels port-forward |
| E8 | image registry `ghcr.io` | private packages; read-only token (`read:packages`) as pull secret |
| E9 | dash0 | external provider (infra guide 07.12.): logs from stdout/stderr, pod metrics, traces from the injected agent; one dataset per group, personal read-only accounts, retention 30 days, until 28.02.2027; DEBUG/TRACE logs and health-check traces are dropped |
| E10 | GitHub Actions (`.github/workflows/ci.yml`) | tests every push without secrets; on `master` pushes the images (F22). **No cluster access**: the API is reachable from the FH VPN only and there is no CI ServiceAccount, so the former flow F23 (CI deploy) is gone (decision #47) |
| P0 | energy community EG-TTM | level 0 only: P1–P3 with their stores |
| P1 | data cache | only OctoMesh reader; holds the OctoMesh client secret |
| P2 | dashboard | the only service with users; holds the OIDC client secret |
| P3 | trader | the only service that talks to IMC; holds the trading API key; sees aggregates only |
| DS1 | cache DB | SQLite on PVC: frozen days incl. per-meter values (personal) |
| DS2 | trader DB | SQLite on PVC: positions, idempotency keys, forecasts, trades (aggregates) |
| DS3 | Kubernetes Secrets | readable by everyone with namespace rights |
| DS4 | short-term cache of P1 | in memory, lost with the pod: open days (60 s) incl. per-meter values (personal), master data (5 min) |
| DS5 | Data Protection keys of P2 | `/data/keys` on the dashboard's PVC, not encrypted at rest; protect login cookies, Blazor circuits and antiforgery tokens |

## Threat model (STRIDE)

Method from the lab: for every element and flow, go through **S**poofing, **T**ampering, **R**epudiation, **I**nformation disclosure, **D**enial of service and **E**levation of privilege, rate the impact (H/M/L: harm if it happens, taking likelihood in the lab setting into account) and decide: **mitigate** (with which control), **accept** (with the reason) or **transfer** (someone else is responsible). Controls marked *planned* are part of the roadmap ([roadmap.md](roadmap.md)).

| # | Element / flow | STRIDE | Threat | Impact | Decision | Control or reason |
|---|---|---|---|---|---|---|
| T1 | F1 / P2 | S | someone on the internet opens the dashboard without being a member | H (personal data) | mitigate | no Ingress until the OIDC login is active (AAA rule); today access only via `kubectl port-forward`; with Ingress: OIDC login via OctoMesh Identity, fallback policy "authenticated" on every endpoint except the probes (built, `LoginTests`); the Ingress exists only in the same component as the login switch |
| T2 | F1 | I | traffic read on the way (HTTP not redirected to HTTPS on 26.11.) | H | mitigate | Ingress with `force-ssl-redirect`, wildcard certificate; port-forward goes through the authenticated Kubernetes API tunnel |
| T3 | F1 / P2 | E | logged-in user of another community or a non-member sees our data | H | mitigate (planned) | OIDC login only for the tenant `eg-ttm` (`acr_values=tenant:eg-ttm`), check the tenant claim; roles from OctoMesh for operator functions |
| T4 | P2 | T | CSRF / script injection in pages | M | mitigate | Blazor antiforgery and HTML encoding by default; no raw HTML from data |
| T5 | F2 | I | per-meter values on screen, screenshots, slides | M | mitigate | show per-meter pages only after login; demo with aggregated pages; course rule: no secrets or personal data in screenshots |
| T6 | P1 / P3 (F18) | S | another namespace calls our internal APIs (no NetworkPolicy until 15.01.) | H | mitigate | every internal endpoint needs an `X-Api-Key` of a known caller (decision #25); 401 for unknown callers, logged with remote address (built for the data cache API, `DataCacheApiTests`); NetworkPolicy when the infra team allows it |
| T7 | F8 / P1 | I | trader (or whoever has its key) reads per-meter data | H (data minimisation) | mitigate | per-endpoint caller list: per-meter endpoints only for `dashboard`; 403 + log for `trader` (mandatory security test, R-SE-1; built and tested) |
| T8 | F7, F8, F15 | I / T | internal HTTP inside the namespace is unencrypted | L | accept | traffic stays in the cluster network; no mTLS/mesh in the lab; revisit with NetworkPolicies |
| T9 | F7, F8, F15 | R | a caller denies having made a request | L | mitigate | `X-Request-Id` on every internal call; denied requests (401/403) logged with request ID, caller, endpoint and remote address (the data cache also with the reason), "clear cache" logged with its caller (built); successful reads are not logged per caller yet (planned: one access log line per request, WP-35); stdout → dash0 |
| T10 | F4 / F19 | S | fake OctoMesh endpoint answers our data cache, or receives its client secret | M | mitigate | HTTPS to `*.machasing.com` with certificate validation; endpoints from configuration, not from data |
| T11 | F4 / F5 | E | the client `eg-ttm-api` can also write (`EnergyCommunityManagement`) and could change master data by mistake | M | mitigate | GraphQL guard refuses `mutation`/`subscription` (decision #5); adapter writes only from the data cache and only in lab 4b; ask for separate read/write clients |
| T12 | F4 | D | OctoMesh or its identity is down (503 seen on 15.11.) | M | mitigate | cached frozen days stay available; readiness does not depend on OctoMesh (decision #11); token cooldown (decision #12) |
| T13 | F4 | I | data of another tenant is returned | H | transfer | tenant isolation is OctoMesh's job (token bound to `tenant:eg-ttm`); our live tests read only our tenant |
| T14 | DS1 | I | PVC / SQLite file copied (personal data at rest) | M | accept (lab) | only pods in our namespace mount it; `local-path` storage without encryption at rest is the platform's offer; data is a cache and can be rebuilt; delete with the PVC |
| T15 | DS1 / DS2 | D | data lost with the PVC or node (no backup) | M | mitigate (planned) | DS1 is a rebuildable cache; DS2 (trader history) gets a backup/restore procedure (infra drills, 29.01.) |
| T16 | DS2 | T | position history changed afterwards, so the audit trail is wrong | M | mitigate (planned) | append-only status history per delivery day in the trader DB (built: `TraderStore` table `history`); the platform keeps its own record (contract "Nachvollziehbarkeit") |
| T17 | F10 | S | someone submits positions in our name (stolen API key) | H | mitigate | API key only in the trader's Secret and env, never logged (tested); HTTPS; rotate via the platform admin if leaked |
| T18 | F10 | T | duplicated or replayed submission creates a second trade | H | mitigate | `Idempotency-Key` persisted before sending and reused on retries; at most one position per day in the trader DB; the platform answers `POSITION_ALREADY_EXISTS` (built and tested against the simulator) |
| T19 | F10 / F11 | R | dispute about what we submitted or what the platform answered | M | mitigate | trader stores request, idempotency key, platform `id` and every `requestId` with timestamps |
| T20 | F10 | I | per-meter data in the position | H | mitigate | the trader has no per-meter data (T7); the position carries only community totals |
| T21 | F11 | T | wrong or manipulated result (amount, price) | M | mitigate (planned) | validate results against our position (allocated ≤ requested, amount = quantity × price rounded); show deviations |
| T22 | E3 | D | platform down, `429`, market `FAILED` | M | mitigate | timeouts, no blind retries (only after 5xx with the same key), `Retry-After`, status per delivery day in the dashboard |
| T23 | F12 / F13 | I | AIT receives more than the agreed aggregates | M | mitigate | the forecast request v1.0 has no data fields at all (`additionalProperties: false`); AIT's history comes only through the daily-totals interface (F14, community totals only) |
| T24 | F13 | D / T | forecast missing, late or implausible | M | mitigate | defined fallback "simulated forecast" marked as such (decision #29) or error status; plausibility limits before submitting; v1.0 gives `modelVersion`, `dataUntil` (≤ D−2), `weatherFallback` and the backtest MAE to store and show |
| T25 | F14 | S / E | someone other than AIT calls the daily totals API, or AIT asks for another community | H | mitigate (token check built 11.12., `DataCacheTokenTests`; provisional route and Ingress 12.12., `AitProfileTests`; client open) | OctoMesh token of our client `eg-ttm-ait` checked in the data cache (issuer, signature, lifetime, tenant `eg-ttm`, client ID); the client has **no roles**, so its token reads nothing in OctoMesh directly; only community totals; rejected requests logged (mandatory test); an Ingress only for the AIT routes (decision #41, roadmap WP-38, WP-39) |
| T26 | DS3 / E5 | I | everyone with namespace rights can read every Secret (`x` in k9s) | M | accept / transfer | only team members get kubeconfigs (infra); one Secret per service so a pod sees only its own (built: `eg-ttm-data-cache` holds the OctoMesh secret and the callers' keys, `eg-ttm-dashboard` only its keys for data cache and trader, `eg-ttm-trader` its keys and later the trading API key); no screenshots of `:secrets`; rotate when a key leaks |
| T27 | E5 | R | no audit log of the Kubernetes API (who changed what) | L | transfer | API server belongs to FH IT; we document deployments in Git (manifests) and commit history |
| T28 | P1–P3 | E | container breakout / privilege escalation | M | mitigate | non-root UID, read-only root filesystem, no capabilities, `allowPrivilegeEscalation: false`, seccomp `RuntimeDefault`, no service account token |
| T29 | P1–P3 | D | a service uses too many resources (quota of the namespace) | L | mitigate | `requests`/`limits` on every pod; one replica each; quota checked in operations |
| T30 | P3 / simulator | S / T | someone uses the simulator's dev accounts (fake keys in the repo) to place or settle positions | L | mitigate | the simulator runs only as the trader's sidecar on `127.0.0.1` (no Service, no Ingress), in kind by default and in cloud-lab only on purpose; it holds no real data and loses its state with the pod; the real trading API key is never used with it (decision #35) |
| T30b | F20 / E8 images (`ghcr.io`) | T | tampered or unknown image deployed | M | mitigate | private packages, pull secret; CI builds and pushes only `master` commits that passed tests and smoke test, tagged with the commit hash (never `latest`) and labelled with the commit (decision #39); the deploy script takes the tag of the latest `master` unless given another, stops if the overlay does not carry it, and shows the running and the new images before it applies (decision #47) |
| T31 | F21 / E9 logs (dash0) | I | secrets or personal data in logs, which then sit at an external provider | M | mitigate | secrets never logged (tests); logs contain IDs and totals, not per-meter values; check `kubectl logs` before a rollout (infra rule); a leaked credential is reported to the infra team and rotated |
| T32 | E6 | D | OctoMesh Identity down: no login, no service tokens | M | accept | infra rule; cached data stays visible to logged-in sessions; documented in operations |
| T33 | E10 / F23 (removed) | E / I | a workflow changed on a feature branch (or a malicious pull request) reads the cluster credentials and deploys or reads Secrets | — | avoided | **no longer applies** (decision #47): GitHub holds no cluster credentials and cannot reach the API; deploys run from a team member's machine with the personal kubeconfig (F17, T26, T27). Still: test jobs get no secret, `GITHUB_TOKEN` read-only except `packages: write` in the publish job, merges to `master` via pull request |
| T34 | E10 | T | a compromised third-party action or base image ends up in the deployed image | M | mitigate / accept | only actions of GitHub (`actions/*`) and Microsoft (`azure/setup-kubectl`), pinned to major versions; base images from `mcr.microsoft.com`; pinning to commit SHAs is possible later |
| T35 | E5 / E6 | E / T | our team members hold **UserManagement** in the tenant (since 11.12., for OIDC clients only) and could change users, groups, roles or the platform's clients (`octo-…`, `energy-community-app`, `eg-ttm-api`), or give a client roles it does not need | H | mitigate | course rules (page 13) in [lab-platform.md](lab-platform.md#own-oidc-client-course-page-13-11122026): only clients `eg-ttm-*`, the dashboard client gets no roles and no `octo_api`, unused clients deleted; changes in the Studio by one person and noted in the team; Identity refuses roles we don't hold (`role-not-held`) |
| T36 | F14 / client `eg-ttm-ait` | S / I | the client secret of `eg-ttm-ait` leaks at AIT or during the handover, so anyone can fetch tokens and read our community totals | M (community aggregates only) | mitigate / transfer | handover only in person (course page 13), never by chat, ticket or repo; the client has no roles, so its tokens read nothing in OctoMesh (T47); a token only opens the AIT routes (community totals, T38); on a leak: new secret in the Studio, handed over again, infra team informed (runbook WP-28); keeping the secret safe at AIT is AIT's job (transfer). Planned: client WP-38, handover WP-10 |
| T37 | F14 | S | a token captured on the way or from AIT's logs is replayed by someone else within its lifetime | L | mitigate / accept | HTTPS only (Ingress `force-ssl-redirect`); lifetime checked with 1 min skew; we never log or store the token (built, `DataCacheTokenTests`); audience check switched on once the claims of the real token are known (WP-38 step 1); replay within the lifetime is accepted: OctoMesh issues plain bearer tokens, and they read only community totals |
| T38 | Ingress `eg-ttm-ait` (TB1) | I / E | the public Ingress exposes more of the data cache than the AIT routes: the per-meter routes of `/api/v1`, `/health`, `/metrics` | H | mitigate | the Ingress forwards only the path prefix `/ait/` (component `deploy/cloud-lab/ait`, on since 12.12.); the group `/ait/v1` admits only the caller `ait`, and `ait` gets `403` on every `/api/v1` route (built, `DataCacheTokenTests`); from outside other paths answer `404` (check in [operations.md](operations.md#publish-the-ait-interface)); the infra team confirmed on 12.12. that a service token counts as the login of the AAA rule (decision #46) |
| T39 | Ingress `eg-ttm-ait` / P1 | D | floods on the public route exhaust the data cache, its OctoMesh queries or the identity's discovery endpoint | M | mitigate | Ingress limits per client IP: 5 requests/s, 10 connections, bodies ≤ 16 KB (Ingress on since 12.12., WP-39); signing keys fetched once and cached (`The_keys_are_fetched_once_and_reused`); a refused token never causes an OctoMesh query (asserted in `DataCacheTokenTests`); frozen days come from DS1; at most `Data:MaxRangeDays` (92) days per request, the AIT route's own limit is 31 days (decision #45); pod limits (T29) |
| T40 | F14 / P1 | R | it cannot be shown later what AIT read and when | L | mitigate | denied requests are logged with request ID, reason and endpoint (built); the AIT route logs one line per answered request with caller, route, period, request ID and unreadable days (built 12.12., `AIT_reads_the_community_quarter_hours_of_a_day_with_its_token`); the remote address in the log is the Ingress controller, so the caller is known from the token's client ID |
| T41 | F12 / F13 | S | a wrong or fake AIT host (configuration error, DNS) answers with a forecast or receives our AIT API key | H (the forecast drives the trade) | mitigate (planned) | AIT base URL from configuration, validated like the trading client's (HTTPS only, loopback only for tests; model: `TradingPlatformOptionsTests`); certificate validation stays on (no custom validation callback anywhere in `src/`); WP-33 |
| T42 | F12 | I | the AIT API key leaks (logs, Git, screenshots), so someone requests forecasts in our name | M | mitigate (planned) | key only in the trader's Secret `eg-ttm-trader` and in user-secrets, sent only in the `Authorization` header, never logged (test like `TradingPlatformClientTests`; the smoke test checks the logs); rotation through AIT; WP-33 |
| T43 | F13 / P3.3 | T | a forecast answer that does not belong to the request (other `requestId`, `communityId` or `deliveryDay`, a `FAILED` or stale job) is used for the position | H | mitigate (planned) | the trader uses a result only with status `DONE`, the stored `requestId`, `communityId` = `eg-ttm`, the requested delivery day and `dataUntil` ≤ D−2; otherwise the simulated fallback (decision #29) with the reason in the history; plausibility limits as in T24; tests against a fake AIT (WP-33) |
| T44 | E4 / F12 | D | AIT stays `PENDING` until market close, answers `5xx` or not at all, or our polling hammers it | M | mitigate (planned) | `requestId` stored before sending and reused on a resend (the contract makes `POST` idempotent); polling with an interval and a hard deadline before `closesAt`, then the simulated forecast marked as such (decision #29); WP-33 |
| T45 | F12 / F13 / DS2 | R | it is unclear which forecast a position was based on | L | mitigate (planned) | the trader stores `requestId`, `modelVersion`, `dataUntil`, `completedAt` and `quality` with the position and in its history (today: source and version of the simulated forecast); WP-33 |
| T46 | E4 | I / E | another community reads our forecast jobs, or our key reads theirs | M | transfer | AIT binds each API key to one `communityId` and answers `404` for another community's job (contract v1.0); our `requestId`s are random UUIDs; a breach is reported to AIT and the course staff |
| T47 | OIDC clients `eg-ttm-ait`, `eg-ttm-dashboard` (E6) | E | a client gets roles, scopes or grant types it does not need (e.g. `EnergyCommunityReporting` on `eg-ttm-ait` would let AIT read OctoMesh directly, per-meter values included) | H | mitigate (planned) | `eg-ttm-ait`: grant `client_credentials` only, no roles (decision #41); `eg-ttm-dashboard`: grant `authorization_code` only, scopes `openid profile`, no roles, no `octo_api`, no offline access, no auto-provisioning ([operations.md](operations.md#switch-on-the-login)); after creating and after every change a second team member checks the client in the Studio (WP-38, WP-18); rules of T35 |
| T48 | F3 / client `eg-ttm-dashboard` | S / I | an authorization code or the dashboard's client secret is intercepted, e.g. through the extra redirect URI `http://localhost:8080/signin-oidc` | M | mitigate | confidential client with PKCE and `acr_values=tenant:eg-ttm` (built, `LoginTests`); exact redirect URIs; client secret only in the Secret `eg-ttm-dashboard-oidc`; planned: register only the `https` redirect URI on the cloud client and use no `http` one (WP-18) |
| T49 | F1 / P2 session | S / I | the login cookie is stolen, or stays valid after logout or after a member is removed in OctoMesh (self-contained cookie, 8 h sliding) | M | mitigate (planned) | built: `HttpOnly`, `SameSite=Lax`, HTTPS at the Ingress, `POST /logout` ends the cookie and the OctoMesh session; planned (ASVS V3.3.1, V3.4.1, V7.4.1, V7.4.2): cookie name with `__Host-` and `Secure` always, HSTS of at least one year, shorter cookie lifetime, sessions kept server-side so logout invalidates them (WP-35) |
| T50 | DS5 | I / T | the Data Protection keys on the dashboard's PVC are copied and used to forge login cookies or antiforgery tokens | M | accept (lab) | only the dashboard pod mounts the PVC; `local-path` storage without encryption at rest is the platform's offer (as T14); the framework rolls keys over (default lifetime 90 days); a copy needs namespace rights (T26) |
| T51 | P1 / P3 `/health`, `/metrics` (F18) | I | the operational endpoints of data cache and trader answer every pod in the cluster without a key | L | accept | they show status and counters, no secrets and no per-meter values; no Ingress forwards them (the AIT Ingress forwards `/ait/` only, the dashboard's need a login); closed by the NetworkPolicy once the infra allows it (AS-01, WP-35) |
| T52 | E10 / E8 images | I | course credential files, user-secrets or `.git` end up in an image or package | H | mitigate | `.dockerignore` keeps `Infos/`, `.git/`, `.claude/`, tests, docs and local databases out of the build context; user-secrets live outside the repo; the smoke test runs the images with dummy secrets and fails when one appears in the logs (built); packages private |
| T53 | E10 / F22, E5 / F17 | R | it is unclear which commit runs in cloud-lab | L | mitigate | image tag = short commit hash and a commit label, never `latest`; the Actions run and its job summary name the tag (built, decision #39); the deploy script prints the running and the new tag (built, decision #47); `kubectl get deploy -o wide` shows it |
| T54 | simulator / P3 | T | positions settled by the simulator are taken for real trades (sidecar left on in cloud-lab) | L | mitigate | the component is not part of the cloud-lab overlay and is added only on purpose; the trader logs its platform URL at start (`TraderHost`); the simulator keeps no state beyond the pod |
| T55 | F10 / E3 | S | a wrong or fake platform host receives the trading API key or sends fake results | H | mitigate | the client refuses a base URL that is not HTTPS (HTTP only on loopback, for the simulator) or carries a query (built, `TradingPlatformOptionsTests`); certificate validation stays on |
| T56 | E10 / E8, F17 | D | GitHub Actions or `ghcr.io` are down, or no team member with VPN and a valid kubeconfig is available: no new version | L | accept | running pods are not affected; images can be pushed by hand (operations.md, step 1); every team member has a personal kubeconfig and the deploy script (WP-01) |

**Mandatory security test** (assignment slide 11, R-SE-1): "access to another community's data is rejected and logged" is covered by T3 (login only for our tenant), T6/T7 (internal APIs: unknown caller 401, wrong caller 403, both logged), T13 (OctoMesh tenant isolation) and T25, T38 (AIT interface: tokens of other tenants or clients 401, the caller `ait` 403 outside `/ait/v1`, both logged). Test protocol: automated tests per internal endpoint plus the access matrix test for M3.

## STRIDE overview per module

Task 5 of 15.01.2027 (WP-36): the threats of the table above, grouped by module, each STRIDE category with the decision and the measure derived from it. **Decision**: mitigate, accept or transfer (as in the table). **Status**: *built* (in the code or manifests, with the test that shows it) or *planned* with the work package from [roadmap.md](roadmap.md) that builds it; WP-34 turns the planned ones into the SbD plan. A category without a threat of its own says why.

| Module | DFD elements | Threats |
|---|---|---|
| [Data cache](#data-cache-p1) | P1, DS1, DS4, F4–F8, F19 | T6–T15, T28, T29, T31, T51 |
| [AIT daily-totals interface](#ait-daily-totals-interface-p15-f14) | P1.5, F14, Ingress `eg-ttm-ait`, client `eg-ttm-ait` | T23, T25, T36–T40, T47 |
| [Dashboard](#dashboard-p2) | P2, DS5, F1–F3, F7, F15 | T1–T5, T8, T9, T29, T32, T35, T48–T50 |
| [Trader](#trader-p3) | P3, DS2, F8–F11, F15, F17 | T6, T9, T15, T16, T18–T22, T28, T29, T51 |
| [AIT forecast client](#ait-forecast-client-p33-f12-f13) | P3.3, F12, F13, E4 | T23, T24, T41–T46 |
| [Trading client library](#trading-client-library-p35) | P3.5, F10, F11 | T17–T22, T55 |
| [Trading platform simulator](#trading-platform-simulator) | `tools/TradingPlatformSimulator`, sidecar of P3 in kind | T30, T54 |
| [CI/CD](#cicd-github-actions-ghcrio-deploy-script) | E5, E8, E10, F17, F20, F22 | T26, T27, T30b, T34, T52, T53, T56 (T33 avoided) |
| [OIDC clients in our tenant](#oidc-clients-in-our-tenant) | E6, clients `eg-ttm-ait`, `eg-ttm-dashboard`, UserManagement | T32, T35, T36, T47, T48 |

Threats of the whole namespace (T26 Secrets readable with namespace rights, T27 no Kubernetes audit log, T31 logs at dash0) apply to every module and are listed once, under CI/CD and the data cache.

### Data cache (P1)

| STRIDE | Threats | Decision | Derived measure | Status |
|---|---|---|---|---|
| S | T6 other namespace calls the API; T10 fake OctoMesh endpoint | mitigate | one `X-Api-Key` per caller, 401 logged; HTTPS to `*.machasing.com` with certificate validation | built (`DataCacheApiTests`); planned: refuse non-HTTPS OctoMesh URLs in the options validation like the trading client (WP-35) |
| T | T11 accidental writes through `eg-ttm-api` | mitigate | GraphQL guard refuses `mutation` and `subscription`; parameterised SQLite statements | built (`GraphQlDocumentGuardTests`) |
| R | T9 caller denies a request | mitigate | request ID on every call, denials and "clear cache" logged with caller | partly built; planned: one access log line per successful request (WP-35) |
| I | T7 trader reads per-meter data; T8 plain HTTP in the namespace; T13 data of another tenant; T14 DS1 copied; T31 personal data in logs; T51 `/health`, `/metrics` open in the cluster | mitigate T7, T31; accept T8, T14, T51; transfer T13 | caller list per endpoint (per-meter only `dashboard`, 403 logged); no per-meter values in logs; NetworkPolicy once allowed | T7 built (`DataCacheApiTests`, R-SE-1); T31 built (`Token_is_never_logged`, smoke test); NetworkPolicy planned (AS-01, WP-35) |
| D | T12 OctoMesh down; T15 DS1 lost; T29 resource use | mitigate T12, T29; accept T15 (rebuildable cache) | frozen days from DS1, readiness independent of OctoMesh, token cooldown, at most 4 parallel queries, `MaxRangeDays`; pod limits | built (`ReadThroughTests`, `EnergyDataServiceTests`) |
| E | T11 the client may write; T28 container breakout | mitigate | read-only guard (T11); non-root, read-only root filesystem, no capabilities, no service account token | built (manifests, smoke test); ask for a read-only OctoMesh client (WP-11) |

### AIT daily-totals interface (P1.5, F14)

| STRIDE | Threats | Decision | Derived measure | Status |
|---|---|---|---|---|
| S | T25 someone other than AIT calls; T36 client secret leaks; T37 token replay | mitigate T25, T36; accept T37 within the token lifetime; transfer the safekeeping at AIT (T36) | local token check: RS256 signature with the issuer's discovery keys, issuer, lifetime, optional audience, `tenant_id` = `eg-ttm`, client ID `eg-ttm-ait`; 401 logged with the reason, never the token; secret handed over in person; rotation runbook | token check built (`DataCacheTokenTests`, decision #42); client planned (WP-38), handover (WP-10), runbook (WP-28), audience check after the first real token (WP-38) |
| T | T37 token changed on the way; answer changed on the way | mitigate | signature check (T25); HTTPS only via the Ingress with `force-ssl-redirect` | built (check); Ingress on since 12.12. (decision #46), check from outside open (WP-39) |
| R | T40 what AIT read | mitigate | one access log line per AIT request (caller, route, period, request ID, unreadable days) | built (`AitProfileTests`) |
| I | T23 AIT gets more than agreed; T38 Ingress exposes more than `/ait/` | mitigate | only community totals and data quality per day in the agreed format; Ingress forwards only `/ait/`; caller `ait` 403 on every `/api/v1` route | caller check built (`A_valid_AIT_token_is_the_caller_ait_which_may_use_none_of_todays_endpoints`); provisional route with community totals only (`No_per_meter_data_is_read_or_returned`); format agreement and contract test planned (WP-10); Ingress check from outside (WP-39) |
| D | T39 floods on the public route | mitigate | Ingress limits per IP (5 req/s, 10 connections, 16 KB); keys cached; no OctoMesh query for a refused token; range limit; 503 (not 401) when the keys are unreachable | check built (`The_keys_are_fetched_once_and_reused`, `An_unreachable_issuer_is_503_not_401`); Ingress limits prepared (WP-39); route limit 31 days built (`Invalid_periods_get_400_without_reading_OctoMesh`) |
| E | T25 AIT asks for another community or per-meter data; T47 the client gets roles | mitigate | the AIT routes serve only our community's totals (no community parameter); `eg-ttm-ait` without roles, checked by a second person | caller check built; provisional route without a community parameter built (decision #45); client planned (WP-38) |

### Dashboard (P2)

| STRIDE | Threats | Decision | Derived measure | Status |
|---|---|---|---|---|
| S | T1 non-member opens the dashboard; T48 code or client secret intercepted; T49 session cookie stolen | mitigate | no Ingress without login; OIDC code flow with PKCE and `acr_values=tenant:eg-ttm`, fallback policy "authenticated"; only the `https` redirect URI; `__Host-` cookie, `Secure` always | login built, off (`LoginTests`); switch on with the client (WP-18); cookie hardening (WP-35) |
| T | T4 CSRF, script injection; T50 Data Protection keys copied | mitigate T4; accept T50 (lab) | antiforgery, HTML encoding, no raw HTML (`MarkupString` not used); logout only by `POST` | built |
| R | T9 who cleared the cache or saw which page | mitigate | the data cache logs "clear cache" with the caller `dashboard`; planned: log the logged-in user for operator actions together with the role concept | partly built; planned (WP-11, WP-35) |
| I | T2 traffic read on the way; T5 per-meter values on screen; T8 internal HTTP; T49 cookie valid after logout | mitigate T2, T5, T49; accept T8 | Ingress with `force-ssl-redirect`; per-meter pages only after login; HSTS ≥ 1 year; shorter session lifetime, server-side session end on logout | `force-ssl-redirect` in the component (built, off); HSTS and session lifetime planned (WP-35) |
| D | T32 OctoMesh Identity down; T29 resource use | accept T32; mitigate T29 | banner instead of failure when the data cache is down; pod limits | built |
| E | T3 user of another tenant or non-operator uses operator functions; T35 UserManagement misused | mitigate | check the tenant claim after login; roles from OctoMesh for operator functions (e.g. "clear cache"); T35 rules | planned (WP-35 with the role concept WP-11) |

### Trader (P3)

| STRIDE | Threats | Decision | Derived measure | Status |
|---|---|---|---|---|
| S | T6 other namespace calls the trader API | mitigate | one key per caller; `dashboard` reads, only `operator` starts runs; 401/403 logged | built (`TraderApiTests`) |
| T | T16 history changed; T18 duplicate submission; T21 manipulated result | mitigate | append-only history; `Idempotency-Key` stored before sending, one position per day; check results against our position | T16, T18 built (`MandatoryScenarioTests`, `TradingClientAgainstSimulatorTests`); T21 planned (WP-35) |
| R | T19 dispute about submission or answer; T9 caller of the trader API denies a request | mitigate | store request, key, platform `id`, every `requestId` with timestamps; trader API denials logged with request ID and caller | built; access log line for successful requests planned (WP-35) |
| I | T20 per-meter data in the position; T8 internal HTTP; T51 `/health`, `/metrics` open in the cluster | mitigate T20; accept T8, T51 | the trader gets community totals only (F8); NetworkPolicy once allowed | T20 built (`Per_meter_data_is_only_for_the_dashboard_and_a_trader_attempt_is_logged`); NetworkPolicy planned (AS-01, WP-35) |
| D | T15 DS2 lost; T22 platform down; T29 resource use | mitigate | backup and restore of DS2; timeouts, retry only after 5xx with the same key; status per day; pod limits | T22, T29 built; T15 planned (WP-28) |
| E | T28 container breakout; T6 a reader starts runs | mitigate | container hardening; `POST /api/v1/runs` only for `operator` | built |

### AIT forecast client (P3.3, F12, F13)

Not built yet (WP-33, contract v1.0 in [data-contract.md § 2](data-contract.md#forecast-api-v10-eg--ait)); today the trader uses the simulated forecast (decision #29). All measures below are acceptance criteria of WP-33.

| STRIDE | Threats | Decision | Derived measure | Status |
|---|---|---|---|---|
| S | T41 fake AIT host | mitigate | HTTPS-only base URL validated at start, certificate validation on | planned (WP-33) |
| T | T24 implausible forecast; T43 answer not matching the request | mitigate | plausibility limits; accept only `DONE` with our `requestId`, `communityId`, delivery day and `dataUntil` ≤ D−2; otherwise simulated fallback with the reason | planned (WP-33) |
| R | T45 which forecast drove the position | mitigate | store `requestId`, `modelVersion`, `dataUntil`, `completedAt`, `quality` with the position | planned (WP-33); source and version stored today |
| I | T23 AIT gets more than agreed; T42 API key leaks; T46 other communities' jobs | mitigate T23, T42; transfer T46 | the request carries only `requestId`, `communityId`, `deliveryDay` (`additionalProperties: false`); key only in the Secret, never logged; AIT binds keys to communities | planned (WP-33) |
| D | T24 AIT down; T44 `PENDING` until close or our polling hammers AIT | mitigate | bounded polling with a deadline before `closesAt`; stored `requestId` reused; simulated fallback marked as such | fallback for a missing forecast built (`Analytics_outage_gives_a_traceable_status_and_no_position`); AIT part planned (WP-33) |
| E | T46 our key used for another community | transfer | AIT answers `403` or `404` for another `communityId` (contract v1.0) | AIT's control |

### Trading client library (P3.5)

| STRIDE | Threats | Decision | Derived measure | Status |
|---|---|---|---|---|
| S | T17 positions in our name with a stolen key; T55 fake platform host | mitigate | key only from Secret or user-secrets, never logged; HTTPS-only base URL without query | built (`TradingPlatformClientTests`, `TradingPlatformOptionsTests`) |
| T | T18 replayed submission; T21 manipulated result | mitigate | `Idempotency-Key`; contract rules checked before sending; every exchange validated against the OpenAPI file in tests; result checks in the trader | built (`Positions_the_contract_forbids_are_not_sent`, `OpenApiContractTests`); T21 planned (WP-35) |
| R | T19 dispute | mitigate | `X-Request-Id` on every call, the platform's request ID kept in errors | built |
| I | T20 per-meter data sent | mitigate | the request types carry only community totals | built |
| D | T22 platform down, `429` | mitigate | timeouts, `Retry-After`, retry only after 5xx | built |
| E | — (the client has no privileges of its own) | mitigate | the client implements the `ENERGY_COMMUNITY` role only; its key comes from the platform with that role | built |

### Trading platform simulator

A test tool (`tools/TradingPlatformSimulator`): fake dev accounts, in-memory state, in Kubernetes only as the trader's sidecar on `127.0.0.1`.

| STRIDE | Threats | Decision | Derived measure | Status |
|---|---|---|---|---|
| S | T30 someone uses the dev accounts | mitigate | loopback only, no Service, no Ingress; the real API key is never used with it | built (component `trading-simulator`, decision #35) |
| T | T54 simulated trades taken for real | mitigate | component only on purpose, not in the cloud-lab overlay; trader logs its platform URL | built |
| R | no audit trail inside the simulator | accept | it holds no real data; the trader's history (T19) is the record | — |
| I | dev credentials in the repo | accept | they are fake and valid only for the simulator (T30) | — |
| D | sidecar takes the trader's resources | mitigate | own `resources.limits` in the component | built |
| E | container breakout | mitigate | `allowPrivilegeEscalation: false`, read-only root filesystem (as T28) | built |

### CI/CD (GitHub Actions, ghcr.io, deploy script)

| STRIDE | Threats | Decision | Derived measure | Status |
|---|---|---|---|---|
| S | T33 a branch workflow poses as the deploy | avoid | CI does not deploy and holds no cluster credentials; only team members with a personal kubeconfig, from the FH VPN | built (decision #47) |
| T | T30b tampered image deployed; T34 compromised action or base image | mitigate; accept major-version pinning for now | private packages, images only from tested `master` commits, tag = commit hash; actions only from GitHub and Microsoft; NuGet audit as error | built; SHA pinning of actions planned (WP-35) |
| R | T27 no Kubernetes audit log; T53 which commit runs | transfer T27; mitigate T53 | manifests in Git, tag and label = commit, run log and job summary | built |
| I | T26 Secrets readable with namespace rights; T52 credential files in an image | accept/transfer T26; mitigate T52 | one Secret per service, no screenshots of Secrets; test jobs get no secret; `.dockerignore` keeps `Infos/` and `.git/` out; smoke test checks logs for secrets | built |
| D | T56 GitHub or `ghcr.io` down, nobody with VPN and kubeconfig | accept | manual image push; every team member can deploy with the script | built (decision #47) |
| E | `GITHUB_TOKEN` too broad | mitigate | `GITHUB_TOKEN` read-only except `packages: write` in the publish job; no cluster credentials in GitHub (T33 avoided) | built (workflow, decision #47) |

### OIDC clients in our tenant

Our team holds UserManagement since 11.12. (course page 13); two clients of our own: `eg-ttm-ait` (`client_credentials`, for AIT, WP-38) and `eg-ttm-dashboard` (`authorization_code`, login built but off, component `deploy/cloud-lab/login`, WP-18). Neither exists yet.

| STRIDE | Threats | Decision | Derived measure | Status |
|---|---|---|---|---|
| S | T36 secret of `eg-ttm-ait` leaks; T48 code or secret of `eg-ttm-dashboard` intercepted | mitigate | secrets generated, only in the Kubernetes Secret or handed over in person; PKCE; only the `https` redirect URI; rotation runbook | PKCE built (`LoginTests`); clients planned (WP-38, WP-18); runbook (WP-28) |
| T | T35 platform clients, users, groups or roles changed by mistake | mitigate | only clients `eg-ttm-*` changed, by one person, noted in the team | rule in place (lab-platform.md); applied in WP-38, WP-18 |
| R | T35 who changed a client | mitigate | each change noted in the team with date and person; the client values are documented in [operations.md](operations.md#switch-on-the-login) | planned with the clients (WP-38, WP-18) |
| I | T36, T48 secrets | mitigate | as under S; the dashboard client's secret only in the Secret `eg-ttm-dashboard-oidc` | planned (WP-18, WP-38) |
| D | T32 OctoMesh Identity down: no login, no AIT tokens (503) | accept | logged-in sessions keep working; AIT gets 503 and retries | built (`An_unreachable_issuer_is_503_not_401`) |
| E | T35 UserManagement misused; T47 clients get roles they don't need | mitigate | no roles on either client, `eg-ttm-dashboard` without `octo_api`; a second person checks each client after creation; unused clients deleted | planned (WP-38, WP-18) |

### Planned measures for the SbD plan (WP-34)

Every *planned* measure above, with the work package that builds it. Target dates follow the [order of work until 15.01.2027](roadmap.md#order-of-work-until-15012027).

| Measure | Threats | WP | Target |
|---|---|---|---|
| Create `eg-ttm-ait` without roles, confirm the token claims, audience check, second-person check | T25, T36, T37, T47 | WP-38 | 18.12.2026 |
| Daily-totals route: community totals only, range limit, access log line (provisional route built 12.12.), contract test; handover of the secret in person | T23, T36, T39, T40 | WP-10 | 08.01.2027 |
| Ingress `eg-ttm-ait` with only `/ait/` and limits (on 12.12.); infra confirmed the token as login (12.12.); check from outside | T37, T38, T39 | WP-39 | 08.01.2027 |
| AIT forecast client: HTTPS-only URL, key never logged, answer matched to the request, plausibility, bounded polling, provenance stored | T23, T24, T41–T45 | WP-33 | 23.12.2026 (fake), live when AIT gives host and key |
| Create `eg-ttm-dashboard` (https redirect URI only, no roles), switch on login and Ingress | T1, T2, T47, T48 | WP-18 | 08.01.2027 |
| Cookie `__Host-` and `Secure` always, HSTS ≥ 1 year, shorter session, server-side logout | T49 | WP-35 | 14.01.2027 |
| Tenant claim and roles after login; user named in operator logs | T3, T9 | WP-35, WP-11 | 14.01.2027 (role concept with the security board) |
| Result validation against our position | T21 | WP-35 | 14.01.2027 |
| Access log line per successful internal request | T9 | WP-35 | 14.01.2027 |
| HTTPS-only check for the OctoMesh URLs | T10 | WP-35 | 14.01.2027 |
| NetworkPolicy for our namespace | T6, T8, T51 | WP-35 | when the infra allows it (15.01.2027) |
| Pin GitHub actions to commit SHAs | T34 | WP-35 | 14.01.2027 |
| Backup and restore of DS2; leaked-key runbook | T15, T36 | WP-28 | 29.01.2027 (M5) |

## OWASP Security-by-Design review checklist

The checklist from the lab is in `Infos/27112026/OWASP-SbD-Review-Checklist.xlsx` (39 controls in five domains). The sheet's column "old" marks AS-01, DM-02, RR-06, AC-01, AC-02, MT-06 and MT-07 (meaning not noted); "Critical" is set for AS-01 and AS-03. Answers for the target design:

| ID | Control (short) | Our answer |
|---|---|---|
| AS-01 | trust zones enforced, cross-zone traffic only via governed layers | zones = TB1–TB5 above; public traffic only via Ingress with login; no NetworkPolicy until 15.01. (so internal APIs authenticate callers, T6) |
| AS-02 | unified service addressing | Kubernetes service DNS inside the namespace; external endpoints from configuration |
| AS-03 | clear service boundaries, each service owns its data | internal: 3 services (data cache, dashboard, trader), each with its own store; dashboard and trader depend on the data cache. External: depends on OctoMesh (no data without it), trading (we cannot trade without it) and forecasting (we could still trade, but only based on simulated data from the previous week) |
| AS-04 | no long synchronous chains | at most two hops (dashboard → data cache → OctoMesh); the trader works on a schedule, not in a user request |
| AS-05 | contracts defined and versioned | trade contract 0.3.1 (`Api-Version` header), own APIs under `/api/v1`, [data-contract.md](data-contract.md) |
| AS-06 | messaging durability, DLQ | no messaging; the trader's state in DS2 is the durable "queue" of pending work |
| AS-07 | startup resilience, minimum replicas | services start without their dependencies (readiness does not depend on OctoMesh/IMC/AIT); one replica each (SQLite RWO) |
| AS-08 | legacy behind an anti-corruption layer | OctoMesh and the trade contract are wrapped in their own client libraries; domain model in `EgDashboard.Core` |
| DM-01 | data classified, owners named | see "Data classification"; owner per store = the owning service |
| DM-02 | encryption in transit and at rest | HTTPS to all external systems; at rest: none on `local-path` (accepted, T14) |
| DM-03 | idempotent handlers, duplicate suppression | `Idempotency-Key` on positions; one value per slot in aggregation |
| DM-04 | sagas instead of 2PC | no distributed transactions; the trader stores intent before calling the platform and reconciles with `GET /positions` |
| DM-05 | retention and minimisation per data class | trader gets aggregates only; cache can be cleared; retention per class still to define (roadmap) |
| DM-06 | consistency model documented | frozen-day rule (06:00 Vienna on d+1), open days live; trader shows the platform's last known state |
| RR-01 | retries with backoff + jitter | HTTP resilience handler for OctoMesh reads; trading: no automatic retry except after 5xx with the same key |
| RR-02 | circuit breakers, degraded modes | token cooldown; cached days when OctoMesh is down; simulated forecast as fallback |
| RR-03 | async semantics | n/a (no messaging) |
| RR-04 | HA of shared integration layers | n/a for us (OctoMesh/Ingress are run by the platform) |
| RR-05 | idempotency key on mutating endpoints, concurrency control | our only mutating calls are to the platform (`Idempotency-Key`); `POST /api/v1/runs` runs one job per delivery day at a time |
| RR-06 | timeouts, health probes | timeouts on every outgoing call; liveness/readiness probes on every pod |
| RR-07 | quotas, rate limits at edges | namespace quota and limits; Ingress rate limiting is the infra team's; load test target 200 calls/60 s, p95 ≤ 2 s |
| RR-08 | caching, back-pressure | SQLite + short-term cache; at most 4 parallel OctoMesh queries |
| AC-01 | TLS/mTLS, verified service identity | TLS outside the cluster; inside: API keys per caller (no mesh, T8) |
| AC-02 | central IdP, short-lived tokens | OctoMesh Identity for users (OIDC, prepared; our own client since 11.12.) and services (`client_credentials`) |
| AC-03 | RBAC/ABAC, least privilege | per-endpoint caller lists on internal APIs; OctoMesh roles via the lab group only |
| AC-04 | central authorisation at gateway | not available in the lab (no mesh); authorisation in each service, tested |
| AC-05 | secret manager, rotation, no secrets in code/logs | Kubernetes Secrets, user-secrets locally; no secrets in code or logs (tested); rotation by hand |
| AC-06 | regulatory controls (privacy) | 15-minute load profiles are personal data (GDPR): minimisation towards AIT/IMC, login, no per-meter export |
| AC-07 | least privilege in CI/CD and tools | registry pull token read-only (`read:packages` only); CI pushes images only and holds no cluster credentials, deploys run with personal kubeconfigs (namespace rights only) from the FH VPN (decision #47) |
| MT-01 | structured logs with correlation IDs | JSON logs on stdout, `X-Request-Id` through all internal and trading calls |
| MT-02 | metrics, SLOs, alerts | `/metrics`; dash0 (pod metrics, traces, dashboard "Gruppen-Übersicht"), alerts by infra (15.01.) |
| MT-03 | security and negative tests from the threat model | tests for T6/T7 (401/403), secrets not logged, trade contract errors |
| MT-04 | SbD controls verifiable in tests | caller checks, idempotency, contract validation against the OpenAPI file |
| MT-05 | API specs and runbooks published | [data-contract.md](data-contract.md), [operations.md](operations.md), decisions log |
| MT-06 | incident response plan | open: runbook with roles and leaked-key procedure (roadmap, infra drills 29.01.) |
| MT-07 | audit log retention ≥ 12 months | open: dash0 keeps logs 30 days (and ends 28.02.2027), so it is no audit store; the trader DB keeps the trade history |

## ASVS 5.0 Level 1 check plan

Task 6 of 15.01.2027 (WP-37): how we check every Level 1 requirement of the **OWASP Application Security Verification Standard 5.0.0** (May 2025). The team chose 5.0.0; **the version is still to be confirmed with the course staff** (roadmap WP-37). Source of the IDs and requirements: the release `v5.0.0` of `github.com/OWASP/ASVS`, file `5.0/docs_en/OWASP_Application_Security_Verification_Standard_5.0.0_en.flat.json`. Level 1 has **70 requirements** in the chapters V1–V15; V16 (Security Logging and Error Handling) and V17 (WebRTC) have none. The titles below are our short wording; the exact text is in the standard.

Columns: **Applies to** DC = data cache (incl. the AIT routes), DB = dashboard, TR = trader (incl. trading and forecast client), SIM = trading platform simulator, CI = CI/CD and images; N/A with the reason. **How checked**: existing automated test (class or test name), planned test, manual check, or code/config review (the grep or file that shows it). **Status**: met, partly, open, N/A. **Who** is filled in by the team; **When** is the date of the (re)check or of the work package that closes the gap. Findings that need work go to WP-34 (plan) and WP-35 (build).

Summary (11.12.2026): 26 met, 18 partly, 7 open, 19 N/A. The open ones: cookie prefix (V3.3.1), HSTS (V3.4.1), session end after logout and account removal (V7.4.1, V7.4.2), grants of our two clients (V10.4.4), TLS versions at the Ingress (V12.1.1), remediation time frames (V15.1.1).

### V1 Encoding and Sanitization

| ID | Requirement (short) | Applies to | How checked | Status | Who | When |
|---|---|---|---|---|---|---|
| V1.2.1 | output encoded for its context (HTML, attributes, headers) | DB, DC, TR | review: Razor encodes every expression, `MarkupString` is not used in `src/`; JSON only through `System.Text.Json`; `X-Request-Id` echoed only with 1–128 characters. Planned bUnit test: a metering point name with `<script>` renders as text | met (review); test planned | | 14.01.2027 (WP-35) |
| V1.2.2 | untrusted data in URLs encoded, only safe URL schemes | DB, DC, TR | review: `Uri.EscapeDataString` for path and query values (`DashboardData`, `MeteringPoints.razor`, `TradingPlatformClient`, `OctoMeshOptions.GraphQlUrl`); links in pages are relative and never taken from data | met | | 14.01.2027 (recheck) |
| V1.2.3 | no JavaScript or JSON injection | DB, DC, TR, SIM | review: JSON only by serialising typed records, never built from strings; no JavaScript generated (charts are SVG from Razor, no `IJSRuntime` in `src/`) | met | | 14.01.2027 (recheck) |
| V1.2.4 | parameterised database queries | DC, TR | review: SQLite statements with `$` parameters only (`SqliteDayCache`, `TraderStore`); GraphQL documents are constants with variables; tests: `GraphQlDocumentGuardTests` (no mutations) | met | | 14.01.2027 (recheck) |
| V1.2.5 | no OS command injection | — | N/A: no service runs OS commands (no `Process` API in `src/` or `tools/`) | N/A | | — |
| V1.3.1 | HTML from WYSIWYG editors sanitised | — | N/A: no HTML input anywhere | N/A | | — |
| V1.3.2 | no `eval` or dynamic code execution | DB, DC, TR, SIM | review: none in `src/` or `tools/` | met | | 14.01.2027 (recheck) |
| V1.5.1 | XML parsers without external entities (XXE) | DB | review: no XML from outside is parsed; the only XML is the dashboard's own Data Protection key ring on its PVC, read by the framework (.NET resolves no external entities by default) | met | | 14.01.2027 (recheck) |

### V2 Validation and Business Logic

| ID | Requirement (short) | Applies to | How checked | Status | Who | When |
|---|---|---|---|---|---|---|
| V2.1.1 | validation rules documented | DC, TR | review of [data-contract.md](data-contract.md): data cache API (§ 5: day format, range limit), trade contract draft 0.3.1, forecast contract v1.0; AIT route provisional (§ 2, decision #45), format not agreed yet | partly | | 08.01.2027 (WP-10) |
| V2.2.1 | input checked against business rules (allow lists, ranges) | DC, TR | tests: `Invalid_parameters_get_400` (day format, range over `MaxRangeDays`), `Positions_the_contract_forbids_are_not_sent`, start-up validation (`Weak_or_unknown_caller_configuration_stops_the_start`, `OctoMeshTokenOptionsTests`, `TradingPlatformOptionsTests`). Missing: plausibility of AIT forecasts (T24, WP-33), checks on platform results (T21, WP-35) | partly | | 14.01.2027 (WP-33, WP-35) |
| V2.2.2 | validation at a trusted service layer | DB, DC, TR | review: all checks run in the services; Blazor Server has no client-side logic | met | | 14.01.2027 (recheck) |
| V2.3.1 | business flows only in the expected order | TR | tests: one state per delivery day (plan, store the intent, submit, poll until `SETTLED`), nothing sent after `closesAt` (`MandatoryScenarioTests`) | met | | 14.01.2027 (recheck) |

### V3 Web Frontend Security

| ID | Requirement (short) | Applies to | How checked | Status | Who | When |
|---|---|---|---|---|---|---|
| V3.2.1 | responses not rendered in an unintended context | DC, TR, DB | review: the APIs answer JSON only and need `X-Api-Key` or `Authorization`, so a browser that opens them gets only the 401 JSON. Planned: `X-Content-Type-Options: nosniff` and `Content-Security-Policy: sandbox` on API responses in the shared `EgTtm.Hosting`, with a test | partly | | 14.01.2027 (WP-35) |
| V3.2.2 | text rendered as text, not HTML | DB | review: Razor text output only, no `MarkupString`, no JavaScript that writes HTML; planned bUnit test as in V1.2.1 | met | | 14.01.2027 (WP-35) |
| V3.3.1 | cookies `Secure` with `__Host-` or `__Secure-` prefix | DB | review of `Hosting/DashboardAuthentication.cs`: the login cookie is called `eg-ttm-dashboard` with `SecurePolicy = SameAsRequest`, no prefix. To do: `__Host-eg-ttm-dashboard` with `CookieSecurePolicy.Always`, the same for the antiforgery cookie; test in `LoginTests`; check all cookies in the browser once the login is on | open | | 14.01.2027 (WP-35) |
| V3.4.1 | HSTS on every response, `max-age` ≥ 1 year | DB, DC (AIT route) | manual: `curl -sI` on `https://eg-ttm-dashboard.machasing.com/healthz` and the AIT host. The apps send no HSTS (`Program.cs`: TLS ends at the Ingress), and whether the Ingress does is unknown. To do: send `Strict-Transport-Security: max-age=31536000` from the services or confirm it at the Ingress | open | | 14.01.2027 (WP-35, after WP-18) |
| V3.4.2 | CORS origin fixed or allow-listed | DB, DC, TR | review: no service configures CORS (no `AddCors`/`UseCors`), so no `Access-Control-Allow-Origin` is sent; the OIDC client has no CORS origins | met | | 14.01.2027 (recheck) |
| V3.5.1 | CSRF protection (antiforgery or a non-safelisted header) | DB, DC, TR | review: Blazor forms carry an antiforgery token (`UseAntiforgery`); the logout form sends `<AntiforgeryToken />`, but `POST /logout` is a minimal-API endpoint without form binding, so the token is **not validated** there and only the login cookie's `SameSite=Lax` protects it (a cross-site POST does not carry the cookie); the APIs need `X-Api-Key` or `Authorization`, which a cross-site form cannot send. Planned: validate the token on `/logout` (`IAntiforgery.ValidateRequestAsync` or form binding) with a test | partly | | 14.01.2027 (WP-35) |
| V3.5.2 | no sensitive call without CORS preflight | DC, TR | tests: without `X-Api-Key` or `Authorization` (both not CORS-safelisted) every API call is 401 (`Missing_or_unknown_keys_get_401_and_are_logged_without_the_key`, `TraderApiTests`, `DataCacheTokenTests`) | met | | 14.01.2027 (recheck) |
| V3.5.3 | sensitive functions not through `GET` | DB, DC, TR | review: changes only through `POST` (`/logout`, `/api/v1/cache/clear`, `/api/v1/runs`); every `GET` is read-only | met | | 14.01.2027 (recheck) |

### V4 API and Web Service

| ID | Requirement (short) | Applies to | How checked | Status | Who | When |
|---|---|---|---|---|---|---|
| V4.1.1 | `Content-Type` with charset on every response with a body | DB, DC, TR, SIM | review: `Results.Json` (`application/json; charset=utf-8`), health answers from `ServiceHosting` with charset, pages `text/html`. Planned: one test per service that checks the header on every route, errors and `/metrics` included | partly | | 14.01.2027 (WP-35) |
| V4.4.1 | WebSockets only over TLS (WSS) | DB | Blazor Server's circuit: behind the Ingress only `https`/`wss` (`force-ssl-redirect`); through `kubectl port-forward` it runs inside the API server's TLS tunnel. Manual check in the browser's network tab once the Ingress is live | partly | | 08.01.2027 (WP-18) |

### V5 File Handling

| ID | Requirement (short) | Applies to | How checked | Status | Who | When |
|---|---|---|---|---|---|---|
| V5.2.1 | only files of a manageable size accepted | — | N/A: no file upload in any service (no `IFormFile`, no `InputFile`); request bodies on the AIT Ingress are limited to 16 KB anyway | N/A | | — |
| V5.2.2 | extension and content of uploaded files checked | — | N/A: no file upload | N/A | | — |
| V5.3.1 | uploaded files never executed | — | N/A: no file upload; `wwwroot` holds only build assets, the root filesystem is read-only | N/A | | — |
| V5.3.2 | file paths from trusted data only | DC, DB, TR | review: the only paths are the SQLite files and the key folder, from configuration (`DataProtection:KeysPath` and the stores' paths), never from a request | met | | 14.01.2027 (recheck) |

### V6 Authentication

People never enter a password in our services: they log in at OctoMesh Identity (OIDC, WP-18), services use per-caller keys or OctoMesh tokens. So the password requirements are N/A; the simulator's `/auth/login` implements the trade contract with fake dev accounts and is a test tool (T30).

| ID | Requirement (short) | Applies to | How checked | Status | Who | When |
|---|---|---|---|---|---|---|
| V6.1.1 | controls against credential stuffing and brute force documented | DB, DC, TR | review of this page. To write in the SbD plan: user login is OctoMesh Identity's (transfer); our credentials are keys of at least 24 characters and signed tokens; the AIT Ingress allows 5 requests/s per IP; no account lockout exists that an attacker could trigger | partly | | 08.01.2027 (WP-34) |
| V6.2.1 | passwords at least 8 characters | — | N/A: no passwords (see above) | N/A | | — |
| V6.2.2 | users can change their password | — | N/A: no passwords; done at OctoMesh Identity | N/A | | — |
| V6.2.3 | password change needs the current password | — | N/A: no passwords | N/A | | — |
| V6.2.4 | new passwords checked against the top 3000 | — | N/A: no passwords | N/A | | — |
| V6.2.5 | no composition rules for passwords | — | N/A: no passwords | N/A | | — |
| V6.2.6 | password fields masked | — | N/A: no password fields | N/A | | — |
| V6.2.7 | paste and password managers allowed | — | N/A: no password fields | N/A | | — |
| V6.2.8 | password checked exactly as entered | — | N/A: no passwords | N/A | | — |
| V6.3.1 | brute-force controls implemented as documented | DB, DC, TR | user login: OctoMesh Identity (transfer); keys: start refuses keys under 24 characters (`Weak_or_unknown_caller_configuration_stops_the_start`), wrong keys 401 and logged; AIT route: Ingress limits (on since 12.12.). Manual check after WP-39: more than 5 requests/s from one IP are refused by the Ingress | partly | | 08.01.2027 (WP-39) |
| V6.3.2 | no default accounts | DB, DC, TR, SIM | review: the services have no user accounts; the simulator's dev accounts exist only in `appsettings.Development.json` and in the trader's loopback sidecar (T30) | met | | 14.01.2027 (recheck) |
| V6.4.1 | system-generated initial passwords random and short-lived | — | N/A: we issue no passwords or activation codes (the OIDC client secrets are generated, `openssl rand -base64 32`, but are not people's passwords) | N/A | | — |
| V6.4.2 | no password hints or secret questions | — | N/A: no password functions | N/A | | — |

### V7 Session Management

Sessions exist only in the dashboard, and only with the login on (WP-18); the checks marked "after WP-18" run in cloud-lab.

| ID | Requirement (short) | Applies to | How checked | Status | Who | When |
|---|---|---|---|---|---|---|
| V7.2.1 | session tokens checked by a trusted backend | DB | review: the login cookie is decrypted and checked on the server (Data Protection), Blazor circuits live on the server; tests: `LoginTests` (pages need a login) | met | | 08.01.2027 (after WP-18) |
| V7.2.2 | dynamic session tokens, no static API secrets | DB; DC, TR | DB: a cookie issued at each login. The service APIs use static keys per caller (decision #25): no user sessions, replacement by OctoMesh tokens blocked (WP-19) | partly | | after M4 (WP-19) |
| V7.2.3 | reference tokens from a CSPRNG with ≥ 128 bits | — | N/A: we issue no reference tokens of our own; the login cookie is self-contained (Data Protection), Blazor circuit IDs come from the framework | N/A | | — |
| V7.2.4 | new session token on every login | DB | review: the cookie is issued only after the OIDC callback, there is no session before login; planned E2E check that a second login gives a new cookie | met | | 08.01.2027 (WP-18) |
| V7.4.1 | logout or expiry ends the session for good | DB | review: `POST /logout` deletes the cookie and ends the OctoMesh session, but a copied cookie stays valid until it expires (self-contained, 8 h sliding). To do: server-side session store (`ITicketStore`) or a much shorter lifetime; test | open | | 14.01.2027 (WP-35) |
| V7.4.2 | sessions end when an account is disabled | DB | review: the cookie is not checked against OctoMesh again during its lifetime. To do: lifetime of at most the OctoMesh session without sliding, or re-validation; document what remains | open | | 14.01.2027 (WP-35) |

### V8 Authorization

| ID | Requirement (short) | Applies to | How checked | Status | Who | When |
|---|---|---|---|---|---|---|
| V8.1.1 | authorization rules documented (function and data level) | DC, TR, DB | review: caller lists per endpoint in [data-contract.md § 5](data-contract.md) and on this page (T7, T25, T38); missing: user roles (member, operator) in the role concept | partly | | WP-11 (M1 catch-up), 14.01.2027 |
| V8.2.1 | functions only with explicit permission | DC, TR, DB | tests: caller lists, 401/403 logged (`DataCacheApiTests`, `TraderApiTests`, `DataCacheTokenTests`); in the dashboard every logged-in user of our tenant may use every page, "clear cache" included (T3) | partly | | 14.01.2027 (WP-35, WP-11) |
| V8.2.2 | data-level access (IDOR, BOLA) | DC, DB | tests: per-meter values only for `dashboard`, totals for `trader` and `ait` (`Per_meter_data_is_only_for_the_dashboard_and_a_trader_attempt_is_logged`, `A_valid_AIT_token_is_the_caller_ait_which_may_use_none_of_todays_endpoints`); OctoMesh limits our client to our tenant (T13); open: whether members see only their own metering points (role concept) | partly | | WP-11 |
| V8.3.1 | authorization at a trusted service layer | DC, TR, DB | review: endpoint filters in the services; Blazor Server checks on the server | met | | 14.01.2027 (recheck) |

### V9 Self-contained Tokens

| ID | Requirement (short) | Applies to | How checked | Status | Who | When |
|---|---|---|---|---|---|---|
| V9.1.1 | signature checked before the token is used | DC, DB | tests: foreign key, unsigned and malformed tokens 401 (`DataCacheTokenTests`); the dashboard's ID token is checked by the framework's OIDC handler | met | | 14.01.2027 (recheck) |
| V9.1.2 | algorithm allow-list, never `none` | DC | review: `ValidAlgorithms` = RS256 only, `RequireSignedTokens` (`OctoMeshTokens.cs`); test `unsigned` refused. Planned: test with an HS256 token signed with the public key (key confusion) | met | | 23.12.2026 (WP-38) |
| V9.1.3 | keys only from trusted, configured sources | DC | review: keys only from the discovery document of the configured issuer (HTTPS enforced at start, `OctoMeshTokenOptionsTests`); test: a key of another `kid` is refused (`foreign-key-other-kid`) | met | | 14.01.2027 (recheck) |
| V9.2.1 | `nbf` and `exp` checked | DC | tests: expired token 401 (`DataCacheTokenTests`); `RequireExpirationTime`, `ValidateLifetime`, 1 min skew | met | | 14.01.2027 (recheck) |

### V10 OAuth and OIDC

Level 1 asks only for authorization-server controls. The authorization server is OctoMesh Identity (run by the platform); what we control is the configuration of our clients in the Studio.

| ID | Requirement (short) | Applies to | How checked | Status | Who | When |
|---|---|---|---|---|---|---|
| V10.4.1 | redirect URIs pre-registered, exact match | our client `eg-ttm-dashboard` | OctoMesh Identity compares redirect URIs character by character (course page 13; [operations.md](operations.md#switch-on-the-login)); our part: register only `https://eg-ttm-dashboard.machasing.com/signin-oidc`, not the documented `http://localhost` URI (T48); manual check in the Studio | partly | | 08.01.2027 (WP-18) |
| V10.4.2 | authorization code usable only once | — | N/A for us: authorization server control of OctoMesh Identity (transfer); our side: PKCE and client secret make a stolen code useless | N/A | | — |
| V10.4.3 | authorization code short-lived (≤ 10 min) | — | N/A for us: authorization server control of OctoMesh Identity (transfer) | N/A | | — |
| V10.4.4 | each client gets only the grants it needs | our clients | manual: a second person checks in the Studio that `eg-ttm-ait` has only `client_credentials` and `eg-ttm-dashboard` only `authorization_code` (T47) | open (clients not created) | | 18.12.2026 (WP-38), 08.01.2027 (WP-18) |
| V10.4.5 | refresh token replay prevented for public clients | — | N/A: both clients are confidential, offline access is off (no refresh tokens) | N/A | | — |

### V11 Cryptography

| ID | Requirement (short) | Applies to | How checked | Status | Who | When |
|---|---|---|---|---|---|---|
| V11.3.1 | no ECB, no weak padding | DB, DC | review: no encryption code of our own; Data Protection (framework default) uses AES-256-CBC with HMAC-SHA256; RS256 on OctoMesh tokens is a signature chosen by OctoMesh, not encryption | met | | 14.01.2027 (recheck) |
| V11.3.2 | only approved ciphers and modes (e.g. AES-GCM) | DB | review: Data Protection default AES-256-CBC + HMAC-SHA256 (authenticated, but not GCM). To decide: switch to AES-256-GCM with `UseCryptographicAlgorithms` | partly | | 14.01.2027 (WP-35) |
| V11.4.1 | only approved hash functions, no MD5 | DC, TR | review: SHA-256 for the constant-time key comparison (`DataCacheApiEndpoints`, `TraderHost`); no MD5 or SHA-1 in `src/` or `tools/` | met | | 14.01.2027 (recheck) |

### V12 Secure Communication

| ID | Requirement (short) | Applies to | How checked | Status | Who | When |
|---|---|---|---|---|---|---|
| V12.1.1 | only TLS 1.2 and 1.3 | Ingress (infra), outgoing calls | TLS ends at the infra's Ingress (transfer); manual: `openssl s_client` with `-tls1_1` must fail, `-tls1_2` and `-tls1_3` succeed on both hosts; outgoing calls use the OS defaults (no `SslProtocols` set in `src/`) | open | | 08.01.2027 (after WP-18, WP-39) |
| V12.2.1 | TLS for every external connection, no fallback | DB, DC, TR | tests and review: trading platform HTTPS only (`Enabled_client_needs_an_https_url_and_an_api_key`); token issuer HTTPS only (`OctoMeshTokenOptionsTests`); OIDC authority HTTPS only (`DashboardAuthenticationOptions`); Ingress with `force-ssl-redirect`. Gaps: OctoMesh URLs are HTTPS by default but not enforced (WP-35); AIT forecast client not built (WP-33) | partly | | 14.01.2027 (WP-35, WP-33) |
| V12.2.2 | publicly trusted certificates on external services | Ingress | the wildcard certificate `*.machasing.com` comes from the infra (transfer); manual: the browser shows a public CA; certificate validation is never switched off in our clients (no validation callback in `src/`) | met | | 08.01.2027 (after WP-18) |

### V13 Configuration

| ID | Requirement (short) | Applies to | How checked | Status | Who | When |
|---|---|---|---|---|---|---|
| V13.4.1 | no `.git` or other source control metadata deployed | CI (images of DC, DB, TR, SIM) | review: `.dockerignore` excludes `.git/` (and `Infos/`, `.claude/`); planned: the smoke test lists the image filesystem (`docker export`) and fails on `.git` | met | | 14.01.2027 (WP-35) |

### V14 Data Protection

| ID | Requirement (short) | Applies to | How checked | Status | Who | When |
|---|---|---|---|---|---|---|
| V14.2.1 | no sensitive data in URLs or query strings | DB, DC, TR | review: keys in `X-Api-Key`/`X-API-Key`, tokens in `Authorization`; query strings carry only days, ranges and IDs; the OIDC code in the callback is part of the protocol (one use, PKCE) | met | | 14.01.2027 (recheck) |
| V14.3.1 | client storage cleared after logout | DB | review: no browser storage used (no `localStorage`, `ProtectedBrowserStorage` or JS interop); after logout every page asks for a login. Planned: `Clear-Site-Data` on `/logout` | partly | | 14.01.2027 (WP-35) |

### V15 Secure Coding and Architecture

| ID | Requirement (short) | Applies to | How checked | Status | Who | When |
|---|---|---|---|---|---|---|
| V15.1.1 | time frames for fixing vulnerable or outdated components documented | DB, DC, TR, SIM, CI | not documented yet: define them in the SbD plan (e.g. by severity of the NuGet audit finding) | open | | 08.01.2027 (WP-34) |
| V15.2.1 | components kept within those time frames | DB, DC, TR, SIM, CI | CI: NuGet audit findings are build errors on every push with a fresh restore (decision #40); base images from `mcr.microsoft.com` with the floating `11.0` tag; no automated update pull requests. Check against V15.1.1 once defined | partly | | 14.01.2027 (WP-35) |
| V15.3.1 | only the required fields returned | DC, TR | review: typed DTOs per endpoint (`EgTtm.DataCache.Contracts`, `EgTtm.Trader.Contracts`); the trader and AIT get no per-meter fields (tests as in V8.2.2); `/api/v1/status` (client ID, URLs) only for `dashboard`; the AIT route's fields are agreed in WP-10 | partly | | 08.01.2027 (WP-10) |
