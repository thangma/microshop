#!/usr/bin/env bash
# Guardrail for harness neutrality (Gate A item 7, docs/HARNESSES.md section 2).
#
# Fails when:
#   - AGENTS.md is missing, or has stopped being the substantive instruction file;
#   - a harness adapter is missing, too long, or restates rules instead of pointing at AGENTS.md;
#   - docs/HARNESSES.md does not mention an adapter the script knows about;
#   - a vendor-specific agent configuration is tracked by git.
#
# Plain bash + git only. No agent, model or network involved.

set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$ROOT"

MAX_ADAPTER_LINES=25
MIN_AGENTS_LINES=40

ADAPTERS=(
  "CLAUDE.md"
  "GEMINI.md"
  ".github/copilot-instructions.md"
  ".cursor/rules/agents.mdc"
  ".windsurf/rules/agents.md"
  ".clinerules/agents.md"
  ".aider.conf.yml"
)

# Files that only make sense inside one person's harness. Tracked copies break everyone else.
FORBIDDEN_TRACKED=(
  ".claude/settings.json"
  ".claude/settings.local.json"
  ".claude/commands"
  ".mcp.json"
  ".cursor/mcp.json"
  ".vscode/mcp.json"
  "CLAUDE.local.md"
  "AGENTS.local.md"
)

failures=0
fail() { printf 'FAIL  %s\n' "$*" >&2; failures=$((failures + 1)); }
pass() { printf 'ok    %s\n' "$*"; }

# 1. AGENTS.md exists and still carries the instructions.
if [[ ! -f AGENTS.md ]]; then
  fail "AGENTS.md is missing"
else
  lines=$(wc -l <AGENTS.md | tr -d ' ')
  if (( lines < MIN_AGENTS_LINES )); then
    fail "AGENTS.md has only $lines lines (expected >= $MIN_AGENTS_LINES); is it still the source of truth?"
  elif ! grep -qi 'harness' AGENTS.md; then
    fail "AGENTS.md does not mention harnesses; neutrality statement was removed"
  else
    pass "AGENTS.md present ($lines lines)"
  fi
fi

# 2. Every adapter exists, stays small, and points at AGENTS.md without restating rules.
for adapter in "${ADAPTERS[@]}"; do
  if [[ ! -f "$adapter" ]]; then
    fail "adapter missing: $adapter"
    continue
  fi

  lines=$(wc -l <"$adapter" | tr -d ' ')
  if (( lines > MAX_ADAPTER_LINES )); then
    fail "$adapter has $lines lines (max $MAX_ADAPTER_LINES); move the content into AGENTS.md"
    continue
  fi

  if ! grep -q 'AGENTS\.md' "$adapter"; then
    fail "$adapter does not reference AGENTS.md"
    continue
  fi

  # YAML config (Aider) is a pointer by nature; the markdown adapters must stay prose-only.
  if [[ "$adapter" == *.yml || "$adapter" == *.yaml ]]; then
    pass "$adapter is a pointer ($lines lines)"
    continue
  fi

  # Bullet lists, numbered lists, tables and code fences are how rules sneak back in.
  if grep -nE '^[[:space:]]*([-*+][[:space:]]|[0-9]+\.[[:space:]]|\||```)' "$adapter" >/dev/null; then
    fail "$adapter looks like it contains rules (list, table or code block); adapters only point at AGENTS.md"
    continue
  fi

  pass "$adapter is a pointer ($lines lines)"
done

# 3. The harness doc must mention each adapter, so adding one is a documented change.
if [[ ! -f docs/HARNESSES.md ]]; then
  fail "docs/HARNESSES.md is missing"
else
  for adapter in "${ADAPTERS[@]}"; do
    base="$(basename "$adapter")"
    grep -qF "$base" docs/HARNESSES.md || fail "docs/HARNESSES.md does not mention $adapter"
  done
  grep -qF '.aider.conf.yml' docs/HARNESSES.md || fail "docs/HARNESSES.md does not mention .aider.conf.yml"
  pass "docs/HARNESSES.md covers every adapter"
fi

# 4. No tracked vendor agent configuration.
if ! command -v git >/dev/null 2>&1; then
  printf 'warn  git not available; skipped tracked-config check\n' >&2
else
  tracked=$(git ls-files -- "${FORBIDDEN_TRACKED[@]}" 2>/dev/null || true)
  if [[ -n "$tracked" ]]; then
    while IFS= read -r path; do
      fail "vendor agent config is tracked: $path (keep it local and git-ignored)"
    done <<<"$tracked"
  else
    pass "no vendor agent config tracked"
  fi
fi

echo
if (( failures > 0 )); then
  printf '%d harness-neutrality check(s) failed\n' "$failures" >&2
  exit 1
fi

echo "agent docs are harness-neutral"
