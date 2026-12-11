# Roadmap (preliminary)

Planning of the next steps as of 02.12.2026 (updated 11.12.2026 with the new course material), task 4 from the lab of 27.11. Derived from the open rows in [requirements.md](requirements.md) and the course timeline ([lab-platform.md](lab-platform.md#course-timeline-from-the-course-repo--proposed)). Target design: [architecture.md](architecture.md#target-design-three-services). The team fills in the column "Who"; update status and dates after every lab.

## Where we stand (11.12.2026)

| Done | Open from earlier milestones |
|---|---|
| offline dashboard (overview, day profile, metering points, quality, status), container, kind rehearsal | **M1** role concept in the tenant with the security board (R-SE-7) |
| trading client for contract draft 0.3.1 (tested against a fake) | **M2** role-protected daily-totals interface for AIT incl. client and contract (R-FC-1, T25) |
| application design (three services), DFD + STRIDE threat model, requirements matrix | |
| cloud-lab overlay (port-forward), OIDC login prepared | |
| data cache as its own service (WP-16); all three services deployable together, trader with the simulator as sidecar in kind (WP-17) | **M3** (~11.12.): position from the AIT forecast to a test market (WP-13), member billing (WP-12), access matrix test (WP-14) |
| CI on GitHub Actions, images to `ghcr.io` (WP-32; the deploy waits for the CI ServiceAccount) | |
| new on 11.12.: AIT forecast contract v1.0 (client: WP-33), own OIDC client allowed (login: WP-18), dash0 ready (WP-24) | **15.01.**: AIT integration, market connection, SbD planning and measures, STRIDE per module, ASVS Level 1 check plan (WP-33, WP-10, WP-27, WP-13, WP-34–37) |

## Work packages

Status: **next** (until the next lab), **planned**, **blocked** (dependency missing), **done**.

### Until the next lab (~04.12.) and M3 (~11.12.)

| ID | Work package | Requirements | Depends on | Acceptance | Status | Who |
|---|---|---|---|---|---|---|
| WP-01 | Deploy the dashboard to cloud-lab (port-forward) | R-TE-3, LAB 1 | personal kubeconfig, ghcr.io token (GitHub account) | pod Ready in `grp-eg-ttm`, `/readyz` 200, pages load via port-forward; status in lab-platform.md | next | |
| WP-02 | OpenAPI contract validation in tests (`OpenApiContract`) | R-TP-3 | — | every request of our client and every fake answer is validated against `Infos/HandelsplatformAPI.yaml` | done | |
| WP-03 | Fix client and fake deviations from the contract (`intervalStart` with `Z`, decimals check, request ID echo, only documented status codes, consistent states) | R-TP-4, R-TP-10 | WP-02 | contract validation green | done | |
| WP-04 | Stateful trading platform simulator implementing the whole contract (incl. ADMIN, login, settlement rule of group 1) | R-TP-15, LAB 3 | WP-02 | every endpoint × documented status code tested; golden tests with the contract examples (20.11.: margin 4.80 EUR; oversupply 75/45 kWh); our client runs a full market day against it | done | |
| WP-05 | Trading client as library `src/EgTtm.TradingPlatform` | — | — | builds, tests moved, web app unchanged | done | |
| WP-06 | Data cache API `/api/v1` with per-caller keys inside today's web app | R-SB-2, R-SE-1 | — | aggregates for `trader`, per-meter only for `dashboard`; 401/403 logged (tests) | done | |
| WP-07 | Trader service: simulated forecast, `PositionPlanner`, store, scheduler, `POST /api/v1/runs` | R-PO-1…4, R-TP-6, R-TP-9, R-FC-3 | WP-04, WP-05, WP-06 | the mandatory scenarios surplus, deficit, zero, correction before/after close, rejection, analytics outage pass against the simulator | done | |
| WP-08 | Dashboard page "Trading" (forecast, position, status, allocation, price, errors) | R-DB-3, R-TP-14 | WP-07 | page test + screenshot; shows a full simulated market day | done | |
| WP-09 | Lab 4b: own meters via the adapter (e.g. battery as two meters), valid and invalid reference readings | R-MP-3, R-RD-1, R-RD-7, scenarios "new / unknown metering point", "duplicate" | adapter access (lab 4b) | own meter visible in the D+1 allocation; invalid readings rejected with a traceable error (tests) | planned | |
| WP-10 | M2 catch-up: daily-totals interface for AIT (contract, OctoMesh token check, client for AIT) | R-FC-1, R-SB-2, T25 | AIT contact, WP-06 | contract in data-contract.md; foreign tenant/role rejected and logged | blocked (format of the daily totals: the AIT forecast contract v1.0 covers only the forecast direction) | |
| WP-11 | M1 catch-up: role concept (persons, services, clients) with the security board | R-SE-7, R-IN-2 | security board | documented in security.md | planned | |
| WP-12 | M3: basic member billing from `G.03` / `G.01T − P.01T` (L1/L2 only) in the data cache | C08 M3, decision #30 | WP-06 | billing per member and day on real data, quality rule tested | planned | |
| WP-13 | M3: position from the AIT forecast to a **test market** of a real platform | R-PO-6 | WP-33, platform host + API key, WP-07 | one position per day in the test market, result in the dashboard | blocked (AIT host + key, IMC host) | |
| WP-33 | AIT forecast client per contract v1.0 (`Infos/openapi-v1.0.yaml`): `POST /v1/forecasts` with a stored `requestId`, poll `GET /v1/forecasts/{requestId}`, Bearer key from the trader's Secret, problem types mapped to statuses, simulated forecast as fallback; store `modelVersion`, `dataUntil`, `quality`, `uncertainty`; team decision on `netKwh` vs. `G.01` production − consumption ([data-contract.md](data-contract.md#open-questions-about-the-ait-interface)); contract tests against the YAML like `OpenApiContract` | R-FC-1, R-FC-2, R-FC-3, R-PO-1 | WP-07; for live use: AIT host + API key | tests against a fake AIT for `DONE`, `FAILED`, `PENDING` at the deadline, 401/403/404/409/422 and outage; dashboard shows source `AIT` with model version | next (contract available, can be built against a fake); **due 15.01.**, task 1 "AIT integration" | |
| WP-14 | M3: access matrix test (a foreign token is rejected) | R-SE-1 | WP-06, WP-10 | test protocol for every interface | planned | |
| WP-31 | Consistency check of the D+1 allocation per day: Σ `G.03` = Σ (`G.01T` − `P.01T`) (tolerance for rounding down to 0.001 kWh per quarter hour and anchor), shown on `/quality` with day, register and anchor, plus a text to report it to the course staff | R-RD-8 | — | Core tests with consistent, inconsistent and rounded data; page test | done | |
| WP-15 | Rerun the live tests after the platform upgrade (~11.12.) | — | upgrade window | `EG_LIVE_TESTS=1` green | planned | |
| WP-32 | CI/CD on GitHub Actions: tests and smoke test on every push, images to `ghcr.io` and deploy to cloud-lab on every `master` | R-TE-7, R-IN-12 | CI ServiceAccount kubeconfig from the infra team (secret `CLOUD_LAB_KUBECONFIG`), cluster API reachable from the runner | push to `master` → three pods with the new tag Ready in `grp-eg-ttm` ([operations.md](operations.md#continuous-deployment-to-cloud-lab)) | CI done (11.12.); deploy blocked (ServiceAccount) | |

### Until 15.01.2027 (tasks of 11.12.)

The six tasks due on 15.01. ([lab-platform.md](lab-platform.md#tasks-until-15012027-received-11122026)): (1) AIT integration = WP-33 + WP-10; (2) market connection = WP-27 + WP-13; (3)–(6) are the new packages below.

| ID | Work package | Requirements | Depends on | Acceptance | Status | Who |
|---|---|---|---|---|---|---|
| WP-34 | **SbD project planning** (task 3): which measures are built by when and by whom: the "mitigate" controls of the STRIDE table that are still planned (T3, T15, T21, T25, T35), the open OWASP checklist items (AS-01 NetworkPolicy, MT-06 incident response, MT-07 audit retention), the role concept (WP-11) and the ASVS findings (WP-37) | R-SE-9 | WP-36, WP-37, WP-11 | plan in [security.md](security.md): every measure with owner, date and a work package or the reason it is accepted | next | |
| WP-35 | **Integrate the SbD measures** (task 4) from WP-34, e.g. tenant claim and roles after login (T3), result validation (T21), authentication of the AIT interface (T25), NetworkPolicy once the infra allows it (AS-01), backup of the trader DB (T15, WP-28) | R-SE-10 | WP-34 | each measure built with a test or a documented check; status in security.md | planned | |
| WP-36 | **Threat model: STRIDE overview per module** (task 5): data cache, dashboard, trader, trading client, simulator, CI/CD and the new AIT client, from the table T1–T35 (new flows of the AIT client and the OIDC login added), each with its derived measures | R-SE-11, R-SE-4 | WP-33 for the AIT flows | overview table in security.md; every threat with decision and measure, linked to WP-34 | next | |
| WP-37 | **Plan of the ASVS Level 1 checks** (task 6): every OWASP ASVS Level 1 requirement, applicable or not per service (with reason), how it is checked (automated test, manual check, review), who and when | R-SE-12 | ASVS version agreed with the course staff | check plan in security.md, complete for every Level 1 requirement | next | |

### Until M4 (~22.01.)

| ID | Work package | Requirements | Depends on | Acceptance | Status | Who |
|---|---|---|---|---|---|---|
| WP-16 | Data cache as its own service; dashboard reads only through the API | decision #24 | WP-06 | dashboard has no OctoMesh secret anymore | done (02.12., decision #34) | |
| WP-17 | Kubernetes manifests for three services (limits, probes, PVCs, one Secret per service) | R-TE-3, R-IN-4 | WP-07, WP-16 | all three Ready in cloud-lab within the quota | partial: manifests done and rehearsed in kind (02.12., decision #35); deploy to cloud-lab by the team (WP-01) | |
| WP-18 | Switch on the OIDC login + Ingress: create our OIDC client `eg-ttm-dashboard` in the Studio (course page 13), Secret, component `login` | R-IN-1, R-IN-6, R-IN-13 | UserManagement in our tenant (since 11.12.), WP-01 | checks in operations.md "Switch on the login" | next (unblocked 11.12.) | |
| WP-19 | Service-to-service tokens from OctoMesh Identity instead of API keys | R-IN-2, decision #25 | per-service clients: since 11.12. we could create them ourselves, but page 13 says service calls use `eg-ttm-api` and releases UserManagement for web-app clients; ask the course staff first | internal APIs accept only tokens of our tenant and role | blocked (clarify with the course staff) | |
| WP-20 | Market trades in member billing (revenue to producers, cost to consumers; rule documented) | C08 M4 | WP-12, WP-13 | billing with market values | planned | |
| WP-21 | Deviation analysis position vs. actuals; corrected actuals versioned | R-PO-5, R-RD-5 | WP-07 | page or report per delivery day | planned | |
| WP-22 | Edge cases: day without production, late values, `L3` data | C08 M4 | WP-12 | tests per case | planned | |
| WP-23 | Metering point management in the dashboard (create, change, deactivate, history) | R-MP-1, R-MP-2, R-DB-4 | WP-09 | functions with role check; history visible | planned | |
| WP-24 | dash0: accept the invitations, check logs, metrics and traces of all three services in dataset `grp-eg-ttm` (service names, no duplicate traces from agent + our own OTLP export, agent works with the read-only chiseled image, no secrets in logs); own dashboards, alerts (infra 15.01.) | R-IN-9, MT-02 | dash0 ready (guide 07.12.), WP-01 (pods in cloud-lab) | logs and metrics of all services in dash0, each request once ([operations.md](operations.md#dash0-cloud-lab)) | planned | |
| WP-25 | Load test 200 calls / 60 s, p95 ≤ 2 s | R-IN-10 | WP-17 | protocol | planned | |
| WP-26 | Security audit of another community (assignment from the course staff) | C08 M4 | assignment | audit report | planned | |
| WP-27 | Switch to trade contract v1.0 when published; add the example datasets as fixtures (**due 15.01.**, task 2 "market connection") | R-TP-3 | IMC groups | contract tests green on v1.0 | blocked | |

### Until M5 (~29.01.)

| ID | Work package | Requirements | Depends on | Acceptance | Status | Who |
|---|---|---|---|---|---|---|
| WP-28 | Backup and restore of the trader DB, failure drill, runbook (incl. leaked-key procedure) | R-IN-8, MT-06 | infra drills (29.01.) | restore proven | planned | |
| WP-29 | End-to-end demo: metering points → readings → position → forecast → offer/demand → result in the dashboard → errors traceable | PDF 15 | all above | demo script and rehearsal | planned | |
| WP-30 | Final documentation: architecture, operations, data model and example data | R-TE-8 | — | docs reviewed | planned | |

## Dependencies we need from others

| What | From | Needed for | Asked |
|---|---|---|---|
| personal kubeconfig, namespace name confirmed | infra team | WP-01 | |
| CI ServiceAccount for `grp-eg-ttm` (kubeconfig or token) and how GitHub runners reach the cluster API | infra team | WP-32 | |
| OIDC client for the dashboard: no longer needed from others, we create it ourselves since 11.12. (course page 13); each of us logs out of the Studio and in again once | — | WP-18 | |
| may we create our own `client_credentials` clients per service (one identity per service)? | course staff | WP-19 | |
| per-service OctoMesh clients | infra team / course staff | WP-19 | |
| forecast API: contract received (v1.0 of 27.11.2026 `Infos/openapi-v1.0.yaml`); still needed: which of the three AIT services, its host, our API key (bound to `eg-ttm`), how AIT gets our history and master data (daily-totals format) | AIT | WP-10, WP-13, WP-33 | |
| platform host, API key, test market, contract v1.0, example datasets `beispiele_v0.3/` | IMC groups | WP-13, WP-27 | |
| answers to the open contract questions | IMC groups | WP-04, WP-07 ([data-contract.md](data-contract.md#open-questions-about-the-trade-contract)) | |
