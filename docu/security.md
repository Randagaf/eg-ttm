# Security: data flow, threat model, review

Status (03.12.2026): DFD (in three levels) and STRIDE threat model for the **target design** (three services, [architecture.md](architecture.md#target-design-three-services)); task from the lab of 27.11.2026 ([lab-platform.md](lab-platform.md#tasks-from-the-lab-of-27112026-until-the-next-lab)). Rules from the infra team that apply to every group (login, least privilege, accounting): [lab-platform.md](lab-platform.md#infra-services-and-aaa-rules-service-catalogue-26112026). Requirements and their status: [requirements.md](requirements.md#5-security). Update this page when an element, a flow or a control changes.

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
    E4 -.->|"F14 daily totals request (M2)"| P1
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

    E5 -->|"F17 kubectl / k9s<br/>(personal kubeconfig)"| E7
    E7 -->|"F17 apply manifests,<br/>create / read Secrets"| DS3
    E7 -->|"F17 port-forward, logs,<br/>POST /api/v1/runs (key: operator)"| TB4
    DS3 -->|"F16 env vars at pod start<br/>(one Secret per service)"| P1
    DS3 -->|"F16"| P2
    DS3 -->|"F16"| P3
    E8 -->|"F20 images (pull secret)"| TB4
    E10 -->|"F22 push images<br/>(GITHUB_TOKEN, master only)"| E8
    E10 -->|"F23 kubectl apply<br/>(CI ServiceAccount, master only)"| E7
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
| P1.5 | AIT interface | planned (M2 catch-up): OctoMesh token of our client `eg-ttm-ait` (no roles), community totals only (T25, decision #41) |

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
| E5 | team member with kubeconfig | personal kubeconfig, rights in our namespace only; can read Secrets |
| E6 | OctoMesh Identity | issues service tokens (`client_credentials`, F19) and user logins (OIDC, F3) |
| E7 | Kubernetes API server | run by FH IT; checks kubeconfigs, tunnels port-forward |
| E8 | image registry `ghcr.io` | private packages; read-only token (`read:packages`) as pull secret |
| E9 | dash0 | external provider (infra guide 07.12.): logs from stdout/stderr, pod metrics, traces from the injected agent; one dataset per group, personal read-only accounts, retention 30 days, until 28.02.2027; DEBUG/TRACE logs and health-check traces are dropped |
| E10 | GitHub Actions (`.github/workflows/ci.yml`) | tests every push without secrets; on `master` pushes the images (F22) and deploys them with the group's CI ServiceAccount (F23), whose kubeconfig is a secret of the environment `cloud-lab` (only `master` can read it) |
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
| T9 | F7, F8, F15 | R | a caller denies having made a request | L | mitigate | request log with `X-Request-Id`, caller name, endpoint, status on stdout → dash0 |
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
| T25 | F14 | S / E | someone other than AIT calls the daily totals API, or AIT asks for another community | H | mitigate (token check built 11.12., `DataCacheTokenTests`; client, route and Ingress open) | OctoMesh token of our client `eg-ttm-ait` checked in the data cache (issuer, signature, lifetime, tenant `eg-ttm`, client ID); the client has **no roles**, so its token reads nothing in OctoMesh directly; only community totals; rejected requests logged (mandatory test); an Ingress only for the AIT routes (decision #41, roadmap WP-38, WP-39) |
| T26 | DS3 / E5 | I | everyone with namespace rights can read every Secret (`x` in k9s) | M | accept / transfer | only team members get kubeconfigs (infra); one Secret per service so a pod sees only its own (built: `eg-ttm-data-cache` holds the OctoMesh secret and the callers' keys, `eg-ttm-dashboard` only its keys for data cache and trader, `eg-ttm-trader` its keys and later the trading API key); no screenshots of `:secrets`; rotate when a key leaks |
| T27 | E5 | R | no audit log of the Kubernetes API (who changed what) | L | transfer | API server belongs to FH IT; we document deployments in Git (manifests) and commit history |
| T28 | P1–P3 | E | container breakout / privilege escalation | M | mitigate | non-root UID, read-only root filesystem, no capabilities, `allowPrivilegeEscalation: false`, seccomp `RuntimeDefault`, no service account token |
| T29 | P1–P3 | D | a service uses too many resources (quota of the namespace) | L | mitigate | `requests`/`limits` on every pod; one replica each; quota checked in operations |
| T30 | P3 / simulator | S / T | someone uses the simulator's dev accounts (fake keys in the repo) to place or settle positions | L | mitigate | the simulator runs only as the trader's sidecar on `127.0.0.1` (no Service, no Ingress), in kind by default and in cloud-lab only on purpose; it holds no real data and loses its state with the pod; the real trading API key is never used with it (decision #35) |
| T30 | F20 / E8 images (`ghcr.io`) | T | tampered or unknown image deployed | M | mitigate | private packages, pull secret; CI builds and pushes only `master` commits that passed tests and smoke test, tagged with the commit hash (never `latest`) and labelled with the commit (decision #39) |
| T31 | F21 / E9 logs (dash0) | I | secrets or personal data in logs, which then sit at an external provider | M | mitigate | secrets never logged (tests); logs contain IDs and totals, not per-meter values; check `kubectl logs` before a rollout (infra rule); a leaked credential is reported to the infra team and rotated |
| T32 | E6 | D | OctoMesh Identity down: no login, no service tokens | M | accept | infra rule; cached data stays visible to logged-in sessions; documented in operations |
| T33 | E10 / F23 | E / I | a workflow changed on a feature branch (or a malicious pull request) reads the cluster credentials and deploys or reads Secrets | H | mitigate | the kubeconfig is an **environment** secret of `cloud-lab`, readable only by `master` runs (deployment branch rule); test jobs get no secret; `GITHUB_TOKEN` read-only except `packages: write` in the publish job; the CI ServiceAccount has rights in `grp-eg-ttm` only (infra); merges to `master` via pull request |
| T35 | E5 / E6 | E / T | our team members hold **UserManagement** in the tenant (since 11.12., for OIDC clients only) and could change users, groups, roles or the platform's clients (`octo-…`, `energy-community-app`, `eg-ttm-api`), or give a client roles it does not need | H | mitigate | course rules (page 13) in [lab-platform.md](lab-platform.md#own-oidc-client-course-page-13-11122026): only clients `eg-ttm-*`, the dashboard client gets no roles and no `octo_api`, unused clients deleted; changes in the Studio by one person and noted in the team; Identity refuses roles we don't hold (`role-not-held`) |
| T34 | E10 | T | a compromised third-party action or base image ends up in the deployed image | M | mitigate / accept | only actions of GitHub (`actions/*`) and Microsoft (`azure/setup-kubectl`), pinned to major versions; base images from `mcr.microsoft.com`; pinning to commit SHAs is possible later |

**Mandatory security test** (assignment slide 11, R-SE-1): "access to another community's data is rejected and logged" is covered by T3 (login only for our tenant), T6/T7 (internal APIs: unknown caller 401, wrong caller 403, both logged), T13 (OctoMesh tenant isolation) and T25 (AIT interface). Test protocol: automated tests per internal endpoint plus the access matrix test for M3.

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
| AC-07 | least privilege in CI/CD and tools | registry pull token read-only (`read:packages` only); CI/CD template (11.12.) with a ServiceAccount per group |
| MT-01 | structured logs with correlation IDs | JSON logs on stdout, `X-Request-Id` through all internal and trading calls |
| MT-02 | metrics, SLOs, alerts | `/metrics`; dash0 (pod metrics, traces, dashboard "Gruppen-Übersicht"), alerts by infra (15.01.) |
| MT-03 | security and negative tests from the threat model | tests for T6/T7 (401/403), secrets not logged, trade contract errors |
| MT-04 | SbD controls verifiable in tests | caller checks, idempotency, contract validation against the OpenAPI file |
| MT-05 | API specs and runbooks published | [data-contract.md](data-contract.md), [operations.md](operations.md), decisions log |
| MT-06 | incident response plan | open: runbook with roles and leaked-key procedure (roadmap, infra drills 29.01.) |
| MT-07 | audit log retention ≥ 12 months | open: dash0 keeps logs 30 days (and ends 28.02.2027), so it is no audit store; the trader DB keeps the trade history |
