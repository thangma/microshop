#!/usr/bin/env bash
# The cheap half of the gates, run before a push (AGENTS.md, "The loop").
#
#   ./scripts/prepush.sh             # Gate A and the manifest check
#   ./scripts/prepush.sh --install   # and install it as .git/hooks/pre-push
#   ./scripts/prepush.sh --gate-a-only
#
# Why this exists: a pipeline is the most expensive way to find out that a file does not compile. In one
# day of phase work, 51 runs cost 378 minutes and 45% of them were red, and the failures they carried
# were found where a five-minute check could have found them first (docs/QUESTIONS.md Q36). This script
# is that check, in the order the pipeline would run it, on the machine that is about to push.
#
# It answers two questions:
#   1. does the solution build, format and pass every static and in-process test - `verify.sh --gate A`
#      (about four minutes on a laptop, and what `.github/workflows/ci.yml` runs on every push);
#   2. do the Kubernetes manifests still hold the four rules a live cluster taught this repository -
#      `scripts/check-k8s.sh`, five seconds, needs kustomize and kubeconform.
#
# It does not start the stack. `verify.sh` without `--gate A` runs Gate B, which is the phase gate and
# costs the ten minutes in docs/TESTING.md; the cluster gate is `.github/workflows/k8s.yml`.
#
# Exit code 1 if a check fails. A check whose tools are missing is reported as SKIPPED with the reason,
# never as a pass - it did not happen.

set -uo pipefail

ROOT=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd)
cd "$ROOT" || exit 1

INSTALL=0
GATE_A_ONLY=0

usage() { sed -n '2,22p' "${BASH_SOURCE[0]}" | sed 's/^# \{0,1\}//'; }

while [[ $# -gt 0 ]]; do
    case "$1" in
        --install) INSTALL=1 ;;
        --gate-a-only) GATE_A_ONLY=1 ;;
        -h|--help) usage; exit 0 ;;
        *) printf 'unknown argument: %s\n\n' "$1" >&2; usage >&2; exit 2 ;;
    esac
    shift
done

if [[ $INSTALL -eq 1 ]]; then
    hook="$ROOT/.git/hooks/pre-push"
    mkdir -p "$(dirname "$hook")"
    cat >"$hook" <<'HOOK'
#!/usr/bin/env bash
# Installed by scripts/prepush.sh --install: the cheap half of the gates before every push
# (AGENTS.md, "The loop"). `git push --no-verify` skips it, which is a decision, not an accident.
exec "$(git rev-parse --show-toplevel)/scripts/prepush.sh"
HOOK
    chmod +x "$hook"
    printf 'installed %s\n' "${hook#"$ROOT"/}"
    printf 'it runs on the next `git push`; `git push --no-verify` skips it\n'
    exit 0
fi

failures=0
skipped=0

run() { # run <label> <command...>
    local label=$1
    shift
    local started elapsed
    started=$(date +%s)
    printf '\n== %s\n' "$label"
    if "$@"; then
        elapsed=$(($(date +%s) - started))
        printf 'PASS  %s (%ss)\n' "$label" "$elapsed"
    else
        elapsed=$(($(date +%s) - started))
        printf 'FAIL  %s (%ss)\n' "$label" "$elapsed" >&2
        failures=$((failures + 1))
    fi
}

skip() {
    skipped=$((skipped + 1))
    printf 'SKIPPED  %s\n' "$1" >&2
}

# A half-finished rebase or merge is not something to push, whatever the checks say.
if [[ -n $(git ls-files --unmerged 2>/dev/null) ]]; then
    printf 'FAIL  the index has unresolved conflicts\n' >&2
    exit 1
fi

if command -v dotnet >/dev/null 2>&1; then
    run "gate A (build, format, tests, architecture)" ./scripts/verify.sh --gate A
else
    skip "gate A: the .NET SDK is not on PATH, so nothing here could have built (global.json pins it)"
fi

if [[ $GATE_A_ONLY -eq 0 ]]; then
    if command -v kustomize >/dev/null 2>&1 || command -v kubectl >/dev/null 2>&1; then
        if command -v kubeconform >/dev/null 2>&1; then
            run "the manifests (render, validate, references, policy)" ./scripts/check-k8s.sh
        else
            skip "the manifest check: kubeconform is not on PATH (docs/KUBERNETES.md section 7)"
        fi
    else
        skip "the manifest check: neither kustomize nor kubectl is on PATH (docs/KUBERNETES.md section 7)"
    fi
fi

printf '\n'
if [[ $failures -gt 0 ]]; then
    printf '%d check(s) failed; the push would have been the expensive way to find out\n' "$failures" >&2
    exit 1
fi

if [[ $skipped -gt 0 ]]; then
    printf 'the cheap checks that could run are green; %d check(s) were skipped - see above\n' "$skipped"
else
    printf 'the cheap checks are green; Gate B and the cluster gate are what CI adds\n'
fi
