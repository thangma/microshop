#!/usr/bin/env bash
# Scenario S10: the database enforces module boundaries, not just the architecture tests.
#
# Requires the `core` profile to be up (docker compose ... up -d --wait). Proves that
#   - catalog_app can create and read inside its own schema,
#   - catalog_app cannot read cart.*,
#   - catalog_app cannot even connect to the keycloak database,
#   - pgvector is installed in shop.
#
# Exit code 0 when every expectation holds, 1 otherwise.

set -uo pipefail

ROOT=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd)
cd "$ROOT" || exit 1

COMPOSE=(docker compose --env-file deploy/.env.example -f deploy/docker-compose.yml)

failures=0

ok() { printf 'ok    %s\n' "$*"; }
bad() {
    printf 'FAIL  %s\n' "$*" >&2
    failures=$((failures + 1))
}

psql_as() { # psql_as <role> <database> <sql>
    "${COMPOSE[@]}" exec -T postgres \
        psql --no-psqlrc --set=ON_ERROR_STOP=1 --username "$1" --dbname "$2" --command "$3"
}

expect_success() { # expect_success <description> <command...>
    local description=$1
    shift
    if "$@" >/tmp/db-check.out 2>&1; then
        ok "$description"
    else
        bad "$description"
        sed 's/^/      /' /tmp/db-check.out | head -5
    fi
}

expect_permission_denied() { # expect_permission_denied <description> <command...>
    local description=$1
    shift
    if "$@" >/tmp/db-check.out 2>&1; then
        bad "$description (the command succeeded, it should have been refused)"
        return
    fi
    if grep -qE 'permission denied|must be owner|no privileges' /tmp/db-check.out; then
        ok "$description"
    else
        bad "$description (refused, but not with a permission error)"
        sed 's/^/      /' /tmp/db-check.out | head -5
    fi
}

printf 'database boundary checks (scenario S10)\n'

expect_success "catalog_app can write in its own schema" \
    psql_as catalog_app shop "CREATE TABLE IF NOT EXISTS catalog.boundary_probe (id integer)"
expect_success "catalog_app can read its own table" \
    psql_as catalog_app shop "SELECT count(*) FROM catalog.boundary_probe"

expect_success "cart_app can write in its own schema" \
    psql_as cart_app shop "CREATE TABLE IF NOT EXISTS cart.boundary_probe (id integer)"

expect_permission_denied "catalog_app cannot read cart.boundary_probe" \
    psql_as catalog_app shop "SELECT count(*) FROM cart.boundary_probe"
expect_permission_denied "catalog_app cannot create objects in the cart schema" \
    psql_as catalog_app shop "CREATE TABLE cart.intruder (id integer)"

expect_success "the vector extension is installed in shop" \
    psql_as catalog_app shop "SELECT extname FROM pg_extension WHERE extname = 'vector'"

expect_success "keycloak_app can connect to the keycloak database" \
    "${COMPOSE[@]}" exec -T postgres psql --no-psqlrc --set=ON_ERROR_STOP=1 \
    --username keycloak_app --dbname keycloak --command "SELECT 1"
expect_permission_denied "catalog_app cannot connect to the keycloak database" \
    "${COMPOSE[@]}" exec -T postgres psql --no-psqlrc --set=ON_ERROR_STOP=1 \
    --username catalog_app --dbname keycloak --command "SELECT 1"

# Leave the database as we found it.
psql_as catalog_app shop "DROP TABLE IF EXISTS catalog.boundary_probe" >/dev/null 2>&1
psql_as cart_app shop "DROP TABLE IF EXISTS cart.boundary_probe" >/dev/null 2>&1

if [[ $failures -ne 0 ]]; then
    printf '%d database boundary check(s) failed\n' "$failures" >&2
    exit 1
fi

printf 'database boundaries hold\n'
