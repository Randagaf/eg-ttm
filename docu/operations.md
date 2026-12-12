# Operations: data cache, dashboard and trader

How to run, configure and observe our services: locally, as containers, in a local kind cluster and in the FH cluster `cloud-lab` (reached with `kubectl port-forward`, no Ingress for the dashboard while the login is off, [decisions.md](decisions.md) #26; in cloud-lab only AIT's path `/ait/` is public, [Publish the AIT interface](#publish-the-ait-interface)). Design: [architecture.md](architecture.md#target-design-three-services). Tests: [testing.md](testing.md).

| Service | Project | Local port | Reads | Kubernetes |
|---|---|---|---|---|
| **data cache** | `src/EgTtm.DataCache` | 8081 | OctoMesh (the only service with the OctoMesh secret) | `eg-ttm-data-cache` (PVC with the SQLite day cache) |
| **dashboard** | `src/EgDashboard.Web` | 8080 | data cache API, trader API | `eg-ttm-dashboard` (PVC with the Data Protection keys) |
| **trader** | `src/EgTtm.Trader` | 8090 | data cache API, trading platform | `eg-ttm-trader` (PVC with the store and its history) |
| trading platform simulator | `tools/TradingPlatformSimulator` | 5080 | — | optional sidecar of the trader, bound to `127.0.0.1` (kind: on; cloud-lab: off) |

## Prerequisites

| Tool | For | Check |
|---|---|---|
| .NET 11 SDK, **x64** | build, test, run | `dotnet --list-sdks` shows `11.0.1xx` under `C:\Program Files\dotnet` (an x86 SDK under `Program Files (x86)` is the wrong one) |
| Docker | container images, smoke test | `docker version` |
| Microsoft Edge | browser tests (Playwright uses the installed Edge) | — |
| JetBrains Rider (current version) | IDE; opens the `.slnx` solution | — |
| Node.js (optional) | only to re-validate the chart palette with the dataviz validator | `node --version` |
| Client secret of `eg-ttm-api` | reading real data | handed out by the course staff; store it with user-secrets (below) |

Install commands, kind/kubectl and the list of NuGet packages: [README § Prerequisites](../README.md#prerequisites).

## Run locally

The dashboard shows nothing without the data cache, so start both. Data cache and dashboard share the user-secrets store `eg-ttm-dashboard` (same `UserSecretsId`), so each value is set once. The internal key is a local throw-away value of at least 24 characters; the dashboard sends it, the data cache accepts it for caller `dashboard`:

```
dotnet user-secrets set "OctoMesh:ClientSecret" "<secret>" --project src/EgTtm.DataCache            # once
dotnet user-secrets set "InternalApi:Callers:dashboard" "<local key>" --project src/EgTtm.DataCache  # once
dotnet user-secrets set "DataCache:ApiKey" "<same local key>" --project src/EgDashboard.Web          # once
dotnet run --project src/EgTtm.DataCache                                                           # http://localhost:8081
dotnet run --project src/EgDashboard.Web                                                           # http://localhost:8080
```

Generate a key with `openssl rand -base64 32` (Git Bash). `dotnet run` uses the launch profiles: environment `Development` (loads user-secrets, readable log lines). Both listen on localhost only and have **no login**: don't expose them. A secret that was stored for the dashboard before the split (`OctoMesh:ClientSecret`) is used by the data cache as it is.

## Run as containers (local)

```
docker build -f src/EgTtm.DataCache/Dockerfile -t eg-ttm-data-cache:local .
docker build -f src/EgDashboard.Web/Dockerfile -t eg-ttm-dashboard:local .
```

Secrets and keys are never in an image. Set them in your own shell (they stay out of the command line and the shell history if you type them at a prompt), then pass the variables by name:

```
# PowerShell (5.1 and 7; -MaskInput exists only in 7 and 5.1 would echo the secret)
$s = Read-Host -AsSecureString "client secret"
$env:OctoMesh__ClientSecret = [System.Net.NetworkCredential]::new('', $s).Password
$b = New-Object byte[] 32; [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($b)
$env:InternalApi__Callers__dashboard = [Convert]::ToBase64String($b); $env:DataCache__ApiKey = $env:InternalApi__Callers__dashboard
# Git Bash
read -rs -p "client secret: " OctoMesh__ClientSecret && export OctoMesh__ClientSecret
export InternalApi__Callers__dashboard="$(openssl rand -base64 32)" DataCache__ApiKey="$InternalApi__Callers__dashboard"

docker network create eg-ttm
docker run -d --rm --name data-cache --network eg-ttm -e OctoMesh__ClientSecret -e InternalApi__Callers__dashboard -v eg-ttm-data-cache-data:/data eg-ttm-data-cache:local
docker run --rm --network eg-ttm -p 127.0.0.1:8080:8080 -e DataCache__BaseUrl=http://data-cache:8080 -e DataCache__ApiKey eg-ttm-dashboard:local
```

Then open http://localhost:8080. Only the dashboard publishes a port, on the local machine only (no login); the data cache is reachable only inside the Docker network. The named volume `eg-ttm-data-cache-data` keeps the day cache between runs; leave `-v …` out for a throw-away cache.

The images (`src/EgTtm.DataCache/Dockerfile`, `src/EgDashboard.Web/Dockerfile`): multi-stage build with the .NET 11 SDK; runtime `mcr.microsoft.com/dotnet/aspnet:11.0-resolute-chiseled-extra` (Ubuntu chiseled: no shell, no package manager; "extra" brings ICU and tzdata for Europe/Vienna); non-root UID 1654; port 8080; JSON logs on stdout; `/data` as a volume (data cache: `/data/eg-ttm-data-cache.db`; dashboard: Data Protection keys in `/data/keys`). Both work with a read-only root filesystem (`--read-only --tmpfs /tmp`), as Kubernetes runs them. `.dockerignore` keeps `Infos/` (course material and credential files), tests, docs and local caches out of the build context.

The trader and the simulator have their own images (`src/EgTtm.Trader/Dockerfile`, store at `/data/eg-ttm-trader.db`; `tools/TradingPlatformSimulator/Dockerfile`, environment `Development` = dev accounts, listens on `127.0.0.1:5080` only). Run the simulator in the trader's network namespace (`docker run --network container:<trader>`), as the smoke test does; that is the sidecar layout of Kubernetes.

**Check the images** without real credentials: `bash scripts/container-smoke-test.sh` builds all four, runs them on a Docker network and checks that the dashboard reads the data cache and the trader, and that the trader reaches the data cache and the simulator (what else it checks: [testing.md](testing.md#opt-in-tests)). After rebuilding an image, stop the running old containers first and reload the browser page (Ctrl+F5).

## Run in local Kubernetes (kind)

A rehearsal of the later deployment in a Kubernetes cluster running in Docker on your own machine. Step-by-step commands: [README](../README.md#run-in-local-kubernetes-kind). Extra tool: [kind](https://kind.sigs.k8s.io/) (`kind version`; tried with v0.33.0, node image Kubernetes v1.37).

The manifests are split into a base and one overlay per cluster (kustomize):

| File | What it is |
|---|---|
| `deploy/kind/cluster.yaml` | kind cluster with one node (`kind create cluster --name eg-ttm --config deploy/kind/cluster.yaml`) |
| `deploy/kind/kustomization.yaml` | namespace + `deploy/base` into namespace `grp-eg-ttm`, images `eg-ttm-data-cache:local`, `eg-ttm-dashboard:local`, `eg-ttm-trader:local`, `eg-ttm-trading-simulator:local`, component `trading-simulator`: `kubectl apply -k deploy/kind` |
| `deploy/kind/namespace.yaml` | namespace `grp-eg-ttm` with the lab cluster's quota and PodSecurity labels (`enforce: baseline`, `warn: restricted`); only for kind, the lab namespace already exists |
| `deploy/base/data-cache-configmap.yaml` | data cache settings without secrets (`OctoMesh__*`, `Data__CachePath=/data/eg-ttm-data-cache.db`) |
| `deploy/base/data-cache-pvc.yaml` | `eg-ttm-data-cache-data`, 1 GiB `ReadWriteOnce` for the SQLite day cache, default StorageClass (`standard` in kind, `local-path` in the lab) |
| `deploy/base/data-cache-deployment.yaml` | one replica, strategy `Recreate`; Secret `eg-ttm-data-cache`; readiness `/readyz` = cache usable |
| `deploy/base/data-cache-service.yaml` | `ClusterIP` `eg-ttm-data-cache`, port 80 → 8080; cluster-internal only, never behind an Ingress |
| `deploy/base/dashboard-configmap.yaml` | dashboard settings without secrets (`DataCache__BaseUrl=http://eg-ttm-data-cache`, `DataCache__Tenant`, `TraderApi__BaseUrl=http://eg-ttm-trader`, `DataProtection__KeysPath=/data/keys`) |
| `deploy/base/dashboard-pvc.yaml` | `eg-ttm-dashboard-data`, the Data Protection keys (it held the day cache before the split; a PVC cannot shrink) |
| `deploy/base/dashboard-deployment.yaml` | one replica, strategy `Recreate`; Secret `eg-ttm-dashboard`; readiness without external checks |
| `deploy/base/dashboard-service.yaml` | `ClusterIP` `eg-ttm-dashboard`, port 80 → 8080 |
| `deploy/base/trader-configmap.yaml` | trader settings without secrets (`DataCache__BaseUrl`, `Trader__StorePath=/data/eg-ttm-trader.db`, `Trader__RunAtLocalTime`, `Trader__Interval`); no trading platform (see [Trader in Kubernetes](#trader-in-kubernetes)) |
| `deploy/base/trader-pvc.yaml` | `eg-ttm-trader-data`, 1 GiB for the trader's SQLite store and history (not rebuildable: deleting it loses the audit trail) |
| `deploy/base/trader-deployment.yaml` | exactly one replica (two would plan the same day twice), strategy `Recreate`; Secret `eg-ttm-trader`; readiness = store usable |
| `deploy/base/trader-service.yaml` | `ClusterIP` `eg-ttm-trader`, port 80 → 8080; cluster-internal only |
| `deploy/components/trading-simulator/` | optional kustomize component: the simulator as a second container in the trader pod on `127.0.0.1:5080`, and the trader's `TradingPlatform__*` pointing at it with the simulator's fake dev key |

All three Deployments: image set by the overlay (`IfNotPresent`), UID 1654, read-only root filesystem with `emptyDir` `/tmp`, no capabilities, no service account token; requests 100m/256Mi, limits 500m/512Mi; startup and liveness probe `/healthz`, readiness `/readyz`.

- **Secrets** (by hand with `kubectl create secret generic …`, never stored as a file), three internal keys, each known to two services:

  | Secret | Keys | Same value as |
  |---|---|---|
  | `eg-ttm-data-cache` | `OctoMesh__ClientSecret`; `InternalApi__Callers__dashboard`; `InternalApi__Callers__trader` | —; dashboard's `DataCache__ApiKey`; trader's `DataCache__ApiKey` |
  | `eg-ttm-dashboard` | `DataCache__ApiKey`; `TraderApi__ApiKey` | data cache's `…dashboard`; trader's `Trader__Callers__dashboard` |
  | `eg-ttm-trader` | `DataCache__ApiKey`; `Trader__Callers__dashboard`; `Trader__Callers__operator`; later `TradingPlatform__ApiKey` | data cache's `…trader`; dashboard's `TraderApi__ApiKey`; your own (for `POST /api/v1/runs`) |

  Without a Secret the pod stays in `CreateContainerConfigError`; create it and the pod starts by itself.
- **Images:** there is no registry; `kind load docker-image <image>:local --name eg-ttm` copies a local image onto the node. After a rebuild: load again, then `kubectl rollout restart deploy/<name>`.
- **Access:** no Ingress and no NodePort (no login yet). `kubectl port-forward svc/eg-ttm-dashboard 8080:80` listens on `localhost` only; the trader's API with `kubectl port-forward svc/eg-ttm-trader 8090:80`, the simulator with `kubectl port-forward deploy/eg-ttm-trader 5080:5080`.
- The pods meet PodSecurity `restricted`, so applying gives no warnings. The day cache survives pod restarts (PVC) but not `kind delete cluster`.

| Symptom | Cause / fix |
|---|---|
| `CreateContainerConfigError`, `secret "…" not found` | create the named secret (in namespace `grp-eg-ttm`) |
| data cache `CrashLoopBackOff`, log `The ClientSecret field is required` | the secret exists but the value is empty. Typical in PowerShell: `"$OctoMesh__ClientSecret"` is an unset PowerShell variable, the environment variable is `"$env:OctoMesh__ClientSecret"`. Create the secret again (the README's command replaces it), then `kubectl rollout restart deploy/eg-ttm-data-cache` |
| dashboard `CrashLoopBackOff`, log `Invalid configuration … DataCache:ApiKey` or `TraderApi` | `eg-ttm-dashboard` lacks `DataCache__ApiKey` or `TraderApi__ApiKey`, or a key is shorter than 24 characters |
| trader pod `1/2` with the simulator component | the simulator container has no probes; `kubectl logs deploy/eg-ttm-trader -c trading-simulator` |
| trading page shows "No forecast" for the next day | the data cache has no final actuals of the same weekday last week (OctoMesh down, or not allocated yet); the trader tries again on the next run |
| dashboard pages say "The data cache refused the request" | `DataCache__ApiKey` differs from `InternalApi__Callers__dashboard`; fix one Secret, restart that Deployment |
| a removed key is still in a Secret | `kubectl apply` of a `--dry-run` Secret merges and keeps old keys; `kubectl delete secret <name>` first, then create it again |
| `secrets "…" already exists` | plain `kubectl create secret` does not overwrite; use the README's form with `--dry-run=client -o yaml \| kubectl apply -f -` |
| PowerShell prompt shows `-MaskInput client secret:` and the typed secret is visible | Windows PowerShell 5.1 has no `-MaskInput`; use `Read-Host -AsSecureString` as shown above |
| `ErrImagePull` / `ImagePullBackOff` for `…:local` | image not loaded into this cluster: `kind load docker-image …` (with `--name eg-ttm`) |
| `exceeded quota` / `must specify limits` | every container needs `resources.limits`, as in the lab cluster |
| `kind` not found right after installing it | open a new terminal (winget changes `PATH` only for new shells) |

## Deploy to cloud-lab

The FH cluster `cloud-lab` (rules: [lab-platform.md](lab-platform.md#kubernetes-cluster-cloud-lab)). Overlay `deploy/cloud-lab`: `deploy/base` (data cache, dashboard, trader) into namespace `grp-eg-ttm`, images from `ghcr.io` (private packages of a GitHub account) with the pull secret `registry-pull` (patched into every Deployment), no trading platform and no simulator (the trader runs but plans nothing until an IMC host and key exist; [Trader in Kubernetes](#trader-in-kubernetes)), **no Ingress for the dashboard** (no active login yet, so it is reached with `kubectl port-forward` only; AAA rule, [decisions.md](decisions.md) #26); the component `ait` publishes only AIT's path `/ait/` of the data cache ([Publish the AIT interface](#publish-the-ait-interface)). Done by a team member with their own kubeconfig; nothing here needs or stores a secret in the repo.

CI pushes the images of every new `master` to `ghcr.io/randagaf/eg-ttm-*` (private packages; [Images from CI](#images-from-ci)) but does **not** deploy: the cluster API is reachable only from the FH network (VPN or eduroam), not from GitHub (infra team, 12.12.2026; [decisions.md](decisions.md) #47). A team member deploys with the script of step 4. Steps 2 and 3 are the one-time setup, step 1 is only needed when CI can't push. You need: the personal kubeconfig from the infra team saved as `~/.kube/cloud-lab` (never commit or share it), FH VPN or eduroam, kubectl, and for step 1 Docker and a **GitHub account**.

**1 Images to ghcr.io** (only without CI: CI pushes every `master` commit, [decisions.md](decisions.md) #39; this is the manual way of #37). Create a personal access token **(classic)** on GitHub (**Settings → Developer settings → Personal access tokens → Tokens (classic)**) with only the scope `write:packages` (GitHub adds `read:packages`) and a short expiry date; fine-grained tokens do not work for `ghcr.io`. `docker login` asks for the password: paste the token there (it is not shown).

```
# PowerShell
$GITHUB_USER = "<github-user>"          # your GitHub user name, in lower case
$REGISTRY = "ghcr.io/$GITHUB_USER"
$TAG = git rev-parse --short HEAD

# Git Bash
GITHUB_USER=<github-user>               # your GitHub user name, in lower case
REGISTRY=ghcr.io/$GITHUB_USER
TAG=$(git rev-parse --short HEAD)

# both shells
docker login ghcr.io -u $GITHUB_USER
docker build -f src/EgTtm.DataCache/Dockerfile -t "$REGISTRY/eg-ttm-data-cache:$TAG" .
docker build -f src/EgDashboard.Web/Dockerfile -t "$REGISTRY/eg-ttm-dashboard:$TAG" .
docker build -f src/EgTtm.Trader/Dockerfile -t "$REGISTRY/eg-ttm-trader:$TAG" .
docker push "$REGISTRY/eg-ttm-data-cache:$TAG"
docker push "$REGISTRY/eg-ttm-dashboard:$TAG"
docker push "$REGISTRY/eg-ttm-trader:$TAG"
echo $TAG
```

The first push creates the three packages (github.com → your profile → **Packages**); they are **private** and stay so. Use a new tag per version (the short commit hash as above, or e.g. `0.2.0`), never `latest`. The deploy script (step 4) takes images from `ghcr.io/randagaf` only, so push there (`<github-user>` = `randagaf`, or a teammate the owner added on each package under **Package settings → Manage access** with the role `Write`) and deploy the printed tag with `bash scripts/deploy-cloud-lab.sh <tag>`. Leave `newTag` in `deploy/cloud-lab/kustomization.yaml` at its placeholder: the script replaces it.

**2 Connect to the cluster:**

```
# PowerShell
$env:KUBECONFIG = "$HOME\.kube\cloud-lab"
# Git Bash
export KUBECONFIG=~/.kube/cloud-lab

kubectl config view --minify -o jsonpath='{..namespace}'   # our namespace, expected grp-eg-ttm
kubectl auth can-i create deployments -n grp-eg-ttm        # yes
```

If the namespace is not `grp-eg-ttm`, change `namespace:` in `deploy/cloud-lab/kustomization.yaml` (and in this page and [lab-platform.md](lab-platform.md)).

**3 Secrets** (by hand, once; running the commands again replaces them). The four internal keys are generated here and never typed or shown; keep `OPERATOR_KEY` in the shell (or a password manager) to start trader runs. The pull secret uses a second GitHub token (classic) with **only** `read:packages`, from the account that owns the packages (or from a teammate the owner gave `Read` access under **Manage access**):

```
# PowerShell
$s = Read-Host -AsSecureString "client secret"
$env:OctoMesh__ClientSecret = [System.Net.NetworkCredential]::new('', $s).Password
function New-Key { $b = New-Object byte[] 32; [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($b); [Convert]::ToBase64String($b) }
$env:DASHBOARD_KEY = New-Key; $env:TRADER_KEY = New-Key; $env:DASHBOARD_TRADER_KEY = New-Key; $env:OPERATOR_KEY = New-Key
kubectl -n grp-eg-ttm create secret generic eg-ttm-data-cache --from-literal=OctoMesh__ClientSecret="$env:OctoMesh__ClientSecret" --from-literal=InternalApi__Callers__dashboard="$env:DASHBOARD_KEY" --from-literal=InternalApi__Callers__trader="$env:TRADER_KEY" --dry-run=client -o yaml | kubectl apply -f -
kubectl -n grp-eg-ttm create secret generic eg-ttm-dashboard --from-literal=DataCache__ApiKey="$env:DASHBOARD_KEY" --from-literal=TraderApi__ApiKey="$env:DASHBOARD_TRADER_KEY" --dry-run=client -o yaml | kubectl apply -f -
kubectl -n grp-eg-ttm create secret generic eg-ttm-trader --from-literal=DataCache__ApiKey="$env:TRADER_KEY" --from-literal=Trader__Callers__dashboard="$env:DASHBOARD_TRADER_KEY" --from-literal=Trader__Callers__operator="$env:OPERATOR_KEY" --dry-run=client -o yaml | kubectl apply -f -
$t = Read-Host -AsSecureString "ghcr read token"
$env:REGISTRY_TOKEN = [System.Net.NetworkCredential]::new('', $t).Password
kubectl -n grp-eg-ttm create secret docker-registry registry-pull --docker-server=ghcr.io --docker-username=<github-user> --docker-password="$env:REGISTRY_TOKEN" --dry-run=client -o yaml | kubectl apply -f -

# Git Bash
read -rs -p "client secret: " OctoMesh__ClientSecret && export OctoMesh__ClientSecret
DASHBOARD_KEY="$(openssl rand -base64 32)" TRADER_KEY="$(openssl rand -base64 32)"
DASHBOARD_TRADER_KEY="$(openssl rand -base64 32)" OPERATOR_KEY="$(openssl rand -base64 32)"
kubectl -n grp-eg-ttm create secret generic eg-ttm-data-cache --from-literal=OctoMesh__ClientSecret="$OctoMesh__ClientSecret" --from-literal=InternalApi__Callers__dashboard="$DASHBOARD_KEY" --from-literal=InternalApi__Callers__trader="$TRADER_KEY" --dry-run=client -o yaml | kubectl apply -f -
kubectl -n grp-eg-ttm create secret generic eg-ttm-dashboard --from-literal=DataCache__ApiKey="$DASHBOARD_KEY" --from-literal=TraderApi__ApiKey="$DASHBOARD_TRADER_KEY" --dry-run=client -o yaml | kubectl apply -f -
kubectl -n grp-eg-ttm create secret generic eg-ttm-trader --from-literal=DataCache__ApiKey="$TRADER_KEY" --from-literal=Trader__Callers__dashboard="$DASHBOARD_TRADER_KEY" --from-literal=Trader__Callers__operator="$OPERATOR_KEY" --dry-run=client -o yaml | kubectl apply -f -
read -rs -p "ghcr read token: " REGISTRY_TOKEN && export REGISTRY_TOKEN
kubectl -n grp-eg-ttm create secret docker-registry registry-pull --docker-server=ghcr.io --docker-username=<github-user> --docker-password="$REGISTRY_TOKEN" --dry-run=client -o yaml | kubectl apply -f -
```

A pull secret `ghcr-pull` from an earlier version of this page is no longer used: `kubectl -n grp-eg-ttm delete secret ghcr-pull --ignore-not-found`.

Upgrading from the single-service deployment: the old Secret `eg-ttm-dashboard` still holds `OctoMesh__ClientSecret`, and `kubectl apply` keeps keys it does not mention. Run `kubectl -n grp-eg-ttm delete secret eg-ttm-dashboard` before creating it again, so the dashboard no longer has the OctoMesh secret.

**4 Deploy and open** with the deploy script (FH VPN or eduroam on; [decisions.md](decisions.md) #47). Both scripts do the same; run them from the repo root:

```
# Git Bash (also macOS / Linux)
bash scripts/deploy-cloud-lab.sh                   # latest master
bash scripts/deploy-cloud-lab.sh 1a2b3c4           # another pushed tag, e.g. a rollback
bash scripts/deploy-cloud-lab.sh --dry-run         # only print the manifests, no cluster access

# PowerShell (Windows PowerShell 5.1 or pwsh)
powershell -ExecutionPolicy Bypass -File scripts\deploy-cloud-lab.ps1
powershell -ExecutionPolicy Bypass -File scripts\deploy-cloud-lab.ps1 -Tag 1a2b3c4
powershell -ExecutionPolicy Bypass -File scripts\deploy-cloud-lab.ps1 -DryRun

kubectl -n grp-eg-ttm port-forward svc/eg-ttm-dashboard 8080:80     # http://localhost:8080
```

The script:

1. Takes the tag: without one it fetches `master` from the GitHub remote `hub` and uses its first 7 hash characters, the tag CI pushed for it (another remote name: environment variable `DEPLOY_REMOTE`). Deploy a commit only after CI's "Publish images" job for it is green; until then its images don't exist.
2. Renders `deploy/cloud-lab` with that tag in place of the placeholder `set-a-pushed-tag` and stops if any of the three images doesn't carry it. With `--dry-run` / `-DryRun` it prints these manifests and stops.
3. Uses `KUBECONFIG`, or `~/.kube/cloud-lab` when it is not set (the PowerShell script restores your `KUBECONFIG` afterwards). Stops if the cluster can't be reached (VPN), if your account may not create Deployments in `grp-eg-ttm`, or if one of the four Secrets of step 3 is missing (it checks only their names).
4. Shows the context, the images running now and the new ones, and asks before applying (`--yes` / `-Yes` skips the question).
5. Runs `kubectl apply`, waits up to 5 minutes per Deployment for `rollout status`, and on failure prints the pods and the last 30 events.

It never creates, changes or shows a Secret. Watch it with `k9s --readonly` (pods, events, logs; don't open `:secrets` on a shared screen). **Check:** three pods `1/1 Running`, `curl http://localhost:8080/readyz` gives 200 through the port-forward, the overview page shows data, the status page says the last OctoMesh call succeeded, the trading page shows no error about the trader (without a platform it lists no delivery days), `kubectl -n grp-eg-ttm get pvc` shows three PVCs `Bound`, and the trader logs `No trading platform configured` once.

**Quota check** (namespace quota 4 CPU, 8 GiB RAM, 20 GiB storage, 30 pods): `kubectl -n grp-eg-ttm describe resourcequota` shows what the group uses. Ours:

| | CPU requests / limits | Memory requests / limits | Storage | Pods |
|---|---|---|---|---|
| data cache, dashboard, trader (each 100m/500m, 256/512 MiB, 1 GiB) | 300m / 1.5 | 768 MiB / 1.5 GiB | 3 GiB | 3 |
| + simulator sidecar (optional) | +50m / +250m | +128 / +256 MiB | — | — |
| **total with simulator** | 350m / 1.75 | 896 MiB / 1.75 GiB | 3 GiB | 3 |

**Update:** after a merge into `master` and a green CI run, run the deploy script again (strategy `Recreate`: short downtime). **Roll back:** run it with an older tag (the tags are on the packages under github.com/Randagaf → **Packages**). **Remove:** `kubectl delete -k deploy/cloud-lab` (also deletes the PVCs: the cache fills again from OctoMesh, but the **trader's history is lost**). The Secrets stay until deleted by hand.

| Symptom | Cause / fix |
|---|---|
| `Unable to connect to the server` / script: `cannot reach the cluster` | VPN / eduroam missing (the cluster API is reachable from the FH network only), or `KUBECONFIG` points at another cluster |
| script: `no kubeconfig` | save your personal kubeconfig as `~/.kube/cloud-lab` or set `KUBECONFIG` |
| script: `cannot fetch master from remote 'hub'` | your GitHub remote has another name: `DEPLOY_REMOTE=<name>` (PowerShell: `$env:DEPLOY_REMOTE = "<name>"`), or give the tag |
| script: `Secrets missing in grp-eg-ttm` | create them once (step 3) |
| script: `deploy/cloud-lab does not use ghcr.io/randagaf/…` | `newName` was changed or `newTag` is no longer the placeholder `set-a-pushed-tag` in `deploy/cloud-lab/kustomization.yaml` |
| PowerShell: `running scripts is disabled on this system` | start it with `powershell -ExecutionPolicy Bypass -File …` as in step 4 |
| pods in `ImagePullBackOff`, event `not found` / `manifest unknown` | no image with that tag: CI has not pushed this commit yet (wait for the green "Publish images" job) or the tag is mistyped; roll back by running the script with the previous tag |
| `forbidden … in the namespace` | wrong namespace name, see step 2 |
| `docker push` says `denied` / `unauthorized` | token is fine-grained or lacks `write:packages`; a teammate pushing to the owner's packages needs `Write` under **Manage access** |
| `ErrImagePull` / `ImagePullBackOff`, `unauthorized` / `denied` | `registry-pull` missing, wrong user/token, the token lacks `read:packages`, or its account has no access to the packages; `newName` must match the pushed image exactly (lower case) |
| `exceeded quota` | the namespace quota (4 CPU, 8 GiB, 20 GiB, 30 pods) is used up by other pods of the group |
| `CreateContainerConfigError` / `The ClientSecret field is required` | Secret `eg-ttm-data-cache` missing or empty: step 3, then `kubectl -n grp-eg-ttm rollout restart deploy/eg-ttm-data-cache` |
| dashboard says "The data cache refused the request" | the Secrets hold different keys: create all three again in one go (step 3) and restart the Deployments |
| dashboard `CrashLoopBackOff` after the update to three services | `eg-ttm-dashboard` lacks `TraderApi__ApiKey` (the ConfigMap now sets `TraderApi__BaseUrl`): step 3 |
| PVC `Pending` | `local-path` binds when the pod is scheduled (`WaitForFirstConsumer`); check the pod's events |

## Images from CI

Every push to `master` on GitHub (`github.com/Randagaf/eg-ttm`) passes through the workflow [`.github/workflows/ci.yml`](../.github/workflows/ci.yml): after the tests and the container smoke test ([testing.md](testing.md#continuous-integration)), the job **Publish images** builds data cache, dashboard and trader and pushes them as `ghcr.io/randagaf/eg-ttm-<service>:<short sha>` (the first 7 hash characters) with the workflow's own `GITHUB_TOKEN` (no personal token). The packages are private and linked to the repository. The job summary lists the images and the deploy command for this tag.

CI does not deploy ([decisions.md](decisions.md) #47): the cluster API is reachable only from the FH network, and there is no ServiceAccount for CI. After a green run, deploy with the script ([Deploy to cloud-lab](#deploy-to-cloud-lab), step 4). Runs on `master` queue instead of cancelling each other, so an image push is never cut off; only the newest waiting run is kept. **Push the images again** (e.g. after a package was deleted): **Actions → CI → Run workflow** on `master`.

**One-time setup:**

1. **Pull secret:** the Secret `registry-pull` in `grp-eg-ttm` must be able to read `ghcr.io/randagaf/eg-ttm-*` (a classic token with only `read:packages` from the account `Randagaf` or from a person it gave `Read` access to the packages). Create it as in step 3 of [Deploy to cloud-lab](#deploy-to-cloud-lab) with `--docker-username=randagaf`.
2. **Package visibility:** after the first run, check under github.com/Randagaf → **Packages** that the three `eg-ttm-*` packages are **private**.
3. **Left over from the CI deploy** (decision #39, removed): if the GitHub environment `cloud-lab`, its secret `CLOUD_LAB_KUBECONFIG` or the repository variable `CLOUD_LAB_RUNNER` exist, delete them (repository **Settings → Environments** / **Secrets and variables → Actions**).

| Symptom | Cause / fix |
|---|---|
| `denied` on `docker push` in "Publish images" | a package with that name already exists and is not linked to the repository: on the package, **Package settings → Manage Actions access**, add `eg-ttm` with role `Write` |
| pods of a fresh deploy in `ImagePullBackOff`, `unauthorized` / `denied` | `registry-pull` cannot read the `randagaf` packages (setup step 1) |

## Switch on the login

The dashboard logs people in with **OctoMesh Identity (OIDC)**, as the infra AAA rule asks; it is **off** until we have created our OIDC client. With the login on, every page, `/health` and `/metrics` need a logged-in user of tenant `eg-ttm`; only the probes `/healthz` and `/readyz` stay open. Only then may the dashboard get an Ingress.

**Create the OIDC client** (since 11.12. we do it ourselves, course page 13; rules in [lab-platform.md](lab-platform.md#own-oidc-client-course-page-13-11122026)): log out of the Studio and in again once (the role UserManagement must be in the token), then Studio → **Access › Clients** (`https://studio.machasing.com/eg-ttm/identity/clients`) → new client. The dashboard is an app with a server (Blazor Server), so a **confidential** client:

| Field | Value |
|---|---|
| Client ID | `eg-ttm-dashboard` (must start with `eg-ttm`) |
| Client Name | `EG TTM Dashboard` (shown on the login page) |
| Client URI | `https://eg-ttm-dashboard.machasing.com/` |
| Allowed Grant Types | `authorization_code` (the app also uses PKCE) |
| Require Client Secret | **on**, set a generated secret (`openssl rand -base64 32`); it goes only into the Secret below |
| Redirect URIs | `https://eg-ttm-dashboard.machasing.com/signin-oidc` (character for character; for local tests also `http://localhost:8080/signin-oidc`) |
| Post Logout Redirect URIs | `https://eg-ttm-dashboard.machasing.com/signout-callback-oidc` |
| CORS Origins | none (the browser never fetches tokens itself) |
| Scopes | `openid`, `profile` (add `role` once the dashboard checks roles; no `octo_api`: the dashboard never calls OctoMesh) |
| Offline Access | off |
| Auto-provision in child tenants | **off** |
| Roles | none (people act with their own rights) |

The app sends `acr_values=tenant:eg-ttm` (`Authentication:Tenant`) and uses the issuer `https://connect.machasing.com`. Common errors (course page 13): a tenant selection instead of our login page = `acr_values` missing; `The specified 'client_id' is invalid` = client searched in another tenant or a typo; `The specified 'redirect_uri' is not valid` = redirect URI differs (port, trailing `/`, `http`/`https`); no **Access** area or `403` on save = old token without UserManagement (log out and in).

In cloud-lab:

1. Put the client ID into `deploy/cloud-lab/login/kustomization.yaml` (`Authentication__ClientId`; not a secret).
2. Create the Secret with the client secret (hidden prompt as in [Deploy to cloud-lab](#deploy-to-cloud-lab)): `kubectl -n grp-eg-ttm create secret generic eg-ttm-dashboard-oidc --from-literal=Authentication__ClientSecret="$env:OIDC_SECRET" --dry-run=client -o yaml | kubectl apply -f -` (Git Bash: `"$OIDC_SECRET"`).
3. Add `- login` under `components:` in `deploy/cloud-lab/kustomization.yaml` (next to `- ait`), commit it, and after merge and green CI deploy with the script ([Deploy to cloud-lab](#deploy-to-cloud-lab), step 4; a plain `kubectl apply -k deploy/cloud-lab` would roll out the placeholder tag `set-a-pushed-tag`). The component switches the login on and adds the Ingress `eg-ttm-dashboard.machasing.com` (class `nginx`, `force-ssl-redirect`, no `tls:` block).
4. Check from outside the FH VPN: `https://eg-ttm-dashboard.machasing.com/` redirects to `connect.machasing.com`, `http://…` redirects to `https://…`, `/healthz` answers without login, `/metrics` does not.

Locally: `dotnet user-secrets set "Authentication:ClientSecret" "<secret>" --project src/EgDashboard.Web`, then run with `Authentication__Enabled=true` and `Authentication__ClientId=<id>` (only if the client also allows `http://localhost:8080/signin-oidc`).

`Authentication:Enabled` is read once at start-up; the app refuses to start if the final configuration says otherwise than at registration, so the login can never end up silently off.

## Publish the AIT interface

AIT reads the community's 15-minute values from the data cache with `GET /ait/v1/community/profile?from=&to=` (provisional, decision #45; [data-contract.md § 2](data-contract.md#2-analytics-interface-eg--ait), decision #41) with an OctoMesh token of our client `eg-ttm-ait` (the data cache's check: `InternalApi:Tokens:*` in [Configuration](#data-cache-srcegttmdatacache), decision #42). The component `deploy/cloud-lab/ait` adds the Ingress `eg-ttm-ait.machasing.com` that forwards **only** the path prefix `/ait/` to the data cache (class `nginx`, `force-ssl-redirect`, at most 5 requests/s and 10 connections per client IP, request bodies up to 16 KB, no `tls:` block). `/api/v1`, `/health`, `/metrics` and the probes stay cluster-internal. **On** in `deploy/cloud-lab` since 12.12.2026 (`components: [ait]`): the infra team has confirmed that an OctoMesh service token counts as the login of the AAA rule ([lab-platform.md](lab-platform.md#infra-services-and-aaa-rules-service-catalogue-26112026), decision #46). It goes live with the next deploy of `master`. Until the OIDC client `eg-ttm-ait` exists in the Studio (`client_credentials`, secret, no roles; roadmap step 1) every request there is `401`; once it exists, confirm the claim names of its token. To take the route offline again, remove the component and delete the Ingress (`kubectl -n grp-eg-ttm delete ingress eg-ttm-data-cache-ait`; `kubectl apply` does not delete it).

Check from outside the FH VPN after the deploy:

1. `https://eg-ttm-ait.machasing.com/ait/v1/community/profile?from=<yesterday>&to=<yesterday>` with a token of `eg-ttm-ait` (`client_credentials`, `scope=octo_api`, `acr_values=tenant:eg-ttm`): `200`; without a token `401`, with a token of `eg-ttm-api` `401` (and an entry in `EgTtm.DataCache.Access`).
2. `https://eg-ttm-ait.machasing.com/api/v1/status`, `/health` and `/metrics`: `404` from the Ingress (not forwarded).
3. `http://eg-ttm-ait.machasing.com/ait/v1/…` redirects to `https://`.

Every answered AIT request leaves one line in the log category `EgTtm.DataCache.Access`: `AIT read /ait/v1/community/profile <from>..<to> request <id> caller ait: <n> days, <m> not readable`. The data cache logs the Ingress controller as remote address, not AIT's address.

## Trader

`src/EgTtm.Trader` ([architecture.md](architecture.md#daily-flow-of-the-trader)): every `Trader:Interval` it fetches the results of unfinished delivery days and, from `Trader:RunAtLocalTime` (Vienna) on, plans the next delivery day: forecast (simulated: actuals of the same weekday one week earlier from the data cache API), `E_net`, at most one position on the trading platform, corrections only before `closesAt`. Every step is stored with its reason in the SQLite file `Trader:StorePath` (one state per day plus an append-only history).

### Trader in Kubernetes

Deployed with data cache and dashboard (`deploy/base/trader-*.yaml`, Secret `eg-ttm-trader`, see the tables above).

- **Without a trading platform** (cloud-lab until an IMC host and key exist): the trader starts and stays ready, logs `No trading platform configured …` once, its scheduler plans and sends nothing, `POST /api/v1/runs` answers `409 PLATFORM_NOT_CONFIGURED`, and `/health` shows `trading-platform` as Degraded. Nothing fails silently and no request goes anywhere.
- **With a platform:** add `TradingPlatform__Enabled: "true"` and `TradingPlatform__BaseUrl: https://<host>` to `deploy/base/trader-configmap.yaml` (or an overlay patch) and `TradingPlatform__ApiKey` to the Secret `eg-ttm-trader`, then `kubectl rollout restart deploy/eg-ttm-trader`.
- **With the simulator** (kind by default; cloud-lab only for a rehearsal: add `components: [../components/trading-simulator]` and the image `eg-ttm-trading-simulator` to `deploy/cloud-lab/kustomization.yaml`): the simulator runs as a second container in the trader pod on `127.0.0.1:5080` only, so neither other pods nor other namespaces reach it; its dev keys are fake values. Its state is lost with every pod restart.

Demo in kind (`OPERATOR_KEY` is still set in the shell where you created the Secrets; otherwise type it at the hidden prompt):

```
kubectl -n grp-eg-ttm port-forward svc/eg-ttm-trader 8090:80 &              # trader API
kubectl -n grp-eg-ttm port-forward deploy/eg-ttm-trader 5080:5080 &         # simulator in the pod
[ -n "$OPERATOR_KEY" ] || read -rs -p "operator key: " OPERATOR_KEY
curl -X POST -H "X-Api-Key: $OPERATOR_KEY" http://localhost:8090/api/v1/runs                      # plan the next day
curl -X POST -H "X-API-Key: dev-admin-api-key" http://localhost:5080/markets/<day>/close            # settle it
curl -X POST -H "X-Api-Key: $OPERATOR_KEY" "http://localhost:8090/api/v1/runs?deliveryDate=<day>"  # fetch the result
```

Then the dashboard's trading page shows the day as settled (tried on 02.12.2026: demand 94.195 kWh, 13.19 EUR).

### Locally, settings, endpoints and logs

**All four locally** (Git Bash; the data cache and dashboard user-secrets from [Run locally](#run-locally) stay in place; the other keys are local throw-away values, at least 24 characters):

```
dotnet run --project tools/TradingPlatformSimulator                       # :5080
InternalApi__Callers__trader=local-trader-key-0123456789abcdef \
  dotnet run --project src/EgTtm.DataCache                                 # :8081
TraderApi__BaseUrl=http://localhost:8090 TraderApi__ApiKey=local-dashboard-key-0123456789ab \
  dotnet run --project src/EgDashboard.Web                                 # :8080
DataCache__ApiKey=local-trader-key-0123456789abcdef TradingPlatform__ApiKey=dev-eg-ttm-api-key \
Trader__Callers__operator=local-operator-key-0123456789abc Trader__Callers__dashboard=local-dashboard-key-0123456789ab \
  dotnet run --project src/EgTtm.Trader                                    # :8090
curl -X POST -H "X-Api-Key: local-operator-key-0123456789abc" http://localhost:8090/api/v1/runs
curl -X POST -H "X-API-Key: dev-admin-api-key" http://localhost:5080/markets/<day>/close    # settle in the simulator
curl -X POST -H "X-Api-Key: local-operator-key-0123456789abc" "http://localhost:8090/api/v1/runs?deliveryDate=<day>"
```

| Key | Default | Meaning |
|---|---|---|
| `Trader:StorePath` | `cache/eg-ttm-trader.db` | SQLite file (relative to the content root; `/data/…` on a PVC in Kubernetes) |
| `Trader:RunAtLocalTime` | `09:00` | from this Vienna time on, runs plan the next delivery day |
| `Trader:Interval` | `00:15:00` | scheduler interval (≥ 10 s) |
| `Trader:SchedulerEnabled` | `true` | `false`: runs only via `POST /api/v1/runs` |
| `Trader:Forecast` | `Simulated` | `Simulated` (decision #29) or `Ait` (AIT forecast contract v1.0 with the settings `Ait:*` below, decision #44). Stays `Simulated` until AIT gives us a host and our API key |
| `Trader:SimulatedForecastLagDays` | `7` | the simulated forecast for day d uses the actuals of d − this many days |
| `Ait:BaseUrl` | — | AIT forecast service, HTTPS (http only on loopback); required with `Trader:Forecast=Ait` |
| `Ait:ApiKey` | — | **secret**: our community's API key from AIT (`Authorization: Bearer`); Secret `eg-ttm-trader` key `Ait__ApiKey` or user-secrets, never in a repo file |
| `Ait:CommunityId` | `eg-ttm` | `communityId` in the request; must match the key (else `403`) |
| `Ait:PollInterval` / `PollTimeout` | `00:00:02` / `00:00:30` | status requests while the job is `PENDING`; after `PollTimeout` the run gives up and the next run (`Trader:Interval`) asks again with the same `requestId` |
| `Ait:RequestTimeout` | `00:00:30` | per HTTP request |
| `Ait:Fallback` | `Simulated` | while AIT has no usable forecast: `Simulated` = use the simulated forecast, marked with the reason (`fallbackReason`), corrected once AIT answers; `None` = no forecast, status `FORECAST_UNAVAILABLE`, no position |
| `Ait:PlausibleMaxKwh` | `100000` | consumption or production per day above this, negative values, `netKwh` outside [−consumption, production] or `dataUntil` later than D−2: the result is refused (treated like no forecast) |
| `Trader:Callers:dashboard` / `operator` | — | **secret**: keys of the callers of the trader API |
| `DataCache:BaseUrl` / `ApiKey` / `RequestTimeout` | `http://localhost:8081` / — / `00:00:30` | data cache API; the key is **secret** (the data cache's key for caller `trader`) |
| `TradingPlatform:*` | off | trading platform client (`Enabled`, `BaseUrl` HTTPS except loopback, `ApiKey` **secret**, `RequestTimeout`); Development: the local simulator. Off: the trader plans nothing (see above) |
| `Logging:Format` | `json` (`simple` in Development) | log format on stdout |

Endpoints: `/healthz`, `/readyz` (store usable), `/health` (also `trading-platform`: configured or not), `/metrics`, the API in [data-contract.md § 6](data-contract.md#6-internal-api-of-the-trader-v1). Logs: category `EgTtm.Trader.TraderScheduler` (effective configuration at start incl. the forecast source and AIT host, without keys; the warning when no platform is configured), `EgTtm.Trader.TraderService` (every step per delivery day with status), `EgTtm.Trader.AitForecastSource` (job created / done with model version and net / failed / refused result / not reachable; **Error** when AIT refuses our key (`401`/`403`) or our request (`400`)), `EgTtm.Trader.FallbackForecastSource` (warning with the reason when the simulated forecast stands in), `EgTtm.Trader.Access` (refused API calls), `EgTtm.TradingPlatform.TradingPlatformClient` (failed platform calls with request ID). Missing or invalid settings stop the start with one critical log line (exit code 1).

## Local trading platform simulator

`tools/TradingPlatformSimulator` is a trading platform for development and tests that implements the **whole** shared trade contract (`Infos/HandelsplatformAPI.yaml`, draft 0.3.1): login and logout with Bearer tokens, `/me`, registration and the admin's community management (status, credentials, delete), positions, markets, market close with settlement, result, allocations, trades and `/health/*`. It keeps everything in memory: a restart starts again with the configured markets and communities. Never deploy it behind an Ingress or a Service (dev credentials, no persistence); in Kubernetes it only runs as the trader's sidecar on `127.0.0.1` ([Trader in Kubernetes](#trader-in-kubernetes)).

```
dotnet run --project tools/TradingPlatformSimulator        # http://localhost:5080 (environment Development)
```

Dev accounts (only in `tools/TradingPlatformSimulator/appsettings.Development.json`, obviously fake values): admin `admin@simulator.local` with API key `dev-admin-api-key`; community `eg-ttm` (ID `3f6c1c8e-5b1f-4c37-a8b1-1c6d9b9d2a10`) with API key `dev-eg-ttm-api-key`; a second community `eg-other` with `dev-eg-other-api-key`. Example (Git Bash):

```
curl -H "X-API-Key: dev-eg-ttm-api-key" "http://localhost:5080/markets?status=OPEN"
curl -X POST -H "X-API-Key: dev-eg-ttm-api-key" -H "Idempotency-Key: $(uuidgen)" -H "Content-Type: application/json" \
     -d '{"deliveryDate":"<an open day>","type":"OFFER","quantityKwh":42.5}' http://localhost:5080/positions
curl -X POST -H "X-API-Key: dev-admin-api-key" http://localhost:5080/markets/<day>/close     # settle the day
```

How it behaves (all from the contract, details and tests in [testing.md](testing.md)):

- **Markets** are created at start, as the contract expects the operator to do outside the API: one `DAY` market per day from today − `DaysBack` to today + `DaysAhead` (Vienna). `closesAt` is the day before delivery at `ClosesAtLocalTime` (Vienna); if that is already past at start (historical market runs), start + `LateMarketWindow`. Days in `QuarterHourDates` are `QUARTER_HOUR` markets.
- **Settlement** when the admin calls `POST /markets/{d}/close`: OPEN positions become CLOSED (REJECTED for a community that is not ACTIVE), then the reference rule of group 1 with fixed prices: pro rata on oversupply (rounded down to 0.001 kWh, the rest by `createdAt`), demands covered from offers and the reserve plant, every amount rounded commercially per trade; result, allocations and trades are stored in one step (`SETTLED`, answer 200). A day in `FailFirstSettlementOf` fails at the first attempt (`FAILED`, answer 202, poll `GET /markets/{d}`); calling close again retries.
- **Rules:** the contract's check order (401 → 429 → 403 → idempotency → 400 → 404 → 403 own resource → 409), idempotency per identity (same key and same JSON content: the stored answer, also after `closesAt`; other content: `409 IDEMPOTENCY_KEY_REUSED`), one position per community, day and interval, `MARKET_CLOSED` from `closesAt`, tenant separation (a community sees only its own data, foreign IDs 403), `X-Request-Id` and `Api-Version` on every answer, API keys and passwords stored only as hashes, rate limit and lockout after failed logins on the public endpoints (`429` with `Retry-After`).
- **Access log:** every 401 and 403 is logged (category `TradingPlatformSimulator.Access`) with request ID, time, identity, endpoint and target community, never with credentials.

| Key (section `Simulator`) | Default | Meaning |
|---|---|---|
| `Admin:Email` / `Password` / `ApiKey` | — | the operator's account (Development only) |
| `Communities:n:Id`, `Email`, `CommunityCode`, `Name`, `Status`, `ApiKey`, `Password` | — | communities known at start (the API can register more) |
| `Markets:DaysBack` / `DaysAhead` | `7` / `3` | which delivery days get a market |
| `Markets:ClosesAtLocalTime` / `LateMarketWindow` | `12:00` / `01:00:00` | `closesAt` rule, see above |
| `Markets:QuarterHourDates:n` | — | days with `QUARTER_HOUR` markets |
| `Prices:BuyEurPerKwh` / `SellEurPerKwh` / `ReserveEurPerKwh` | `0.10` / `0.14` / `0.20` | fixed prices (reference example of the contract) |
| `Reserve:CapacityKwh` | — (enough) | reserve capacity per interval; less gives `PARTIAL` / `UNAVAILABLE` and `RESERVE_SHORTAGE` |
| `RateLimit:PermitLimit` / `Window` / `MaxFailedLogins` / `Lockout` | `20` / `00:01:00` / `5` / `00:01:00` | limits of login and registration |
| `TokenLifetime` | `01:00:00` | validity of Bearer tokens (`expiresIn`) |
| `FailFirstSettlementOf:n` | — | days whose first settlement fails |

## Configuration

`appsettings.json` of each service, overridable by environment variables (`Section__Key`, e.g. `OctoMesh__ClientSecret`). Invalid or missing settings stop a service at start-up with one critical log line (`Invalid configuration, the … does not start: …`) and exit code 1. The trader's keys: [Trader](#trader); the simulator's: [Local trading platform simulator](#local-trading-platform-simulator).

### Data cache (`src/EgTtm.DataCache`)

| Key | Default | Meaning |
|---|---|---|
| `OctoMesh:Tenant` | `eg-ttm` | tenant, bound into every token |
| `OctoMesh:ClientId` | `eg-ttm-api` | service client (`client_credentials`) |
| `OctoMesh:ClientSecret` | — | **secret**: user-secrets locally, environment variable or Kubernetes Secret `eg-ttm-data-cache` otherwise; never in a file in the repo |
| `OctoMesh:TokenUrl` | `https://connect.machasing.com/connect/token` | identity service |
| `OctoMesh:AssetsUrl` | `https://assets.machasing.com` | GraphQL at `{AssetsUrl}/tenants/{Tenant}/GraphQL` |
| `OctoMesh:QuarterHourArchiveId` | `ec0000000000000000000a01` | archive with the 15-minute values |
| `OctoMesh:AttemptTimeout` / `TotalTimeout` | `00:00:30` / `00:01:30` | per HTTP attempt / per call incl. retries |
| `OctoMesh:RetryAttempts` / `RetryDelay` | `3` / `00:00:02` | retries for network errors, 5xx, 408, 429 (exponential, jitter) |
| `OctoMesh:TokenRefreshMargin` | `00:01:00` | renew the token this long before it expires |
| `OctoMesh:TokenFailureCooldown` | `00:00:10` | after a failed token request, further requests fail at once for this long instead of each trying again |
| `Data:CacheEnabled` | `true` | keep frozen, complete days in SQLite |
| `Data:CachePath` | `cache/eg-ttm-data-cache.db` | SQLite file, relative to the content root (`src/EgTtm.DataCache` with `dotnet run`), not in git; `/data/…` in containers |
| `Data:CutOff` | `06:00` | local time on d+1 from which day d is frozen |
| `Data:ShortCacheDuration` | `00:01:00` | reuse of live data (open days) |
| `Data:MasterDataCacheDuration` | `00:05:00` | reuse of the metering point list |
| `Data:MaxRangeDays` / `MaxParallelQueries` | `92` / `4` | largest date range per request / parallel OctoMesh queries |
| `InternalApi:Callers:dashboard` / `InternalApi:Callers:trader` | — (no caller: every API request 401) | **secret**: key of each service that calls the API `/api/v1` (at least 24 characters, each different); Kubernetes Secret or user-secrets, never in a repo file. Generate e.g. with `openssl rand -base64 32` |
| `InternalApi:Tokens:Clients:ait` | `eg-ttm-ait` | OctoMesh client whose access tokens make the caller `ait` (AIT, decision #41); not secret. Must start with `{Tenant}-`. Empty = no token caller: every `Authorization: Bearer` request 401, the issuer is never asked. Only `ait` may use a token |
| `InternalApi:Tokens:Issuer` | `https://connect.machasing.com/` | must equal the token's `iss`; discovery document and signing keys come from `{Issuer}.well-known/openid-configuration`. https only (http only on loopback, for tests) |
| `InternalApi:Tokens:Tenant` | `eg-ttm` | the token's tenant claim must have this value |
| `InternalApi:Tokens:TenantClaim` / `ClientIdClaim` | `tenant_id` / `client_id` | claim names; `tenant_id` is documented by OctoMesh, `client_id` is the usual name and is confirmed with the first real token (roadmap step 1) |
| `InternalApi:Tokens:Audience` | — (not checked) | when set, the token's `aud` must contain it |
| `InternalApi:Tokens:ClockSkew` | `00:01:00` | tolerance for `exp`/`nbf` (0 to 5 minutes) |
| `Logging:Format` | `json` (`simple` in Development) | log format on stdout |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | — | when set, metrics and traces are also exported via OTLP. In cloud-lab the cluster sets it for dash0: **never set it in our manifests** ([dash0](#dash0-cloud-lab)) |

### Dashboard (`src/EgDashboard.Web`)

The dashboard has no OctoMesh client and no OctoMesh secret: all data comes from the data cache.

| Key | Default | Meaning |
|---|---|---|
| `DataCache:BaseUrl` | `http://localhost:8081` | data cache service; in Kubernetes `http://eg-ttm-data-cache` |
| `DataCache:ApiKey` | — | **secret**: the data cache's key for caller `dashboard` (at least 24 characters); Kubernetes Secret `eg-ttm-dashboard` |
| `DataCache:Tenant` | `eg-ttm` | shown on pages (the tenant itself is fixed by the data cache's client) |
| `DataCache:CutOff` | `06:00` | the community calendar (which day is frozen); keep it equal to the data cache's `Data:CutOff` |
| `DataCache:RequestTimeout` | `00:01:00` | timeout per data cache call (a cold range can take several OctoMesh queries) |
| `TraderApi:BaseUrl` | — (page "Trading" says: no trader connected) | trader service, e.g. `http://localhost:8090` or the trader's Kubernetes service |
| `TraderApi:ApiKey` | — | **secret**: the trader's key for caller `dashboard` (at least 24 characters; required when `BaseUrl` is set) |
| `TraderApi:RequestTimeout` | `00:00:15` | timeout of the trader API |
| `Authentication:Enabled` | `false` | login via OctoMesh Identity (OIDC); read at start-up ([Switch on the login](#switch-on-the-login)) |
| `Authentication:Authority` | `https://connect.machasing.com` | OIDC issuer (discovery document); HTTPS required |
| `Authentication:Tenant` | `eg-ttm` | sent as `acr_values=tenant:<tenant>` |
| `Authentication:ClientId` | — | our OIDC client (e.g. `eg-ttm-dashboard`, created in the Studio: [Switch on the login](#switch-on-the-login)); required when the login is on |
| `Authentication:ClientSecret` | — | **secret**: user-secrets locally, Kubernetes Secret `eg-ttm-dashboard-oidc`; required when the login is on |
| `Authentication:Scopes` | `openid profile` | requested scopes |
| `DataProtection:KeysPath` | — (in containers `/data/keys`) | folder for the keys of the login cookie and Blazor circuits; on the volume they survive pod restarts |
| `Logging:Format` | `json` (`simple` in Development) | log format on stdout |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | — | as for the data cache |

The trading-platform client is the library `src/EgTtm.TradingPlatform`, hosted by the trader ([architecture.md](architecture.md#target-design-three-services)). Its settings (section `TradingPlatform`: `Enabled` default `false`, `BaseUrl` HTTPS except loopback, `ApiKey` **secret**, `RequestTimeout` default `00:00:30`, at most five minutes) are validated at the trader's start-up; the API key comes from user-secrets or a Kubernetes Secret and is never logged. The client does not retry by itself; a caller that retries a position submission must reuse the same `Idempotency-Key`.

## Endpoints

Every service has the same operations endpoints (shared library `src/EgTtm.Hosting`):

| Path | Purpose | Answer |
|---|---|---|
| `/healthz` | liveness: the process answers | always 200, no checks; no login needed |
| `/readyz` | readiness | data cache: 200, or 503 if the SQLite file cannot be opened; dashboard: no checks (an outage of the data cache shows as a banner, not as an unready pod); trader: store usable (not the platform, not the data cache) |
| `/health` | all checks for people | data cache: `cache`, `octomesh` (outcome of the **last** call, Degraded after a failure; never calls OctoMesh itself); dashboard: `data-cache` (outcome of the last call); trader: `store`, `trading-platform` (Degraded when none is configured) |
| `/metrics` | Prometheus text format | see Metrics |

Service-specific:

| Service | Path | Purpose |
|---|---|---|
| data cache | `/api/v1/...` | internal API for the trader and the dashboard ([data-contract.md § 5](data-contract.md#5-internal-api-of-the-data-cache-v1)); needs `X-Api-Key` of a caller allowed on the endpoint, 401/403 otherwise. `GET /api/v1/status` and `POST /api/v1/cache/clear` are for the dashboard's status page only |
| dashboard | `/signin-oidc`, `/signout-callback-oidc` | OIDC callbacks, only with the login on |
| dashboard | `POST /logout` | ends the session here and at OctoMesh Identity, only with the login on (button in the header) |
| trader | `/api/v1/...` | [data-contract.md § 6](data-contract.md#6-internal-api-of-the-trader-v1) |

With the login on, every dashboard path except `/healthz` and `/readyz` redirects to OctoMesh Identity when nobody is logged in (pages, `/health` and `/metrics` included).

OctoMesh is deliberately **not** part of any readiness: if the identity service or GraphQL is down, the data cache stays in service and still serves cached days; the dashboard shows the error.

## Logs

All logs go to **stdout**, nothing to files or stderr. Default format: one JSON object per line (`Timestamp` in UTC, `LogLevel`, `Category`, `Message`, `State`, `Scopes`), ready for container log collectors. Locally (Development) readable single lines.

Worth knowing:

| Service | Category | When |
|---|---|---|
| data cache | `EgTtm.DataCache.StartupConfigurationLogger` | at start: tenant, client, URLs, cache path, cut-off, names of the API callers, token callers with their client ID and the issuer (never a secret or key) |
| data cache | `EgDashboard.OctoMesh.AccessTokenProvider` | token issued / rejected (OAuth error code) / identity unreachable |
| data cache | `EgDashboard.OctoMesh.GraphQlClient` | failed queries with operation, HTTP status, GraphQL error code |
| data cache | `EgTtm.DataCache.Data.EnergyDataService` | failed reads; frozen days that stay live because they are incomplete |
| data cache | `EgTtm.DataCache.Data.SqliteDayCache` | cache opened, cleared, unreadable entries |
| data cache | `EgTtm.DataCache.Access` | every rejected API request (401/403) with request ID, caller, reason (e.g. `API key`, `token expired`, `token of tenant eg-other`, `token of client eg-ttm-api`, `signature not valid`), endpoint and remote address, never the key or token: evidence for the security test "foreign access is rejected and logged"; at level Error when a token cannot be checked because the issuer's keys are unreachable (503); also who cleared the cache |
| dashboard | `EgDashboard.Web.Hosting.StartupConfigurationLogger` | at start: tenant, data cache URL, trader URL, login on/off (never a key) |
| dashboard | `EgDashboard.Web.Data.DataCacheClient` | data cache refused a call or is not reachable, with the request ID |
| dashboard | `EgDashboard.Web.Trading.TraderClient` | trader API refused or not reachable, with the request ID |
| trader | `EgTtm.Trader.TraderScheduler`, `…TraderService`, `…Access` | see [Trader](#trader) |
| simulator | `TradingPlatformSimulator.Access` | every 401/403 of the simulator, see below |

Tokens, the OctoMesh client secret, the internal API keys and the trading-platform API key are never logged. The request ID that the dashboard sends (`X-Request-Id`) appears in the data cache's log too, so a failed page can be followed into the data cache.

## Metrics

OpenTelemetry with ASP.NET Core, HttpClient and runtime metrics in every service; resource `service.name` = `eg-ttm-data-cache`, `eg-ttm-dashboard` or `eg-ttm-trader`. The data cache adds:

| Metric (Prometheus name) | Tags | Meaning |
|---|---|---|
| `eg_ttm_data_cache_cache_hits_total` | `kind` | days served from SQLite |
| `eg_ttm_data_cache_cache_misses_total` | `kind` | frozen days not in SQLite yet |
| `eg_ttm_data_cache_octomesh_calls_total` | `kind`, `outcome` (`success`/`error`) | data requests to OctoMesh |

### dash0 (cloud-lab)

In cloud-lab the logs, pod metrics and traces of all three services go to **dash0** without anything in our manifests (infra guide of 07.12.2026, summary in [lab-platform.md](lab-platform.md#kubernetes-cluster-cloud-lab)): log in at `https://app.dash0.com` with your personal account and choose the dataset `grp-eg-ttm`. Logs: our JSON lines from stdout (only Information and above arrive; DEBUG/TRACE are dropped, use `kubectl logs`). Dashboard "Gruppen-Übersicht": CPU, memory, quota, restarts, log errors. Service names: `eg-ttm-data-cache`, `eg-ttm-dashboard`, `eg-ttm-trader`. Kept for 30 days, until 28.02.2027.

The cluster injects an OpenTelemetry agent into new or changed pods and sets `OTEL_EXPORTER_OTLP_ENDPOINT`; never set that variable ourselves (it would switch the agent off). Because our services also switch on their own OTLP export when the variable is set (`AddServiceTelemetry`), check after the first deploy (roadmap WP-24) that dash0 shows each request **once** and that the agent works with the chiseled image and its read-only root filesystem; if traces arrive twice, either our own export or the agent (label `dash0.com/enable: "false"` on the Deployment) has to go.

#### Our dash0 dashboard

[`deploy/dash0/eg-ttm-dashboard.json`](../deploy/dash0/eg-ttm-dashboard.json) is our own dashboard "EG TTM: services" in the Perses format that dash0 uses (decision #48). It is not part of any kustomize overlay and is not applied to the cluster. Our accounts are read-only, so someone with write access to the dataset (the infra team, or we once we get it) imports it: in dash0 **Dashboards → Create → New dashboard → Edit as JSON**, choose the file, **Apply**, **Save**, with dataset `grp-eg-ttm` selected. After a change made in the dash0 UI, export it again (**More actions → Download as JSON**) and commit it to this file, so the file stays the source.

Default time range 24 h, refresh every minute. The sections:

| Section | Panels | Source |
|---|---|---|
| At a glance | API requests, 5xx, p95 response time (warning 1 s, red above **2 s** = course load test R-IN-10), refused calls 401/403, error logs, failed OctoMesh calls | `http.server.request.duration`, `dash0.logs`, `eg_ttm.data_cache.octomesh.calls` |
| HTTP API (incoming) | requests and p95 per service, responses by status code, refused calls (401/403) by route (mandatory security test: the reason is in the `*.Access` log), p95 by route | `http.server.request.duration` |
| AIT interface | requests to `/ait/v1/…` by status (`401` until the client `eg-ttm-ait` exists), p95 | `http.server.request.duration`, `http_route` `/ait/…` |
| Outgoing calls | calls and p95 per calling service and target host (OctoMesh, AIT, trading platform, our own services), failed calls (4xx/5xx, or no answer with its `error.type`) | `http.client.request.duration` |
| Data cache and OctoMesh | OctoMesh calls by kind and outcome, SQLite cache hits and misses | `eg_ttm.data_cache.*` (see [Metrics](#metrics)) |
| Errors and logs | WARN/ERROR/FATAL log lines per Deployment, spans with status ERROR per service, .NET exceptions by type | `dash0.logs`, `dash0.spans`, `dotnet.exceptions` |
| .NET runtime | working set per service (lines at 384 MiB and at the 512 MiB pod limit), CPU cores per service | `dotnet.process.memory.working_set`, `dotnet.process.cpu.time` |

All request panels leave out `/healthz`, `/readyz`, `/health` and `/metrics` (the kubelet's probes would drown the real traffic). CPU, memory per pod, quota and restarts are in the infra team's dashboard "Gruppen-Übersicht" and are not repeated here.

The queries follow dash0's PromQL conventions: an OTel metric is selected by `otel_metric_name` with its dotted name, attributes are labels with `_` instead of `.` (`service_name`, `http_route`, `http_response_status_code`), histograms are used with `histogram_count` and `histogram_quantile`, and every regex is written so it means the same whether dash0 anchors it or not. Check after the import (roadmap WP-24): if a panel stays empty although its service has traffic, open it with **Edit** and look up the metric and label names in dash0's metric explorer (they depend on how the injected agent and our own export arrive). If the request counts are **twice** what they should be, both the agent and our own OTLP export send the same metrics (see above).

## Troubleshooting

| Symptom | Cause / fix |
|---|---|
| data cache: `Invalid configuration … ClientSecret` at start | secret missing: `dotnet user-secrets set … --project src/EgTtm.DataCache` (Development) or `OctoMesh__ClientSecret` |
| dashboard: `Invalid configuration … DataCache:ApiKey` at start | key missing or shorter than 24 characters: user-secrets `DataCache:ApiKey` or `DataCache__ApiKey` |
| every page: "The data cache service could not be reached" | data cache not running, or `DataCache:BaseUrl` wrong (locally `http://localhost:8081`) |
| every page: "The data cache refused the request" | `DataCache:ApiKey` is not the data cache's `InternalApi:Callers:dashboard`; the data cache logs the 401 under `EgTtm.DataCache.Access` |
| trader: `AIT refused our API key with HTTP 401/403` | `Ait:ApiKey` wrong or expired, or `Ait:CommunityId` does not belong to the key; fix the Secret `eg-ttm-trader` (`Ait__ApiKey`) and restart the trader |
| trading page: "AIT forecast missing" | the reason is in the banner and the day's history: `does not know community eg-ttm yet` = AIT has no master data of ours (our daily-totals interface, roadmap WP-10); `still pending` = AIT is slow, the next run asks again; `refused` = implausible result; `not reachable` / `HTTP 5xx` = AIT outage |
| AIT gets `401` from the data cache | the reason is in the data cache's `EgTtm.DataCache.Access` log: `token of client …` (wrong client or `InternalApi:Tokens:Clients:ait`), `token of tenant …` (token requested without `acr_values=tenant:eg-ttm`), `token expired`, `wrong issuer`, `wrong audience`, `signature not valid`; `both an API key and an Authorization header` |
| AIT gets `503 UPSTREAM_ERROR` (`upstreamKind` `Identity`) | the data cache cannot fetch the signing keys from `InternalApi:Tokens:Issuer` (identity down, or wrong issuer URL); the Error log names the issuer |
| `Token request rejected: HTTP 400 (invalid_client)` (data cache log) | wrong client id or secret, or tenant |
| `Identity service connect.machasing.com unavailable: HTTP 503` | outage of the identity service (seen on 15.11.2026); cached days still show, retry later |
| `OctoMesh refused …: HTTP 401/403` | client lacks a role (`StreamDataReader`) or tenant mismatch |
| `GraphQL error … ASSET1004` | query does not match the archive; see [data-contract.md § 4](data-contract.md#4-octomesh-graphql-read-our-own-tenant) |
| days without G.03/P.01T, quality "gaps" | D+1 allocation not (yet) written in OctoMesh; those days stay live and are not cached |
| page loads but no button, filter or chart hover reacts | `_framework/blazor.web.js` is not served (HTTP 404), so the interactive connection never starts. Happened with an image built with `publish --no-restore` (fixed in the Dockerfile); `scripts/container-smoke-test.sh` checks it |
| `dotnet`: SDK 11 not found, or tests fail to start | the `dotnet` on PATH has no x64 SDK 11; see Prerequisites |
| Rider does not open `EG-TTM.slnx` | update Rider (the `.slnx` format needs a current version) |
| old numbers after a simulation reset | status page → Clear cache (the data cache empties its SQLite file), or delete the file while the data cache is stopped |
