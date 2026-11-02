# Energy Community (Energiegemeinschaft) — eg-ttm

Semester project for the course *Verteilte Systeme und Cloud-Technologien* (FH, winter semester 2026/27).

We build and run our own **energy community**. It manages its metering points and meter readings, works out how much energy it will have spare or need the next day, uses a forecast service, and reports that amount to a trading platform.

> **Status:** early setup. Only shared messaging code exists, no runnable service yet.

## What the application does

**Inside the community**
- manage members and metering points (consumers, producers, prosumers)
- import 15-minute meter readings and check them for errors
- add up consumption and production per quarter-hour and per day
- show everything in a web dashboard

**With external systems**
- get a forecast for the next day from the **AIT Analytics service**
- report one **offer** (surplus) or one **demand** (deficit) per day to the **trading platform** (built by the IMC groups)
- receive the trade result (amount, price, status) and show it

```
Smart meters ──readings──▶  Energy Community  ──aggregated profiles──▶  Analytics (AIT)
                            (this project)   ◀──────forecast──────────
                                             ──daily position────────▶  Trading platform (IMC)
                                             ◀──trade result──────────
```

Smart meters only talk to our community. The external services only get the agreed **totals for the whole community**, never data from individual meters.

### How the daily position is calculated

For the next delivery day: `net = forecast production − forecast consumption`

| Result   | Action                          |
|----------|---------------------------------|
| positive | report an offer                 |
| negative | report a demand                 |
| zero     | report nothing (status is kept) |

There is at most one position per day. It can be changed until the market closes. After that the trade is final. If meter readings are corrected later, the history updates, but the closed trade stays as it is.

## Technology

- **C# / .NET**, developed in **JetBrains Rider**
- shipped as a container and deployed to **Kubernetes** (the FH cluster "cloud-lab", our team's namespace `grp-<gruppe>`)
- lab platform: **OctoMesh**. Using it in our app is optional, but the shared data contract is mandatory.

## Getting started

You need the [.NET 9 SDK](https://dotnet.microsoft.com/download) and, ideally, JetBrains Rider.

Build and test from the repo root (there are no tests yet):

```
dotnet build
dotnet test
```

## Documentation

All further documentation goes in [`docu/`](docu/): architecture, operations, interface and data contracts, data model, and decisions.

The original course material (slides and handouts, in German) is in [`Infos/`](Infos/).

## Useful links

- Course repository (team pages, schedule, data contract): https://github.com/fhgerald/vsct-lab-studierende
- OctoMesh tutorials: https://docs.meshmakers.cloud
- Energy community app: `https://energy-community.machasing.com/<tenant>`

## Security

Never commit passwords, tokens or other secrets. They belong in Kubernetes Secrets or local configuration. Each community may only access its own data.
