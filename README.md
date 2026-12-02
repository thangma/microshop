# Shop

A local-first learning demo of a 2026-style e-commerce backend: a .NET modular monolith (Catalog, Cart, Ordering), a few extracted services (Payment mock, Search, Recommendation), a YARP gateway with two BFFs, and RabbitMQ + Wolverine for the transactional outbox, idempotent consumers and an order saga.

Everything runs in Docker on your machine. No cloud account, no API key, no paid license.

**Status:** early. The specs are complete; the code is being built phase by phase. See `docs/PLAN.md` for what is done.

## Layout

- `docs/` - the specs: architecture, conventions, contracts, infrastructure, testing, plan. Start at `docs/ARCHITECTURE.md`.
- `src/` - the .NET solution (`Shop.sln`).
- `tests/` - architecture, module and end-to-end tests.
- `deploy/` - Docker Compose stack, Keycloak realm, Postgres init, observability config.
- `scripts/` - build and verification entry points.

## Quick start

Requires the .NET 10 SDK (`global.json` pins it), Docker with Compose v2, and bash (WSL2 or Git Bash on Windows).

```bash
dotnet build Shop.sln -warnaserror          # build
dotnet test Shop.sln --filter "Category!=E2E"  # unit + integration + architecture
./scripts/verify.sh                          # full verification (both gates)
```

Infrastructure only (apps run from your IDE), and the full stack:

```bash
docker compose -f deploy/docker-compose.yml --profile core up -d --wait
docker compose -f deploy/docker-compose.yml --profile core --profile apps \
    --profile search --profile ai up -d --build --wait
```

Profile `search` adds OpenSearch and profile `ai` adds Ollama with the embedding model pulled on
first boot; both are what `search` (5104) and `reco` (5105) need. Without them, start the apps with
`SEARCH_BACKEND=postgres` and `EMBEDDINGS_PROVIDER=fake`. On Linux, raise
`sudo sysctl -w vm.max_map_count=262144` before the `search` profile - OpenSearch refuses to start
otherwise (`docs/INFRA.md` section 8).

`deploy/.env.example` holds the dev defaults; copy it to `deploy/.env` (git-ignored) before starting containers.

## Working on this repository

Contributors and AI agents start at **[`AGENTS.md`](AGENTS.md)** - the single source of truth for how work is chosen, verified and recorded, and for the non-negotiable rules. Harness-specific entry files (`CLAUDE.md`, `GEMINI.md`, `.github/copilot-instructions.md`, ...) are pointers to it; see `docs/HARNESSES.md`.
