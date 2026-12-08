#!/usr/bin/env bash
# Builds the images of data cache, dashboard, trader and trading platform simulator and checks them
# like a deployment would:
#   - all start as a non-root user with a read-only root filesystem
#   - /healthz and /readyz answer 200 (OctoMesh is not needed for that)
#   - the dashboard reads the data cache over its API (status page with settings and calendar)
#   - the trader reaches the simulator over loopback (sidecar layout, as in Kubernetes) and the data
#     cache with its own key; the dashboard's trading page reads the trader
#   - every page script/stylesheet loads (blazor.web.js makes the pages interactive)
#   - every log line on stdout is JSON, nothing on stderr, no secret or key appears
# Uses a dummy secret, dummy keys, the simulator's fake dev accounts and an unreachable OctoMesh;
# no real credentials involved.
# Usage (repo root, Git Bash or Linux): scripts/container-smoke-test.sh [tag]
set -euo pipefail
# Git Bash on Windows would rewrite /tmp, /data into Windows paths.
export MSYS_NO_PATHCONV=1

TAG="${1:-smoke}"
DATA_IMAGE="eg-ttm-data-cache:$TAG"
WEB_IMAGE="eg-ttm-dashboard:$TAG"
TRADER_IMAGE="eg-ttm-trader:$TAG"
SIM_IMAGE="eg-ttm-trading-simulator:$TAG"
NET="eg-ttm-smoke-$$"
DATA="eg-ttm-data-cache-smoke-$$"
WEB="eg-ttm-dashboard-smoke-$$"
TRADER="eg-ttm-trader-smoke-$$"
SIM="eg-ttm-trading-simulator-smoke-$$"
PORT="${SMOKE_PORT:-18080}"
TRADER_PORT="${SMOKE_TRADER_PORT:-18090}"
SECRET="smoke-test-dummy-secret"
KEY="smoke-test-dashboard-key-0123456789"
TRADER_KEY="smoke-test-trader-key-0123456789ab"
DASHBOARD_TRADER_KEY="smoke-test-dashboard-trader-key-0123"
OPERATOR_KEY="smoke-test-operator-key-0123456789a"

cleanup() {
  docker rm -f "$WEB" "$SIM" "$TRADER" "$DATA" >/dev/null 2>&1 || true
  docker network rm "$NET" >/dev/null 2>&1 || true
}
trap cleanup EXIT
fail() {
  echo "FAIL: $*" >&2
  for c in "$DATA" "$WEB" "$TRADER" "$SIM"; do echo "--- $c" >&2; docker logs "$c" 2>&1 | tail -20 >&2 || true; done
  exit 1
}

echo "== build $DATA_IMAGE, $WEB_IMAGE, $TRADER_IMAGE and $SIM_IMAGE"
docker build --quiet -f src/EgTtm.DataCache/Dockerfile -t "$DATA_IMAGE" . >/dev/null
docker build --quiet -f src/EgDashboard.Web/Dockerfile -t "$WEB_IMAGE" . >/dev/null
docker build --quiet -f src/EgTtm.Trader/Dockerfile -t "$TRADER_IMAGE" . >/dev/null
docker build --quiet -f tools/TradingPlatformSimulator/Dockerfile -t "$SIM_IMAGE" . >/dev/null

echo "== run all (read-only root fs, tmpfs /tmp and /data, own network)"
docker network create "$NET" >/dev/null
docker run -d --name "$DATA" --network "$NET" --network-alias data-cache \
  --read-only --tmpfs /tmp --tmpfs /data:uid=1654,gid=1654 \
  -e OctoMesh__ClientSecret="$SECRET" \
  -e OctoMesh__TokenUrl=http://127.0.0.1:9/connect/token \
  -e OctoMesh__AssetsUrl=http://127.0.0.1:9 \
  -e InternalApi__Callers__dashboard="$KEY" \
  -e InternalApi__Callers__trader="$TRADER_KEY" \
  "$DATA_IMAGE" >/dev/null
# Scheduler off: the check below starts the one run itself.
docker run -d --name "$TRADER" --network "$NET" --network-alias trader -p "127.0.0.1:${TRADER_PORT}:8080" \
  --read-only --tmpfs /tmp --tmpfs /data:uid=1654,gid=1654 \
  -e DataCache__BaseUrl=http://data-cache:8080 \
  -e DataCache__ApiKey="$TRADER_KEY" \
  -e Trader__Callers__dashboard="$DASHBOARD_TRADER_KEY" \
  -e Trader__Callers__operator="$OPERATOR_KEY" \
  -e Trader__SchedulerEnabled=false \
  -e TradingPlatform__Enabled=true \
  -e TradingPlatform__BaseUrl=http://127.0.0.1:5080 \
  -e TradingPlatform__ApiKey=dev-eg-ttm-api-key \
  "$TRADER_IMAGE" >/dev/null
# The simulator shares the trader's network namespace, like the sidecar in deploy/components/trading-simulator.
docker run -d --name "$SIM" --network "container:$TRADER" --read-only --tmpfs /tmp "$SIM_IMAGE" >/dev/null
docker run -d --name "$WEB" --network "$NET" -p "127.0.0.1:${PORT}:8080" \
  --read-only --tmpfs /tmp --tmpfs /data:uid=1654,gid=1654 \
  -e DataCache__BaseUrl=http://data-cache:8080 \
  -e DataCache__ApiKey="$KEY" \
  -e TraderApi__BaseUrl=http://trader:8080 \
  -e TraderApi__ApiKey="$DASHBOARD_TRADER_KEY" \
  "$WEB_IMAGE" >/dev/null

for image in "$DATA_IMAGE" "$WEB_IMAGE" "$TRADER_IMAGE" "$SIM_IMAGE"; do
  user="$(docker inspect --format '{{.Config.User}}' "$image")"
  [ "$user" = "1654" ] || fail "$image user is '$user', expected 1654 (non-root)"
done
echo "ok   all run as user 1654"

for _ in $(seq 1 40); do
  curl -fs "http://127.0.0.1:${PORT}/healthz" >/dev/null 2>&1 && curl -fs "http://127.0.0.1:${TRADER_PORT}/healthz" >/dev/null 2>&1 && break
  sleep 1
done
curl -fs "http://127.0.0.1:${PORT}/healthz" >/dev/null || fail "dashboard /healthz did not answer"
curl -fs "http://127.0.0.1:${PORT}/readyz" | grep -q '"Healthy"' || fail "dashboard /readyz not healthy"
curl -fs "http://127.0.0.1:${TRADER_PORT}/healthz" >/dev/null || fail "trader /healthz did not answer"
curl -fs "http://127.0.0.1:${TRADER_PORT}/readyz" | grep -q '"Healthy"' || fail "trader /readyz not healthy (store on /data?)"
echo "ok   dashboard and trader /healthz, /readyz"

# The data cache has no published port: ask it through the dashboard's status page.
status=""
for _ in $(seq 1 20); do
  status="$(curl -fs "http://127.0.0.1:${PORT}/status" || true)"
  grep -q 'eg-ttm-api' <<<"$status" && break
  sleep 1
done
grep -q 'eg-ttm-api' <<<"$status" || fail "/status page without the data cache's settings (dashboard → data cache API not working?)"
grep -q 'latest frozen day ... 20[0-9][0-9]-' <<<"$status" || fail "community calendar (Europe/Vienna time zone) not working"
echo "ok   /status page shows the data cache's settings and calendar (API and keys work)"
# The status page also shows the data cache's cache file: it must be on the writable /data volume.
grep -q '/data/eg-ttm-data-cache.db' <<<"$status" || fail "data cache does not use /data/eg-ttm-data-cache.db"
echo "ok   data cache keeps its cache on /data"

# One trader run: the market comes from the simulator over loopback; the forecast needs the data
# cache, which answers with the trader's key but has no OctoMesh here, so the defined outcome is
# FORECAST_UNAVAILABLE with "No actuals ..." (a refused key or no platform would give another reason).
run=""
for _ in $(seq 1 20); do
  run="$(curl -fs -X POST -H "X-Api-Key: $OPERATOR_KEY" "http://127.0.0.1:${TRADER_PORT}/api/v1/runs" || true)"
  grep -q '"status":"FORECAST_UNAVAILABLE"' <<<"$run" && break
  sleep 1
done
grep -q '"status":"FORECAST_UNAVAILABLE"' <<<"$run" || fail "trader run did not reach the forecast step: $run"
grep -q '"statusReason":"No actuals for' <<<"$run" || fail "trader → data cache not working: $run"
grep -q '"closesAt":"' <<<"$run" || fail "trader → simulator (market) not working: $run"
echo "ok   trader run: market from the simulator, forecast request answered by the data cache"

trading="$(curl -fs "http://127.0.0.1:${PORT}/trading" || true)"
grep -q 'No trader connected' <<<"$trading" && fail "dashboard says no trader is connected"
grep -q 'No forecast' <<<"$trading" || fail "trading page does not show the trader's delivery day"
echo "ok   dashboard trading page reads the trader"

# Every script and stylesheet the page references must load (blazor.web.js makes the page interactive).
assets="$(echo "$status" | grep -o -E '(src|href)="[^"]+\.(js|css)"' | sed -E 's/^(src|href)="//; s/"$//')"
grep -q 'blazor.web' <<<"$assets" || fail "page does not reference blazor.web.js"
for asset in $assets; do
  code="$(curl -s -w '%{http_code}' "http://127.0.0.1:${PORT}/${asset#/}" | tail -c 3)"  # no -o /dev/null: breaks under Git Bash
  [ "$code" = "200" ] || fail "asset $asset answers HTTP $code"
done
echo "ok   all $(echo "$assets" | wc -l) scripts/stylesheets of the page load (incl. blazor.web.js)"

sleep 1
for c in "$DATA" "$WEB" "$TRADER" "$SIM"; do
  out="$(docker logs "$c" 2>/dev/null)"
  err="$(docker logs "$c" 2>&1 >/dev/null)"
  [ -n "$out" ] || fail "$c: no log output on stdout"
  [ -z "$err" ] || fail "$c: output on stderr: $err"
  if [ -n "$(grep -v '^{' <<<"$out" || true)" ]; then fail "$c: non-JSON log line on stdout"; fi
  if grep -q -e "$SECRET" -e "$KEY" -e "$TRADER_KEY" -e "$DASHBOARD_TRADER_KEY" -e "$OPERATOR_KEY" -e dev-eg-ttm-api-key <<<"$out"; then
    fail "$c: a secret or key appears in the logs"
  fi
done
# Checks read variables through here-strings, never "producer | grep -q": under pipefail the
# producer can get SIGPIPE when grep stops early, which fails a check or hides a finding.
log="$(docker logs "$DATA" 2>/dev/null)"; grep -q 'Data cache for tenant eg-ttm' <<<"$log" || fail "data cache start-up configuration not logged"
log="$(docker logs "$WEB" 2>/dev/null)"; grep -q 'Dashboard for tenant eg-ttm' <<<"$log" || fail "dashboard start-up configuration not logged"
log="$(docker logs "$TRADER" 2>/dev/null)"; grep -q 'Trader plans from' <<<"$log" || fail "trader start-up configuration not logged"
echo "ok   logs of all four: JSON lines on stdout, nothing on stderr, no secret or key"

echo "PASS container smoke test ($DATA_IMAGE, $WEB_IMAGE, $TRADER_IMAGE, $SIM_IMAGE)"
