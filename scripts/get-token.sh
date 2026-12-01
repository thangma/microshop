#!/usr/bin/env bash
# Fetches a dev access token from the local Keycloak realm (docs/INFRA.md section 5).
#
#   ./scripts/get-token.sh            # alice
#   ./scripts/get-token.sh admin      # admin, role admin + customer
#   ./scripts/get-token.sh alice secret
#
# Uses the public `shop-cli` client with direct access grants, which the realm enables for
# dev and tests only. Prints the raw JWT to stdout so it can be piped into curl -H.

set -euo pipefail

USER_NAME="${1:-alice}"
PASSWORD="${2:-$USER_NAME}"
KEYCLOAK_URL="${KEYCLOAK_URL:-http://localhost:8180}"
KEYCLOAK_REALM="${KEYCLOAK_REALM:-shop}"
KEYCLOAK_CLIENT="${KEYCLOAK_CLIENT:-shop-cli}"

endpoint="$KEYCLOAK_URL/realms/$KEYCLOAK_REALM/protocol/openid-connect/token"

response=$(curl -fsS -m 15 -X POST "$endpoint" \
    -d "grant_type=password" \
    -d "client_id=$KEYCLOAK_CLIENT" \
    -d "username=$USER_NAME" \
    -d "password=$PASSWORD" \
    -d "scope=openid") || {
    printf 'Keycloak did not issue a token for %s at %s\n' "$USER_NAME" "$endpoint" >&2
    printf 'Is the stack up (docker compose --profile core up -d --wait)?\n' >&2
    exit 1
}

if command -v jq >/dev/null 2>&1; then
    token=$(printf '%s' "$response" | jq -r '.access_token // empty')
else
    token=$(printf '%s' "$response" |
        python3 -c 'import json,sys; print(json.load(sys.stdin).get("access_token", ""))')
fi

if [[ -z "$token" ]]; then
    printf 'Keycloak answered without an access_token:\n%s\n' "$response" >&2
    exit 1
fi

printf '%s\n' "$token"
