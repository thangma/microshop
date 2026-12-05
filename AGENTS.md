# AGENTS.md

Instructions for AI coding agents working in this repository. Read this file fully before doing anything.

This file is **the single source of truth** and it is **harness-neutral**. It is written for any agent loop: a vendor CLI, an IDE assistant, a cloud runner, a custom orchestrator, or a human pairing with one. It assumes only the capabilities listed in [Tooling assumptions](#tooling-assumptions), never a specific product, model, vendor feature or tool-call syntax. Harness-specific files at the repo root (`CLAUDE.md`, `GEMINI.md`, `.github/copilot-instructions.md`, ...) are **pointers to this file and nothing else**; see `docs/HARNESSES.md`.

Two words used throughout:

- **agent** - whatever assistant or automation is doing the work.
- **harness** - the tool loop around it: editor, CLI, sandbox, supervisor, CI bot.

## Mission

Build **Shop**, a learning demo of a 2026-style e-commerce backend:

- a .NET modular monolith (Catalog, Cart, Ordering),
- a few extracted services (Payment mock, Search, Recommendation),
- a YARP gateway and two BFFs in front,
- asynchronous communication over RabbitMQ using Wolverine, the transactional outbox and an order saga.

Everything must run **locally in Docker**, with **no cloud account, no API key and no paid license**.

## Read order

1. `docs/ARCHITECTURE.md` - what exists and why
2. `docs/CONVENTIONS.md` - how code is written, module boundary rules
3. `docs/CONTRACTS.md` - events, commands, HTTP APIs (source of truth for names and payloads)
4. `docs/INFRA.md` - Docker Compose stack, ports, env vars, Keycloak realm
5. `docs/TESTING.md` - verification gates and required scenarios
6. `docs/PLAN.md` - the work, phase by phase. **This is your task list.**

`docs/HARNESSES.md` describes how these instructions are exposed to different agents; read it only if you are setting up or changing a harness integration.

## How to work

The loop is the same in every harness: read the specs, take one task, prove it, record it.

1. Open `docs/PLAN.md`. Take the first unchecked task in the lowest unfinished phase.
2. Implement only that task. Do not start a later phase until the current phase gate passes.
3. Run the task's **Verify** command(s). Fix until they pass.
4. Tick the checkbox in `docs/PLAN.md` and append one line to `docs/PROGRESS.md` (create it if missing):
   `YYYY-MM-DD HH:MM | <task id> | <agent or harness> | <what changed> | <verify result>`
5. Commit with Conventional Commits, one commit per task. A branch named `phase/<n>-<slug>` is the default for phase work; staying on a longer-lived session branch is equally fine. What matters is that one task is one separable commit and that two tasks are never mixed. If your harness cannot commit (read-only sandbox, no git), leave the change in the working tree and say so in `docs/PROGRESS.md` instead of pretending it is committed.
6. At the end of a phase run `./scripts/verify.sh` (both gates). Only a green run closes the phase.
7. Keep progress visible in files: touch something under `docs/` or `src/` at least every few minutes of real work, and write the `docs/PROGRESS.md` line as you go rather than at the end. Long silent stretches look like a stall to supervisors, reviewers and CI watchers, whatever the harness is.

### The loop costs what you feed it

A pipeline is a verification tool, not a development environment. It is the most expensive way to learn
that something does not compile, and the bill is paid in wall-clock time: one day of phase work on this
repository produced 51 runs, 378 minutes of pipeline, and 45% of them red - several of them the same
commit run twice because a push and a pull request are two refs (`docs/QUESTIONS.md` Q36).

- **Run the cheapest check that can fail first.** `scripts/verify.sh --gate A` (about four minutes: build,
  formatter, tests, architecture rules) and `scripts/check-k8s.sh` (five seconds: render, schema,
  references, and the four rules a live cluster taught this repository). `scripts/prepush.sh` runs both;
  `scripts/prepush.sh --install` puts it in `.git/hooks/pre-push`.
- **One push per task.** Batch the work, keep the commit small, and push when the cheap checks are green.
  Gate B and the cluster gate are the phase's proof, not a linter you poll.
- **Never dispatch a run that already exists.** `gh run list --commit "$(git rev-parse HEAD)"` answers it;
  re-running a green run on the same commit buys nothing.
- **Read the verdict, not the scrollback.** Both gates write `verify-status.json` and republish failures as
  check-run annotations (`docs/TESTING.md` section 6) - that is what a harness that cannot download logs
  should read.
- **When CI is the only machine that can run something**, say so in `docs/PROGRESS.md` and make each run
  answer more than one question; do not spend a fifteen-minute cluster run on a question a grep could have
  answered.

If a requirement is ambiguous or two docs disagree: pick the simplest option that respects the rules below, record it in `docs/QUESTIONS.md` (create if missing) as `decision | alternatives | reason`, and keep going. Stop and wait only for items marked **BLOCKER** in `docs/PLAN.md`, or when a capability you need is genuinely unavailable (say exactly what is missing, do not guess around it).

## Non-negotiable rules

- **Local only.** No Azure/AWS/GCP SDKs, no hosted SaaS. Third-party systems are replaced: payment gateway -> local mock service, LLM/embeddings -> Ollama (with a deterministic fake fallback), identity -> Keycloak.
- **No commercial-license libraries.** Banned: MassTransit (v9+ is commercial; v8 maintenance ends with 2026), MediatR, AutoMapper, FluentAssertions 8+. Use Wolverine, plain handlers, Mapperly or manual mapping, Shouldly. For any package not named in `docs/CONVENTIONS.md`, confirm an OSI-approved license first and note it in `docs/QUESTIONS.md`.
- **Module boundaries are enforced by tests** (`tests/Shop.ArchitectureTests`). Never reference another module's internals, share entities, or touch another module's schema.
- **Cross-boundary communication is async messages** defined in `docs/CONTRACTS.md`. Never invent or change a message name or payload without updating CONTRACTS.md in the same commit.
- **Every message handler is idempotent.** Delivery is at-least-once.
- **No secrets in git.** Dev defaults live only in `deploy/.env.example`; `deploy/.env` is git-ignored.
- **Pin versions.** Exact Docker image tags and NuGet versions (central package management). Record chosen image tags in `docs/INFRA.md`.
- **Never weaken verification to get green.** No deleting tests, no skipped tests, no loosened architecture rules, no edits to `scripts/verify.sh` that bypass a check. If a check is wrong, fix it properly and explain in `docs/QUESTIONS.md`.
- **No harness lock-in.** Nothing in the product, the build, the scripts or these docs may require a specific agent product, model, subscription, plugin, skill, hook, subagent feature, MCP server or slash command. If a harness offers a shortcut, it wraps this repo's plain commands; it never replaces them.

## Repository layout

```
.
├── AGENTS.md                   canonical instructions (source of truth)
├── CLAUDE.md  GEMINI.md  .github/copilot-instructions.md   } pointer adapters,
├── .cursor/rules/  .windsurf/rules/  .clinerules/          } no rules inside
├── .aider.conf.yml
├── Shop.sln
├── global.json  Directory.Build.props  Directory.Packages.props  .editorconfig
├── docs/                       specs (this set) + HARNESSES.md, PROGRESS.md, QUESTIONS.md created by you
├── deploy/
│   ├── docker-compose.yml  .env.example
│   ├── postgres/init/          01-init.sh (databases, schemas, roles, pgvector)
│   ├── keycloak/shop-realm.json
│   ├── otel/otel-collector.yaml  prometheus/  tempo/  loki/  grafana/provisioning/
├── .github/workflows/ci.yml    mirrors Gate A items 1, 2 and 7 on a clean runner
├── scripts/                    verify.sh  smoke.sh  get-token.sh  check-agent-docs.sh
├── src/
│   ├── Shop.BuildingBlocks/            telemetry, auth, messaging, problem details, health
│   ├── Shop.Messages/                  integration events + commands (records only)
│   ├── Shop.Gateway/                   YARP
│   ├── Shop.Bff.Web/  Shop.Bff.Mobile/
│   ├── Shop.Core/                      host of the modular monolith
│   ├── Shop.Modules.Catalog/  Shop.Modules.Catalog.PublicApi/
│   ├── Shop.Modules.Cart/
│   ├── Shop.Modules.Ordering/
│   ├── Shop.Services.Payment/  Shop.Services.Search/  Shop.Services.Recommendation/
├── tests/
│   ├── Shop.ArchitectureTests/  Shop.BuildingBlocks.Tests/  Shop.Modules.*.Tests/  Shop.E2E/
└── web/storefront/                     Next.js (Phase 8)
```

## Commands

The commands below are the contract. They are plain shell, they are what CI runs, and they work the same from any harness.

| Purpose | Command |
|---|---|
| Build (warnings are errors) | `dotnet build Shop.sln -warnaserror` |
| Unit + integration tests | `dotnet test Shop.sln --filter "Category!=E2E"` |
| Start infra only (apps run from IDE) | `docker compose -f deploy/docker-compose.yml --profile core up -d --wait` |
| Start everything | `docker compose -f deploy/docker-compose.yml --profile core --profile apps up -d --build --wait` |
| Optional stacks | add `--profile search`, `--profile ai`, `--profile obs` |
| Stop and wipe | `docker compose -f deploy/docker-compose.yml --profile core --profile apps --profile search --profile ai --profile obs down -v` |
| Get a dev token | `./scripts/get-token.sh alice` |
| End-to-end smoke | `./scripts/smoke.sh` |
| Full verification | `./scripts/verify.sh` (or `--gate A`, `--gate B`) |
| Harness-doc neutrality check | `./scripts/check-agent-docs.sh` |

Scripts are bash. On Windows use WSL2 or Git Bash. There are no PowerShell variants to keep in sync.

## Tooling assumptions

These instructions assume only the following. If your harness does not provide one of them, report the gap instead of inventing a workaround.

- a shell that can run bash (WSL2 or Git Bash on Windows),
- real file read and write in the working tree,
- `git`,
- Docker with Compose v2,
- the .NET 10 SDK pinned by `global.json`,
- outbound network for NuGet, npm and image pulls only.

Nothing else is required or assumed: no web browsing (all specs are in the repo), no vendor API key, no paid model tier, no IDE, no MCP server, no specific reasoning effort. Instructions are plain Markdown - never rely on tool-call syntax, XML tags, front-matter or a particular prompt format surviving.

## Using harness-specific features

Extra harness features are welcome as long as they stay optional sugar over the commands above. Playbook:

| If your harness has... | Do this |
|---|---|
| Slash commands / custom commands | Make the command call the script in `scripts/`; keep the logic in the script, never in the command definition |
| Rules / memory / always-include files | Point at `AGENTS.md`; do not copy rules into them, and never edit them to change behavior (see `docs/HARNESSES.md`) |
| Subagents or parallel agents | One task from `docs/PLAN.md` per agent, with disjoint files; serialize edits to `docs/PLAN.md` and `docs/PROGRESS.md`; a task is done only when its Verify command passed |
| Skills / prompts / templates | Optional helpers; the repo must still be completable without them |
| Hooks / pre-commit / CI automation | May run `./scripts/verify.sh` (or a subset) automatically; never add a check that CI does not also run |
| MCP servers or other tools | Optional. Nothing in this repo requires one; record any you rely on in `docs/QUESTIONS.md` so the next agent is not blocked |
| Auto-approve, sandbox, restricted network | Expected to be fine: everything runs locally with dev credentials and no external accounts |
| A single model or a model router | Irrelevant to these docs; no task depends on a particular model |

## Definition of Done (every task)

- Code builds with zero warnings.
- The task's **Verify** command passes, output captured in `docs/PROGRESS.md`.
- New behavior has tests at the level `docs/TESTING.md` requires.
- No new architecture-test failures; no new banned packages.
- `docs/CONTRACTS.md` updated if any message or endpoint changed.
- Checkbox ticked, progress line appended, commit made.
- No new harness-specific dependency: `./scripts/check-agent-docs.sh` still passes.
