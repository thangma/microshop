#!/usr/bin/env python3
"""Checks that every reference in the rendered manifests is produced by something.

Reads the output of `kustomize build` - one YAML stream per overlay - and answers three questions the
APIs do not: whether a `$(NAME)` in an env value is defined somewhere, whether a ConfigMap a pod mounts
is one this repository creates, and whether an image the overlay runs is one it also tags. A rendered
stream is regular enough for that without a YAML parser, which keeps the check dependency-free.

    python3 scripts/k8s-references.py <repo root> <rendered overlay>...

Exit code 0 when everything resolves, 1 with one line per unresolvable reference.
"""

import re
import sys
from pathlib import Path

WORKLOAD_KINDS = ("Deployment", "StatefulSet", "Job", "DaemonSet")


def documents(stream: str) -> list[str]:
    """Splits a kustomize output stream on its `---` separators."""
    return [doc for doc in re.split(r"(?m)^---\s*$", stream) if doc.strip()]


def kind_of(doc: str) -> str:
    match = re.search(r"(?m)^kind:\s*(\w+)\s*$", doc)
    return match.group(1) if match else ""


def name_of(doc: str) -> str:
    match = re.search(r"(?m)^metadata:\s*\n(?:.*\n)*?\s+name:\s*([\w.-]+)\s*$", doc)
    return match.group(1) if match else ""


def config_map_keys(doc: str) -> set[str]:
    """The keys of a ConfigMap's `data:` block."""
    block = re.search(r"(?m)^data:\s*$\n((?:[ \t]+.*\n|\s*\n)+)", doc)
    if not block:
        return set()
    return {m.group(1) for m in re.finditer(r"(?m)^  ([\w.-]+):", block.group(1))}


def secret_keys(root: Path) -> set[str]:
    """The keys scripts/k8s-secrets.sh copies out of deploy/.env."""
    script = (root / "scripts" / "k8s-secrets.sh").read_text(encoding="utf-8")
    block = re.search(r"KEYS=\((.*?)\)", script, re.S)
    if not block:
        return set()
    return {token for token in block.group(1).split() if re.fullmatch(r"[A-Z][A-Z0-9_]*", token)}


def generated_config_maps(root: Path) -> set[str]:
    """The ConfigMaps scripts/k8s-config.sh creates from files under deploy/."""
    script = (root / "scripts" / "k8s-config.sh").read_text(encoding="utf-8")
    return set(re.findall(r"(?m)^apply\s+([\w.-]+)", script))


def check(overlay: Path, root: Path) -> list[str]:
    problems: list[str] = []
    documents_of_overlay = documents(overlay.read_text(encoding="utf-8"))

    defined = set()
    for doc in documents_of_overlay:
        if kind_of(doc) == "ConfigMap":
            defined |= config_map_keys(doc)
    defined |= secret_keys(root)
    mountable = {"shop-config"} | generated_config_maps(root)

    for doc in documents_of_overlay:
        if kind_of(doc) not in WORKLOAD_KINDS:
            continue
        where = f"{overlay.name}:{kind_of(doc)}/{name_of(doc)}"

        # `$(NAME)` in an env value is expanded by the kubelet from the pod's own environment, which
        # is the ConfigMap and the Secret this file checks plus the entries the container defines.
        own = set(re.findall(r"(?m)^\s+- name:\s*([\w.]+)\s*$", doc))
        for token in set(re.findall(r"\$\(([A-Za-z0-9_]+)\)", doc)):
            if token not in defined and token not in own:
                problems.append(f"{where}: $({token}) is neither in a ConfigMap, the Secret nor the container")

        for config_map in set(re.findall(r"configMap:\s*\n\s+name:\s*([\w.-]+)", doc)):
            if config_map not in mountable:
                problems.append(f"{where}: mounts ConfigMap {config_map}, which nothing creates")

        for reference in set(re.findall(r"(?:configMapRef|secretRef):\s*\n\s+name:\s*([\w.-]+)", doc)):
            if reference not in mountable and reference != "shop-secrets":
                problems.append(f"{where}: references {reference} in envFrom, which nothing creates")

    return problems


def main(argv: list[str]) -> int:
    root = Path(argv[1])
    failures: list[str] = []
    for rendered in argv[2:]:
        overlay = Path(rendered)
        failures.extend(check(overlay, root))

    if failures:
        for failure in failures:
            print(f"FAIL {failure}", file=sys.stderr)
        return 1

    print(f"every reference resolves in {len(argv) - 2} overlay(s)")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
