# Lab platform: what we know

Facts about the lab environment that matter for our work, collected from the course material (`Infos/`, course repo) and from checks against our tenant. Course pages are drafts: check for updates before relying on details. Never put passwords, client secrets, tokens or kubeconfig files into this repo.

## Our community

| | |
|---|---|
| Team | TTM |
| Tenant | `eg-ttm` |
| EC app | https://energy-community.machasing.com/eg-ttm |
| Refinery Studio | https://studio.machasing.com/eg-ttm |
| GraphQL | https://assets.machasing.com/tenants/eg-ttm/GraphQL (playground: `…/graphql/playground`) |
| Token | https://connect.machasing.com/connect/token (`client_credentials`, `scope=octo_api`, `acr_values=tenant:eg-ttm`) |
| Adapter | `https://adapter-eg-ttm.machasing.com/eg-ttm/<route>` |
| MCP server | https://mcp.machasing.com/mcp |
| Service client | `eg-ttm-api` with roles `StreamDataReader`, `EnergyCommunityReporting`, `EnergyCommunityManagement`. The secret is handed out by the course staff and stays outside the repo (user-secrets / environment / Kubernetes Secret) |

### Preset and data (checked 15.11.2026)

- **31 metering points**, all `ACTIVE`, values `SIMULATED`: 25 consumers (10 farms "Landwirtschaft 001–010" with 12,000 kWh/a, 15 households with 4,000 kWh/a) and 6 PV producers with 30 kWp each (180 kWp). That matches the preset **`landwirtschaft`** (10 farms, 15 households, 6 × PV 30 kWp; yearly coverage ratio D 30–42 %, surplus ratio U 58–70 %, sells at midday).
- 68 register anchors: consumers have G.01 consumption and G.03, producers G.01 production, G.01T and P.01T.
- Example day 02.11.2026: consumption 497.9 kWh, production 450.4 kWh, covered 123.0 kWh, surplus 327.3 kWh, D 24.7 %, U 72.7 %, net −47.6 kWh (demand). Typical November: D about 25 %, U about 72 %.
- Consumption is the same every day (497.87 kWh): the simulation has no weather or noise yet (announced for a later upgrade).
- History in the archives from about 10.11.2024.
- **The D+1 allocation was missing for 11.–14.11.2026** (no G.03, G.01T, P.01T) although those days were past the cut-off; earlier days are complete.
- **Who does what** (course page 08, 17.11.): the platform runs the simulation and the D+1 allocation (every evening 20:00 UTC for the previous day; 96/92/100 values per anchor and day in G.03, G.01T, P.01T plus rollups) and catches up missing days. **We** detect gaps and inconsistencies (missing days, missing quarter hours, Σ G.03 ≠ Σ (G.01T − P.01T)), show them in the dashboard and report them to the course staff (FH Teams or in the lab; with day, tenant, register and anchor, never a token). We never start or write the allocation.
- The allocation **rounds down to 0.001 kWh per quarter hour**, so G.01T is slightly below G.01: not a gap.
- `connect.machasing.com` briefly answered **HTTP 503** on 15.11.2026.

Technical details of the GraphQL interface (query names, archives, columns, pitfalls): [data-contract.md § 4](data-contract.md#4-octomesh-graphql-read-our-own-tenant).

### Schedules

- Simulation of the previous day at 04:30 UTC; distribution (D+1 allocation) job at 20:00 UTC, for days past their cut-off.
- Reporting deadline / cut-off: **06:00 Europe/Vienna on the following day** (`CommunitySettings.AllocationCutOffTime`); later values for that day are rejected with `DAY_FROZEN`.
- A community day starts at midnight Vienna: 22:00 UTC in summer, 23:00 UTC in winter; 92 or 100 quarter hours on DST days.

### Own simulated metering points

Optional (course page 04, 23.11.): extra plants whose values the simulation computes (e.g. more PV). A metering point created only in the EC app gets **no** values. Steps: (1) create it in the EC app (type, plant, name, 33-character number, partition factor; not possible in the Studio); (2) in the Studio data explorer set `Metering data source` = `Simulated`, the capacity in kWp (consumers: yearly consumption and load profile H0/G0/L0) and `State` = `Active`, note the rtId; (3) create the participation period with a GraphQL mutation in the playground (`from` = first day at midnight Vienna in UTC, one period per metering point; errors come with HTTP 200 in `errors`); (4) values from the next simulation run (04:30 UTC), allocation from `from` on. A reset `Full` deletes all `Simulated` metering points, own ones included. Example in `eg-lehrende`: "Studio-Test PV 20 kWp". The dashboard does not do these writes (it refuses mutations, decision #5); self-reported meters via the adapter are a different thing ([data-contract.md § 3](data-contract.md#3-octomesh-adapter-eg--lab-platform)).

## Kubernetes cluster "cloud-lab"

From the infra team's onboarding (v1, 27.10.2026), its service catalogue (v1, 26.11.2026, `Infos/service-katalog.pdf`) and the course pages:

- Access with a **personal kubeconfig** (valid 180 days, handed out as a one-time secret by the infra team during lab hours), stored as `~/.kube/cloud-lab` with permissions 600. The API is only reachable via **FH VPN or eduroam**, also for CI: GitHub's runners can't reach it and there is no CI ServiceAccount (infra team, 12.12.2026, correcting the service catalogue), so we deploy by hand with `scripts/deploy-cloud-lab.*` (decision #47). Never share or commit it.
- One namespace per group: `grp-<gruppe>` (example from the onboarding: `grp-eg-mmm`; ours is presumably `grp-eg-ttm`, not confirmed yet).
- Allowed: Pods, Deployments, StatefulSets, Jobs, CronJobs, Services, Ingresses, ConfigMaps, Secrets, PVCs, ServiceAccounts, HPAs, logs/exec/port-forward. Not allowed: anything outside the namespace, RoleBindings, DaemonSets, privileged containers, hostPath, hostNetwork.
- **Quota:** 4 CPU, 8 GiB RAM (requests and limits), 20 GiB PVC storage, 30 pods, 1 LoadBalancer. Every pod needs `resources.limits`; without explicit values a container gets requests 100m/128Mi and limits 500m/512Mi.
- **Pod security:** level `baseline` is enforced; `restricted` (e.g. non-root) only warns. Our image already runs non-root with a read-only root filesystem.
- **Ingress:** HTTPS automatic (wildcard certificate `*.machasing.com`, no `tls:` block, DNS created automatically). Host scheme `<gruppe>-<dienst>.machasing.com`, one level below `machasing.com` only; platform names (`studio`, `assets`, `connect`, `mcp`, `energy-community`, …) are reserved. **An Ingress is reachable from the internet**, not only from the FH network: that is why the dashboard needs a login before it gets one. Infra test of 26.11.: reachable from outside with a valid certificate, but **HTTP is not redirected to HTTPS** yet (a service is also reachable unencrypted; `force-ssl-redirect` is being agreed). The public host names are **not reachable from the FH VPN**: disconnect the VPN to test them.
- **Storage:** StorageClass `local-path` (default). A PVC lives on one node (ReadWriteOnce), no automatic backup, deleting the PVC deletes the data.
- **Databases:** community data (meters, facilities, time series) only via the OctoMesh API of our tenant. The OctoMesh databases (MongoDB, RabbitMQ, CrateDB) are off limits. Our own application data goes into our own database in our namespace (infra provides a template by 11.12.); it lives on a PVC **without backup**, backup and maintenance are our job.
- No network isolation between namespaces by default; NetworkPolicies (with the security board) are planned by 15.01.
- **Observability: dash0** (infra guide v1 of 07.12.2026, `Infos/dash0-fuer-gruppen.pdf`): one dataset per group, named like the namespace (`grp-eg-ttm`), only our own visible (the infra team sees all); a **personal, read-only dash0 account** per person by invitation to the FH address, then the infra team assigns it to the group (until then the dataset is missing; that is not an error); `https://app.dash0.com`, dataset switch top right. Retention **30 days**; the FH trial ends **28.02.2027**. **Nothing to set up in the cluster and no token:**
  - **Logs:** everything the containers write to stdout and stderr (Logs). **Metrics:** CPU, memory and restarts of our pods (Resources). Dashboard "Gruppen-Übersicht": CPU and memory per pod, quota use, restarts, errors in the logs.
  - **Traces** for .NET services without code changes: the cluster injects an **OpenTelemetry agent** into the container at pod start, only for pods created or changed after 07.12. It also sets `OTEL_EXPORTER_OTLP_ENDPOINT` (the collector): **never set it ourselves**, that switches the automatic setup off for the container. Own spans and metrics via the OpenTelemetry SDK need no token either.
  - dash0 groups by **service name**: set it (env `OTEL_SERVICE_NAME` or pod label `app.kubernetes.io/name`) with the group as prefix; otherwise it is derived from the Deployment name. Ours are `eg-ttm-data-cache`, `eg-ttm-dashboard`, `eg-ttm-trader` (set in code, and the Deployment names).
  - **Dropped before dash0:** logs of level DEBUG and TRACE (use `kubectl logs` / k9s for those) and traces of the health paths `/healthz`, `/readyz`, `/livez`, `/ready`. A Deployment with the label `dash0.com/enable: "false"` is not instrumented.
  - Logs go to an **external provider**: no passwords, tokens, connection strings with credentials or personal data in logs; check a service's output with `kubectl logs` before rolling it out. Tell the infra team if credentials slipped into a log, the dataset is missing or no data arrives.
- **k9s** (terminal UI for Kubernetes, `winget install k9s`) uses the same kubeconfig and rights as `kubectl`; `k9s --readonly` for looking only. Handout: `Infos/k9s.pdf`. Careful: in the `:secrets` view, `x` shows every Secret of the namespace in plain text; never in screenshots, slides or chats.

### Infra services and AAA rules (service catalogue, 26.11.2026)

Planned infra services, with the lab date by which they should be ready:

| Ready by | Service |
|---|---|
| 11.12. | dash0 (logs, metrics, traces, one dataset per group; ready, guide of 07.12. above); **CI/CD template** (GitHub Actions: build, image on `ghcr.io`; the catalogue's "deploy into our namespace with a ServiceAccount per group" does not exist: the cluster is reachable from the FH VPN only, deploys are done locally with the kubeconfig, infra team 12.12.2026; we use our own workflow and deploy script, decision #47); database template; example service with trace and dashboard |
| 15.01. | alerts (quota full, `OOMKilled`, crash loops) in dash0; NetworkPolicies; namespaces, Ingress and Secrets of the three IMC trading platforms; **load test: 200 calls in 60 s, p95 ≤ 2 s** |
| 29.01. | backup and restore, failure drills, runbook; optional central DB operator with backups |

The course staff upgrades the platform in a window around **11.12.**, followed by a freeze: rerun the live tests afterwards.

**AAA rules** (authentication, authorisation, accounting) for all groups:

- **Nothing is public without a login.** Every Ingress is reachable from the internet, so every endpoint needs a login. Exceptions: health checks and similar technical endpoints without data (`/healthz`, `/ready`), and endpoints the infra team explicitly approves (e.g. webhooks). The rule is not enforced technically but checked by sampling.
- **Our own services log users in via OctoMesh Identity (OIDC)**, no own user management. **Since 11.12. we create the OIDC client of our web app ourselves** in the Studio (course page 13, see [below](#own-oidc-client-course-page-13-11122026)). The infra team is checking whether the Ingress can do the login in front of the services (for the CI/CD template). If OctoMesh Identity is down, all group services are locked.
- **Service to service:** tokens from OctoMesh Identity (`client_credentials`), as our dashboard already does. **Confirmed by the infra team on 12.12.2026:** on an Ingress, a checked OctoMesh service token counts as the login of the first rule (our AIT route `eg-ttm-ait.machasing.com/ait/`, decision #46).
- **Least privilege:** Kubernetes rights only in our namespace; OctoMesh roles only via the lab group (never TenantManagement, SecretManagement; **UserManagement** in our own tenant since 11.12., released **only for our own OIDC clients**, course page 13). No shared accounts: every person and every service has its own access.
- **Accounting:** every person has an own account; ingress access and group logs go to dash0. There is **no audit log of the Kubernetes API** (the API server belongs to FH IT).
- Contact the infra team during lab hours for missing rights, a full quota, exceptions from the login rule, or leaked credentials.

### Own OIDC client (course page 13, 11.12.2026)

Groups hold the role **UserManagement** in their own tenant and create the OIDC client for their web app themselves: Studio → **Access › Clients** (`https://studio.machasing.com/eg-ttm/identity/clients`). Whoever logged in before 11.12. must log out and in once, otherwise the role is not in the token (no **Access** area, `403` on save).

Rules of the course staff:

- The client ID **starts with our tenant** (e.g. `eg-ttm-dashboard`).
- **Change only our own clients.** Never touch the platform's clients: everything `octo-…`, `energy-community-app`, `octo-pipeline-sa-…` and `eg-ttm-api`; otherwise Studio, the EC app or pipelines stop working in our tenant.
- **Don't change users, groups or roles**, although UserManagement could: it is released for clients only. New users and other rights still come from the course staff.
- Give a client only the roles it really needs; roles we don't hold ourselves are refused (`role-not-held`). A web app whose users act with their own rights needs **no** roles.
- A **client secret is like a password**: only in a Kubernetes Secret, never in the repo, a chat or a ticket.
- Delete clients we no longer need.

Service-to-service calls without a person keep using `eg-ttm-api` (`client_credentials`); page 13 says no new client is needed for that. The app must send **`acr_values=tenant:eg-ttm`**: without it, Identity shows a tenant selection where our client is unknown. Issuer `https://connect.machasing.com/`, user info at `https://connect.machasing.com/connect/userinfo`; with the scope `role` the token carries the person's roles. Field values for our dashboard: [operations.md](operations.md#switch-on-the-login).

## Course timeline (from the course repo, "~" = proposed)

| When | What | Relevance for us |
|---|---|---|
| ~06.11. | M1: platform and contracts, trade data contract v1.0 | v1.0 not seen yet; the latest draft is OpenAPI **0.3.1** in `Infos/HandelsplatformAPI.yaml` |
| **20.11.** | **M2**: communities provide metering points and **daily totals ("Tagessummen/Tagesprofil") via a role-protected interface for AIT** | the dashboard's Core and OctoMesh code can be reused (see data-contract.md § 2) |
| 20.–23.11. | OctoMesh upgrade window | rerun the live tests afterwards |
| 27.11. | Lab 4a: derive the daily balance from the D+1 allocation | already computed by `DailyBalance`. Tasks we took from this lab: see below |
| 27.11. | **AIT forecast contract v1.0** frozen (`Infos/openapi-v1.0.yaml`, received 11.12.): asynchronous `POST`/`GET /v1/forecasts`, one API key per EG | [data-contract.md § 2](data-contract.md#forecast-api-v10-eg--ait); client: roadmap WP-33 |
| ~04.12. | Lab 4b: own meters via the adapter (e.g. a battery as two meters) | adapter routes in data-contract.md § 3 |
| ~11.12. | M3: billing on real data, position from the AIT forecast to a test market, access matrix test. Lab date; platform upgrade window, then freeze | |
| **11.12.** | groups get **UserManagement** in their tenant and create their own OIDC clients (course page 13) | unblocks the dashboard login (roadmap WP-18) |
| **15.01.** | lab date (infra: NetworkPolicies, IMC platform infrastructure, load test) | **deadline for our tasks of 11.12.** (below): AIT integration, market connection, SbD planning and measures, STRIDE per module, ASVS Level 1 check plan |
| ~22.01. | M4: market runs, trades in member billing, nine test scenarios, restore/failure proof | |
| ~29.01. | M5: end-to-end demo, final presentation; submission of the teams | |

### Tasks from the lab of 27.11.2026 (until the next lab)

From the team's notes (`Infos/27112026/`):

1. Deploy the running dashboard into the FH Kubernetes cluster (the AAA rules above apply: no Ingress without a login).
2. Security: a **threat model with STRIDE** (spoofing, tampering, repudiation, information disclosure, denial of service, elevation of privilege) on the **data flow diagram**: rate the impact of each threat and decide whether we handle it, accept it or something else. Additionally asked for: the finished application design, and the DFD including the threat model of our own community. Done: [security.md](security.md) (DFD, STRIDE table) and [architecture.md](architecture.md#target-design-three-services) (application design).
3. Trading platform connection: simulate the data exchange locally against the interface (`Infos/HandelsplatformAPI.yaml`).
4. Preliminary planning of the next steps: [roadmap.md](roadmap.md).

### Tasks until 15.01.2027 (received 11.12.2026)

To be prepared by the lab of 15.01.2027, with where we stand and the work packages in [roadmap.md](roadmap.md#until-15012027-tasks-of-1112):

| # | Task | Where we stand / work packages |
|---|---|---|
| 1 | Integration of the predictions (AIT) service | contract v1.0 documented ([data-contract.md § 2](data-contract.md#forecast-api-v10-eg--ait)); AIT client WP-33, daily totals for AIT WP-10; host and API key from AIT still missing |
| 2 | Finalise the market connection (IMC) | client and simulator for draft 0.3.1 done (WP-04, WP-07); open: contract v1.0 and example data (WP-27), host, API key and test market (WP-13); the infra team prepares the IMC platforms' namespaces by 15.01. |
| 3 | Finalise the Secure-by-Design (SbD) project planning | WP-34 |
| 4 | Integrate the SbD measures | WP-35 (the measures from WP-34) |
| 5 | Threat model incl. a STRIDE overview of the modules and the derived measures | done 11.12. (WP-36): STRIDE table T1–T56 and [overview per module](security.md#stride-overview-per-module) with decisions, measures and their work packages |
| 6 | Completed planning of the ASVS Level 1 checks | draft done 11.12. (WP-37): [ASVS 5.0 Level 1 check plan](security.md#asvs-50-level-1-check-plan), version to confirm with the course staff |

## Reference tenants

`eg-lehrende` (preset `pv-dorf`, surplus at midday) and `eg-urstein` (preset `legacy`, pure buyer) with a shared read-only account for viewing; the passwords are in `Infos/lese-*.txt` and must never be copied anywhere.
