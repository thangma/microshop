# AGENTS.md

Instructions for AI coding agents working in this repository. Read this file fully before doing anything.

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

## How to work

1. Open `docs/PLAN.md`. Take the first unchecked task in the lowest unfinished phase.
2. Implement only that task. Do not start a later phase until the current phase gate passes.
3. Run the task's **Verify** command(s). Fix until they pass.
4. Tick the checkbox in `docs/PLAN.md` and append one line to `docs/PROGRESS.md` (create it if missing):
   `YYYY-MM-DD HH:MM | <task id> | <what changed> | <verify result>`
5. Commit with Conventional Commits, one commit per task, on branch `phase/<n>-<slug>`.
6. At the end of a phase run `./scripts/verify.sh` (both gates). Only a green run closes the phase.
7. Touch a file under `docs/` or `src/` at least every few minutes of real work. Long silent stretches look like a stall to supervisors.

If a requirement is ambiguous or two docs disagree: pick the simplest option that respects the rules below, record it in `docs/QUESTIONS.md` (create if missing) as `decision | alternatives | reason`, and keep going. Stop and wait only for items marked **BLOCKER** in `docs/PLAN.md`.

## Non-negotiable rules

- **Local only.** No Azure/AWS/GCP SDKs, no hosted SaaS. Third-party systems are replaced: payment gateway -> local mock service, LLM/embeddings -> Ollama (with a deterministic fake fallback), identity -> Keycloak.
- **No commercial-license libraries.** Banned: MassTransit (v9+ is commercial; v8 maintenance ends with 2026), MediatR, AutoMapper, FluentAssertions 8+. Use Wolverine, plain handlers, Mapperly or manual mapping, Shouldly. For any package not named in `docs/CONVENTIONS.md`, confirm an OSI-approved license first and note it in `docs/QUESTIONS.md`.
- **Module boundaries are enforced by tests** (`tests/Shop.ArchitectureTests`). Never reference another module's internals, share entities, or touch another module's schema.
- **Cross-boundary communication is async messages** defined in `docs/CONTRACTS.md`. Never invent or change a message name or payload without updating CONTRACTS.md in the same commit.
- **Every message handler is idempotent.** Delivery is at-least-once.
- **No secrets in git.** Dev defaults live only in `deploy/.env.example`; `deploy/.env` is git-ignored.
- **Pin versions.** Exact Docker image tags and NuGet versions (central package management). Record chosen image tags in `docs/INFRA.md`.
- **Never weaken verification to get green.** No deleting tests, no skipped tests, no loosened architecture rules, no edits to `scripts/verify.sh` that bypass a check. If a check is wrong, fix it properly and explain in `docs/QUESTIONS.md`.

## Repository layout

```
.
├── AGENTS.md
├── CLAUDE.md
├── Shop.sln
├── global.json  Directory.Build.props  Directory.Packages.props  .editorconfig
├── docs/                       specs (this set) + PROGRESS.md, QUESTIONS.md created by you
├── deploy/
│   ├── docker-compose.yml  .env.example
│   ├── postgres/init/          01-init.sh (databases, schemas, roles, pgvector)
│   ├── keycloak/shop-realm.json
│   ├── otel/otel-collector.yaml  prometheus/  tempo/  loki/  grafana/provisioning/
├── scripts/                    verify.sh  smoke.sh  get-token.sh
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
│   ├── Shop.ArchitectureTests/  Shop.Modules.*.Tests/  Shop.E2E/
└── web/storefront/                     Next.js (Phase 8)
```

## Commands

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

Scripts are bash. On Windows use WSL2 or Git Bash.

## Definition of Done (every task)

- Code builds with zero warnings.
- The task's **Verify** command passes, output captured in `docs/PROGRESS.md`.
- New behavior has tests at the level `docs/TESTING.md` requires.
- No new architecture-test failures; no new banned packages.
- `docs/CONTRACTS.md` updated if any message or endpoint changed.
- Checkbox ticked, progress line appended, commit made.
