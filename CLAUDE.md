# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Repository state

The app will be written in **C# / .NET**, developed in **JetBrains Rider**. `EG-TTM.sln` exists at the repo root but has no projects yet; otherwise the repo only holds course material in `Infos/` (PDFs in German, extract with `pdftotext -layout <file> -`). When projects are added, fill in the real project layout and the exact commands here.

Changes must build and test with the plain .NET CLI (Rider uses the same SDK), not only inside the IDE:

```
dotnet build
dotnet test
dotnet test --filter "FullyQualifiedName~<TestClassOrMethod>"   # single test
```

Keep Rider/IDE-specific files (`.idea/`, `*.DotSettings.user`) out of commits.

## Documentation

- `README.md` (repo root) is the human-readable overview. Keep it short and current.
- **All other documentation goes in `docu/`**: architecture, operations/deployment, API and data contracts, data model, decisions. Don't create doc files anywhere else.
- **Keep docs up to date in the same change as the code.** When a change affects behaviour, interfaces, the data contract, the data model, deployment or commands, update the matching file in `docu/` (and the README or this file if they are affected). Remove documentation that no longer applies instead of leaving it stale.
- `Infos/` is read-only course material. Don't edit it or add to it.

Course materials, team pages and the shared data contract live in the course repo: github.com/fhgerald/vsct-lab-studierende. Setting up a new community there: `docs/03-neue-energiegemeinschaft.md`.

## Credentials — important

`Infos/lese-*.txt` contain plaintext initial passwords for the shared read-only lab accounts. The course rules say these must not go into repos, chats or AI conversations. Never copy, quote or log their contents, and never add credentials anywhere else in the repo. Secrets belong in Kubernetes Secrets or env config, never in source (this is also a grading requirement).

## Project: Energiegemeinschaft (energy community)

Semester project for "Verteilte Systeme und Cloud-Technologien" (FH, WS 2026/27, IIR/Cybersecurity track). Each team builds and operates **one energy community (EG)** that:

1. manages its own metering points (Zaehlpunkte) and members,
2. imports and validates 15-minute meter readings,
3. aggregates consumption and production (quarter-hour and daily values),
4. fetches a day-ahead forecast from the **AIT Analytics service**,
5. derives the day-ahead position and reports it to a **trading platform (built by the IMC groups)**,
6. receives the trade result and shows everything in a web dashboard.

### System boundary (enforced by design)

Smart Meter Simulator → **EG** ↔ Analytics (AIT) and ↔ Trading platform (IMC).
- Smart meters talk **only** to their own EG. Analytics and trading receive **only agreed aggregated data**, never per-meter data (data minimisation).
- Access to another EG's data must be **rejected and logged**. This is a mandatory security test.
- Interfaces must be authenticated, encrypted and versioned. Use restrictive service accounts.

### Core domain rules

- Day-ahead position for delivery day d: `E_net = E_prod − E_cons` from the **forecast**, not from actual readings. Positive means an offer, negative means a demand, 0 means no trade message (status still recorded). **At most one position per EG per delivery day.**
- Before market close, the position can be changed or cancelled as the data contract allows. After close, trades are immutable. Corrected actuals update history and deviation analysis, never a closed trade.
- Reading validation: only known and **active** metering points are accepted. Intervals (start/end/timezone) must be unambiguous. Energy is in kWh, power in kW. **Idempotent ingestion**, so duplicates are aggregated once. Gaps are flagged and lower data quality (shown in the dashboard). Corrections are versioned and trigger recalculation. Simulated, estimated and valid values must stay distinguishable.
- Metering point master data: globally unique ID, EG assignment, type (consumer/producer/prosumer), position, technical status, activation and deactivation dates, change history.
- Outgoing trade message: EG ID, delivery day, type (offer/demand), forecast kWh, unique message ID, created and modified timestamps. Incoming result: accepted amount, uncovered or unsold amount, price, status, market-close reference, error or rejection reason.
- Trade formats come from a shared data contract (v0.1 end of Oct, v1.0 early Nov) agreed with the IMC groups. Follow it exactly.

### Mandatory test scenarios

New metering point, unknown metering point ID, duplicate reading, reading gap, forecast surplus (exactly one offer), forecast deficit (exactly one demand), zero position, Analytics outage (defined fallback or traceable error), correction before close, correction after close, trade rejection. Validation needs automated tests with valid **and** invalid reference datasets.

### Technical minimums

Containerised app deployed to Kubernetes, persistent storage, documented API, health and readiness endpoints, structured logs and metrics, configurable external endpoints, versioned data contracts, automated tests. The final acceptance is an end-to-end demo: create metering points → import readings → compute position → fetch forecast → report offer/demand → show trade result in the dashboard → errors are traceable.

## Lab platform (OctoMesh on cluster "cloud-lab")

- The lab runs on **OctoMesh** (Identity/OIDC, Asset Repository with GraphQL, Communication Controller with pipelines and adapters, Refinery Studio, MCP server). Storage: MongoDB (master data, one DB per tenant), CrateDB (time series), RabbitMQ. **Using OctoMesh is optional.** The shared data contract is mandatory. Docs: docs.meshmakers.cloud
- Each EG is its own tenant, a child of `energy-community-management`. Lab tenants for reference: `eg-lehrende` (surplus, preset pv-dorf) and `eg-urstein` (buyer, legacy). EC app: `energy-community.machasing.com/<tenant>`. Adapter: `adapter-<tenant>.machasing.com/<tenant>/<route>`.
- Adapter API: token via `client_credentials`, scope `octo_api`, `acr_values tenant:<tenant>` (missing scope or tenant gives 401). Routes for the `MeterReporter` role: `POST /registerMeteringPoint`, `POST /meterReadings` (values `{from, to, kWh}` in UTC), `POST /communityBalance` (preliminary, writes nothing, about 1 min lag). `/manualMeteringEntry` needs `EnergyCommunityManagement`.
- Own meter numbers: 33 characters in the reserved range `AT009998...`, direction `consumption` or `production`.
- Schedules: simulation 04:30 UTC (previous day), distribution 20:00 UTC. Reporting deadline is 06:00 Vienna time on the following day. Values for days past the deadline are rejected.
- OBIS registers: `1-1:1.9.0 G.01` consumption measured, `1-1:2.9.0 G.01` production measured, `G.01T` production contributed, `G.03` used within the community, `P.01T` surplus. Utilisation = G.03 / G.01T; coverage = G.03 / consumption G.01. The EC app's "Verbrauch" tile shows G.03, not total consumption.
- Team Kubernetes namespace `grp-<gruppe>`: quota 4 CPU, 8 GB RAM, 20 GB storage, 30 pods, 1 LoadBalancer. **Every pod needs `resources.limits`.** An Ingress without its own `tls:` block gets HTTPS automatically. Only port 443 is reachable from the FH network.
