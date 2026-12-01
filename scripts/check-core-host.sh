#!/usr/bin/env bash
# Core host checks for P2.1-P2.4: the host composes its modules, the `migrate` and `seed` commands
# work against the dev stack, and the running host serves the two health endpoints.
#
# Requires the `core` profile to be up and a .NET SDK on PATH (Gate B runs on a GitHub runner with
# the SDK pinned by global.json; docs/QUESTIONS.md Q2 explains why the authoring sandbox has none).
#
# Exit code 0 when every expectation holds, 1 otherwise.

set -uo pipefail

ROOT=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd)
cd "$ROOT" || exit 1

BASE_URL="${CORE_HOST_URL:-http://127.0.0.1:5100}"
ENV_FILE="${SHOP_ENV_FILE:-deploy/.env}"
ARTIFACTS="$ROOT/.verify"

failures=0
ok() { printf 'ok    %s\n' "$*"; }
bad() {
    printf 'FAIL  %s\n' "$*" >&2
    failures=$((failures + 1))
}

for tool in dotnet curl docker; do
    if ! command -v "$tool" >/dev/null 2>&1; then
        printf 'check-core-host.sh: %s is required\n' "$tool" >&2
        exit 1
    fi
done

mkdir -p "$ARTIFACTS"

# deploy/.env is read line by line and exported, never sourced: values contain ';' and would run
# as commands. Telemetry is switched off so the command output stays readable.
if [[ -f "$ENV_FILE" ]]; then
    while IFS= read -r line || [[ -n "$line" ]]; do
        [[ -z "${line//[[:space:]]/}" ]] && continue
        [[ "$line" == \#* ]] && continue
        export "$line"
    done < "$ENV_FILE"
fi
export Otel__Enabled=false

# --- migrate -----------------------------------------------------------------------------

migrate_log="$ARTIFACTS/core-migrate.log"
if dotnet run --project src/Shop.Core -- migrate >"$migrate_log" 2>&1; then
    ok 'migrate exits 0'
else
    bad "migrate failed: $(tail -n 3 "$migrate_log" | tr '\n' ' ')"
fi

if grep -q 'migrate: 3 module(s) registered' "$migrate_log"; then
    ok 'migrate sees the module registry (catalog, cart, ordering)'
else
    bad "migrate did not report the module registry: $(grep -c 'migrate:' "$migrate_log" || true) log line(s)"
fi

if dotnet run --project src/Shop.Core -- migrate >>"$migrate_log" 2>&1; then
    ok 'migrate is idempotent (second run exits 0)'
else
    bad 'the second migrate run failed'
fi

tables=$(docker compose --env-file "$ENV_FILE" -f deploy/docker-compose.yml exec -T postgres \
    psql -U "${POSTGRES_USER:-postgres}" -d shop -tAc \
    "select count(*) from information_schema.tables where table_schema = 'wolverine_core'" 2>/dev/null)
tables=${tables//[[:space:]]/}
if [[ "$tables" =~ ^[0-9]+$ ]] && (( tables > 0 )); then
    ok "wolverine_core holds $tables table(s) after migrate"
else
    bad "wolverine_core has no tables after migrate (got '${tables:-<empty>}')"
fi

# The Catalog module owns catalog.products/catalog.stock/catalog.reservations, created by its
# own migrations: this is what proves the module was really registered with the host and not only
# with the test fixture.
catalog_tables=$(docker compose --env-file "$ENV_FILE" -f deploy/docker-compose.yml exec -T postgres \
    psql -U "${POSTGRES_USER:-postgres}" -d shop -tAc \
    "select count(*) from information_schema.tables where table_schema = 'catalog' and table_name in ('products', 'stock', 'reservations', '__ef_migrations')" 2>/dev/null)
catalog_tables=${catalog_tables//[[:space:]]/}
if [[ "${catalog_tables:-0}" == "4" ]]; then
    ok 'migrate created catalog.products, catalog.stock, catalog.reservations and the EF history table'
else
    bad "catalog schema is missing tables after migrate (found ${catalog_tables:-0} of 4)"
fi

# Cart owns four tables (docs/ARCHITECTURE.md section 4), created by its own migration.
cart_tables=$(docker compose --env-file "$ENV_FILE" -f deploy/docker-compose.yml exec -T postgres \
    psql -U "${POSTGRES_USER:-postgres}" -d shop -tAc \
    "select count(*) from information_schema.tables where table_schema = 'cart' and table_name in ('carts', 'cart_items', 'discount_codes', 'idempotency_keys')" 2>/dev/null)
cart_tables=${cart_tables//[[:space:]]/}
if [[ "${cart_tables:-0}" == "4" ]]; then
    ok 'migrate created the four cart tables'
else
    bad "cart schema is missing tables after migrate (found ${cart_tables:-0} of 4)"
fi

# Ordering owns orders and their lines (docs/ARCHITECTURE.md section 4), plus its own history table.
ordering_tables=$(docker compose --env-file "$ENV_FILE" -f deploy/docker-compose.yml exec -T postgres \
    psql -U "${POSTGRES_USER:-postgres}" -d shop -tAc \
    "select count(*) from information_schema.tables where table_schema = 'ordering' and table_name in ('orders', 'order_lines', '__ef_migrations')" 2>/dev/null)
ordering_tables=${ordering_tables//[[:space:]]/}
if [[ "${ordering_tables:-0}" == "3" ]]; then
    ok 'migrate created ordering.orders, ordering.order_lines and the EF history table'
else
    bad "ordering schema is missing tables after migrate (found ${ordering_tables:-0} of 3)"
fi

# --- seed --------------------------------------------------------------------------------

# P2.4: `seed` writes the 20 products of docs/CONTRACTS.md section 3 through the same command the
# API uses, so each one also publishes ProductUpserted through the outbox.
seed_log="$ARTIFACTS/core-seed.log"
if dotnet run --project src/Shop.Core -- seed >"$seed_log" 2>&1; then
    ok 'seed exits 0'
else
    bad "seed failed: $(tail -n 3 "$seed_log" | tr '\n' ' ')"
fi

if grep -q 'seed: catalog created 20 product(s), 0 already present' "$seed_log"; then
    ok 'seed created the 20 products of CONTRACTS section 3'
else
    bad "seed did not create 20 products: $(grep 'seed: catalog' "$seed_log" | tail -n 1)"
fi

if dotnet run --project src/Shop.Core -- seed >>"$seed_log" 2>&1; then
    ok 'seed is idempotent (second run exits 0)'
else
    bad 'the second seed run failed'
fi

if grep -q 'seed: catalog created 0 product(s), 20 already present' "$seed_log"; then
    ok 'the second seed run created nothing'
else
    bad "the second seed run was not a no-op: $(grep 'seed: catalog' "$seed_log" | tail -n 1)"
fi

seed_rows=$(docker compose --env-file "$ENV_FILE" -f deploy/docker-compose.yml exec -T postgres \
    psql -U "${POSTGRES_USER:-postgres}" -d shop -tAc \
    "select count(*) || ':' || count(distinct sku) from catalog.products" 2>/dev/null)
seed_rows=${seed_rows//[[:space:]]/}
if [[ "$seed_rows" == "20:20" ]]; then
    ok 'catalog.products holds 20 products with 20 distinct SKUs'
else
    bad "expected 20 rows with 20 distinct SKUs after seed, got '${seed_rows:-<empty>}'"
fi

cart_discounts=$(docker compose --env-file "$ENV_FILE" -f deploy/docker-compose.yml exec -T postgres \
    psql -U "${POSTGRES_USER:-postgres}" -d shop -tAc \
    "select count(*) from cart.discount_codes" 2>/dev/null)
cart_discounts=${cart_discounts//[[:space:]]/}
if [[ "${cart_discounts:-0}" == "2" ]]; then
    ok 'seed created the two discount codes (WELCOME10, SAVE50K)'
else
    bad "expected 2 discount codes after seed, got '${cart_discounts:-<empty>}'"
fi

# --- the running host --------------------------------------------------------------------

publish_dir="$ARTIFACTS/core-host"
if dotnet publish src/Shop.Core -c Release -o "$publish_dir" -v quiet >"$ARTIFACTS/core-publish.log" 2>&1; then
    ok 'the Core host publishes'
else
    bad "publish failed: $(tail -n 3 "$ARTIFACTS/core-publish.log" | tr '\n' ' ')"
fi

host_log="$ARTIFACTS/core-host.log"
host_pid=""
cleanup() {
    if [[ -n "$host_pid" ]] && kill -0 "$host_pid" 2>/dev/null; then
        kill "$host_pid" 2>/dev/null
        wait "$host_pid" 2>/dev/null
    fi
}
trap cleanup EXIT

ASPNETCORE_URLS="$BASE_URL" dotnet "$publish_dir/Shop.Core.dll" >"$host_log" 2>&1 &
host_pid=$!

started=false
for _ in $(seq 1 60); do
    if curl -fsS -m 2 "$BASE_URL/health/live" >/dev/null 2>&1; then
        started=true
        break
    fi
    if ! kill -0 "$host_pid" 2>/dev/null; then
        break
    fi
    sleep 1
done

if [[ "$started" != true ]]; then
    bad "the host did not answer /health/live within 60s: $(tail -n 5 "$host_log" | tr '\n' ' ')"
else
    ok "the host answers /health/live on $BASE_URL"

    ready_status=$(curl -s -o /dev/null -w '%{http_code}' -m 5 "$BASE_URL/health/ready")
    if [[ "$ready_status" == "200" ]]; then
        ok '/health/ready answers 200'
    else
        bad "/health/ready answered $ready_status"
    fi
fi

cleanup
host_pid=""

if [[ $failures -ne 0 ]]; then
    # The exception header is at the top of the log, the useful tail is at the bottom: print both
    # so the annotation published by infra.yml carries the reason without the action logs.
    for excerpt in "$migrate_log" "$host_log" "$ARTIFACTS/core-publish.log"; do
        [[ -s "$excerpt" ]] || continue
        printf '\n---- %s\n' "${excerpt#"$ROOT/"}"
        grep -m 8 -E 'Unhandled exception|Exception:|fail:|error [A-Z]+[0-9]+' "$excerpt" |
            cut -c1-400 | sed 's/^/   | /'
    done
    printf '\n%d core host check(s) failed\n' "$failures" >&2
    exit 1
fi

printf 'core host checks hold\n'
