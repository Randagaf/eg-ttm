#!/usr/bin/env bash
# Deploys data cache, dashboard and trader to the FH cluster "cloud-lab" from your own machine
# (docu/operations.md#deploy-to-cloud-lab, docu/decisions.md #47). The cluster API is reachable only
# through the FH VPN, so CI pushes the images and a team member deploys them with this script:
#   - tag: the short commit hash of master on GitHub (the tag CI pushed), or the one given
#   - renders deploy/cloud-lab with that tag and checks that all three images carry it
#   - checks cluster access and the hand-made Secrets, shows what runs now, asks before applying
#   - kubectl apply, waits for the rollout; on failure shows the pods and the last events
# Needs git, kubectl, the FH VPN (or eduroam) and your own kubeconfig ($KUBECONFIG, default
# ~/.kube/cloud-lab). Secrets are never created or changed here (operations.md, step 3).
# Usage (repo root, Git Bash, macOS or Linux): scripts/deploy-cloud-lab.sh [--dry-run] [--yes] [tag]
#   tag        an image tag CI pushed, e.g. an older commit for a rollback (default: latest master)
#   --dry-run  only print the manifests that would be applied; no cluster access
#   --yes      don't ask before applying
# scripts/deploy-cloud-lab.ps1 does the same in PowerShell; keep both in step.
set -euo pipefail

NAMESPACE=grp-eg-ttm
REGISTRY=ghcr.io/randagaf
SERVICES="data-cache dashboard trader"
REMOTE="${DEPLOY_REMOTE:-hub}"   # the GitHub remote (github.com/Randagaf/eg-ttm)
PLACEHOLDER=set-a-pushed-tag     # newTag in deploy/cloud-lab/kustomization.yaml

fail() { echo "error: $*" >&2; exit 1; }

DRY_RUN=false
YES=false
TAG=""
for arg in "$@"; do
  case "$arg" in
    --dry-run) DRY_RUN=true ;;
    --yes) YES=true ;;
    -h|--help) sed -n '2,15p' "$0" | sed 's/^# \{0,1\}//'; exit 0 ;;
    -*) fail "unknown option $arg (see --help)" ;;
    *) [ -z "$TAG" ] || fail "give at most one tag"; TAG="$arg" ;;
  esac
done

cd "$(dirname "$0")/.."

if [ -z "$TAG" ]; then
  git fetch --quiet "$REMOTE" master || fail "cannot fetch master from remote '$REMOTE' (set DEPLOY_REMOTE to the GitHub remote)"
  sha=$(git rev-parse FETCH_HEAD)
  TAG="${sha:0:7}"   # CI tags with the first 7 characters of the commit hash
  echo "Tag $TAG: latest master on $REMOTE ($(git log -1 --format='%cs %s' FETCH_HEAD))" >&2
fi
[[ "$TAG" =~ ^[A-Za-z0-9_][A-Za-z0-9_.-]{0,127}$ ]] || fail "'$TAG' is not a valid image tag"
[ "$TAG" != "$PLACEHOLDER" ] || fail "give a tag CI pushed"

rendered=$(mktemp)
trap 'rm -f "$rendered"' EXIT
kubectl kustomize deploy/cloud-lab | sed "s|^\( *image: $REGISTRY/eg-ttm-[a-z-]*\):$PLACEHOLDER\$|\1:$TAG|" > "$rendered"
# deploy/cloud-lab must name the registry CI pushes to and keep the placeholder tag, or the
# replacement above silently does nothing.
for service in $SERVICES; do
  grep -q "image: $REGISTRY/eg-ttm-$service:$TAG\$" "$rendered" \
    || fail "deploy/cloud-lab does not use $REGISTRY/eg-ttm-$service:$PLACEHOLDER"
done

if $DRY_RUN; then
  cat "$rendered"
  exit 0
fi

if [ -z "${KUBECONFIG:-}" ]; then
  export KUBECONFIG="$HOME/.kube/cloud-lab"
  [ -f "$KUBECONFIG" ] || fail "no kubeconfig: save yours as ~/.kube/cloud-lab or set KUBECONFIG"
fi
context=$(kubectl config current-context 2>/dev/null) || fail "no current context in $KUBECONFIG"

answer=$(kubectl auth can-i create deployments -n "$NAMESPACE" --request-timeout=15s 2>&1) || true
case "$answer" in
  yes) ;;
  no*) fail "context '$context' may not create Deployments in $NAMESPACE (wrong kubeconfig or namespace?)" ;;
  *) echo "$answer" >&2
     fail "cannot reach the cluster of context '$context': connect the FH VPN (the API is reachable from the FH network only)" ;;
esac

# Only the names are printed; the hand-made Secrets are never shown or changed.
missing=""
for secret in eg-ttm-data-cache eg-ttm-dashboard eg-ttm-trader registry-pull; do
  kubectl -n "$NAMESPACE" get secret "$secret" -o name >/dev/null 2>&1 || missing="$missing $secret"
done
[ -z "$missing" ] || fail "Secrets missing in $NAMESPACE:$missing (create them once: docu/operations.md#deploy-to-cloud-lab, step 3)"

echo "Context:   $context" >&2
echo "Namespace: $NAMESPACE" >&2
for service in $SERVICES; do
  current=$(kubectl -n "$NAMESPACE" get deploy "eg-ttm-$service" -o jsonpath='{.spec.template.spec.containers[0].image}' 2>/dev/null) || current="(not deployed)"
  echo "  eg-ttm-$service: $current -> $REGISTRY/eg-ttm-$service:$TAG" >&2
done
if ! $YES; then
  read -r -p "Deploy $TAG? Pods restart (strategy Recreate: short downtime) [y/N] " reply || reply=""
  case "$reply" in y|Y|yes) ;; *) echo "Nothing deployed." >&2; exit 1 ;; esac
fi

kubectl apply -f "$rendered"
for service in $SERVICES; do
  if ! kubectl -n "$NAMESPACE" rollout status "deploy/eg-ttm-$service" --timeout=5m; then
    kubectl -n "$NAMESPACE" get pods -o wide || true
    kubectl -n "$NAMESPACE" get events --sort-by=.lastTimestamp | tail -30 || true
    fail "eg-ttm-$service did not become ready with $TAG (troubleshooting: docu/operations.md#deploy-to-cloud-lab)"
  fi
done
echo "Deployed $TAG to $NAMESPACE. Dashboard: kubectl -n $NAMESPACE port-forward svc/eg-ttm-dashboard 8080:80" >&2
