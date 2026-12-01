#!/usr/bin/env bash
# Identity checks for P1.3: the realm issues tokens the APIs will accept.
#
# Requires the `core` profile to be up. Verifies, using scripts/get-token.sh:
#   - alice gets iss=http://localhost:8180/realms/shop, aud contains shop-api, roles contains customer
#   - admin gets the same issuer and audience plus the admin role
#   - the access token lifespan is 15 minutes
#   - the shop-web client is a public client that only allows the code flow with PKCE
#
# Exit code 0 when every expectation holds, 1 otherwise.

set -uo pipefail

ROOT=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd)
cd "$ROOT" || exit 1

KEYCLOAK_URL="${KEYCLOAK_URL:-http://localhost:8180}"
COMPOSE=(docker compose --env-file deploy/.env.example -f deploy/docker-compose.yml)

failures=0
ok() { printf 'ok    %s\n' "$*"; }
bad() {
    printf 'FAIL  %s\n' "$*" >&2
    failures=$((failures + 1))
}

for tool in curl python3; do
    if ! command -v "$tool" >/dev/null 2>&1; then
        printf 'check-keycloak.sh: %s is required\n' "$tool" >&2
        exit 1
    fi
done

# claim <token> <claim path>: prints a claim, one element per line for arrays.
claim() {
    python3 - "$1" "$2" <<'PY'
import base64, json, sys

token, path = sys.argv[1], sys.argv[2]
payload = token.split('.')[1]
payload += '=' * (-len(payload) % 4)
data = json.loads(base64.urlsafe_b64decode(payload))

value = data
for part in path.split('.'):
    value = value.get(part) if isinstance(value, dict) else None

if isinstance(value, list):
    print('\n'.join(str(item) for item in value))
elif value is not None:
    print(value)
PY
}

expect_claim() { # expect_claim <token> <claim path> <expected value> <description>
    local token=$1 claim_path=$2 expected=$3 description=$4
    if claim "$token" "$claim_path" | grep -qx -- "$expected"; then
        ok "$description"
    else
        bad "$description (got: $(claim "$token" "$claim_path" | tr '\n' ' '))"
    fi
}

expect_claim_contains() { # substring match, for audiences that Keycloak may extend
    local token=$1 claim_path=$2 expected=$3 description=$4
    if claim "$token" "$claim_path" | grep -q -- "$expected"; then
        ok "$description"
    else
        bad "$description (got: $(claim "$token" "$claim_path" | tr '\n' ' '))"
    fi
}

echo 'waiting for keycloak'
for _ in $(seq 1 30); do
    if curl -fsS -m 5 "$KEYCLOAK_URL/realms/shop/.well-known/openid-configuration" >/dev/null 2>&1; then
        ok 'the shop realm answers its discovery document'
        break
    fi
    sleep 2
done

alice=$(./scripts/get-token.sh alice) || {
    bad 'alice cannot get a token'
    exit 1
}
admin=$(./scripts/get-token.sh admin) || {
    bad 'admin cannot get a token'
    exit 1
}
ok 'alice and admin got tokens through shop-cli'

expect_claim "$alice" iss "http://localhost:8180/realms/shop" 'alice token issuer is the public issuer'
expect_claim_contains "$alice" aud "shop-api" 'alice token audience contains shop-api'
expect_claim "$alice" roles "customer" 'alice has the customer role'
expect_claim "$admin" roles "admin" 'admin has the admin role'
expect_claim "$admin" roles "customer" 'admin also has the customer role'

lifespan=$(python3 - "$alice" <<'PY'
import base64, json, sys
payload = sys.argv[1].split('.')[1]
payload += '=' * (-len(payload) % 4)
data = json.loads(base64.urlsafe_b64decode(payload))
print(int(data['exp']) - int(data['iat']))
PY
)
if [[ "$lifespan" == "900" ]]; then
    ok 'the access token lifespan is 900 seconds'
else
    bad "the access token lifespan is ${lifespan}s, expected 900s"
fi

# The shop-web client: code flow with PKCE only, no direct grants (public HTTP checks,
# so no admin credentials are needed).
auth_endpoint="$KEYCLOAK_URL/realms/shop/protocol/openid-connect/auth"

status=$(curl -s -o /tmp/keycloak-pkce.html -w '%{http_code}' -G "$auth_endpoint" \
    --data-urlencode "client_id=shop-web" \
    --data-urlencode "response_type=code" \
    --data-urlencode "redirect_uri=http://localhost:3000/" \
    --data-urlencode "scope=openid" \
    --data-urlencode "code_challenge=E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM" \
    --data-urlencode "code_challenge_method=S256")
if [[ "$status" == "200" ]]; then
    ok 'shop-web accepts an authorization request with S256 PKCE'
else
    bad "shop-web rejected a valid S256 PKCE request (HTTP $status)"
fi

status=$(curl -s -o /tmp/keycloak-nopkce.html -w '%{http_code}' -G "$auth_endpoint" \
    --data-urlencode "client_id=shop-web" \
    --data-urlencode "response_type=code" \
    --data-urlencode "redirect_uri=http://localhost:3000/" \
    --data-urlencode "scope=openid")
if [[ "$status" == "200" ]]; then
    bad 'shop-web accepted an authorization request without PKCE, but S256 is required'
else
    ok 'shop-web refuses an authorization request without PKCE'
fi

body=$(curl -s -X POST "$KEYCLOAK_URL/realms/shop/protocol/openid-connect/token" \
    -d "grant_type=password" -d "client_id=shop-web" \
    -d "username=alice" -d "password=alice")
if printf '%s' "$body" | grep -q 'unauthorized_client'; then
    ok 'shop-web refuses the direct access grant'
else
    bad "shop-web answered a password grant: $body"
fi

if [[ $failures -ne 0 ]]; then
    printf '%d identity check(s) failed\n' "$failures" >&2
    exit 1
fi

printf 'identity checks hold\n'
