# Data contracts

All interfaces leaving the EG are versioned. Field names and formats below are **not final** until the shared trade contract is agreed. When it is, the agreed version is authoritative: link it here and follow it exactly.

## Common conventions

- Energy in **kWh**, power in **kW**, prices in **EUR/kWh**.
- Timestamps in **UTC** (ISO 8601). Delivery days and deadlines are interpreted in **Europe/Vienna** time.
- Intervals are 15 minutes and must have an unambiguous start, end and timezone.
- Every message carries a schema version.
- Only aggregated community data leaves the EG, never per-meter data.

## 1. Trade contract (EG ↔ trading platform, IMC)

Shared by all EGs and all three IMC platforms. Schedule: v0.1 end of October, v1.0 early November (by M1). Source: course repo `docs/10-team-handelsplattform.md`, section "Datenvertrag Handel".

**Status: agreed version not yet recorded here.** Add the version number and a link or copy of the agreed schema.

### Objects named in the course material

`EnergyCommunity`, `DailyEnergyPosition`, `PowerPlant`, `DailyMarketResult`, `EnergyPurchase`, `EnergySale`.

### Outgoing: daily position (EG → platform)

One position per EG per delivery day: **either** an offer **or** a demand.

| Field | Meaning |
|---|---|
| message ID | unique per message |
| EG ID | our community |
| delivery day | day d |
| type | `offer` (`E_net > 0`) or `demand` (`E_net < 0`) |
| forecast energy | kWh, from the AIT forecast, not from actuals |
| price indication | optional, not binding |
| created / modified | timestamps |

- `E_net = 0`: no message is sent, the status is still recorded internally.
- Before market close the position can be changed or cancelled as the contract allows. After close it is immutable.

### Incoming: trade result (platform → EG)

| Field | Meaning |
|---|---|
| accepted amount | kWh |
| uncovered / unsold amount | kWh |
| price | EUR/kWh |
| status | as defined in the contract |
| market-close reference | which market close this belongs to |
| error / rejection reason | when rejected |

Open points (course material, Oct 2026): how EGs reach the three platforms (all, or a fixed one); whether AIT matching is part of the platform.

## 2. Analytics interface (EG ↔ AIT)

- EG provides daily sums / daily profile of the community ("Tagessummen/Tagesprofil"), role-protected, with a dedicated client for AIT (milestone M2).
- EG fetches the day-ahead forecast of production and consumption.

**Status: format not defined yet.**

## 3. OctoMesh adapter (EG → lab platform)

Route base: `adapter-<tenant>.machasing.com/<tenant>/<route>`. Token via `client_credentials`, scope `octo_api`, `acr_values tenant:<tenant>`.

| Route | Purpose |
|---|---|
| `POST /registerMeteringPoint` | register an own metering point (33-character ID in the range `AT009998...`, direction `consumption` or `production`) |
| `POST /meterReadings` | report readings; values `{from, to, kWh}` in UTC |
| `POST /communityBalance` | preliminary balance, writes nothing, about 1 min lag |

Values for days past the reporting deadline (06:00 Vienna time on the following day) are rejected. Details: course repo `docs/05-eigene-zaehler.md`.

## 4. Internal messages (RabbitMQ)

Exchanges are declared in `EnergyManagementGeneral` (see [architecture.md](architecture.md)). Payloads are JSON serialised with `System.Text.Json`. **Payload schemas per exchange are not defined yet.** Add them here when they are fixed.
