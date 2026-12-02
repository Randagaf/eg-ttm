# Security: data flow, threat model, review

Status (02.12.2026): DFD and STRIDE threat model for the **target design** (three services, [architecture.md](architecture.md#target-design-three-services)); task from the lab of 27.11.2026 ([lab-platform.md](lab-platform.md#tasks-from-the-lab-of-27112026-until-the-next-lab)). Rules from the infra team that apply to every group (login, least privilege, accounting): [lab-platform.md](lab-platform.md#infra-services-and-aaa-rules-service-catalogue-26112026). Requirements and their status: [requirements.md](requirements.md#5-security). Update this page when an element, a flow or a control changes.

## Data classification

| Class | Data | Where it may go |
|---|---|---|
| **Personal** | 15-minute values per metering point, master data of members (names, addresses as display names), billing per member | OctoMesh, data cache, dashboard (after login). Never to the trader, AIT or the trading platforms |
| **Community aggregate** | community totals per day or 15-minute slot, forecast, position, trades | data cache, trader, dashboard, AIT, trading platform (only what the contract asks for) |
| **Secret** | OctoMesh client secret, trading API key, internal API keys, OIDC client secret, ghcr pull token, kubeconfig | Kubernetes Secrets in our namespace, user-secrets locally; never in Git, images, logs, screenshots or chats |
| **Operational** | logs, metrics, request IDs | stdout, `/metrics`, dash0 |

## Data flow diagram

Elements: **E** external entity, **P** process, **DS** data store, **F** data flow. Dashed boxes are trust boundaries (TB). From the team's hand sketch `Infos/dfd_scetch.png`, extended with the flows of the target design (user login, trader → dashboard, secrets).

```mermaid
flowchart LR
    E1(["E1 User<br/>(member / operator, browser)"])
    E5(["E5 Team member<br/>with kubeconfig"])
    subgraph TB1["TB1 Internet / public Ingress"]
        ING["Ingress<br/>(only with login)"]
    end
    subgraph TB2["TB2 OctoMesh lab platform"]
        E2["E2 OctoMesh<br/>tenant eg-ttm<br/>(GraphQL, adapter)"]
        E6["E6 OctoMesh Identity<br/>(OIDC, tokens)"]
    end
    subgraph TB3["TB3 Cluster cloud-lab (no NetworkPolicy between namespaces)"]
        subgraph TB4["TB4 Namespace grp-eg-ttm"]
            P1["P1 Data cache"]
            DS1[("DS1 Cache DB<br/>PVC")]
            P2["P2 Dashboard"]
            P3["P3 Trader"]
            DS2[("DS2 Trader DB<br/>PVC")]
            DS3[("DS3 Kubernetes<br/>Secrets")]
        end
        OTHER["Other namespaces<br/>(other teams)"]
    end
    subgraph TB5["TB5 Other organisations"]
        E3["E3 Trading platforms<br/>(IMC)"]
        E4["E4 Forecasting<br/>(AIT)"]
    end

    E1 -->|"F1 HTTPS request, OIDC login"| ING
    ING -->|"F1"| P2
    P2 -->|"F2 pages incl. per-meter values"| E1
    P2 -.->|"F3 OIDC code flow"| E6
    E2 -->|"F4 master data, 15-min readings<br/>GraphQL, client_credentials"| P1
    P1 -->|"F5 own meters / readings (lab 4b)"| E2
    P1 <-->|"F6"| DS1
    P1 -->|"F7 community data + per-meter values<br/>(key: dashboard)"| P2
    P1 -->|"F8 community totals only<br/>(key: trader)"| P3
    P3 <-->|"F9"| DS2
    P3 -->|"F10 position, X-API-Key"| E3
    E3 -->|"F11 market, allocations, trades"| P3
    P3 -->|"F12 aggregated history"| E4
    E4 -->|"F13 forecast"| P3
    E4 -->|"F14 daily totals request (M2)"| P1
    P3 -->|"F15 position, trade result<br/>(key: dashboard)"| P2
    DS3 -->|"F16 env vars at pod start"| P1
    DS3 -->|"F16"| P2
    DS3 -->|"F16"| P3
    E5 -->|"F17 kubectl / k9s, port-forward"| TB4
    OTHER -.->|"F18 unwanted: direct calls<br/>to our services"| P1
```

| ID | Element | Notes |
|---|---|---|
| E1 | user | members and operators; today only team members via `kubectl port-forward`, later via Ingress + OIDC |
| E2 | OctoMesh tenant `eg-ttm` | source of master data and readings; target of own meters (adapter) |
| E3 | trading platforms (IMC) | contract draft 0.3.1, API key per platform |
| E4 | AIT forecasting | contract not agreed yet |
| E5 | team member with kubeconfig | personal kubeconfig, rights in our namespace only; can read Secrets |
| E6 | OctoMesh Identity | issues service tokens (`client_credentials`) and user logins (OIDC) |
| P1 | data cache | only OctoMesh reader; holds the OctoMesh client secret |
| P2 | dashboard | the only service with users; holds the OIDC client secret |
| P3 | trader | the only service that talks to IMC; holds the trading API key; sees aggregates only |
| DS1 | cache DB | SQLite on PVC: frozen days incl. per-meter values (personal) |
| DS2 | trader DB | SQLite on PVC: positions, idempotency keys, forecasts, trades (aggregates) |
| DS3 | Kubernetes Secrets | readable by everyone with namespace rights |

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
| T10 | F4 | S | fake OctoMesh endpoint answers our data cache | M | mitigate | HTTPS to `*.machasing.com` with certificate validation; endpoints from configuration, not from data |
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
| T23 | F12 / F13 | I | AIT receives more than the agreed aggregates | M | mitigate | trader sends only community totals; contract with AIT lists the fields |
| T24 | F13 | D / T | forecast missing, late or implausible | M | mitigate | defined fallback "simulated forecast" marked as such (decision #29) or error status; plausibility limits before submitting |
| T25 | F14 | S / E | someone other than AIT calls the daily totals API, or AIT asks for another community | H | mitigate (planned, M2) | OctoMesh token with tenant and role checked; only community totals; rejected requests logged (mandatory test) |
| T26 | DS3 / E5 | I | everyone with namespace rights can read every Secret (`x` in k9s) | M | accept / transfer | only team members get kubeconfigs (infra); one Secret per service so a pod sees only its own (built: `eg-ttm-data-cache` holds the OctoMesh secret and the callers' keys, `eg-ttm-dashboard` only its keys for data cache and trader, `eg-ttm-trader` its keys and later the trading API key); no screenshots of `:secrets`; rotate when a key leaks |
| T27 | E5 | R | no audit log of the Kubernetes API (who changed what) | L | transfer | API server belongs to FH IT; we document deployments in Git (manifests) and commit history |
| T28 | P1–P3 | E | container breakout / privilege escalation | M | mitigate | non-root UID, read-only root filesystem, no capabilities, `allowPrivilegeEscalation: false`, seccomp `RuntimeDefault`, no service account token |
| T29 | P1–P3 | D | a service uses too many resources (quota of the namespace) | L | mitigate | `requests`/`limits` on every pod; one replica each; quota checked in operations |
| T30 | P3 / simulator | S / T | someone uses the simulator's dev accounts (fake keys in the repo) to place or settle positions | L | mitigate | the simulator runs only as the trader's sidecar on `127.0.0.1` (no Service, no Ingress), in kind by default and in cloud-lab only on purpose; it holds no real data and loses its state with the pod; the real trading API key is never used with it (decision #35) |
| T30 | images (`ghcr.io`) | T | tampered or unknown image deployed | M | mitigate | private repository, pull secret; images built from tagged commits; later CI/CD template (11.12.) |
| T31 | logs (dash0) | I | secrets or personal data in logs | M | mitigate | secrets never logged (tests); logs contain IDs and totals, not per-meter values |
| T32 | E6 | D | OctoMesh Identity down: no login, no service tokens | M | accept | infra rule; cached data stays visible to logged-in sessions; documented in operations |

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
| AC-02 | central IdP, short-lived tokens | OctoMesh Identity for users (OIDC, prepared) and services (`client_credentials`) |
| AC-03 | RBAC/ABAC, least privilege | per-endpoint caller lists on internal APIs; OctoMesh roles via the lab group only |
| AC-04 | central authorisation at gateway | not available in the lab (no mesh); authorisation in each service, tested |
| AC-05 | secret manager, rotation, no secrets in code/logs | Kubernetes Secrets, user-secrets locally; no secrets in code or logs (tested); rotation by hand |
| AC-06 | regulatory controls (privacy) | 15-minute load profiles are personal data (GDPR): minimisation towards AIT/IMC, login, no per-meter export |
| AC-07 | least privilege in CI/CD and tools | ghcr pull token read-only; CI/CD template (11.12.) with a ServiceAccount per group |
| MT-01 | structured logs with correlation IDs | JSON logs on stdout, `X-Request-Id` through all internal and trading calls |
| MT-02 | metrics, SLOs, alerts | `/metrics`, OTLP to dash0 (from 11.12.), alerts by infra (15.01.) |
| MT-03 | security and negative tests from the threat model | tests for T6/T7 (401/403), secrets not logged, trade contract errors |
| MT-04 | SbD controls verifiable in tests | caller checks, idempotency, contract validation against the OpenAPI file |
| MT-05 | API specs and runbooks published | [data-contract.md](data-contract.md), [operations.md](operations.md), decisions log |
| MT-06 | incident response plan | open: runbook with roles and leaked-key procedure (roadmap, infra drills 29.01.) |
| MT-07 | audit log retention ≥ 12 months | open: dash0 retention unknown; the trader DB keeps the trade history |
