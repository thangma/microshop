#!/usr/bin/env bash
# Prints the state a stuck checkout leaves behind: the broker's queues and the rows the saga, the
# reservation, the cart and the outbox are supposed to write. Gate B publishes this as one
# annotation when a run fails (docs/TESTING.md section 6), and a developer can run it by hand:
#
#   ./scripts/stack-state.sh
#
# Needs the `core` and `apps` profiles up. Reads `deploy/.env`; never writes anything.

set -uo pipefail

ROOT=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd)
cd "$ROOT" || exit 1

ENV_FILE="${SHOP_ENV_FILE:-deploy/.env}"
MANAGEMENT_URL="${RABBITMQ_MANAGEMENT_URL:-http://localhost:15672}"
COMPOSE_FILE="deploy/docker-compose.yml"

dev_env_value() { # dev_env_value <key>: the value from the environment, else from the env file
    local key=$1 value
    value=$(printenv "$key" 2>/dev/null || true)
    if [[ -z "$value" && -f "$ENV_FILE" ]]; then
        value=$(sed -n "s/^[[:space:]]*${key}[[:space:]]*=[[:space:]]*//p" "$ENV_FILE" | tail -n 1)
        value=${value%$'\r'}
    fi
    printf '%s' "$value"
}

queues() {
    local user pass
    user=$(dev_env_value RABBITMQ_DEFAULT_USER)
    pass=$(dev_env_value RABBITMQ_DEFAULT_PASS)
    [[ -n "$user" && -n "$pass" ]] || {
        printf 'queues: no broker credentials in %s\n' "$ENV_FILE"
        return 0
    }

    local answer
    answer=$(curl -fsS -m 10 -u "$user:$pass" "$MANAGEMENT_URL/api/queues/shop" 2>/dev/null) || {
        # The HTTP API needs the broker to be healthy; rabbitmqctl needs nothing but the container.
        printf 'queues (rabbitmqctl):\n'
        docker compose -f "$COMPOSE_FILE" --profile core exec -T rabbitmq \
            rabbitmqctl -p "$(dev_env_value RABBITMQ_DEFAULT_VHOST || echo shop)" list_queues name messages_ready messages_unacknowledged consumers 2>&1 |
            grep -vE '^Timeout|^Listing|^$' | head -12
        return 0
    }

    printf '%s' "$answer" | python3 -c 'import json, sys
queues = sorted(json.load(sys.stdin), key=lambda q: q["name"])
for queue in queues:
    print("queue %-28s ready=%-3d unacked=%-3d consumers=%d" % (
        queue["name"], queue["messages_ready"], queue["messages_unacknowledged"], queue["consumers"]))'
}

dead_letter_peek() {
    local user pass
    user=$(dev_env_value RABBITMQ_DEFAULT_USER)
    pass=$(dev_env_value RABBITMQ_DEFAULT_PASS)
    [[ -n "$user" && -n "$pass" ]] || return 0

    local answer
    answer=$(curl -fsS -m 10 -u "$user:$pass" -H 'Content-Type: application/json' \
        -X POST "$MANAGEMENT_URL/api/queues/shop/wolverine-dead-letter-queue/get" \
        -d '{"count": 5, "ackmode": "ack_requeue_true", "encoding": "auto"}' 2>/dev/null) || return 0

    printf '%s' "$answer" | python3 -c 'import json, sys
for message in json.load(sys.stdin):
    properties = message.get("properties", {})
    headers = properties.get("headers", {})
    print("dead-letter %s" % message.get("routing_key", "<none>"))
    for key in sorted(headers):
        if key.startswith("exception") or key in ("message-type", "saga-id"):
            print("  %s=%s" % (key, str(headers[key])[:400]))' 2>/dev/null || true
}

sql() { # sql <label> <query>: one line of output, or the reason there is none
    local label=$1 query=$2 answer
    answer=$(docker compose -f "$COMPOSE_FILE" --profile core exec -T postgres \
        psql -U postgres -d "$(dev_env_value POSTGRES_DB || echo shop)" -tA -v ON_ERROR_STOP=1 -c "$query" 2>&1) ||
        {
            printf '%s: %s\n' "$label" "$(printf '%s' "$answer" | tail -n 1)"
            return 0
        }
    printf '%s: %s\n' "$label" "$(printf '%s' "$answer" | tr '\n' ' ' | tr -s ' ')"
}

queues
dead_letter_peek
sql orders "select status || '=' || count(*) from ordering.orders group by status"
sql reservations "select state || '=' || count(*) from catalog.reservations group by state"
sql carts "select status || '=' || count(*) from cart.carts group by status"
sql payments "select state || '=' || count(*) from payment.payments group by state"
sql last_order "select id || ' ' || status || ' ' || created_at from ordering.orders order by created_at desc limit 1"
sql outbox "select count(*) from wolverine_core.wolverine_outgoing_envelopes"
sql inbox "select count(*) from wolverine_core.wolverine_incoming_envelopes"
sql dead_letters "select count(*) from wolverine_core.wolverine_dead_letters"
sql wolverine_owner "select string_agg(distinct tableowner, ',') from pg_tables where schemaname = 'wolverine_core'"
sql catalog_can_write_outbox "select has_table_privilege('catalog_app', 'wolverine_core.wolverine_outgoing_envelopes', 'INSERT')::text || ' usage=' || has_schema_privilege('catalog_app', 'wolverine_core', 'USAGE')::text"
sql cart_can_write_outbox "select has_table_privilege('cart_app', 'wolverine_core.wolverine_outgoing_envelopes', 'INSERT')::text"
sql ordering_can_write_outbox "select has_table_privilege('ordering_app', 'wolverine_core.wolverine_outgoing_envelopes', 'INSERT')::text"
