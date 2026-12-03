#!/usr/bin/env bash
# Creates the ConfigMaps that carry files this repository already owns into the cluster (docs/KUBERNETES.md).
#
#   ./scripts/k8s-config.sh                      # namespace shop, configmaps from deploy/
#   NAMESPACE=shop-dev ./scripts/k8s-config.sh   # somewhere else
#
# The manifests in deploy/k8s reference these ConfigMaps by name and nothing else. Keeping the files
# where they are - deploy/keycloak/shop-realm.json, deploy/postgres/init/01-init.sh, deploy/otel/... -
# means the compose stack and the cluster read one copy of each, and a kustomize load restrictor never
# has to be switched off to reach outside its own directory.
#
# Idempotent: every ConfigMap is created or replaced, so re-running after editing a file is the update
# path. Exit code 0 on success, 1 when kubectl is missing or the cluster did not answer.

set -euo pipefail

ROOT="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd)"
NAMESPACE="${NAMESPACE:-shop}"

command -v kubectl >/dev/null 2>&1 || { printf 'kubectl is not on PATH\n' >&2; exit 1; }
cd "$ROOT" || exit 1

apply() { # apply <name> <from-file arguments...>
    local name=$1
    shift
    printf -- '-- configmap %s\n' "$name"
    kubectl create configmap "$name" --namespace "$NAMESPACE" "$@" \
        --dry-run=client -o yaml | kubectl apply -f - >/dev/null
}

# The database, its schemas and its roles: one script, run by the entrypoint on first boot.
apply postgres-init --from-file=01-init.sh=deploy/postgres/init/01-init.sh
# The realm the stack signs in against, imported by `start-dev --import-realm`.
apply keycloak-realm --from-file=shop-realm.json=deploy/keycloak/shop-realm.json
# Per-object broker metrics, which is what the dashboards and the dead-letter panel read.
apply rabbitmq-config --from-file=20-shop.conf=deploy/rabbitmq/20-shop.conf
# The observability pipeline: the same collector, scrape and dashboard files as compose.
apply otel-config --from-file=collector.yaml=deploy/otel/collector.yaml
apply prometheus-config --from-file=prometheus.yml=deploy/prometheus/prometheus.yml
apply tempo-config --from-file=tempo.yaml=deploy/tempo/tempo.yaml
apply loki-config --from-file=loki.yaml=deploy/loki/loki.yaml
apply postgres-exporter-queries --from-file=queries.yaml=deploy/postgres-exporter/queries.yaml
# Grafana reads the provider files from the two directories they are named after, and the dashboards
# from the path the provider names.
apply grafana-provisioning \
    --from-file=datasources.yaml=deploy/grafana/provisioning/datasources/datasources.yaml \
    --from-file=dashboards.yaml=deploy/grafana/provisioning/dashboards/dashboards.yaml
apply grafana-dashboards \
    --from-file=golden-signals.json=deploy/grafana/dashboards/golden-signals.json \
    --from-file=messaging.json=deploy/grafana/dashboards/messaging.json
# The embedding-model entrypoint, only used by overlays that include the `ai` component.
apply ollama-start --from-file=start-ollama.sh=deploy/ollama/start.sh

printf 'configmaps in namespace %s are up to date\n' "$NAMESPACE"
