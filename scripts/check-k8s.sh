#!/usr/bin/env bash
# Renders every overlay of deploy/k8s and validates it (docs/KUBERNETES.md).
#
#   ./scripts/check-k8s.sh
#
# Three questions, all answered without a cluster:
#   1. does kustomize render each overlay, and is every document a valid object of that Kubernetes
#      version (kubeconform, strict: unknown fields are errors)?
#   2. does every value a pod references exist - `$(POSTGRES_DB)` comes from the Secret,
#      `$(KC_HOSTNAME)` from the ConfigMap, and nothing is referenced that neither defines?
#   3. is every ConfigMap a pod mounts one this repository creates (scripts/k8s-config.sh), so an
#      overlay cannot mount a name that will never exist?
#
# Needs `kustomize` (or `kubectl`) and `kubeconform` on PATH; `.github/workflows/k8s.yml` installs both.
# Exit code 1 on the first overlay that fails any of the three.

set -euo pipefail

ROOT="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd)"
KUBERNETES_VERSION="${KUBERNETES_VERSION:-1.33.0}"
WORK=$(mktemp -d)
trap 'rm -rf "$WORK"' EXIT

if command -v kustomize >/dev/null 2>&1; then
    render() { kustomize build "$1"; }
elif command -v kubectl >/dev/null 2>&1; then
    render() { kubectl kustomize "$1"; }
else
    printf 'neither kustomize nor kubectl is on PATH\n' >&2
    exit 1
fi

command -v kubeconform >/dev/null 2>&1 || { printf 'kubeconform is not on PATH\n' >&2; exit 1; }

for overlay in kind full; do
    printf -- '-- rendering deploy/k8s/overlays/%s\n' "$overlay"
    render "$ROOT/deploy/k8s/overlays/$overlay" >"$WORK/$overlay.yaml"

    printf -- '-- validating %s against Kubernetes %s\n' "$overlay" "$KUBERNETES_VERSION"
    kubeconform -strict -summary -kubernetes-version "$KUBERNETES_VERSION" "$WORK/$overlay.yaml"
done

printf -- '-- cross-checking the references of the rendered manifests\n'
python3 "$ROOT/scripts/k8s-references.py" "$ROOT" "$WORK/kind.yaml" "$WORK/full.yaml"
