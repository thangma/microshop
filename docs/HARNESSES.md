# Harnesses

How these instructions are delivered to whatever AI agent works on the repo, and the rules that keep them vendor-neutral.

## 1. One source of truth

All instructions live in `AGENTS.md` at the repo root. That is the emerging AGENTS.md convention, read natively by Codex, Jules, Amp, Cursor, Zed, Aider, Gemini CLI, Factory, OpenHands and others, and by any custom loop that reads Markdown.

Every other agent file in this repo is a **pointer**: a few lines that say "read `AGENTS.md`" and nothing else. If two files both state rules, they drift, and the agent that reads the stale one loses.

```
AGENTS.md  <-- the only place rules live
├── CLAUDE.md                        Claude Code (also imports AGENTS.md inline)
├── GEMINI.md                        Gemini CLI
├── .github/copilot-instructions.md  GitHub Copilot
├── .cursor/rules/agents.mdc         Cursor (alwaysApply)
├── .windsurf/rules/agents.md        Windsurf
├── .clinerules/agents.md            Cline
└── .aider.conf.yml                  Aider (read: AGENTS.md)
```

Tools that already read `AGENTS.md` (Codex, Jules, Zed, Amp, OpenHands, ...) need no adapter.

## 2. Rules for adapters

1. An adapter contains a pointer, the harness name and nothing normative. Target: under 15 lines.
2. An adapter never restates a rule, a command or a checklist. If something must change, it changes in `AGENTS.md` or in the `docs/` spec it belongs to.
3. One file per harness, at the path that harness documents. No wrapper scripts, no symlink games, no generated content that needs a build step.
4. Adapters are inputs to the agent, never inputs to the build or the product. Nothing under `src/`, `tests/`, `deploy/` or `scripts/` may read or depend on them.
5. A harness-specific trick (slash command, hook, subagent prompt, MCP server) stays in the user's local harness config, outside the repo, unless it is genuinely useful to everyone - in which case it becomes a script in `scripts/` plus a row in `AGENTS.md`.

`./scripts/check-agent-docs.sh` enforces rules 1 to 4 (Gate A, item 7). CI runs it, so an adapter cannot quietly grow into a second rulebook.

## 3. Adding a harness

1. Confirm the file path from that harness's own documentation.
2. Copy an existing adapter, change the heading and the relative link.
3. Run `./scripts/check-agent-docs.sh`.
4. Add one row to the table in section 1 and one line to the layout tree in `AGENTS.md`.
5. Do not touch `AGENTS.md` behavior for this; if the new harness needs different instructions, the instructions were not neutral yet - fix that instead.

## 4. Capability contract

The instructions assume only: bash, file read/write, git, Docker Compose v2, the pinned .NET 10 SDK, and network for NuGet/npm/image pulls. They assume no browsing (specs are in the repo), no cloud account, no vendor API key, no IDE, no MCP server, no particular model or reasoning mode, and no specific tool-call format.

Two consequences worth stating explicitly:

- A harness that cannot run a shell or write files cannot do this work. Say so; do not simulate results.
- Verification is `./scripts/verify.sh`, not "the agent looked at it". Any harness that cannot run the gate is a review aid only.

## 5. LLM use inside the product is a different thing

Phase 6 embeds products with **Ollama** running locally, with a deterministic fake fallback. That is a runtime dependency of `Shop.Services.Recommendation`, chosen because it needs no API key and no cloud account. It has nothing to do with the agent harness: the repo does not require an agent to be a particular model, and the app does not require an agent to run at all.

## 6. Deliberately absent

No `.claude/settings.json`, no MCP configuration, no vendor SDK, no "skills" directory, no subagent definitions, no CI job that calls a hosted agent API. They are per-user or per-org choices and would make the repo unusable for every other harness. If you add one for your own workflow, keep it out of git (add it to `.gitignore`) and record why in `docs/QUESTIONS.md`.
