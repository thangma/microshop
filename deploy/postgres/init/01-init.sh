#!/usr/bin/env bash
# First-boot initialisation of the Shop database (docs/INFRA.md section 4).
#
# Runs inside the postgres container, as the superuser, only when the data volume is empty.
# A shell script rather than plain SQL because every password comes from the environment.
#
# Creates: databases shop and keycloak, extension vector in shop, one schema per module and
# service plus the Wolverine schemas, one login role per schema owner, and grants that stop
# a module from touching another module's schema (scenario S10).

set -euo pipefail

require_env() {
    local name
    for name in "$@"; do
        if [[ -z "${!name:-}" ]]; then
            printf '01-init.sh: %s is required\n' "$name" >&2
            exit 1
        fi
    done
}

require_env CORE_DB_PASSWORD CATALOG_DB_PASSWORD CART_DB_PASSWORD ORDERING_DB_PASSWORD \
    PAYMENT_DB_PASSWORD RECO_DB_PASSWORD KEYCLOAK_DB_PASSWORD

KEYCLOAK_DB_USER="${KEYCLOAK_DB_USER:-keycloak_app}"
PGUSER_BOOTSTRAP="${POSTGRES_USER:-postgres}"
SHOP_DB="${POSTGRES_DB:-shop}"

psql_admin() {
    psql --no-psqlrc --set=ON_ERROR_STOP=1 --username "$PGUSER_BOOTSTRAP" --dbname postgres "$@"
}

psql_in() {
    psql --no-psqlrc --set=ON_ERROR_STOP=1 --username "$PGUSER_BOOTSTRAP" --dbname "$1" "${@:2}"
}

create_role() {
    local role=$1 password=$2
    psql_admin --set=role="$role" --set=pw="$password" <<'SQL'
SELECT format('CREATE ROLE %I LOGIN PASSWORD %L', :'role', :'pw')
WHERE NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = :'role')\gexec
SELECT format('ALTER ROLE %I PASSWORD %L', :'role', :'pw')\gexec
SQL
    printf 'role %s ready\n' "$role"
}

echo 'creating roles'
create_role core_app "$CORE_DB_PASSWORD"
create_role catalog_app "$CATALOG_DB_PASSWORD"
create_role cart_app "$CART_DB_PASSWORD"
create_role ordering_app "$ORDERING_DB_PASSWORD"
create_role payment_app "$PAYMENT_DB_PASSWORD"
create_role reco_app "$RECO_DB_PASSWORD"
create_role search_app "$SEARCH_DB_PASSWORD"
create_role "$KEYCLOAK_DB_USER" "$KEYCLOAK_DB_PASSWORD"

echo 'creating databases'
psql_admin --set=shop="$SHOP_DB" --set=kc="$KEYCLOAK_DB_USER" <<'SQL'
SELECT format('CREATE DATABASE %I OWNER %I', :'shop', current_user)
WHERE NOT EXISTS (SELECT 1 FROM pg_database WHERE datname = :'shop')\gexec
SELECT format('CREATE DATABASE %I OWNER %I', 'keycloak', :'kc')
WHERE NOT EXISTS (SELECT 1 FROM pg_database WHERE datname = 'keycloak')\gexec
SQL

echo "creating schemas and grants in $SHOP_DB"
psql_in "$SHOP_DB" <<SQL
CREATE EXTENSION IF NOT EXISTS vector;

CREATE SCHEMA IF NOT EXISTS catalog AUTHORIZATION catalog_app;
CREATE SCHEMA IF NOT EXISTS cart AUTHORIZATION cart_app;
CREATE SCHEMA IF NOT EXISTS ordering AUTHORIZATION ordering_app;
CREATE SCHEMA IF NOT EXISTS payment AUTHORIZATION payment_app;
CREATE SCHEMA IF NOT EXISTS reco AUTHORIZATION reco_app;
-- Search owns the PostgreSQL fallback index (Search__Backend=postgres) and its inbox.
CREATE SCHEMA IF NOT EXISTS search AUTHORIZATION search_app;
CREATE SCHEMA IF NOT EXISTS wolverine_core AUTHORIZATION core_app;
CREATE SCHEMA IF NOT EXISTS wolverine_payment AUTHORIZATION payment_app;
CREATE SCHEMA IF NOT EXISTS wolverine_reco AUTHORIZATION reco_app;
CREATE SCHEMA IF NOT EXISTS wolverine_search AUTHORIZATION search_app;

-- Module roles share the core messaging schema, nothing else.
GRANT USAGE, CREATE ON SCHEMA wolverine_core TO catalog_app, cart_app, ordering_app;

-- Sharing the schema is not enough: the saga, the outbox and the inbox live in wolverine_core and a
-- handler writes them with the module's own connection, so without table rights every handler that
-- returns a message dies at runtime - in a container only, because the integration tests connect as a
-- superuser. That is how the phase-5 gate first showed up: `catalog.reserve-stock` dead-lettered and
-- every order sat in `Pending` (docs/PROGRESS.md, docs/QUESTIONS.md Q20).
GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA wolverine_core
    TO catalog_app, cart_app, ordering_app;
GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA wolverine_core
    TO catalog_app, cart_app, ordering_app;

-- Wolverine creates its tables on first start, long after this script has run, so the same rights have
-- to apply to whatever appears later. Any of the four roles may be the one that creates them first.
ALTER DEFAULT PRIVILEGES FOR ROLE core_app IN SCHEMA wolverine_core
    GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO catalog_app, cart_app, ordering_app;
ALTER DEFAULT PRIVILEGES FOR ROLE core_app IN SCHEMA wolverine_core
    GRANT USAGE, SELECT ON SEQUENCES TO catalog_app, cart_app, ordering_app;
ALTER DEFAULT PRIVILEGES FOR ROLE catalog_app IN SCHEMA wolverine_core
    GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO core_app, cart_app, ordering_app;
ALTER DEFAULT PRIVILEGES FOR ROLE cart_app IN SCHEMA wolverine_core
    GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO core_app, catalog_app, ordering_app;
ALTER DEFAULT PRIVILEGES FOR ROLE ordering_app IN SCHEMA wolverine_core
    GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO core_app, catalog_app, cart_app;

-- Nobody but an owner may create objects in the public schema.
REVOKE ALL ON SCHEMA public FROM PUBLIC;

-- pgvector installs its type into `public`, and a type is only reachable from a role that may use
-- that schema. Without this grant every `CREATE TABLE ... vector(N)` of the Recommendation service
-- fails with `type "vector" does not exist` - a permission error dressed as a syntax one, invisible
-- to the integration tests because they connect as the superuser (docs/QUESTIONS.md Q25).
GRANT USAGE ON SCHEMA public TO reco_app;

-- Connection is opt-in: a role that is not listed cannot even connect.
REVOKE CONNECT ON DATABASE "$SHOP_DB" FROM PUBLIC;
GRANT CONNECT ON DATABASE "$SHOP_DB" TO core_app, catalog_app, cart_app, ordering_app, payment_app, reco_app, search_app;

-- Each module applies its own migrations, and "create schema if not exists" is checked against
-- the database before it looks at the schema, so the module roles need CREATE here as well. It
-- only lets them add a schema: data in another module's schema stays unreachable (scenario S10).
GRANT CREATE ON DATABASE "$SHOP_DB" TO core_app, catalog_app, cart_app, ordering_app, payment_app, reco_app, search_app;
SQL

echo 'locking down the keycloak database'
psql_in keycloak --set=kc="$KEYCLOAK_DB_USER" <<'SQL'
REVOKE ALL ON DATABASE keycloak FROM PUBLIC;
SELECT format('GRANT CONNECT ON DATABASE keycloak TO %I', :'kc')\gexec
SELECT format('GRANT ALL ON SCHEMA public TO %I', :'kc')\gexec
SQL

echo 'postgres initialisation finished'
