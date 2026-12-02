#!/usr/bin/env bash
# Builds the images of the data cache and the dashboard and checks them like a deployment would:
#   - both start as a non-root user with a read-only root filesystem
#   - /healthz and /readyz answer 200 (OctoMesh is not needed for that)
#   - the dashboard reads the data cache over its API (status page with settings and calendar)
#   - every page script/stylesheet loads (blazor.web.js makes the pages interactive)
#   - every log line on stdout is JSON, nothing on stderr, no secret or key appears
# Uses a dummy secret, dummy keys and an unreachable OctoMesh; no real credentials involved.
# Usage (repo root, Git Bash or Linux): scripts/container-smoke-test.sh [tag]
set -euo pipefail
# Git Bash on Windows would rewrite /tmp, /data into Windows paths.
export MSYS_NO_PATHCONV=1

TAG="${1:-smoke}"
DATA_IMAGE="eg-ttm-data-cache:$TAG"
WEB_IMAGE="eg-ttm-dashboard:$TAG"
NET="eg-ttm-smoke-$$"
DATA="eg-ttm-data-cache-smoke-$$"
WEB="eg-ttm-dashboard-smoke-$$"
PORT="${SMOKE_PORT:-18080}"
SECRET="smoke-test-dummy-secret"
KEY="smoke-test-dashboard-key-0123456789"

cleanup() {
  docker rm -f "$WEB" "$DATA" >/dev/null 2>&1 || true
  docker network rm "$NET" >/dev/null 2>&1 || true
}
trap cleanup EXIT
fail() {
  echo "FAIL: $*" >&2
  for c in "$DATA" "$WEB"; do echo "--- $c" >&2; docker logs "$c" 2>&1 | tail -20 >&2 || true; done
  exit 1
}

echo "== build $DATA_IMAGE and $WEB_IMAGE"
docker build --quiet -f src/EgTtm.DataCache/Dockerfile -t "$DATA_IMAGE" . >/dev/null
docker build --quiet -f src/EgDashboard.Web/Dockerfile -t "$WEB_IMAGE" . >/dev/null

echo "== run both (read-only root fs, tmpfs /tmp and /data, own network)"
docker network create "$NET" >/dev/null
docker run -d --name "$DATA" --network "$NET" --network-alias data-cache \
  --read-only --tmpfs /tmp --tmpfs /data:uid=1654,gid=1654 \
  -e OctoMesh__ClientSecret="$SECRET" \
  -e OctoMesh__TokenUrl=http://127.0.0.1:9/connect/token \
  -e OctoMesh__AssetsUrl=http://127.0.0.1:9 \
  -e InternalApi__Callers__dashboard="$KEY" \
  "$DATA_IMAGE" >/dev/null
docker run -d --name "$WEB" --network "$NET" -p "127.0.0.1:${PORT}:8080" \
  --read-only --tmpfs /tmp --tmpfs /data:uid=1654,gid=1654 \
  -e DataCache__BaseUrl=http://data-cache:8080 \
  -e DataCache__ApiKey="$KEY" \
  "$WEB_IMAGE" >/dev/null

for image in "$DATA_IMAGE" "$WEB_IMAGE"; do
  user="$(docker inspect --format '{{.Config.User}}' "$image")"
  [ "$user" = "1654" ] || fail "$image user is '$user', expected 1654 (non-root)"
done
echo "ok   both run as user 1654"

for _ in $(seq 1 40); do
  curl -fs "http://127.0.0.1:${PORT}/healthz" >/dev/null 2>&1 && break
  sleep 1
done
curl -fs "http://127.0.0.1:${PORT}/healthz" >/dev/null || fail "dashboard /healthz did not answer"
curl -fs "http://127.0.0.1:${PORT}/readyz" | grep -q '"Healthy"' || fail "dashboard /readyz not healthy"
echo "ok   dashboard /healthz, /readyz"

# The data cache has no published port: ask it through the dashboard's status page.
status=""
for _ in $(seq 1 20); do
  status="$(curl -fs "http://127.0.0.1:${PORT}/status" || true)"
  echo "$status" | grep -q 'eg-ttm-api' && break
  sleep 1
done
echo "$status" | grep -q 'eg-ttm-api' || fail "/status page without the data cache's settings (dashboard → data cache API not working?)"
echo "$status" | grep -q 'latest frozen day ... 20[0-9][0-9]-' || fail "community calendar (Europe/Vienna time zone) not working"
echo "ok   /status page shows the data cache's settings and calendar (API and keys work)"
# The status page also shows the data cache's cache file: it must be on the writable /data volume.
echo "$status" | grep -q '/data/eg-ttm-data-cache.db' || fail "data cache does not use /data/eg-ttm-data-cache.db"
echo "ok   data cache keeps its cache on /data"

# Every script and stylesheet the page references must load (blazor.web.js makes the page interactive).
assets="$(echo "$status" | grep -o -E '(src|href)="[^"]+\.(js|css)"' | sed -E 's/^(src|href)="//; s/"$//')"
echo "$assets" | grep -q 'blazor.web' || fail "page does not reference blazor.web.js"
for asset in $assets; do
  code="$(curl -s -w '%{http_code}' "http://127.0.0.1:${PORT}/${asset#/}" | tail -c 3)"  # no -o /dev/null: breaks under Git Bash
  [ "$code" = "200" ] || fail "asset $asset answers HTTP $code"
done
echo "ok   all $(echo "$assets" | wc -l) scripts/stylesheets of the page load (incl. blazor.web.js)"

sleep 1
for c in "$DATA" "$WEB"; do
  out="$(docker logs "$c" 2>/dev/null)"
  err="$(docker logs "$c" 2>&1 >/dev/null)"
  [ -n "$out" ] || fail "$c: no log output on stdout"
  [ -z "$err" ] || fail "$c: output on stderr: $err"
  if echo "$out" | grep -v '^{' | grep -q .; then fail "$c: non-JSON log line on stdout"; fi
  if echo "$out" | grep -q -e "$SECRET" -e "$KEY"; then fail "$c: a secret or key appears in the logs"; fi
done
docker logs "$DATA" 2>/dev/null | grep -q 'Data cache for tenant eg-ttm' || fail "data cache start-up configuration not logged"
docker logs "$WEB" 2>/dev/null | grep -q 'Dashboard for tenant eg-ttm' || fail "dashboard start-up configuration not logged"
echo "ok   logs of both: JSON lines on stdout, nothing on stderr, no secret or key"

echo "PASS container smoke test ($DATA_IMAGE, $WEB_IMAGE)"
