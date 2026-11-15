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
- **The D+1 allocation was missing for 11.–14.11.2026** (no G.03, G.01T, P.01T) although those days were past the cut-off; earlier days are complete. Worth asking the course staff if it persists.
- `connect.machasing.com` briefly answered **HTTP 503** on 15.11.2026.

Technical details of the GraphQL interface (query names, archives, columns, pitfalls): [data-contract.md § 4](data-contract.md#4-octomesh-graphql-read-our-own-tenant).

### Schedules

- Simulation of the previous day at 04:30 UTC; distribution (D+1 allocation) job at 20:00 UTC, for days past their cut-off.
- Reporting deadline / cut-off: **06:00 Europe/Vienna on the following day** (`CommunitySettings.AllocationCutOffTime`); later values for that day are rejected with `DAY_FROZEN`.
- A community day starts at midnight Vienna: 22:00 UTC in summer, 23:00 UTC in winter; 92 or 100 quarter hours on DST days.

## Kubernetes cluster "cloud-lab"

From the infra team's onboarding (v1, 27.10.2026) and the course pages:

- Access with a **personal kubeconfig** (valid 180 days, handed out as a one-time secret by the infra team during lab hours), stored as `~/.kube/cloud-lab` with permissions 600. The API is only reachable via **FH VPN or eduroam**. Never share or commit it.
- One namespace per group: `grp-<gruppe>` (example from the onboarding: `grp-eg-mmm`; ours is presumably `grp-eg-ttm`, not confirmed yet).
- Allowed: Pods, Deployments, StatefulSets, Jobs, CronJobs, Services, Ingresses, ConfigMaps, Secrets, PVCs, ServiceAccounts, HPAs, logs/exec/port-forward. Not allowed: anything outside the namespace, RoleBindings, DaemonSets, privileged containers, hostPath, hostNetwork.
- **Quota:** 4 CPU, 8 GiB RAM (requests and limits), 20 GiB PVC storage, 30 pods, 1 LoadBalancer. Every pod needs `resources.limits`; without explicit values a container gets requests 100m/128Mi and limits 500m/512Mi.
- **Pod security:** level `baseline` is enforced; `restricted` (e.g. non-root) only warns. Our image already runs non-root with a read-only root filesystem.
- **Ingress:** HTTPS automatic (wildcard certificate `*.machasing.com`, no `tls:` block, DNS created automatically). Host scheme `<gruppe>-<dienst>.machasing.com`, one level below `machasing.com` only; platform names (`studio`, `assets`, `connect`, `mcp`, `energy-community`, …) are reserved. **An Ingress is reachable from the internet**, not only from the FH network: that is why the dashboard needs a login before it gets one.
- **Storage:** StorageClass `local-path` (default). A PVC lives on one node (ReadWriteOnce), no automatic backup, deleting the PVC deletes the data.
- No network isolation between namespaces by default.
- **Observability:** dash0 with one dataset per group (prepared by the infra team); services export via OTLP. Our app switches OTLP on when `OTEL_EXPORTER_OTLP_ENDPOINT` is set.

## Course timeline (from the course repo, "~" = proposed)

| When | What | Relevance for us |
|---|---|---|
| ~06.11. | M1: platform and contracts, trade data contract v1.0 | contract still to be recorded in [data-contract.md](data-contract.md) |
| **20.11.** | **M2**: communities provide metering points and **daily totals ("Tagessummen/Tagesprofil") via a role-protected interface for AIT** | next work item; the dashboard's Core and OctoMesh code can be reused (see data-contract.md § 2) |
| 20.–23.11. | OctoMesh upgrade window | rerun the live tests afterwards |
| 27.11. | Lab 4a: derive the daily balance from the D+1 allocation | already computed by `DailyBalance` |
| ~04.12. | Lab 4b: own meters via the adapter (e.g. a battery as two meters) | adapter routes in data-contract.md § 3 |
| ~11.12. | M3: billing on real data, position from the AIT forecast to a test market, access matrix test | |
| ~22.01. | M4: market runs, trades in member billing, nine test scenarios, restore/failure proof | |
| ~29.01. | M5: end-to-end demo, final presentation | |

## Reference tenants

`eg-lehrende` (preset `pv-dorf`, surplus at midday) and `eg-urstein` (preset `legacy`, pure buyer) with a shared read-only account for viewing; the passwords are in `Infos/lese-*.txt` and must never be copied anywhere.
