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

# The shared messaging schema is shared on purpose (docs/QUESTIONS.md Q20): a module handler writes the
# outbox, the inbox and the saga with its own connection, so every module role needs real DML rights on
# wolverine_core. A missing GRANT is invisible until a message dies at runtime, which is exactly what
# happened to `catalog.reserve-stock` (P5.5).
outbox_privilege() { # outbox_privilege <role>
    local role=$1 answer
    if ! answer=$(psql_as "$role" shop "SELECT to_regclass('wolverine_core.wolverine_outgoing_envelopes')" 2>&1); then
        bad "$role cannot reach wolverine_core.wolverine_outgoing_envelopes"
        sed 's/^/      /' <<<"$answer" | head -5
        return
    fi
    if ! grep -q 'wolverine_outgoing_envelopes' <<<"$answer"; then
        printf 'skip  %s: the shared outbox does not exist yet (no Core host has started)\n' "$role"
        return
    fi
    answer=$(psql_as "$role" shop "SELECT has_table_privilege(current_user, 'wolverine_core.wolverine_outgoing_envelopes', 'INSERT') AND has_table_privilege(current_user, 'wolverine_core.wolverine_incoming_envelopes', 'SELECT')" 2>&1)
    if grep -qE '^ t$' <<<"$answer"; then
        ok "$role may write the shared outbox and read the inbox"
    else
        bad "$role may write the shared outbox and read the inbox (got: $answer)"
    fi
}

for role in catalog_app cart_app ordering_app; do
    outbox_privilege "$role"
done

expect_success "the vector extension is installed in shop" \
    psql_as catalog_app shop "SELECT extname FROM pg_extension WHERE extname = 'vector'"

# The type lives in `public`, so using it needs USAGE on that schema as well as the extension
# (docs/QUESTIONS.md Q25). Without this line the Recommendation service dies at start-up with
# `type "vector" does not exist`, and nothing else in the gate notices.
expect_success "reco_app can use the vector type" \
    psql_as reco_app shop "SELECT '[1,2,3]'::vector"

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
