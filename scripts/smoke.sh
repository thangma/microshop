#!/usr/bin/env bash
# End-to-end smoke test through the gateway (docs/TESTING.md section 6, docs/PLAN.md P5.4).
#
#   ./scripts/smoke.sh                        # against the compose stack on localhost
#   GATEWAY_URL=http://gateway:8080 ./scripts/smoke.sh
#
# Get a token for alice and admin, create a product as admin, then as alice: list products,
# add the product to the cart, apply WELCOME10, check out with an Idempotency-Key and poll the
# order to Confirmed. Then the same with the payment mock in `fail` mode, expecting Cancelled
# and a restored stock. Every call except the mock switch goes through the gateway; the mock is
# the Payment service's own dev-only control surface (docs/CONTRACTS.md section 2).
#
# Prints one PASS/FAIL line per step and exits non-zero on the first failure. The mock mode is
# restored in a trap, so a failure in the middle does not leave the stack in `fail` mode.

set -euo pipefail

ROOT=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)
# The gateway's host port is `GATEWAY_PORT` in deploy/.env (deploy/docker-compose.yml maps it to the
# container's 8080), so a machine where 8080 was taken does not need GATEWAY_URL exported by hand. An
# explicit GATEWAY_URL still wins: it is how Gate B points this script at a port-forward.
gateway_port="${GATEWAY_PORT:-}"
if [[ -z "$gateway_port" && -f "$ROOT/deploy/.env" ]]; then
    gateway_port=$(sed -n 's/^GATEWAY_PORT=//p' "$ROOT/deploy/.env" | tail -1 | tr -d '\r')
fi
GATEWAY_URL="${GATEWAY_URL:-http://localhost:${gateway_port:-8080}}"
PAYMENT_URL="${PAYMENT_URL:-http://localhost:5103}"
POLL_SECONDS="${POLL_SECONDS:-90}"
POLL_INTERVAL="${POLL_INTERVAL:-1}"
# S8 of docs/TESTING.md section 5: a created product is searchable within 5 s; its neighbours need
# an embedding, which the real model computes in a second or two and a cold one in longer.
SEARCH_SECONDS="${SEARCH_SECONDS:-10}"
RECO_SECONDS="${RECO_SECONDS:-60}"

step=0

# rabbit_summary: one line per queue, ready / unacknowledged / consumers. A checkout that stays
# Pending is almost always a message nobody consumes, and the queue depths say which one.
rabbit_summary() {
    local env_file="$ROOT/deploy/.env" user pass
    [[ -f "$env_file" ]] || return 0
    user=$(sed -n 's/^RABBITMQ_DEFAULT_USER=//p' "$env_file" | tail -1)
    pass=$(sed -n 's/^RABBITMQ_DEFAULT_PASS=//p' "$env_file" | tail -1)
    [[ -n "$user" && -n "$pass" ]] || return 0
    curl -fsS -m 5 -u "$user:$pass" 'http://localhost:15672/api/queues/%2Fshop' 2>/dev/null |
        python3 -c 'import json, sys
for q in json.load(sys.stdin):
    print("queue %s ready=%d unacked=%d consumers=%d" % (
        q["name"], q["messages_ready"], q["messages_unacknowledged"], q["consumers"]))' 2>/dev/null ||
        printf 'rabbit: the management API did not answer\n'
}

# dump_logs: when smoke runs inside Gate B the containers are on this machine, and their last
# complaints are the only evidence a reviewer gets. Written to stdout on purpose: Gate B captures
# stdout into .verify/b8.log.
dump_logs() {
    rabbit_summary
    command -v docker >/dev/null 2>&1 || return 0
    [[ -f "$ROOT/deploy/docker-compose.yml" ]] || return 0
    local env_file=()
    [[ -f "$ROOT/deploy/.env" ]] && env_file=(--env-file "$ROOT/deploy/.env")
    # compose hides a service that is not in an enabled profile, and `logs` is no exception.
    local -a compose=(docker compose "${env_file[@]}" -f "$ROOT/deploy/docker-compose.yml"
        --profile core --profile apps --profile search --profile ai --profile obs)
    local service
    for service in payment core; do
        "${compose[@]}" logs --no-color --tail=25 "$service" 2>&1 | tail -3
    done
}

fail() {
    # The reason goes first and the evidence after it: Gate B publishes the tail of this log as one
    # annotation and GitHub truncates it at the end, so the answer must not be the part that is cut.
    printf 'FAIL  %s\n' "$1" >&2
    dump_logs
    exit 1
}

pass() {
    step=$((step + 1))
    printf 'PASS  %d. %s\n' "$step" "$1"
}

# json <body>: prints the value at the jq path of $1, using jq when present and python3 otherwise.
json() { # json <jq-path> ; body on stdin
    local path=$1
    if command -v jq >/dev/null 2>&1; then
        jq -r "($path) // empty"
    else
        python3 -c '
import json, sys
path = [part for part in sys.argv[1].strip(".").split(".") if part]
value = json.load(sys.stdin)
for part in path:
    value = value[int(part)] if isinstance(value, list) else value[part]
print("" if value is None else value)
' "$path"
    fi
}

# api <token-or-empty> <method> <url> [body] [extra curl args...]: prints "status<TAB>body".
api() {
    local token=$1 method=$2 url=$3 body=""
    if (( $# >= 4 )); then
        body=$4
        shift 4
    else
        shift 3
    fi
    local -a args=(-sS -m 30 -o /tmp/smoke-body -w '%{http_code}' -X "$method")
    [[ -n "$token" ]] && args+=(-H "Authorization: Bearer $token")
    [[ -n "$body" ]] && args+=(-H 'Content-Type: application/json' -d "$body")
    local status
    status=$(curl "${args[@]}" "$@" "$url" 2>/dev/null) || status=000
    printf '%s\t%s' "$status" "$(cat /tmp/smoke-body)"
}

# json_length <path>: the number of elements at the array path, with jq or python3.
json_length() {
    if command -v jq >/dev/null 2>&1; then
        jq -r "($1) | length"
    else
        python3 -c '
import json, sys
value = json.load(sys.stdin)
for part in [part for part in sys.argv[1].strip(".").split(".") if part]:
    value = value[int(part)] if isinstance(value, list) else value[part]
print(len(value))
' "$1"
    fi
}

# json_array_length: the number of elements of a top-level JSON array (`jq "() | length"` is a
# syntax error, which is how the first phase-6 S8 step failed).
json_array_length() {
    if command -v jq >/dev/null 2>&1; then
        jq -r 'length'
    else
        python3 -c 'import json, sys; print(len(json.load(sys.stdin)))'
    fi
}

# poll_cart <token> <expected item count> <what>: polls GET /bff/web/cart until it holds that many
# items, and leaves the answer in POLLED_CART. The cart reacts to `OrderConfirmed` and
# `OrderCancelled` asynchronously, so reading it right after the order changed its status is a race
# the first phase-6 gate lost (docs/QUESTIONS.md Q26).
POLLED_CART=""
poll_cart() {
    local token=$1 expected=$2 what=$3
    local deadline=$((SECONDS + POLL_SECONDS)) answer status count
    while ((SECONDS < deadline)); do
        answer=$(api "$token" GET "$GATEWAY_URL/bff/web/cart")
        status=$(status_of "$answer")
        [[ $status == 200 ]] || fail "$what: GET /bff/web/cart answered $status - $(body_of "$answer")"
        count=$(body_of "$answer" | json_length '.items')
        if [[ $count == "$expected" ]]; then
            POLLED_CART=$(body_of "$answer")
            return 0
        fi
        sleep "$POLL_INTERVAL"
    done
    fail "$what: the cart holds $count item(s) after $POLL_SECONDS s, expected $expected - $(body_of "$answer")"
}

# create_product <token> <name prefix> <price> <onHand>: creates a product through the gateway and
# leaves the answer in CREATED_PRODUCT and its SKU in CREATED_SKU. A 503 means the BFF spent its
# whole budget of `Downstreams:TimeoutSeconds` (5 s) without an answer from Core, which happens on a
# loaded or freshly started container (docs/INFRA.md section 8); the retry uses a new SKU, so a first
# attempt that did land cannot collide with it.
CREATED_PRODUCT=""
CREATED_SKU=""
create_product() {
    local token=$1 prefix=$2 price=$3 on_hand=$4
    local attempt answer status sku
    for attempt in 1 2 3 4; do
        sku="$prefix-$(date +%s)-$RANDOM"
        answer=$(api "$token" POST "$GATEWAY_URL/bff/web/products" \
            "{\"sku\":\"$sku\",\"name\":\"$prefix $sku\",\"description\":\"Created by scripts/smoke.sh\",\"category\":\"Coffee\",\"price\":$price,\"currency\":\"VND\",\"onHand\":$on_hand}")
        status=$(status_of "$answer")
        if [[ $status == 201 ]]; then
            CREATED_PRODUCT=$(body_of "$answer")
            CREATED_SKU=$sku
            return 0
        fi
        if [[ $status != 503 ]]; then
            fail "admin creates a product: expected HTTP 201, got $status - $(body_of "$answer")"
        fi
        printf 'retry  creating %s answered 503 on attempt %d: %s\n' "$sku" "$attempt" "$(body_of "$answer")" >&2
        sleep 3
    done
    fail "admin creates a product: still 503 after 4 attempts - $(body_of "$answer")"
}

status_of() { printf '%s' "${1%%$'\t'*}"; }
body_of() { printf '%s' "${1#*$'\t'}"; }

expect_status() { # expect_status <answer> <status> <what>
    [[ $(status_of "$1") == "$2" ]] || fail "$3: expected HTTP $2, got $(status_of "$1") - $(body_of "$1")"
}

# poll_order <token> <orderId> <expected status> <what>: polls until the order has the status and
# leaves the answer in POLLED_ORDER. It never runs in a command substitution: a `fail` inside `$( )`
# would swallow the container logs dump_logs prints for the gate log.
POLLED_ORDER=""
# search_for <token> <query>: polls /bff/web/search until the query answers with at least one item,
# and leaves the answer in SEARCHED. S8 allows five seconds (docs/TESTING.md section 5).
SEARCHED=""
search_for() {
    local token=$1 query=$2
    local deadline=$((SECONDS + SEARCH_SECONDS)) answer status count
    while ((SECONDS < deadline)); do
        answer=$(api "$token" GET "$GATEWAY_URL/bff/web/search?q=$query")
        status=$(status_of "$answer")
        [[ $status == 200 ]] || fail "GET /bff/web/search?q=$query answered $status - $(body_of "$answer")"
        count=$(body_of "$answer" | json_length '.items')
        if [[ $count -ge 1 ]]; then
            SEARCHED=$(body_of "$answer")
            return 0
        fi
        sleep "$POLL_INTERVAL"
    done
    fail "S8: '$query' found nothing in search within $SEARCH_SECONDS s"
}

# recommend_for <token> <productId>: polls the product page of the web BFF until the neighbour list
# is not empty, and leaves that list in RECOMMENDED. The BFF degrades a missing Recommendation
# service to an empty list, so an empty one is retried rather than read as "no neighbours".
RECOMMENDED=""
recommend_for() {
    local token=$1 product_id=$2
    local deadline=$((SECONDS + RECO_SECONDS)) answer status count
    while ((SECONDS < deadline)); do
        answer=$(api "$token" GET "$GATEWAY_URL/bff/web/products/$product_id")
        status=$(status_of "$answer")
        [[ $status == 200 ]] || fail "GET /bff/web/products/$product_id answered $status - $(body_of "$answer")"
        count=$(body_of "$answer" | json_length '.recommendations')
        if [[ $count -ge 1 ]]; then
            RECOMMENDED=$(body_of "$answer" | json '.recommendations')
            return 0
        fi
        sleep "$POLL_INTERVAL"
    done
    fail "S8: the product page of $product_id still had no recommendations after $RECO_SECONDS s"
}

poll_order() {
    local token=$1 order_id=$2 expected=$3 what=$4
    local deadline=$((SECONDS + POLL_SECONDS)) answer status current
    while ((SECONDS < deadline)); do
        answer=$(api "$token" GET "$GATEWAY_URL/bff/web/orders/$order_id")
        status=$(status_of "$answer")
        if [[ $status == 200 ]]; then
            current=$(body_of "$answer" | json '.status')
            if [[ $current == "$expected" ]]; then
                POLLED_ORDER=$(body_of "$answer")
                return 0
            fi
        elif [[ $status != 404 ]]; then
            fail "$what: GET /bff/web/orders/$order_id answered $status - $(body_of "$answer")"
        fi
        sleep "$POLL_INTERVAL"
    done
    fail "$what: the order was not $expected within $POLL_SECONDS s (last: $answer)"
}

on_stderr() {
    if [[ -n "${payment_available:-}" ]]; then
        curl -fsS -m 10 -o /dev/null -X PUT "$PAYMENT_URL/api/v1/payment/mock/behavior" \
            -H "Authorization: Bearer ${ADMIN_TOKEN:-}" -H 'Content-Type: application/json' \
            -d '{"mode":"success"}' || printf 'warning: the payment mock was left in a non-default mode\n' >&2
    fi
}
trap on_stderr EXIT

# 1. tokens --------------------------------------------------------------------------------
ALICE_TOKEN=$("$ROOT/scripts/get-token.sh" alice) || fail 'alice got no token from Keycloak'
ADMIN_TOKEN=$("$ROOT/scripts/get-token.sh" admin) || fail 'admin got no token from Keycloak'
pass 'tokens for alice and admin'

# 1b. S9: identity is refused where CONTRACTS says it is ------------------------------------
# No token at all, and a token whose role is the wrong one. Both are answered by the edge, so they
# prove the gateway's policy and not a BFF's good manners.
anonymous=$(api "" GET "$GATEWAY_URL/bff/web/cart")
expect_status "$anonymous" 401 'the cart without a token is refused'
pass 'S9: an anonymous cart call is 401'

wrong_role=$(api "$ALICE_TOKEN" POST "$GATEWAY_URL/bff/web/products" \
    '{"sku":"smoke-forbidden","name":"Forbidden","category":"Coffee","price":1000,"currency":"VND","onHand":1}')
if [[ $(status_of "$wrong_role") == 403 ]]; then
    pass 'S9: a customer creating a product is 403'
else
    fail "S9: a customer creating a product answered $(status_of "$wrong_role"), expected 403 - $(body_of "$wrong_role")"
fi

# 2. admin creates a product, through the gateway ------------------------------------------
available=$(api "$ADMIN_TOKEN" GET "$PAYMENT_URL/api/v1/payment/mock/behavior")
payment_available=1
[[ $(status_of "$available") == 200 ]] || fail "the payment mock did not answer: $(status_of "$available")"

create_product "$ADMIN_TOKEN" Smoke-coffee 125000 25
sku=$CREATED_SKU
product_id=$(printf '%s' "$CREATED_PRODUCT" | json '.id')
[[ -n $product_id ]] || fail "the created product has no id: $CREATED_PRODUCT"
pass "admin created product $sku ($product_id) through the gateway"

# 2b. S8: the product is searchable, and its page recommends a neighbour ---------------------
search_for "$ALICE_TOKEN" "$sku"
search_names=$(printf '%s' "$SEARCHED" | json_length '.items')
pass "S8: '$sku' is in search ($search_names item(s)) within $SEARCH_SECONDS s"

create_product "$ADMIN_TOKEN" "Smoke-coffee-$sku-twin" 135000 5
pass 'admin created a similar product for the recommendation'

recommend_for "$ALICE_TOKEN" "$product_id"
reco_ids=$(printf '%s' "$RECOMMENDED" | json_array_length)
pass "S8: the product page recommends $reco_ids neighbour(s) within $RECO_SECONDS s"

# The service must never recommend the product to itself.
if printf '%s' "$RECOMMENDED" | grep -q "$product_id"; then
    fail "S8: the recommendations of $product_id contain the product itself: $RECOMMENDED"
fi
pass 'the recommendations do not contain the product itself'

# 3. alice lists products, fills the cart, applies WELCOME10, checks out ---------------------
listed=$(api "$ALICE_TOKEN" GET "$GATEWAY_URL/bff/web/products?page=1&pageSize=50")
expect_status "$listed" 200 'alice lists products'
pass 'alice lists the catalogue through the gateway'

added=$(api "$ALICE_TOKEN" PUT "$GATEWAY_URL/bff/web/cart/items/$product_id" '{"quantity":2}')
expect_status "$added" 200 'alice adds the product to the cart'
pass 'alice added 2 to the cart'

discounted=$(api "$ALICE_TOKEN" POST "$GATEWAY_URL/bff/web/cart/discount" '{"code":"WELCOME10"}')
expect_status "$discounted" 200 'alice applies WELCOME10'
pass 'alice applied WELCOME10'

idempotency_key="smoke-$(uuidgen 2>/dev/null || echo "$sku")"
checked_out=$(api "$ALICE_TOKEN" POST "$GATEWAY_URL/bff/web/cart/checkout" '' -H "Idempotency-Key: $idempotency_key")
expect_status "$checked_out" 202 'alice checks out'
order_id=$(body_of "$checked_out" | json '.orderId')
[[ -n $order_id ]] || fail "checkout answered without an orderId: $(body_of "$checked_out")"
pass "alice checked out ($order_id, Idempotency-Key $idempotency_key)"

poll_order "$ALICE_TOKEN" "$order_id" Confirmed 'happy path'
order=$POLLED_ORDER
[[ $(printf '%s' "$order" | json '.cancelReason') == '' ]] || fail "a confirmed order carries a cancel reason: $order"
pass 'the order reached Confirmed'

poll_cart "$ALICE_TOKEN" 0 'after a confirmed order'
pass 'the cart is empty after the order was confirmed'

product=$(api "$ALICE_TOKEN" GET "$GATEWAY_URL/bff/web/products/$product_id")
expect_status "$product" 200 'alice reads the product back'
on_hand=$(body_of "$product" | json '.product.onHand')
[[ $on_hand == 23 ]] || fail "the stock did not decrease by 2: onHand is $on_hand, expected 23"
pass 'the stock decreased by the ordered quantity'

# 4. the same with the payment mock failing -------------------------------------------------
switched=$(api "$ADMIN_TOKEN" PUT "$PAYMENT_URL/api/v1/payment/mock/behavior" '{"mode":"fail"}')
expect_status "$switched" 200 'admin switches the payment mock to fail'
pass 'the payment mock is in fail mode'

create_product "$ADMIN_TOKEN" Smoke-failure 99000 10
sku_fail=$CREATED_SKU
product_fail=$(printf '%s' "$CREATED_PRODUCT" | json '.id')
[[ -n $product_fail ]] || fail "the second created product has no id: $CREATED_PRODUCT"

added_fail=$(api "$ALICE_TOKEN" PUT "$GATEWAY_URL/bff/web/cart/items/$product_fail" '{"quantity":3}')
expect_status "$added_fail" 200 'alice adds the failing product to the cart'

checked_out_fail=$(api "$ALICE_TOKEN" POST "$GATEWAY_URL/bff/web/cart/checkout" '' -H "Idempotency-Key: smoke-fail-$sku_fail")
expect_status "$checked_out_fail" 202 'alice checks out with the mock failing'
order_fail=$(body_of "$checked_out_fail" | json '.orderId')
pass "alice checked out ($order_fail) with the payment mock failing"

poll_order "$ALICE_TOKEN" "$order_fail" Cancelled 'payment failure'
cancelled=$POLLED_ORDER
reason=$(printf '%s' "$cancelled" | json '.cancelReason')
[[ $reason == PaymentFailed ]] || fail "the order was cancelled with reason '$reason', expected PaymentFailed"
pass 'the order reached Cancelled with PaymentFailed'

product_fail_after=$(api "$ALICE_TOKEN" GET "$GATEWAY_URL/bff/web/products/$product_fail")
expect_status "$product_fail_after" 200 'alice reads the failing product back'
on_hand_fail=$(body_of "$product_fail_after" | json '.product.onHand')
[[ $on_hand_fail == 10 ]] || fail "the stock was not restored: onHand is $on_hand_fail, expected 10"
pass 'the stock went back to its previous value'

poll_cart "$ALICE_TOKEN" 1 'after a cancelled order'
pass 'the cart was reopened with the item back'

# 5. restore the mock ----------------------------------------------------------------------
restored=$(api "$ADMIN_TOKEN" PUT "$PAYMENT_URL/api/v1/payment/mock/behavior" '{"mode":"success"}')
expect_status "$restored" 200 'admin restores the payment mock'
payment_available=""
pass 'the payment mock is back in success mode'

printf '\nsmoke: %d checks passed\n' "$step"
