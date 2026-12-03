#!/usr/bin/env bash
# Runs the repository's own smoke test against the cluster (docs/KUBERNETES.md, docs/TESTING.md section 6).
#
#   ./scripts/k8s-verify.sh
#
# It starts five port-forwards - the gateway, the payment mock, Keycloak, the broker's management API
# and the storefront - on the same local ports the compose stack publishes, then runs scripts/smoke.sh
# unchanged. That is the point: the scenarios are the same scenarios, and nothing here reaches around
# the gateway or needs a different build.
#
# Exit code is smoke.sh's. The port-forwards are killed on the way out, so a failed run leaves nothing
# behind.

set -euo pipefail

ROOT="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd)"
NAMESPACE="${NAMESPACE:-shop}"
cd "$ROOT" || exit 1

command -v kubectl >/dev/null 2>&1 || { printf 'kubectl is not on PATH\n' >&2; exit 1; }

pids=()
forward() { # forward <service> <local>:<remote>
    kubectl --namespace "$NAMESPACE" port-forward "svc/$1" "$2" >/dev/null 2>&1 &
    pids+=("$!")
}

cleanup() {
    local pid
    for pid in "${pids[@]:-}"; do
        kill "$pid" 2>/dev/null || true
    done
}
trap cleanup EXIT

printf -- '-- port-forwards\n'
forward gateway 8080:8080
forward payment 5103:8080
forward keycloak 8180:8080
forward rabbitmq 15672:15672
forward storefront 3000:3000

# A port-forward is ready when it accepts a connection; asking the gateway for its liveness is the
# cheapest honest check, and the same one the compose waits use.
for _ in $(seq 1 30); do
    if curl -fsS -m 2 http://localhost:8080/health/live >/dev/null 2>&1; then
        break
    fi
    sleep 1
done

# The storefront serves pages of its own, and the smoke test only goes through the gateway: one
# request to `/` is what proves the Next.js pod of this cluster rendered something.
printf -- '-- the storefront answers on /\n'
code=000
for _ in $(seq 1 30); do
    code=$(curl -sS -m 5 -o /dev/null -w '%{http_code}' http://localhost:3000/ 2>/dev/null) || code=000
    [[ $code == 200 ]] && break
    sleep 1
done
if [[ $code != 200 ]]; then
    printf 'the storefront answered %s, not 200\n' "$code" >&2
    exit 1
fi

printf -- '-- smoke test through the gateway\n'
GATEWAY_URL=http://localhost:8080 \
PAYMENT_URL=http://localhost:5103 \
KEYCLOAK_URL=http://localhost:8180 \
    ./scripts/smoke.sh
