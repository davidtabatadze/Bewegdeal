#!/usr/bin/env bash
set -euo pipefail

# ── Arguments ────────────────────────────────────────────────────────────────

usage() {
    echo "usage: run.sh <browse|live|upload> [NAME=VALUE ...]" >&2
    exit 1
}

SCRIPT="${1:-}"
if [[ ! "$SCRIPT" =~ ^(browse|live|upload)$ ]]; then
    usage
fi
shift
for setting in "$@"; do
    if [[ "$setting" != *=* ]]; then
        usage
    fi
    export "${setting?}"
done

# ── Password ─────────────────────────────────────────────────────────────────

HERE="$(cd "$(dirname "$0")" && pwd)"
PASSWORD_FILE="${LT_PASSWORD_FILE:-/root/loadtest-password}"
if [[ ! -s "$PASSWORD_FILE" ]]; then
    echo "missing or empty $PASSWORD_FILE" >&2
    exit 1
fi
LT_PASSWORD="$(head -n 1 "$PASSWORD_FILE" | tr -d '\r')"
export LT_PASSWORD

# ── Output ───────────────────────────────────────────────────────────────────

case "$SCRIPT" in
    browse) PORT=5665 ;;
    live) PORT=5666 ;;
    upload) PORT=5667 ;;
esac
OUT="${LT_RESULTS:-/root/loadtest-results}/$(date +%Y%m%d-%H%M%S)-${SCRIPT}-${PROFILE:-run}"
mkdir -p "$OUT"
printf '%s\n' "script=$SCRIPT" "$@" > "$OUT/settings.txt"

export K6_WEB_DASHBOARD=true
export K6_WEB_DASHBOARD_HOST=127.0.0.1
export K6_WEB_DASHBOARD_PORT="$PORT"
export K6_WEB_DASHBOARD_EXPORT="$OUT/dashboard.html"

# ── Run ──────────────────────────────────────────────────────────────────────

echo "Live dashboard: ssh -L ${PORT}:127.0.0.1:${PORT} root@<this server>, then http://localhost:${PORT}"
set +e
k6 run \
    --out "csv=$OUT/metrics.csv.gz" \
    --system-tags "status,method,name,scenario,expected_response,error_code" \
    "$HERE/$SCRIPT.js" 2>&1 | tee "$OUT/k6.log"
STATUS=${PIPESTATUS[0]}
set -e
echo "k6 exit code: $STATUS" | tee -a "$OUT/k6.log"
echo "Results: $OUT"
