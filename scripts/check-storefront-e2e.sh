#!/usr/bin/env bash
# The browser test of the storefront (docs/TESTING.md section 6, P8.2).
#
# Runs the one Playwright test of `web/storefront/e2e` against the stack the compose file started:
# alice signs in through Keycloak, adds a product, checks out and sees the order `Confirmed`. It
# needs the `apps` profile (the storefront, the gateway, the BFFs) and, through them, `core`.
#
# Prints one `ok`/`FAIL` line and exits non-zero on failure, the shape the other check scripts use.

set -uo pipefail

ROOT=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd)
cd "$ROOT" || exit 1

STOREFRONT_URL=${STOREFRONT_URL:-http://localhost:3000}
STOREFRONT="$ROOT/web/storefront"

if ! curl -fsS -m 5 "$STOREFRONT_URL/" >/dev/null 2>&1; then
    printf 'FAIL  the storefront does not answer on %s (is the apps profile up?)\n' "$STOREFRONT_URL" >&2
    exit 1
fi

if [[ ! -d "$STOREFRONT/node_modules" ]]; then
    printf 'installing the storefront dependencies\n'
    (cd "$STOREFRONT" && npm ci --no-audit --no-fund) || {
        printf 'FAIL  npm ci failed\n' >&2
        exit 1
    }
fi

# The browsers are not part of `npm ci`. `playwright install` is a no-op when the build is already in
# the cache, so this is cheap on a developer's machine and a download on a fresh runner.
if ! (cd "$STOREFRONT" && npx --no-install playwright install chromium); then
    printf 'FAIL  the chromium build playwright needs could not be installed\n' >&2
    exit 1
fi

printf 'the storefront end-to-end test\n'

if (cd "$STOREFRONT" && STOREFRONT_URL="$STOREFRONT_URL" CI=1 npm run e2e); then
    printf 'ok    alice signed in, bought a product, and saw the order Confirmed\n'
    exit 0
fi

printf 'FAIL  the storefront end-to-end test failed\n' >&2
exit 1
