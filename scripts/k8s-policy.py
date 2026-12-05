#!/usr/bin/env python3
"""Checks the three things a cluster told us the hard way, in seconds instead of fifteen minutes.

Each of these started life as a red `k8s` run whose cause was visible in the YAML:

  * a pod that sets `runAsNonRoot` while its image declares no user, which the kubelet answers with
    "container has runAsNonRoot and image will run as root" - the storefront was that pod;
  * a set of CPU *requests* larger than the node the CI runner gives us, which leaves pods `Pending`
    and says nothing until the apply times out;
  * a Job that writes the database without running the migrations first, which is a race the seed won
    twice and lost twice before its backoff limit saved it;
  * and a .NET host with a liveness probe but no startup probe, which restarts a process that was
    still building its EF model.

    python3 scripts/k8s-policy.py <repo root> <rendered overlay>...

Reads `kustomize build` output, one YAML stream per overlay, plus `deploy/k8s/kind-config.yaml` (how
many nodes the check assumes) and `scripts/k8s-images.sh` (which Dockerfile builds which image).

No YAML library: the repository's other manifest check is dependency-free on purpose, and this one has
to run on a developer's machine before a push. The parser below handles the subset kustomize emits -
block and flow collections, quoted scalars, literal blocks and the anchors our own base files use.
`docs/KUBERNETES.md` section 7 says what it does not prove.

Exit code 0 when every rule passes, 1 with one line per violation.
"""

from __future__ import annotations

import os
import re
import sys
from pathlib import Path

# The runner the cluster gate runs on (docs/KUBERNETES.md section 7). A laptop's kind node is bigger;
# the check exists to catch a request total that cannot fit *any* declared machine, so the smallest
# one is the useful default. Override with K8S_NODE_CPU when running against something smaller.
DEFAULT_NODE_CPU = 4

# Images are only checked for a liveness probe here when they come from this repository; a datastore's
# probe is the upstream image's business (docs/KUBERNETES.md section 5).
WORKLOAD_KINDS = ("Deployment", "StatefulSet", "Job", "DaemonSet")

# A kind node also runs the cluster's own pods - kube-proxy, the CNI, coredns, metrics-server, the
# local-path provisioner - which ask for roughly this much CPU between them and are not in these
# manifests. Without it the budget is a number the scheduler will disagree with.
SYSTEM_RESERVE_MILLIS = 400


class YamlError(Exception):
    """A document the parser does not understand; the caller reports it as a failure, not a skip."""


# --------------------------------------------------------------------------------------------------
# A small YAML reader: enough for kustomize output, and no dependency to install.
# --------------------------------------------------------------------------------------------------


def _strip_comment(line: str) -> str:
    out, quote = [], ""
    for index, char in enumerate(line):
        if quote:
            out.append(char)
            if char == quote and (index == 0 or line[index - 1] != "\\"):
                quote = ""
        elif char in "\"'":
            quote = char
            out.append(char)
        elif char == "#" and (index == 0 or line[index - 1] in " \t"):
            break
        else:
            out.append(char)
    return "".join(out).rstrip()


def _entries(text: str) -> list[tuple[int, str]]:
    """(indent, content) for every line that carries one, with `---` left to the caller."""
    entries = []
    for raw in text.splitlines():
        line = _strip_comment(raw)
        if not line.strip():
            continue
        entries.append((len(line) - len(line.lstrip(" ")), line.strip()))
    return entries


def _split_flow(value: str) -> list[str]:
    """`["migrate", "seed"]` -> ['migrate', 'seed']; a plain scalar comes back as one item."""
    body = value.strip()
    if not body.startswith("["):
        return [_scalar(body)]
    body = body[1:-1] if body.endswith("]") else body[1:]
    items, current, quote = [], "", ""
    for char in body:
        if quote:
            current += char
            if char == quote:
                quote = ""
        elif char in "\"'":
            quote = char
            current += char
        elif char == ",":
            items.append(_scalar(current))
            current = ""
        else:
            current += char
    if current.strip():
        items.append(_scalar(current))
    return items


def _scalar(value: str):
    text = value.strip()
    if text in ("", "~", "null"):
        return None
    if text == "{}":
        return {}
    if text == "[]":
        return []
    if len(text) >= 2 and text[0] == text[-1] and text[0] in "\"'":
        body = text[1:-1]
        # A double-quoted scalar escapes its own quotes; nothing else in these manifests does.
        return body.replace('\\"', '"').replace("\\\\", "\\") if text[0] == '"' else body
    if text.startswith("[") and text.endswith("]"):
        return _split_flow(text)
    return text


class _Reader:
    def __init__(self, entries: list[tuple[int, str]], anchors: dict):
        self.entries = entries
        self.anchors = anchors
        self.index = 0

    def done(self) -> bool:
        return self.index >= len(self.entries)

    def peek(self) -> tuple[int, str]:
        return self.entries[self.index]

    def block(self, indent: int):
        if self.done():
            return None
        current_indent, content = self.peek()
        if current_indent < indent:
            return None
        if content.startswith("- ") or content == "-":
            return self.sequence(current_indent)
        return self.mapping(current_indent)

    def sequence(self, indent: int) -> list:
        items = []
        while not self.done():
            current_indent, content = self.peek()
            if current_indent != indent or not (content.startswith("- ") or content == "-"):
                break
            self.index += 1
            rest = content[1:].strip()
            if rest == "":
                items.append(self.block(indent + 1))
                continue
            if re.match(r"^[\w.\-/]+\s*:(\s|$)", rest) or rest.startswith("- "):
                # `- name: core` opens a mapping whose first key is on this line: rewind it as one.
                self.entries.insert(self.index, (indent + 2, rest))
                items.append(self.mapping(indent + 2))
                continue
            items.append(_scalar(rest))
        return items

    def mapping(self, indent: int) -> dict:
        result: dict = {}
        while not self.done():
            current_indent, content = self.peek()
            if current_indent != indent or content.startswith("- "):
                break
            key, _, rest = content.partition(":")
            if not _:
                raise YamlError(f"expected a key: value at indent {indent}, found {content!r}")
            key = _scalar(key.strip())
            rest = rest.strip()
            self.index += 1

            anchor = None
            if rest.startswith("&"):
                anchor, _, rest = rest[1:].partition(" ")
                rest = rest.strip()

            if rest.startswith("*"):
                name = rest[1:].strip()
                if name not in self.anchors:
                    raise YamlError(f"alias *{name} before its anchor")
                value = self.anchors[name]
            elif rest in ("|", "|-", ">", ">-", "|+", ">+"):
                value = self.literal(indent)
            elif rest == "":
                value = self.block(indent + 1) if not self.done() and self.peek()[0] > indent else None
            else:
                value = _scalar(rest)

            if anchor:
                self.anchors[anchor] = value
            result[key] = value
        return result

    def literal(self, indent: int) -> str:
        """A `|` or `>` block, keeping the indentation its own lines were written with."""
        lines: list[str] = []
        base = None
        while not self.done() and self.peek()[0] > indent:
            depth, content = self.peek()
            base = depth if base is None else min(base, depth)
            lines.append((depth, content))
            self.index += 1
        if base is None:
            return ""
        return "\n".join(" " * (depth - base) + content for depth, content in lines)


def documents(text: str) -> list[dict]:
    """Every `---`-separated document of a stream, parsed."""
    anchors: dict = {}
    documents = []
    for chunk in re.split(r"(?m)^---\s*$", text):
        entries = _entries(chunk)
        if not entries:
            continue
        reader = _Reader(entries, anchors)
        value = reader.block(entries[0][0])
        if isinstance(value, dict):
            documents.append(value)
    return documents


# --------------------------------------------------------------------------------------------------
# Helpers over a parsed manifest.
# --------------------------------------------------------------------------------------------------


def is_true(value) -> bool:
    return str(value).strip().lower() in ("true", "yes")


def dig(node, *keys):
    for key in keys:
        if not isinstance(node, dict) or key not in node:
            return None
        node = node[key]
    return node


def as_list(value) -> list:
    if value is None:
        return []
    return value if isinstance(value, list) else [value]


def pod_spec(doc: dict) -> dict:
    spec = dig(doc, "spec", "template", "spec")
    return spec if isinstance(spec, dict) else {}


def containers(pod: dict) -> list[dict]:
    return [item for item in as_list(pod.get("containers")) if isinstance(item, dict)]


def init_containers(pod: dict) -> list[dict]:
    return [item for item in as_list(pod.get("initContainers")) if isinstance(item, dict)]


def cpu_millis(value) -> int:
    """`25m` -> 25, `1` -> 1000, `0.5` -> 500."""
    text = str(value).strip()
    try:
        if text.endswith("m"):
            return int(float(text[:-1]))
        return int(float(text) * 1000)
    except ValueError:
        raise YamlError(f"a CPU quantity I cannot read: {text!r}")


def image_map(root: Path) -> dict[str, str]:
    """`shop/core` -> the Dockerfile that builds it, from scripts/k8s-images.sh."""
    script = (root / "scripts" / "k8s-images.sh").read_text(encoding="utf-8")
    mapping = {}
    for match in re.finditer(r"(?m)^build\s+(\S+)\s+(\S+)", script):
        mapping[f"shop/{match.group(1)}"] = match.group(2)
    return mapping


def dockerfile_user(root: Path, dockerfile: str) -> str | None:
    """The value of the last `USER` line of a Dockerfile, or None when it declares none."""
    path = root / dockerfile
    if not path.exists():
        return None
    user = None
    for line in path.read_text(encoding="utf-8").splitlines():
        stripped = line.strip()
        if stripped.upper().startswith("USER "):
            user = stripped.split(None, 1)[1].strip()
    return user


def image_is_nonroot(root: Path, images: dict[str, str], image: str) -> bool | None:
    """True/False when the Dockerfile says, None when the image is not built here."""
    repository = image.rsplit(":", 1)[0]
    dockerfile = images.get(repository)
    if dockerfile is None:
        return None
    user = dockerfile_user(root, dockerfile)
    if user is None:
        return False
    return user.strip().lower() not in ("root", "0", "root:root", "0:0")


def db_bearing(pod: dict) -> bool:
    """A pod that holds database credentials: an env name or a mounted Secret that says so."""
    for container in containers(pod) + init_containers(pod):
        for entry in as_list(container.get("env")):
            if isinstance(entry, dict) and re.search(
                r"ConnectionStrings|POSTGRES|Database", str(entry.get("name", "")), re.IGNORECASE
            ):
                return True
        for source in as_list(container.get("envFrom")):
            if isinstance(source, dict) and dig(source, "secretRef", "name") == "shop-secrets":
                return True
    return False


def runs_migrate(pod: dict) -> bool:
    for container in init_containers(pod):
        words = as_list(container.get("args")) + as_list(container.get("command"))
        if any(str(word).strip() == "migrate" for word in words):
            return True
    return False


# --------------------------------------------------------------------------------------------------
# The rules.
# --------------------------------------------------------------------------------------------------


def check(root: Path, overlay: str, docs: list[dict], node_cpu: int) -> tuple[list[str], int]:
    problems: list[str] = []
    images = image_map(root)
    requested = 0

    for doc in docs:
        kind = doc.get("kind") or ""
        name = dig(doc, "metadata", "name") or "?"
        if kind not in WORKLOAD_KINDS:
            continue
        pod = pod_spec(doc)
        if not pod:
            continue

        # 1. runAsNonRoot without a user: the kubelet refuses to start the container.
        pod_security = pod.get("securityContext") or {}
        pod_nonroot = is_true(pod_security.get("runAsNonRoot"))
        pod_user = pod_security.get("runAsUser")
        if pod_nonroot and pod_user is None:
            for container in containers(pod):
                if dig(container, "securityContext", "runAsUser") is not None:
                    continue
                image = str(container.get("image") or "")
                nonroot = image_is_nonroot(root, images, image)
                if nonroot is True:
                    continue
                if nonroot is None:
                    problems.append(
                        f"{kind}/{name}: sets runAsNonRoot but names no user, and {image} is not an "
                        f"image this repository builds - say `runAsUser:` or prove the user in a "
                        f"Dockerfile scripts/k8s-images.sh knows about"
                    )
                else:
                    problems.append(
                        f"{kind}/{name}: sets runAsNonRoot and container {container.get('name')!r} "
                        f"runs {image}, whose Dockerfile ({images[image.rsplit(':', 1)[0]]}) declares "
                        f"no USER - the kubelet answers CreateContainerConfigError, so set runAsUser"
                    )

        # 2. CPU requests against the node every pod has to share.
        for container in containers(pod):
            requests = dig(container, "resources", "requests") or {}
            if "cpu" in requests:
                requested += cpu_millis(requests["cpu"])

        # 3. A Job that writes the database has to migrate first.
        if kind == "Job" and db_bearing(pod) and not runs_migrate(pod):
            problems.append(
                f"Job/{name}: holds database credentials but runs no `migrate` init container - it "
                f"races core's migration and retries against schemas that do not exist yet"
            )

        # 4. A host from this repository gets a startup probe before its liveness probe counts.
        for container in containers(pod):
            image = str(container.get("image") or "")
            if image.rsplit(":", 1)[0] not in images:
                continue
            if container.get("livenessProbe") is not None and container.get("startupProbe") is None:
                problems.append(
                    f"{kind}/{name}: container {container.get('name')!r} ({image}) has a liveness "
                    f"probe and no startupProbe - a host that is still building its EF model is a "
                    f"restart loop"
                )

    budget = node_cpu * 1000 - SYSTEM_RESERVE_MILLIS
    if requested > budget:
        problems.append(
            f"{overlay}: the workloads request {requested}m of CPU for a node that offers "
            f"{node_cpu * 1000}m, {SYSTEM_RESERVE_MILLIS}m of which the cluster's own pods need - "
            f"budget {budget}m. Pods that do not fit stay Pending and the apply times out without "
            f"saying why (set K8S_NODE_CPU when the node is not the CI runner's {DEFAULT_NODE_CPU} vCPU)"
        )

    return problems, requested


def main(argv: list[str]) -> int:
    if len(argv) < 2:
        print(__doc__.splitlines()[0], file=sys.stderr)
        print("usage: k8s-policy.py <repo root> <rendered overlay>...", file=sys.stderr)
        return 2

    root = Path(argv[0]).resolve()
    node_cpu = int(os.environ.get("K8S_NODE_CPU", DEFAULT_NODE_CPU))

    failures: list[str] = []
    for path_text in argv[1:]:
        path = Path(path_text)
        try:
            docs = documents(path.read_text(encoding="utf-8"))
        except YamlError as error:
            failures.append(f"{path.name}: {error}")
            continue
        overlay = path.stem
        problems, requested = check(root, overlay, docs, node_cpu)
        workloads = sum(1 for doc in docs if doc.get("kind") in WORKLOAD_KINDS)
        if problems:
            failures.extend(problems)
        budget = node_cpu * 1000 - SYSTEM_RESERVE_MILLIS
        print(
            f"{overlay}: {workloads} workload(s), {requested}m of CPU requested of a {budget}m "
            f"budget, {len(problems)} problem(s)"
        )

    if failures:
        print("\none line per violation:", file=sys.stderr)
        for failure in failures:
            print(f"  {failure}", file=sys.stderr)
        return 1
    print("the four cluster lessons are checks now")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
