#!/usr/bin/env bash
# Brings the stack up on Kubernetes (docs/KUBERNETES.md).
#
#   ./scripts/k8s-up.sh                 # onto the current kubectl context (overlay kind by default)
#   ./scripts/k8s-up.sh --kind          # create the kind cluster, build and load the images, then all of it
#   OVERLAY=full ./scripts/k8s-up.sh    # with OpenSearch, the model and the observability stack
#
# The order is the compose `depends_on` order, said out loud: the datastores before Keycloak, the
# migrations and the seed before the hosts that need them, the hosts before the edge. Every wait is a
# `kubectl rollout status` or a Job condition, so a failure names the pod that did not become ready
# rather than a timeout with no address.
#
# Exit code 1 when kubectl, kind or docker is missing, or when a rollout does not finish.

set -euo pipefail

ROOT="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$ROOT" || exit 1

NAMESPACE="${NAMESPACE:-shop}"
OVERLAY="${OVERLAY:-kind}"
KIND_CLUSTER="${KIND_CLUSTER:-shop}"
CREATE_CLUSTER=0
TIMEOUT="${TIMEOUT:-600s}"

while [[ $# -gt 0 ]]; do
    case "$1" in
        --kind) CREATE_CLUSTER=1 ;;
        -h|--help)
            sed -n '2,16p' "$0" | sed 's/^# \{0,1\}//'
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

# A wait that fails should hand back the cluster it found, not just the line it was waiting for: the
# pods that are not ready and the events that say why are the only useful part of a red run.
describe_the_cluster() {
    printf -- '-- pods\n'
    kubectl --namespace "$NAMESPACE" get pods -o wide
    printf -- '-- events\n'
    kubectl --namespace "$NAMESPACE" get events --sort-by=.lastTimestamp | tail -n 20
}

wait_rollout() { # wait_rollout <kind/name ...>
    local target
    for target in "$@"; do
        printf -- '-- waiting for %s\n' "$target"
        kubectl --namespace "$NAMESPACE" rollout status "$target" --timeout "$TIMEOUT" || {
            describe_the_cluster
            return 1
        }
    done
}

if [[ $CREATE_CLUSTER -eq 1 ]]; then
    command -v kind >/dev/null 2>&1 || { printf 'kind is not on PATH\n' >&2; exit 1; }
    if ! kind get clusters 2>/dev/null | grep -qx "$KIND_CLUSTER"; then
        printf -- '-- creating kind cluster %s\n' "$KIND_CLUSTER"
        kind create cluster --config deploy/k8s/kind-config.yaml
        # OpenSearch needs this on the node, not on the host (docs/INFRA.md section 8); with the base
        # overlay nothing reads it, and setting it costs one command.
        docker exec "${KIND_CLUSTER}-control-plane" sysctl -w vm.max_map_count=262144 >/dev/null
    fi
    KIND_CLUSTER="$KIND_CLUSTER" ./scripts/k8s-images.sh
fi

printf -- '-- namespace and configuration\n'
kubectl create namespace "$NAMESPACE" --dry-run=client -o yaml | kubectl apply -f - >/dev/null
./scripts/k8s-config.sh
./scripts/k8s-secrets.sh

printf -- '-- applying deploy/k8s/overlays/%s\n' "$OVERLAY"
kubectl apply -k "deploy/k8s/overlays/${OVERLAY}"

# The datastores first: everything else discovers them by name and would only restart while waiting.
wait_rollout statefulset/postgres statefulset/rabbitmq deployment/redis deployment/keycloak

# The catalogue seed is a Job, so "ready" is a condition rather than a rollout.
printf -- '-- waiting for the seed job\n'
kubectl --namespace "$NAMESPACE" wait --for=condition=complete job/shop-seed --timeout "$TIMEOUT" || {
    kubectl --namespace "$NAMESPACE" describe job shop-seed
    kubectl --namespace "$NAMESPACE" logs job/shop-seed --tail=40 --all-containers 2>&1 || true
    describe_the_cluster
    exit 1
}

# Whatever the overlay applied, in one list: the base has eight deployments and the kind overlay
# adds six more, and listing them by hand is how a manifest ends up applied but never waited for.
mapfile -t deployments < <(kubectl --namespace "$NAMESPACE" get deployment -o name)
wait_rollout "${deployments[@]}"

printf '\nthe stack is up in namespace %s\n' "$NAMESPACE"
printf '  gateway     http://localhost:30080  (NodePort; `kubectl port-forward svc/gateway 8080:8080` also works)\n'
printf '  keycloak    kubectl --namespace %s port-forward svc/keycloak 8180:8080\n' "$NAMESPACE"
printf '  grafana     kubectl --namespace %s port-forward svc/grafana 3001:3000\n' "$NAMESPACE"
printf '  smoke test  ./scripts/k8s-verify.sh\n'
