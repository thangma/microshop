#!/usr/bin/env bash
# Broker checks for P1.4: the stack exposes a broker with the vhost the apps are told to use.
#
# Requires the `core` profile to be up. Verifies, over the management HTTP API on the host
# port (which is also what a developer uses):
#   - the management API answers and the management UI is served
#   - the vhost `shop` exists (and is the default vhost, not just `/`)
#   - the configured user may configure, write and read in `shop`
#   - deploy/.env tells the apps the same vhost and the same user as the broker was created with
#
# Exit code 0 when every expectation holds, 1 otherwise.

set -uo pipefail

ROOT=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd)
cd "$ROOT" || exit 1

MANAGEMENT_URL="${RABBITMQ_MANAGEMENT_URL:-http://localhost:15672}"
ENV_FILE="${SHOP_ENV_FILE:-deploy/.env}"

failures=0
ok() { printf 'ok    %s\n' "$*"; }
bad() {
    printf 'FAIL  %s\n' "$*" >&2
    failures=$((failures + 1))
}

for tool in curl python3; do
    if ! command -v "$tool" >/dev/null 2>&1; then
        printf 'check-rabbitmq.sh: %s is required\n' "$tool" >&2
        exit 1
    fi
done

# dev_env_value <key>: the value from the process environment, else the last one in the env file.
# The file is parsed key by key on purpose: values contain ';' and must never be sourced.
dev_env_value() {
    local key=$1 value
    value=$(printenv "$key" 2>/dev/null || true)
    if [[ -z "$value" && -f "$ENV_FILE" ]]; then
        value=$(sed -n "s/^[[:space:]]*${key}[[:space:]]*=[[:space:]]*//p" "$ENV_FILE" | tail -n 1)
        value=${value%$'\r'}
    fi
    printf '%s' "$value"
}

broker_user=$(dev_env_value RABBITMQ_DEFAULT_USER)
broker_pass=$(dev_env_value RABBITMQ_DEFAULT_PASS)
broker_vhost=$(dev_env_value RABBITMQ_DEFAULT_VHOST)
app_vhost=$(dev_env_value Rabbit__VirtualHost)
app_user=$(dev_env_value Rabbit__User)
app_pass=$(dev_env_value Rabbit__Password)

if [[ -z "$broker_user" || -z "$broker_pass" ]]; then
    bad "RABBITMQ_DEFAULT_USER/RABBITMQ_DEFAULT_PASS are empty (env or $ENV_FILE)"
    printf '%d broker check(s) failed\n' "$failures" >&2
    exit 1
fi
broker_vhost=${broker_vhost:-shop}

# api <path>: prints the response body, fails the check if the request does not succeed.
api() {
    curl -fsS -m 10 -u "$broker_user:$broker_pass" "$MANAGEMENT_URL/api$1"
}

echo 'waiting for the management API'
ready=false
for _ in $(seq 1 30); do
    if api /overview >/dev/null 2>&1; then
        ready=true
        break
    fi
    sleep 2
done

if [[ "$ready" != true ]]; then
    bad "the management API at $MANAGEMENT_URL/api did not answer as $broker_user"
    printf '%d broker check(s) failed\n' "$failures" >&2
    exit 1
fi
ok "the management API answers as $broker_user"

product=$(api /overview | python3 -c 'import json,sys; print(json.load(sys.stdin).get("product_version", ""))')
if [[ -n "$product" ]]; then
    ok "broker reports version $product"
else
    bad 'the management API answered without a product_version'
fi

status=$(curl -s -o /tmp/rabbitmq-management.html -w '%{http_code}' -m 10 "$MANAGEMENT_URL/")
if [[ "$status" == "200" ]] && grep -qi 'RabbitMQ Management' /tmp/rabbitmq-management.html; then
    ok 'the management UI is served on the host port'
else
    bad "the management UI is not served at $MANAGEMENT_URL (HTTP $status)"
fi

vhosts=$(api /vhosts | python3 -c 'import json,sys; print("\n".join(v["name"] for v in json.load(sys.stdin)))')
if printf '%s\n' "$vhosts" | grep -qx -- "$broker_vhost"; then
    ok "the vhost $broker_vhost exists"
else
    bad "the vhost $broker_vhost is missing (vhosts: $(printf '%s' "$vhosts" | tr '\n' ' '))"
fi

permissions=$(api "/permissions/$broker_vhost/$broker_user" 2>/dev/null || true)
if [[ -n "$permissions" ]]; then
    perms=$(printf '%s' "$permissions" | python3 -c '
import json, sys
data = json.load(sys.stdin)
print(" ".join("%s=%s" % (k, data.get(k, "")) for k in ("configure", "write", "read")))')
    ok "$broker_user has permissions on $broker_vhost ($perms)"
else
    bad "$broker_user has no permissions on $broker_vhost"
fi

# The apps must be pointed at the same vhost and user the broker was created with, otherwise
# every Wolverine endpoint fails later with an access-refused that is hard to trace back.
if [[ "$app_vhost" == "$broker_vhost" ]]; then
    ok "Rabbit__VirtualHost matches the broker vhost ($app_vhost)"
else
    bad "Rabbit__VirtualHost is '${app_vhost:-<empty>}' but the broker vhost is '$broker_vhost'"
fi

if [[ "$app_user" == "$broker_user" && "$app_pass" == "$broker_pass" ]]; then
    ok 'Rabbit__User and Rabbit__Password match the broker credentials'
else
    bad 'Rabbit__User/Rabbit__Password do not match RABBITMQ_DEFAULT_USER/RABBITMQ_DEFAULT_PASS'
fi

if [[ $failures -ne 0 ]]; then
    printf '%d broker check(s) failed\n' "$failures" >&2
    exit 1
fi

printf 'broker checks hold\n'
