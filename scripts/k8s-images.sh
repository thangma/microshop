#!/usr/bin/env bash
# Builds the eight application images with the names the cluster expects (docs/KUBERNETES.md).
#
#   ./scripts/k8s-images.sh                  # shop/<name>:dev, in the local Docker daemon
#   KIND_CLUSTER=shop ./scripts/k8s-images.sh  # and load them into that kind node
#
# Compose builds the same Dockerfiles under its own naming scheme; a cluster needs names it can pull,
# so this is the compose build with an explicit tag. Eight images, one per host of deploy/docker-compose.yml.
# Exit code 1 when a build fails - the caller should not apply manifests that would ImagePullBackOff.

set -euo pipefail

ROOT="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd)"
TAG="${IMAGE_TAG:-dev}"
KIND_CLUSTER="${KIND_CLUSTER:-}"

command -v docker >/dev/null 2>&1 || { printf 'docker is not on PATH\n' >&2; exit 1; }
cd "$ROOT" || exit 1

# name:dockerfile, with the storefront the one that builds from its own directory.
build() { # build <name> <dockerfile> [context]
    local name=$1 dockerfile=$2 context=${3:-.}
    printf -- '-- building shop/%s:%s from %s\n' "$name" "$TAG" "$dockerfile"
    docker build --quiet --file "$dockerfile" --tag "shop/${name}:${TAG}" "$context" >/dev/null
}

build core src/Shop.Core/Dockerfile
build payment src/Shop.Services.Payment/Dockerfile
build search src/Shop.Services.Search/Dockerfile
build reco src/Shop.Services.Recommendation/Dockerfile
build bff-web src/Shop.Bff.Web/Dockerfile
build bff-mobile src/Shop.Bff.Mobile/Dockerfile
build gateway src/Shop.Gateway/Dockerfile
build storefront web/storefront/Dockerfile web/storefront

if [[ -n "$KIND_CLUSTER" ]]; then
    command -v kind >/dev/null 2>&1 || { printf 'KIND_CLUSTER is set but kind is not on PATH\n' >&2; exit 1; }
    for name in core payment search reco bff-web bff-mobile gateway storefront; do
        printf -- '-- loading shop/%s:%s into kind cluster %s\n' "$name" "$TAG" "$KIND_CLUSTER"
        kind load docker-image "shop/${name}:${TAG}" --name "$KIND_CLUSTER" >/dev/null
    done
fi

printf 'eight images are built%s\n' "${KIND_CLUSTER:+ and loaded into $KIND_CLUSTER}"
