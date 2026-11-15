#!/usr/bin/env bash
# Builds the dashboard image and checks it like a deployment would:
#   - starts as a non-root user with a read-only root filesystem
#   - /healthz and /readyz answer 200 (OctoMesh is not needed for that)
#   - every log line on stdout is JSON, nothing on stderr, the secret never appears
#   - the cache volume /data is writable
# Uses a dummy secret and an unreachable OctoMesh; no real credentials involved.
# Usage (repo root, Git Bash or Linux): scripts/container-smoke-test.sh [image-tag]
set -euo pipefail
# Git Bash on Windows would rewrite /tmp, /data into Windows paths.
export MSYS_NO_PATHCONV=1

IMAGE="${1:-eg-ttm-dashboard:smoke}"
NAME="eg-ttm-dashboard-smoke-$$"
PORT="${SMOKE_PORT:-18080}"
SECRET="smoke-test-dummy-secret"

cleanup() { docker rm -f "$NAME" >/dev/null 2>&1 || true; }
trap cleanup EXIT
fail() { echo "FAIL: $*" >&2; docker logs "$NAME" 2>&1 | tail -20 >&2 || true; exit 1; }

echo "== build $IMAGE"
docker build --quiet -f src/EgDashboard.Web/Dockerfile -t "$IMAGE" . >/dev/null

echo "== run (read-only root fs, tmpfs /tmp and /data)"
docker run -d --name "$NAME" -p "127.0.0.1:${PORT}:8080" \
  --read-only --tmpfs /tmp --tmpfs /data:uid=1654,gid=1654 \
  -e OctoMesh__ClientSecret="$SECRET" \
  -e OctoMesh__TokenUrl=http://127.0.0.1:9/connect/token \
  -e OctoMesh__AssetsUrl=http://127.0.0.1:9 \
  "$IMAGE" >/dev/null

user="$(docker inspect --format '{{.Config.User}}' "$IMAGE")"
[ "$user" = "1654" ] || fail "image user is '$user', expected 1654 (non-root)"
echo "ok   runs as user $user"

for _ in $(seq 1 30); do
  curl -fs "http://127.0.0.1:${PORT}/healthz" >/dev/null 2>&1 && break
  sleep 1
done
curl -fs "http://127.0.0.1:${PORT}/healthz" >/dev/null || fail "/healthz did not answer"
echo "ok   /healthz"
curl -fs "http://127.0.0.1:${PORT}/readyz" | grep -q '"Healthy"' || fail "/readyz not healthy (cache volume not writable?)"
echo "ok   /readyz (cache usable)"
status="$(curl -fs "http://127.0.0.1:${PORT}/status")" || fail "/status page not served"
echo "$status" | grep -q 'eg-ttm-api' || fail "/status page without settings"
echo "$status" | grep -q 'latest frozen day ... 20[0-9][0-9]-' || fail "community calendar (Europe/Vienna time zone) not working in the image"
echo "ok   /status page, Europe/Vienna calendar works"

# Every script and stylesheet the page references must load (blazor.web.js makes the page interactive).
assets="$(echo "$status" | grep -o -E '(src|href)="[^"]+\.(js|css)"' | sed -E 's/^(src|href)="//; s/"$//')"
echo "$assets" | grep -q 'blazor.web' || fail "page does not reference blazor.web.js"
for asset in $assets; do
  code="$(curl -s -w '%{http_code}' "http://127.0.0.1:${PORT}/${asset#/}" | tail -c 3)"  # no -o /dev/null: breaks under Git Bash
  [ "$code" = "200" ] || fail "asset $asset answers HTTP $code"
done
echo "ok   all $(echo "$assets" | wc -l) scripts/stylesheets of the page load (incl. blazor.web.js)"

sleep 1
out="$(docker logs "$NAME" 2>/dev/null)"
err="$(docker logs "$NAME" 2>&1 >/dev/null)"
[ -n "$out" ] || fail "no log output on stdout"
[ -z "$err" ] || fail "output on stderr: $err"
if echo "$out" | grep -v '^{' | grep -q .; then fail "non-JSON log line on stdout"; fi
echo "$out" | grep -q 'Dashboard for tenant eg-ttm' || fail "start-up configuration not logged"
if echo "$out" | grep -q "$SECRET"; then fail "secret appears in the logs"; fi
echo "ok   logs: $(echo "$out" | wc -l) JSON lines on stdout, nothing on stderr, no secret"

echo "PASS container smoke test ($IMAGE)"
