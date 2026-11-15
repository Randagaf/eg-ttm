# Architecture

Status: early. The offline dashboard is being built (see below). Sections marked **planned** are the target design, not built yet. Update this page when a part is built or the design changes.

## System context

```
Smart Meter Simulator ──readings──▶  Energy Community (EG, this project)  ──aggregated profiles──▶  Analytics (AIT)
                                                                          ◀──────forecast──────────
                                                                          ──daily position────────▶  Trading platform (IMC)
                                                                          ◀──trade result──────────
```

- Smart meters talk **only** to our EG.
- Analytics and trading receive **only aggregated community data**, never per-meter data (data minimisation).
- Requests for another EG's data are rejected and logged.
- All external interfaces are authenticated, encrypted (HTTPS) and versioned. Message formats are described in [data-contract.md](data-contract.md).

## Components (planned)

| Component | Responsibility |
|---|---|
| Metering point registry | Master data of metering points: unique ID, type (consumer/producer/prosumer), status, activation/deactivation dates, change history |
| Reading ingestion | Accepts 15-minute readings; validates (known and active metering point, unambiguous interval, kWh); idempotent; flags gaps; versions corrections |
| Aggregation | Quarter-hour and daily sums of consumption and production; recalculates after corrections |
| Forecast client | Fetches the day-ahead forecast from AIT Analytics; defined fallback or traceable error on outage |
| Position service | `E_net = E_prod − E_cons` from the forecast; at most one position per delivery day; change or cancel only before market close |
| Trading client | Sends the offer/demand to the trading platform, receives the trade result |
| Dashboard | Web UI: readings, data quality, position, trade result, errors |
| Ops endpoints | Health and readiness, structured logs, metrics |

## Offline dashboard (planned, first building block)

A standalone, read-only dashboard that reads our tenant `eg-ttm` via OctoMesh GraphQL and visualises master data, daily balances, key figures and data quality. Not connected to AIT or the trading platforms. Plan, decisions and steps: [offline-dashboard-plan.md](offline-dashboard-plan.md).

## What exists today

The code skeleton of the offline dashboard (step 2 of the plan): solution `EG-TTM.slnx` with `src/EgDashboard.Core`, `src/EgDashboard.OctoMesh`, `src/EgDashboard.Web` (Blazor Server, starts and serves an empty page) and `tests/EgDashboard.IntegrationTests`. The RabbitMQ library `EnergyManagementGeneral`, copied from an earlier project, was removed: the dashboard reads OctoMesh directly and needs no message broker.

## Deployment (planned)

Container image deployed to the team namespace `grp-<gruppe>` on the cluster `cloud-lab`:
- every pod sets `resources.limits` (namespace quota: 4 CPU, 8 GB RAM, 20 GB storage, 30 pods)
- persistent storage via a PVC
- reachable over HTTPS through an Ingress (only port 443 is open from the FH network)
- external endpoints (AIT, trading platform, adapter) are configurable, secrets come from Kubernetes Secrets
