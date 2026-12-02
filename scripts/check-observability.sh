#!/usr/bin/env bash
# The observability pipeline of the `obs` profile (docs/INFRA.md section 6).
#
# Requires `docker compose --profile obs up -d --wait` (verify.sh does it as B1 for phase 7).
# Proves that
#   - the collector, Tempo, Loki, Prometheus and Grafana answer their own health endpoints,
#   - the three Grafana datasources are provisioned and each reports OK through the Grafana API,
#   - Prometheus scrapes the collector's metrics endpoint, i.e. the apps' OTLP metrics arrive.
#
# Prints one `ok <check>` line per assertion and exits non-zero if one fails, the shape
# scripts/check-db-boundaries.sh already uses.

set -uo pipefail

ROOT=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd)
cd "$ROOT" || exit 1

TEMPO_URL="${TEMPO_URL:-http://localhost:3200}"
LOKI_URL="${LOKI_URL:-http://localhost:3100}"
PROMETHEUS_URL="${PROMETHEUS_URL:-http://localhost:9090}"
GRAFANA_URL="${GRAFANA_URL:-http://localhost:3001}"

failures=0

ok() { printf 'ok    %s\n' "$*"; }
bad() {
    printf 'FAIL  %s\n' "$*" >&2
    failures=$((failures + 1))
}

# dev_env_value <KEY>: the environment wins, then deploy/.env (read, never sourced).
dev_env_value() {
    local key=$1 value=${!1:-}
    if [[ -n "$value" ]]; then
        printf '%s' "$value"
        return 0
    fi
    if [[ -f "$ROOT/deploy/.env" ]]; then
        sed -n "s/^${key}=//p" "$ROOT/deploy/.env" | tail -1
    fi
}

GRAFANA_USER=$(dev_env_value GRAFANA_ADMIN_USER)
GRAFANA_USER=${GRAFANA_USER:-admin}
GRAFANA_PASSWORD=$(dev_env_value GRAFANA_ADMIN_PASSWORD)
[[ -n "$GRAFANA_PASSWORD" ]] || { printf 'FAIL  GRAFANA_ADMIN_PASSWORD is not set\n' >&2; exit 1; }

# expect_body <description> <url>: the endpoint answers 2xx, whatever the body says.
expect_body() {
    local description=$1 url=$2
    if curl -fsS -m 10 "$url" >/tmp/obs-check.out 2>&1; then
        ok "$description"
    else
        bad "$description"
        sed 's/^/      /' /tmp/obs-check.out | head -3
    fi
}

# expect_contains <description> <url> <text>: the body contains the text.
expect_contains() {
    local description=$1 url=$2 text=$3
    if curl -fsS -m 10 "$url" 2>/dev/null | grep -q "$text"; then
        ok "$description"
    else
        bad "$description"
        printf '      the answer did not contain %s\n' "$text" >&2
    fi
}

printf 'observability pipeline (profile obs)\n'

expect_body "the collector's Prometheus endpoint answers" "http://localhost:8889/metrics"
expect_contains "Tempo reports ready" "$TEMPO_URL/ready" "ready"
expect_contains "Loki reports ready" "$LOKI_URL/ready" "ready"
expect_contains "Prometheus reports ready" "$PROMETHEUS_URL/-/ready" "Ready"
expect_contains "Grafana reports its health" "$GRAFANA_URL/api/health" '"database"[[:space:]]*:[[:space:]]*"ok"'

# The datasources are files (deploy/grafana/provisioning), and Grafana tries each one itself: its
# own `health` answer is the assertion, not a curl from here.
printf 'grafana datasources\n'
for uid in prometheus tempo loki; do
    if curl -fsS -m 10 -u "$GRAFANA_USER:$GRAFANA_PASSWORD" \
        "$GRAFANA_URL/api/datasources/uid/$uid/health" 2>/dev/null | grep -q '"status":"OK"'; then
        ok "the $uid datasource is provisioned and healthy"
    else
        bad "the $uid datasource is not healthy"
        curl -sS -m 10 -u "$GRAFANA_USER:$GRAFANA_PASSWORD" \
            "$GRAFANA_URL/api/datasources/uid/$uid/health" 2>&1 | sed 's/^/      /' | head -3
    fi
done

# `up == 1` per scrape job: the collector's metrics endpoint is how the apps' OTLP metrics leave the
# pipeline, so a down target there means no dashboard can show anything.
printf 'prometheus scrape targets\n'
targets=$(curl -fsS -m 10 "$PROMETHEUS_URL/api/v1/targets?state=active" 2>/dev/null) || targets=""
if [[ -z "$targets" ]]; then
    bad "Prometheus did not answer /api/v1/targets"
else
    while IFS=$'\t' read -r job health; do
        [[ -n "$job" ]] || continue
        if [[ "$health" == "up" ]]; then
            ok "the $job target is up"
        else
            bad "the $job target is $health"
        fi
    done < <(printf '%s' "$targets" | python3 -c '
import json, sys

for target in json.load(sys.stdin)["data"]["activeTargets"]:
    print("%s\t%s" % (target["labels"].get("job", "?"), target["health"]))
')
fi

if [[ $failures -ne 0 ]]; then
    printf '%d observability check(s) failed\n' "$failures" >&2
    exit 1
fi

printf 'observability pipeline ok\n'
