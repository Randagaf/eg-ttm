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
| CI on GitHub Actions, images to `ghcr.io`; deploy by hand with `scripts/deploy-cloud-lab.*` from the FH VPN (WP-32, decision #47: no CI deploy) | |
| new on 11.12.: AIT forecast contract v1.0 (client: WP-33), own OIDC client allowed (login: WP-18), dash0 ready (WP-24) | **15.01.**: AIT integration, market connection, SbD planning and measures, STRIDE per module, ASVS Level 1 check plan (WP-33, WP-10, WP-27, WP-13, WP-34–37) |

## Order of work until 15.01.2027

Agreed 11.12.2026 (decision #41). **Top priority: the OIDC client for AIT** (`eg-ttm-ait`, WP-38). Without it AIT cannot read our data: the course asks for it since M2 (page 08: "Tagessummen/Tagesprofil for AIT, role-protected, with a client for AIT"), AIT gets data only through the communities' interfaces since M2 (page 09), and until then the AIT service answers our forecast requests with `404` "no master data received" (contract v1.0). The other tasks are ordered so that work waiting for others (AIT format, IMC contract) runs alongside work we can finish ourselves.

### Main track: AIT reads our daily totals

| Step | When | What | WP | Done when |
|---|---|---|---|---|
| 1 | 14.–16.12. | **Create the OIDC client `eg-ttm-ait`** in the Studio (Access › Clients; log out and in once first): grant type `client_credentials`, secret required, **no roles**, no `offline_access`, no auto-provision in child tenants. Fetch one token with it and note which claims it carries (`client_id`, tenant, `aud`, `scope`, lifetime), without logging or pasting the token. The client secret goes only into the password store of the person who created it, until the handover (step 7) | WP-38 | client exists; claims documented in [operations.md](operations.md); the course staff confirmed that a `client_credentials` client for AIT is fine under page 13 (page 08 asks for one, page 13 releases UserManagement "for clients") |
| 2 | same Studio session | also create the dashboard client `eg-ttm-dashboard` (`authorization_code`, values in [operations.md](operations.md#switch-on-the-login)), so the tenant is changed once and by one person (T35) | WP-18 | client exists; switching on the login follows in step 8 |
| 3 | from 14.12. | **Agree the daily-totals format with AIT** before building the endpoint: registers AIT needs, daily totals vs. 96-slot profile, period and its limit, time zone, missing and late values (data quality), error cases; tell them how they call us (host from step 6, `Authorization: Bearer` with a token of `eg-ttm-ait`, `acr_values=tenant:eg-ttm`) and agree how the client secret reaches them (in person in the lab, never by chat, ticket or repo, page 13) | WP-10 | format agreed in writing; contract in [data-contract.md](data-contract.md#2-analytics-interface-eg--ait) (questions and our proposals: [data-contract.md](data-contract.md#questions-to-agree-with-ait-on-the-daily-totals-roadmap-step-3)) |
| 4 | 14.–23.12. | **Token check in the data cache** (independent of the format, starts right away): OctoMesh tokens as a second way in next to `X-Api-Key`: issuer `https://connect.machasing.com/`, signature with the keys from discovery, lifetime, tenant `eg-ttm`, client `eg-ttm-ait` (configurable, claim names from step 1); the new caller `ait` is allowed only on the AIT routes, never on per-meter routes; 401/403 logged without the token. Tests with tokens signed by a key of `FakeOctoMesh`: valid, expired, foreign tenant, other client, wrong issuer, unsigned, AIT on a per-meter route | WP-38 | tests green; mandatory test "foreign data is rejected and logged" covered for the AIT interface (R-SE-1, T25) |
| 5 | provisional route 12.12., final after step 3 | **Daily-totals endpoint** in the data cache per the agreed format (a provisional route with the 15-minute values exists, decision #45): community totals only, data quality per day, versioned route; contract tests like `OpenApiContract` if AIT accepts an OpenAPI file | WP-10 | endpoint and contract tested on recorded real data |
| 6 | after step 4 | **Ingress `eg-ttm-ait.machasing.com`** to the data cache with **only** the AIT path prefix (everything else of the data cache stays cluster-internal), `force-ssl-redirect`, as an optional kustomize component like `login`; the infra team confirms that an OctoMesh service token counts as the "login" of the AAA rule (R-IN-1) | WP-39 | from outside: AIT route with a valid token `200`, without token `401`, other paths `404` |
| 7 | after steps 5, 6 and a deploy to cloud-lab (WP-01 or WP-32) | **Handover to AIT**: host, contract, client ID, client secret in person; AIT reads our totals; then `POST /v1/forecasts` for `eg-ttm` is no longer `404` | WP-10, WP-33 | AIT reads our data in the cluster; first real forecast in the trader |

### Parallel tracks

| Track | From | What | WP |
|---|---|---|---|
| Forecast client | 14.12. | AIT forecast client per contract v1.0 against a fake AIT (all statuses, problem types, outage → simulated fallback); live as soon as AIT gives us host and API key (asked in step 3) | WP-33 |
| Security documents | 14.12. | STRIDE overview per module incl. the new flows (AIT → Ingress → data cache, the two OIDC clients), then the ASVS Level 1 check plan; in January the SbD plan from both, then its measures (T25 is built by steps 4–6) | WP-36, WP-37 → WP-34 → WP-35 |
| Deployment | now | deploy with `scripts/deploy-cloud-lab.sh` (or `.ps1`) and a personal kubeconfig from the FH VPN (WP-01, WP-32): steps 6–8 need pods in cloud-lab | WP-01, WP-32 |
| Login | after step 2 and the deploy | 8: switch on the dashboard login + Ingress | WP-18 |
| Market connection | when IMC publishes contract v1.0 and a test market | switch to v1.0 (WP-27), position from the AIT forecast to the test market (WP-13); if nothing arrives by 08.01., document the state and the open questions for 15.01. | WP-27, WP-13 |

### Weeks

| Week | Goal |
|---|---|
| 14.–18.12. | steps 1–3 done (client, claims, questions to AIT and the course staff); step 4, WP-33 and WP-36 done (11.12.) |
| 21.–23.12. | WP-37 draft done (11.12.); WP-34 started; step 5 started if AIT has answered |
| holidays | nothing that depends on others; no change in the Studio |
| 04.–08.01. | steps 5–7; WP-34; login switched on (WP-18); decide on WP-27 / WP-13 (08.01.) |
| 11.–14.01. | WP-35 measures; rerun the live tests (WP-15); docs and requirements matrix checked; demo of the six tasks for the lab on 15.01. |

### Risks

| Risk | Effect | What we do |
|---|---|---|
| AIT answers late on the format | step 5 and the handover slip | steps 1, 4 and 6 don't need the format; ask again in the lab; offer the course example "Tagessummen" ([data-contract.md](data-contract.md#reference-the-course-example-tagessummen-not-a-contract)) as a starting point |
| the token of a client without roles carries no usable client or tenant claim | step 4 cannot tell AIT apart | found out in step 1 already; then ask the course staff for a dedicated role for AIT clients |
| ~~the infra team does not count a service token as login on an Ingress~~ (gone: confirmed 12.12.) | no Ingress for AIT | fall back to the cluster-internal Service `eg-ttm-data-cache.grp-eg-ttm.svc` (needs an allow rule once NetworkPolicies come on 15.01.) |
| no pods in cloud-lab (no kubeconfig, no VPN) | steps 6–8 cannot be shown | WP-01 with the deploy script as soon as a personal kubeconfig works |
| the client secret leaks | foreign callers read our community totals | rotate the secret in the Studio, hand it over again, report to the infra team (runbook WP-28) |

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
| WP-10 | M2 catch-up: daily-totals interface for AIT in the data cache: format agreed with AIT **first**, then the endpoint (community totals only, data quality), contract in data-contract.md | R-FC-1, R-SB-2, T25 | AIT answer on the format, WP-38 | contract agreed and in data-contract.md; AIT reads our totals through the Ingress (WP-39) | provisional route `/ait/v1/community/profile` with the community's 15-minute values built 12.12. (decision #45, `AitProfileTests`); next: agree the format with AIT and adapt the route (steps 3, 5, 7 of the order above) | |
| WP-38 | **OIDC client `eg-ttm-ait` for AIT** (`client_credentials`, no roles) and the token check in the data cache: issuer, signature, lifetime, tenant `eg-ttm`, client `eg-ttm-ait`; caller `ait` only on the AIT routes | R-SE-1, R-IN-2, R-IN-13, T25 | UserManagement (since 11.12.) | client exists without roles; foreign tenant, other client, expired or unsigned token rejected and logged (tests) | token check done (step 4, 11.12., decision #42); **top priority**: create the client (step 1) and confirm the claim names | |
| WP-39 | Ingress `eg-ttm-ait.machasing.com` to the data cache with only the AIT path prefix, as an optional kustomize component | R-IN-1, R-IN-6 | WP-38, pods in cloud-lab (WP-01 / WP-32), infra OK that a service token counts as login | from outside: AIT route with token `200`, without `401`, other paths `404` | component `deploy/cloud-lab/ait` built (11.12.), switched on 12.12. after the infra OK (decision #46), live with the next deploy of `master`; next: the check from outside ([operations.md](operations.md#publish-the-ait-interface)) | |
| WP-11 | M1 catch-up: role concept (persons, services, clients) with the security board | R-SE-7, R-IN-2 | security board | documented in security.md | planned | |
| WP-12 | M3: basic member billing from `G.03` / `G.01T − P.01T` (L1/L2 only) in the data cache | C08 M3, decision #30 | WP-06 | billing per member and day on real data, quality rule tested | planned | |
| WP-13 | M3: position from the AIT forecast to a **test market** of a real platform | R-PO-6 | WP-33, platform host + API key, WP-07 | one position per day in the test market, result in the dashboard | blocked (AIT host + key, IMC host) | |
| WP-33 | AIT forecast client per contract v1.0 (`Infos/openapi-v1.0.yaml`): `POST /v1/forecasts` with a stored `requestId`, poll `GET /v1/forecasts/{requestId}`, Bearer key from the trader's Secret, problem types mapped to statuses, simulated forecast as fallback; store `modelVersion`, `dataUntil`, `quality`, `uncertainty`; team decision on `netKwh` vs. `G.01` production − consumption ([data-contract.md](data-contract.md#open-questions-about-the-ait-interface)); contract tests against the YAML like `OpenApiContract` | R-FC-1, R-FC-2, R-FC-3, R-PO-1 | WP-07; for live use: AIT host + API key | tests against a fake AIT for `DONE`, `FAILED`, `PENDING` at the deadline, 401/403/404/409/422 and outage; dashboard shows source `AIT` with model version | client done against a contract-checked fake (11.12., decision #44: position from `netKwh`); live use needs AIT host + API key (`Trader:Forecast=Ait`); **due 15.01.**, task 1 | |
| WP-14 | M3: access matrix test (a foreign token is rejected) | R-SE-1 | WP-06, WP-10 | test protocol for every interface | planned | |
| WP-31 | Consistency check of the D+1 allocation per day: Σ `G.03` = Σ (`G.01T` − `P.01T`) (tolerance for rounding down to 0.001 kWh per quarter hour and anchor), shown on `/quality` with day, register and anchor, plus a text to report it to the course staff | R-RD-8 | — | Core tests with consistent, inconsistent and rounded data; page test | done | |
| WP-15 | Rerun the live tests after the platform upgrade (~11.12.) | — | upgrade window | `EG_LIVE_TESTS=1` green | planned | |
| WP-32 | CI/CD: tests and smoke test on every push, images to `ghcr.io` on every `master` (GitHub Actions); deploy to cloud-lab by hand with `scripts/deploy-cloud-lab.sh` / `.ps1` (no CI deploy: the API is reachable from the FH VPN only, decision #47) | R-TE-7, R-IN-12 | personal kubeconfig, FH VPN | push to `master`, green CI, deploy script → three pods with the new tag Ready in `grp-eg-ttm` ([operations.md](operations.md#deploy-to-cloud-lab)) | CI and scripts done (12.12.); first deploy with the script open (WP-01) | |

### Until 15.01.2027 (tasks of 11.12.)

The six tasks due on 15.01. ([lab-platform.md](lab-platform.md#tasks-until-15012027-received-11122026)): (1) AIT integration = WP-33 + WP-10; (2) market connection = WP-27 + WP-13; (3)–(6) are the new packages below.

| ID | Work package | Requirements | Depends on | Acceptance | Status | Who |
|---|---|---|---|---|---|---|
| WP-34 | **SbD project planning** (task 3): which measures are built by when and by whom: the planned measures listed in [security.md](security.md#planned-measures-for-the-sbd-plan-wp-34) (threats T3, T9, T10, T15, T21, T25, T35, T36–T49, T51), the open OWASP checklist items (AS-01 NetworkPolicy, MT-06 incident response, MT-07 audit retention), the role concept (WP-11) and the open and partly met ASVS items (WP-37) | R-SE-9 | WP-36, WP-37, WP-11 | plan in [security.md](security.md): every measure with owner, date and a work package or the reason it is accepted | next (inputs WP-36 and WP-37 done 11.12.) | |
| WP-35 | **Integrate the SbD measures** (task 4) from WP-34, e.g. tenant claim and roles after login (T3), result validation (T21), authentication of the AIT interface (T25, token check built 11.12.), NetworkPolicy once the infra allows it (AS-01), backup of the trader DB (T15, WP-28), cookie hardening (`__Host-` prefix, `Secure`) and HSTS (ASVS V3.3.1, V3.4.1), server-side logout and antiforgery check on `/logout` (V7.4.1, V3.5.1), `nosniff` and `Content-Security-Policy` on API answers, HTTPS-only OctoMesh URLs, one access log line per request (T9, T40), actions pinned to commit SHAs (T34), a `.git` check in the smoke test (V13.4.1) | R-SE-10 | WP-34 | each measure built with a test or a documented check; status in security.md | planned | |
| WP-36 | **Threat model: STRIDE overview per module** (task 5): data cache, dashboard, trader, trading client, simulator, CI/CD and the new AIT client, from the table T1–T35 (new flows of the AIT client and the OIDC login added), each with its derived measures | R-SE-11, R-SE-4 | WP-33 for the AIT flows | overview table in security.md; every threat with decision and measure, linked to WP-34 | done (11.12.: overview per module incl. AIT interface, AIT forecast client and OIDC clients, new rows T36–T56; revisit when WP-10 is built) | |
| WP-37 | **Plan of the ASVS Level 1 checks** (task 6): every OWASP ASVS Level 1 requirement, applicable or not per service (with reason), how it is checked (automated test, manual check, review), who and when | R-SE-12 | ASVS version agreed with the course staff | check plan in security.md, complete for every Level 1 requirement | done (11.12.: check plan for all 70 Level 1 requirements of ASVS 5.0.0: 26 met, 18 partly, 7 open, 19 N/A); open: confirm the version with the course staff | |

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
| WP-24 | dash0: accept the invitations, check logs, metrics and traces of all three services in dataset `grp-eg-ttm` (service names, no duplicate traces from agent + our own OTLP export, agent works with the read-only chiseled image, no secrets in logs); own dashboard (`deploy/dash0/eg-ttm-dashboard.json`, import and check its panels), alerts (infra 15.01.) | R-IN-9, MT-02 | dash0 ready (guide 07.12.), WP-01 (pods in cloud-lab) | logs and metrics of all services in dash0, each request once ([operations.md](operations.md#dash0-cloud-lab)) | planned | |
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
| OIDC client for the dashboard: no longer needed from others, we create it ourselves since 11.12. (course page 13); each of us logs out of the Studio and in again once | — | WP-18 | |
| may we create our own `client_credentials` clients per service (one identity per service)? | course staff | WP-19 | |
| per-service OctoMesh clients | infra team / course staff | WP-19 | |
| a `client_credentials` client for AIT (`eg-ttm-ait`) is fine under the rules of page 13 | course staff | WP-38 | |
| format of the daily totals; how AIT wants to receive the client secret; host and API key of the forecast service | AIT | WP-10, WP-33 | |
| an OctoMesh service token counts as the login of the AAA rule on an Ingress (AIT route) | infra team | WP-39 | yes, confirmed 12.12.2026 |
| forecast API: contract received (v1.0 of 27.11.2026 `Infos/openapi-v1.0.yaml`); still needed: which of the three AIT services, its host, our API key (bound to `eg-ttm`), how AIT gets our history and master data (daily-totals format) | AIT | WP-10, WP-13, WP-33 | |
| platform host, API key, test market, contract v1.0, example datasets `beispiele_v0.3/` | IMC groups | WP-13, WP-27 | |
| answers to the open contract questions | IMC groups | WP-04, WP-07 ([data-contract.md](data-contract.md#open-questions-about-the-trade-contract)) | |
