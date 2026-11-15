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

## 5. OctoMesh GraphQL (read, our own tenant)

The offline dashboard reads tenant `eg-ttm` from `https://assets.machasing.com/tenants/eg-ttm/GraphQL` with the client `eg-ttm-api` (token: `client_credentials`, `scope=octo_api`, `acr_values=tenant:eg-ttm`). This is OctoMesh's interface, not one we define. The table records what we checked against the tenant on 15.11.2026; the schema may change with platform upgrades.

| Topic | Finding |
|---|---|
| Queries | under `runtime` with the **singular** field name: `energyCommunityConsumer`, `energyCommunityProducer`, `energyCommunityCustomer`, `basicEnergyOperatingFacility`, `basicEnergyEnergyMeasurement` (the plural fields belong to mutations). Paging with `first`/`after`, `totalCount`, `pageInfo { hasNextPage endCursor }` |
| Associations | need `ckTypeIds`: consumer/producer `parent(ckTypeIds: ["Basic.Energy/OperatingFacility"])`, facility `customer(ckTypeIds: ["EnergyCommunity/Customer"])`, metering point `children(ckTypeIds: ["Basic.Energy/EnergyMeasurement"])` (register anchors with `obisCode`), `periods(ckTypeIds: ["EnergyCommunity/ParticipationPeriod"])` with `timeRange { from to }` |
| Metering point attributes | `meteringPointNumber`, `name`, `state` (`NEW`, `ACTIVE`, `INACTIVE`, `DELETED`), `partitionFactor`, `meteringDataSource` (`EDA`, `SIMULATED`, `SELF_REPORTED`); consumer `energyConsumption`; producer `energyProductionCapacity`, `productionType` (`SOLAR`, `HEP`, `WIND`, …) |
| Archives | `ec…a01` `energy-measurements` (15 min, base), `a02` hourly, **`a03` daily** (Vienna calendar days), `a04` weekly, `a05` monthly, `a06` yearly |
| 15-minute rows (`a01`) | `simple` query, columns `window_start`, `window_end`, `amount.value`, `amount.unit` (`KWh`), `obisCode`, `dataQuality` (`L1`/`L2`/`L3`); row `rtId` = anchor, `timestamp` = slot end |
| Grouping (`a01`) | `groupingAggregation` with `groupByColumnPaths` (`obisCode`, `window_start`, `dataQuality`) and `columnPaths` `{ attributePath: "amount.value", aggregationType: SUM / COUNT }` → result columns `amountvalue_sum`, `amountvalue_count` |
| Rollups (`a02`–`a06`) | only `Amount.Value` and `DataQuality` are rolled up (`amountvalue_sum`, `amountvalue_max`, `dataquality_max`), **per anchor**: there is no `obisCode` column. **Not used by us:** a `simple` query on `a03` ignored the `rtIds` filter, and its sums did not match the 15-minute values (about twice as high for 02.11.2026) |
| Paging of rows | `rows(first, after)` is only stable with a `sortOrder` on a unique key (`window_start` + `rtId`). Without it, pages overlap: 111 unique rows out of 204 in the test |
| Errors | execution errors with HTTP 200 in `errors` (e.g. `ASSET1004 Invalid column paths`); schema validation errors with HTTP 400 and `errors` (e.g. `PROVIDED_NON_NULL_ARGUMENTS`) |
| Data | simulated values have floating-point noise (e.g. `2.2e-16`): we round to 6 decimals. On 15.11.2026 the D+1 allocation (G.03, G.01T, P.01T) was missing for 12.11. and 14.11. although both were past the cut-off; earlier days were complete |

**Security note:** the generic interface is coarse. With this client the schema also offers system types (identity users, clients, secrets queries, …). The dashboard only sends the queries listed above, and its client refuses mutations.
