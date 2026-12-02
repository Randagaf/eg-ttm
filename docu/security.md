# Security: data flow, threat model, review

Status: **work in progress** (task from the lab of 27.11.2026, see [lab-platform.md](lab-platform.md#tasks-from-the-lab-of-27112026-until-the-next-lab)). The data flow diagram is a first sketch; the STRIDE threat model is still to be done. Rules from the infra team that apply to every group (login, least privilege, accounting): [lab-platform.md](lab-platform.md#infra-services-and-aaa-rules-service-catalogue-26112026).

## Data flow diagram (sketch of 02.12.2026)

Drawn from the team's hand sketch `Infos/dfd_scetch.png`. The sketch splits the EG into **three services** inside our namespace: a **data cache** (the only one that reads OctoMesh), the **dashboard** and the **trader**; dashboard and trader depend on the data cache. The flow labels are added from the interfaces we know ([data-contract.md](data-contract.md)); check them when the design is final.

```mermaid
flowchart LR
    USER(["User (browser)"])
    subgraph OMB["OctoMesh lab platform"]
        OM["OctoMesh<br/>tenant eg-ttm"]
    end
    subgraph NS["Trust boundary: Kubernetes namespace grp-eg-ttm"]
        CACHE["Data cache"]
        DB[("Cache / database<br/>on PVC")]
        DASH["Dashboard"]
        TRADER["Trader"]
    end
    subgraph EXT["Other teams"]
        TP["Trading platforms (IMC)"]
        FC["Forecasting (AIT)"]
    end

    OM -->|"master data, 15-min readings<br/>GraphQL, client_credentials"| CACHE
    CACHE <--> DB
    CACHE -->|"daily balances,<br/>per-meter values"| DASH
    DASH -->|"web pages (HTTPS, Ingress)"| USER
    CACHE -->|"aggregated community data"| TRADER
    TRADER -->|"position: offer / demand<br/>X-API-Key"| TP
    TP -->|"market, allocations, trades"| TRADER
    TRADER -->|"community daily totals"| FC
    FC -->|"day-ahead forecast"| TRADER
```

## Threat model (STRIDE): to do

Method from the lab: for every element and flow of the DFD go through **S**poofing, **T**ampering, **R**epudiation, **I**nformation disclosure, **D**enial of service and **E**levation of privilege, rate the impact, and decide per threat: handle it (with which control), accept it, or another treatment. Write the result here as a table (element or flow, STRIDE category, threat, impact, decision, control or reason).

Facts already known that the threat model has to take into account:

- The dashboard shows **per-meter 15-minute values** (personal data). Analytics and trading may only receive aggregated community data.
- **Every Ingress is reachable from the internet**; HTTP was not yet redirected to HTTPS on 26.11. The AAA rule asks for a login via OctoMesh Identity (OIDC) on every endpoint except health checks.
- **No network isolation between namespaces** until the NetworkPolicies (planned by 15.01.): other namespaces can reach our services inside the cluster.
- If **OctoMesh Identity** is down, logins and service tokens fail (the dashboard keeps showing cached days, see [decisions.md](decisions.md) #11).
- Secrets (OctoMesh client secret, trading API key) are Kubernetes Secrets; **everyone with read rights in the namespace can read them** (e.g. `x` in k9s).
- The OctoMesh client `eg-ttm-api` can also write (role `EnergyCommunityManagement`); the dashboard refuses mutations itself ([decisions.md](decisions.md) #5).
- The trading contract (draft 0.3.1) authenticates the EG with an **API key** per platform, requires an `Idempotency-Key` on `POST /positions`, answers foreign data with `403` and logs every `401`/`403` with a request ID.
- There is **no audit log of the Kubernetes API**; ingress access and group logs go to dash0.

## OWASP Security-by-Design review checklist

The checklist from the lab is in `Infos/27112026/OWASP-SbD-Review-Checklist.xlsx` (39 controls in five domains: architecture, data, reliability, access control, monitoring). Answered so far:

| ID | Control (short) | Our answer |
|---|---|---|
| AS-03 | clear service boundaries, each service owns its data | internal: 3 services (data cache, dashboard, trader); dashboard and trader depend on the data cache. External: depends on OctoMesh (no data without it), trading (we cannot trade without it) and forecasting (we could still buy, but only based on last year's data) |
| AS-04 | no long synchronous chains | one central service on our side (the data cache) |

The sheet also has the columns "Critical" (yes for AS-01 and AS-03) and "old" (yes for AS-01, DM-02, RR-06, AC-01, AC-02, MT-06, MT-07); what "old" means is not noted in the sheet.
