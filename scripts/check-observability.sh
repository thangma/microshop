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

# How long a readiness assertion may wait (B9 runs right after the stack comes up); the default is
# what a cold profile needs, and a smaller value is only for exercising this script by hand.
WAIT_SECONDS=${OBS_WAIT_SECONDS:-60}

GRAFANA_USER=$(dev_env_value GRAFANA_ADMIN_USER)
GRAFANA_USER=${GRAFANA_USER:-admin}
GRAFANA_PASSWORD=$(dev_env_value GRAFANA_ADMIN_PASSWORD)
[[ -n "$GRAFANA_PASSWORD" ]] || { printf 'FAIL  GRAFANA_ADMIN_PASSWORD is not set\n' >&2; exit 1; }

# wait_for_contains <description> <url> <text> [seconds]: the body eventually contains the text.
# Tempo answers /ready with 503 while its ingester warms up and Grafana needs a few seconds after
# its migration, so one shot at each would make B9 a race against the machine it is testing.
wait_for_contains() {
    local description=$1 url=$2 text=$3 budget=${4:-60}
    local deadline=$((SECONDS + budget)) body=""
    while (( SECONDS < deadline )); do
        body=$(curl -fsS -m 10 "$url" 2>/dev/null) && grep -q "$text" <<<"$body" && { ok "$description"; return 0; }
        sleep 2
    done
    bad "$description"
    printf '      the answer did not contain %s after %ss\n' "$text" "$budget" >&2
    printf '      %s\n' "$(printf '%s' "$body" | cut -c1-300)" >&2
    return 1
}

printf 'observability pipeline (profile obs)\n'

wait_for_contains "the collector's Prometheus endpoint answers" "http://localhost:8889/metrics" "otelcol" "$WAIT_SECONDS"
wait_for_contains "Tempo reports ready" "$TEMPO_URL/ready" "ready" "$WAIT_SECONDS"
wait_for_contains "Loki reports ready" "$LOKI_URL/ready" "ready" "$WAIT_SECONDS"
wait_for_contains "Prometheus reports ready" "$PROMETHEUS_URL/-/ready" "Ready" "$WAIT_SECONDS"
wait_for_contains "Grafana reports its health" "$GRAFANA_URL/api/health" '"database"[[:space:]]*:[[:space:]]*"ok"' "$((WAIT_SECONDS + 30))"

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

# --- the provisioned dashboards, P7.3 ----------------------------------------------------------
#
# A dashboard that is not in the API is not provisioned, and a panel whose metric does not exist
# renders "No data" forever without anyone noticing. Both are checked here: the two dashboards by
# title, and the outbox metric by name.
printf 'grafana dashboards\n'
search=$(curl -fsS -m 10 -u "$GRAFANA_USER:$GRAFANA_PASSWORD" \
    "$GRAFANA_URL/api/search?type=dash-db" 2>/dev/null) || search=""
for title in "Shop - request rate, errors and duration" "Shop - outbox, queues and dead letters"; do
    if printf '%s' "$search" | grep -qF "\"title\":\"$title\""; then
        ok "the dashboard '$title' is provisioned"
    else
        bad "the dashboard '$title' is missing"
        printf '      %s\n' "$(printf '%s' "$search" | cut -c1-300)" >&2
    fi
done

printf 'the messaging panels have data\n'
outbox=$(curl -fsS -m 10 --get "$PROMETHEUS_URL/api/v1/query" \
    --data-urlencode 'query=count(shop_messaging_outbox_pending)' 2>/dev/null) || outbox=""
if printf '%s' "$outbox" | python3 -c '
import json, sys

try:
    raise SystemExit(0 if json.load(sys.stdin)["data"]["result"] else 1)
except Exception:
    raise SystemExit(1)
'; then
    ok "the outbox backlog gauge is scraped from postgres-exporter"
else
    bad "the outbox backlog gauge is missing (deploy/postgres-exporter/queries.yaml)"
    printf '      %s\n' "$(printf '%s' "$outbox" | cut -c1-300)" >&2
fi

# --- instrumentation, P7.2 ---------------------------------------------------------------------
#
# Everything below needs a request to have gone through the stack, which is why B9 runs after the
# smoke test: the trace, the metric and the log line all describe that checkout.

printf 'wolverine metrics\n'
metric_answer=$(curl -fsS -m 10 --get "$PROMETHEUS_URL/api/v1/query" \
    --data-urlencode 'query=count({__name__=~"wolverine_.+"})' 2>/dev/null) || metric_answer=""
if printf '%s' "$metric_answer" | python3 -c '
import json, sys

try:
    raise SystemExit(0 if json.load(sys.stdin)["data"]["result"] else 1)
except Exception:
    raise SystemExit(1)
'; then
    ok "Prometheus holds Wolverine's own metrics"
else
    bad "Prometheus holds no wolverine_* metric"
    printf '      %s\n' "$(printf '%s' "$metric_answer" | cut -c1-300)" >&2
fi

printf 'traces across the broker\n'
trace_report=$(python3 - "$TEMPO_URL" <<'PY'
import json
import sys
import time
import urllib.parse
import urllib.request

tempo = sys.argv[1].rstrip("/")
now = int(time.time())
query = urllib.parse.urlencode({
    "tags": "service.name=shop-gateway",
    "limit": "20",
    "start": str(now - 3600),
    "end": str(now),
})

try:
    with urllib.request.urlopen(f"{tempo}/api/search?{query}", timeout=15) as response:
        found = json.load(response)
except Exception as error:  # noqa: BLE001 - Tempo not answering is a failed check, not a crash
    print("tempo did not answer: %s" % error)
    raise SystemExit(1)

services_by_trace = {}

for entry in found.get("traces", []):
    trace_id = entry.get("traceID")

    if not trace_id:
        continue

    try:
        with urllib.request.urlopen(f"{tempo}/api/traces/{trace_id}", timeout=15) as response:
            trace = json.load(response)
    except OSError:
        continue

    names = set()

    for batch in trace.get("batches", []):
        for attribute in batch.get("resource", {}).get("attributes", []):
            if attribute.get("key") == "service.name":
                names.add(attribute["value"]["stringValue"])

    if names:
        services_by_trace[trace_id] = sorted(names)

wanted = {"shop-gateway", "shop-bff-web", "shop-core", "shop-payment"}
matching = [trace for trace, names in services_by_trace.items() if wanted.issubset(names)]

print("traces=%d matching=%d" % (len(services_by_trace), len(matching)))

for trace, names in list(services_by_trace.items())[:6]:
    print("  %s: %s" % (trace, ",".join(names)))

if matching:
    print("match=%s" % matching[0])

raise SystemExit(0 if matching else 1)
PY
)
if [[ $? -eq 0 ]]; then
    ok "a checkout trace spans gateway, bff-web, core and payment ($(printf '%s' "$trace_report" | head -1))"
else
    bad "no trace spans all four services"
    printf '%s\n' "$trace_report" | sed 's/^/      /' >&2
fi

printf 'logs carry the trace id\n'
# The id the trace probe just matched, so this is the correlation Grafana draws and not a proxy for it.
trace_id=$(printf '%s\n' "$trace_report" | sed -n 's/^match=//p' | head -1)
log_filter="trace_id=$trace_id"
[[ -n "$trace_id" ]] || log_filter="trace_id="
now_ns=$(date +%s%N)
start_ns=$((now_ns - 3600 * 1000000000))
log_answer=$(curl -fsS -m 10 --get "$LOKI_URL/loki/api/v1/query_range" \
    --data-urlencode "query={service_name=\"shop-core\"} |= \"$log_filter\"" \
    --data-urlencode 'limit=5' \
    --data-urlencode "start=$start_ns" \
    --data-urlencode "end=$now_ns" 2>/dev/null) || log_answer=""
if printf '%s' "$log_answer" | python3 -c '
import json, sys

try:
    streams = json.load(sys.stdin)["data"]["result"]
except Exception:
    raise SystemExit(1)

lines = [value for stream in streams for value in stream["values"]]
raise SystemExit(0 if lines else 1)
' 2>/dev/null; then
    ok "Loki holds the shop-core lines of that trace ($log_filter)"
else
    bad "Loki holds no shop-core line for $log_filter"
    printf '      %s\n' "$(printf '%s' "$log_answer" | cut -c1-300)" >&2
fi

if [[ $failures -ne 0 ]]; then
    printf '%d observability check(s) failed\n' "$failures" >&2
    exit 1
fi

printf 'observability pipeline ok\n'
