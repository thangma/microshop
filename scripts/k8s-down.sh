#!/usr/bin/env bash
# Takes the stack down (docs/KUBERNETES.md). The namespace is the whole stack - deleting it is the
# equivalent of `docker compose down -v`, volumes included, which is what makes a clean-room run possible.
#
#   ./scripts/k8s-down.sh               # delete the namespace
#   ./scripts/k8s-down.sh --kind        # and the kind cluster it ran in
#
# Exit code 1 when kubectl or kind is missing.

set -euo pipefail

NAMESPACE="${NAMESPACE:-shop}"
KIND_CLUSTER="${KIND_CLUSTER:-shop}"
DELETE_CLUSTER=0

while [[ $# -gt 0 ]]; do
    case "$1" in
        --kind) DELETE_CLUSTER=1 ;;
        -h|--help)
            sed -n '2,10p' "$0" | sed 's/^# \{0,1\}//'
            exit 0
            ;;
        *)
            printf 'unknown argument: %s\n' "$1" >&2
            exit 1
            ;;
    esac
    shift
done

command -v kubectl >/dev/null 2>&1 || { printf 'kubectl is not on PATH\n' >&2; exit 1; }

# Nothing to talk to is the state this script is asked for, not an error: a caller that tears down
# after a failed bring-up should not fail again because the bring-up never got that far.
if ! kubectl cluster-info >/dev/null 2>&1; then
    printf 'no cluster answers kubectl: nothing to delete\n'
    exit 0
fi

printf -- '-- deleting namespace %s\n' "$NAMESPACE"
kubectl delete namespace "$NAMESPACE" --ignore-not-found --wait=true

if [[ $DELETE_CLUSTER -eq 1 ]]; then
    command -v kind >/dev/null 2>&1 || { printf 'kind is not on PATH\n' >&2; exit 1; }
    if kind get clusters 2>/dev/null | grep -qx "$KIND_CLUSTER"; then
        printf -- '-- deleting kind cluster %s\n' "$KIND_CLUSTER"
        kind delete cluster --name "$KIND_CLUSTER"
    else
        printf 'kind cluster %s does not exist\n' "$KIND_CLUSTER"
    fi
fi

printf 'the stack is gone\n'
