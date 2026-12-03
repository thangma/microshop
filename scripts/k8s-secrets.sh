#!/usr/bin/env bash
# Creates the `shop-secrets` Secret from deploy/.env (docs/KUBERNETES.md).
#
#   ./scripts/k8s-secrets.sh                          # from deploy/.env
#   SHOP_ENV_FILE=deploy/.env.local ./scripts/k8s-secrets.sh
#
# Only the credential keys are copied, never the whole file: deploy/.env also carries the *host*
# wiring of infra mode (`Host=localhost`, `Rabbit__Host=localhost`), and a pod that inherited those
# would look for PostgreSQL on its own loopback. The manifests spell out the in-cluster names and use
# these values for the passwords (and the two Keycloak bootstraps) only.
#
# No secret is written to git: this reads a git-ignored file and writes to the cluster. Exit code 1
# when the file is missing, a key is missing, or kubectl is not available.

set -euo pipefail

ROOT="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd)"
ENV_FILE="${SHOP_ENV_FILE:-$ROOT/deploy/.env}"
NAMESPACE="${NAMESPACE:-shop}"

command -v kubectl >/dev/null 2>&1 || { printf 'kubectl is not on PATH\n' >&2; exit 1; }
[[ -f "$ENV_FILE" ]] || { printf '%s is missing: cp deploy/.env.example deploy/.env\n' "$ENV_FILE" >&2; exit 1; }

# The credentials the manifests reference, and nothing else.
KEYS=(
    POSTGRES_USER POSTGRES_PASSWORD POSTGRES_DB
    CORE_DB_PASSWORD CATALOG_DB_PASSWORD CART_DB_PASSWORD ORDERING_DB_PASSWORD
    PAYMENT_DB_PASSWORD SEARCH_DB_PASSWORD RECO_DB_PASSWORD
    KEYCLOAK_DB_USER KEYCLOAK_DB_PASSWORD
    RABBITMQ_DEFAULT_USER RABBITMQ_DEFAULT_PASS RABBITMQ_DEFAULT_VHOST
    KC_BOOTSTRAP_ADMIN_USERNAME KC_BOOTSTRAP_ADMIN_PASSWORD
    GRAFANA_ADMIN_USER GRAFANA_ADMIN_PASSWORD
    STOREFRONT_AUTH_SECRET
)

missing=()
args=()
for key in "${KEYS[@]}"; do
    value=$(sed -n "s/^${key}=//p" "$ENV_FILE" | tail -1)
    if [[ -z "$value" ]]; then
        missing+=("$key")
        continue
    fi
    args+=("--from-literal=${key}=${value}")
done

if [[ ${#missing[@]} -gt 0 ]]; then
    printf 'missing in %s: %s\n' "$ENV_FILE" "${missing[*]}" >&2
    exit 1
fi

printf -- '-- secret shop-secrets (%d keys)\n' "${#args[@]}"
kubectl create secret generic shop-secrets --namespace "$NAMESPACE" "${args[@]}" \
    --dry-run=client -o yaml | kubectl apply -f - >/dev/null

printf 'shop-secrets in namespace %s is up to date\n' "$NAMESPACE"
