#!/usr/bin/env bash
# Replays what Wolverine dead-lettered (docs/RUNBOOK.md section 2).
#
# A message lands in `wolverine-dead-letter-queue` after `Messaging:MaxHandlerAttempts` failed
# executions (P9.1). This moves messages from that queue back to the exchange and routing key they
# came from, so the consumer that owns them sees them again.
#
#   ./scripts/replay-dead-letter.sh                 # show what would be replayed, change nothing
#   ./scripts/replay-dead-letter.sh --apply         # replay everything, print each message
#   ./scripts/replay-dead-letter.sh --apply --limit 5
#
# It reads first and writes second on purpose: the default is a dry run, because replaying a message
# whose handler is still broken only fills the queue again. Fix the handler, then replay.
#
# Exit codes: 0 replayed or nothing to do, 1 a message could not be replayed (it is printed so it can
# be recovered by hand), 2 usage or configuration error.

set -uo pipefail

ROOT=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd)
cd "$ROOT" || exit 1

MANAGEMENT_URL="${RABBITMQ_MANAGEMENT_URL:-http://localhost:15672}"
ENV_FILE="${SHOP_ENV_FILE:-deploy/.env}"
QUEUE="${DEAD_LETTER_QUEUE:-wolverine-dead-letter-queue}"
EXCHANGE="${DEAD_LETTER_FALLBACK_EXCHANGE:-shop.events}"
LIMIT=20
APPLY=0

while [[ $# -gt 0 ]]; do
    case "$1" in
        --apply) APPLY=1 ;;
        --limit)
            LIMIT=${2:-}
            shift
            ;;
        -h|--help)
            sed -n '2,20p' "$0" | sed 's/^# \{0,1\}//'
            exit 0
            ;;
        *)
            printf 'unknown argument: %s\n' "$1" >&2
            exit 2
            ;;
    esac
    shift
done

if ! [[ "$LIMIT" =~ ^[0-9]+$ ]] || [[ "$LIMIT" -lt 1 ]]; then
    printf -- '--limit needs a positive number, got %s\n' "$LIMIT" >&2
    exit 2
fi

for tool in curl python3; do
    command -v "$tool" >/dev/null 2>&1 || {
        printf '%s is required\n' "$tool" >&2
        exit 2
    }
done

# dev_env_value <key>: the environment first, then the last assignment in the env file. The file is
# parsed rather than sourced: values contain ';' (docs/INFRA.md section 3).
dev_env_value() {
    local key=$1 value
    value=$(printenv "$key" 2>/dev/null || true)
    if [[ -z "$value" && -f "$ENV_FILE" ]]; then
        value=$(sed -n "s/^[[:space:]]*${key}[[:space:]]*=[[:space:]]*//p" "$ENV_FILE" | tail -n 1)
        value=${value%$'\r'}
    fi
    printf '%s' "$value"
}

user=$(dev_env_value RABBIT_USER)
[[ -n "$user" ]] || user=$(dev_env_value RABBITMQ_DEFAULT_USER)
secret=$(dev_env_value RABBIT_PASSWORD)
[[ -n "$secret" ]] || secret=$(dev_env_value RABBITMQ_DEFAULT_PASS)
vhost=$(dev_env_value Rabbit__VirtualHost)
[[ -n "$vhost" ]] || vhost=$(dev_env_value RABBITMQ_DEFAULT_VHOST)
vhost=${vhost:-shop}
export DEAD_LETTER_FALLBACK_EXCHANGE="$EXCHANGE"

if [[ -z "$user" || -z "$secret" ]]; then
    printf 'broker credentials missing: set RABBIT_USER and RABBIT_PASSWORD, or create deploy/.env from deploy/.env.example\n' >&2
    exit 2
fi

api() { curl -fsS -m 15 -u "$user:$secret" "$MANAGEMENT_URL/api$1"; }

encoded_vhost=$(python3 -c 'import sys, urllib.parse; print(urllib.parse.quote(sys.argv[1], safe=""))' "$vhost")
encoded_queue=$(python3 -c 'import sys, urllib.parse; print(urllib.parse.quote(sys.argv[1], safe=""))' "$QUEUE")

depth=$(api "/queues/$encoded_vhost/$encoded_queue" 2>/dev/null |
    python3 -c 'import json,sys; print(json.load(sys.stdin).get("messages", 0))' 2>/dev/null) || depth=""

if [[ -z "$depth" ]]; then
    printf 'queue %s not found on %s (is the stack up, and has an app started?)\n' "$QUEUE" "$MANAGEMENT_URL" >&2
    exit 2
fi

if [[ "$depth" -eq 0 ]]; then
    printf 'nothing to replay: %s is empty\n' "$QUEUE"
    exit 0
fi

# Peek: `ack_requeue_true` reads without consuming, so nothing is lost if this run stops early.
peek=$(curl -fsS -m 15 -u "$user:$secret" -H 'content-type: application/json' \
    -X POST "$MANAGEMENT_URL/api/queues/$encoded_vhost/$encoded_queue/get" \
    -d "{\"count\": $LIMIT, \"ackmode\": \"ack_requeue_true\", \"encoding\": \"auto\", \"truncate\": 50000}")

printf '%s' "$peek" | python3 -c '
import json, os, sys

messages = json.load(sys.stdin)
if not messages:
    print("nothing to replay")
    raise SystemExit(0)

for message in messages:
    properties = message.get("properties") or {}
    headers = properties.get("headers") or {}
    death = headers.get("x-death") or []
    if death:
        target = death[0].get("exchange") or os.environ.get("DEAD_LETTER_FALLBACK_EXCHANGE", "shop.events")
        keys = death[0].get("routing-keys") or []
        key = keys[0] if keys else message.get("routing_key", "")
        print("%s -> %s (%s)" % (message.get("routing_key", ""), target, key))
    else:
        print("%s (no x-death header; replaying to the fallback exchange)" % message.get("routing_key", ""))
'

if [[ "$APPLY" -eq 0 ]]; then
    printf '\n%d message(s) in %s (limit %d); nothing was changed. Re-run with --apply to replay them.\n' \
        "$depth" "$QUEUE" "$LIMIT"
    exit 0
fi

# Take the messages off the queue, then publish each one where it came from. A publish that fails is
# printed in full: the message is no longer in the dead-letter queue at that point, so the print is
# the recovery path.
taken=$(curl -fsS -m 15 -u "$user:$secret" -H 'content-type: application/json' \
    -X POST "$MANAGEMENT_URL/api/queues/$encoded_vhost/$encoded_queue/get" \
    -d "{\"count\": $LIMIT, \"ackmode\": \"ack_requeue_false\", \"encoding\": \"auto\"}")

plan=$(printf '%s' "$taken" | python3 -c '
import json, os, sys

for message in json.load(sys.stdin):
    properties = message.get("properties") or {}
    headers = properties.get("headers") or {}
    death = headers.get("x-death") or []
    exchange = os.environ.get("DEAD_LETTER_FALLBACK_EXCHANGE", "shop.events")
    routing_key = message.get("routing_key", "")
    if death:
        exchange = death[0].get("exchange") or exchange
        keys = death[0].get("routing-keys") or []
        if keys:
            routing_key = keys[0]
    print(json.dumps({
        "exchange": exchange,
        "routing_key": routing_key,
        "payload": message.get("payload", ""),
        "payload_encoding": "string",
        "properties": {"headers": headers},
    }))
')

replayed=0
failed=0

while IFS= read -r line; do
    [[ -n "$line" ]] || continue
    exchange=$(printf '%s' "$line" | python3 -c 'import json,sys; print(json.load(sys.stdin)["exchange"])')
    encoded_exchange=$(python3 -c 'import sys, urllib.parse; print(urllib.parse.quote(sys.argv[1], safe=""))' "$exchange")

    if curl -fsS -m 15 -u "$user:$secret" -H 'content-type: application/json' \
        -X POST "$MANAGEMENT_URL/api/exchanges/$encoded_vhost/$encoded_exchange/publish" -d "$line" >/dev/null; then
        replayed=$((replayed + 1))
    else
        failed=$((failed + 1))
        printf 'could not replay: %s\n' "$line" >&2
    fi
done <<< "$plan"

printf 'replayed %d message(s), %d could not be replayed\n' "$replayed" "$failed"

[[ "$failed" -eq 0 ]] || exit 1
