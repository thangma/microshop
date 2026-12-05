# Plan

Work top to bottom. A phase is closed only when its **Gate** passes (`./scripts/verify.sh --phase <n>`). Tick tasks as you finish them. **BLOCKER** items must be escalated, everything else follows the rule in AGENTS.md about ambiguity.

Task format: `[ ] Pn.m title` then what to deliver and `Verify:`.

---

## Phase 0 - Foundation and guardrails

- [x] **P0.1 Solution skeleton.** `Shop.sln`, `global.json` (.NET 10 SDK), `Directory.Build.props`, `Directory.Packages.props`, `.editorconfig`, `.gitignore`, `.dockerignore`, short `README.md` (quick start plus one line pointing contributors and agents at `AGENTS.md` and `docs/`). Create every project listed in AGENTS.md layout as an empty compiling project with the correct references (CONVENTIONS section 3 and 4), plus `Shop.Core` minimal host returning 200 on `/health/live`.
  Verify: `dotnet build Shop.sln -warnaserror`
- [x] **P0.2 BuildingBlocks.** `AddShopTelemetry`, `AddShopAuth` (JWT bearer with separate metadata address and valid issuer, role policies `admin` and `customer`), `AddShopMessaging` (Wolverine + RabbitMQ + PostgreSQL outbox/inbox, options validated on start), `AddShopProblemDetails`, `MapShopHealth`. Unit tests for options binding and validation failures.
  Verify: `dotnet test --filter "Category=Unit"`
- [x] **P0.3 Architecture tests.** `tests/Shop.ArchitectureTests` implementing every rule in CONVENTIONS section 4, including the banned-package rule. Prove a forbidden reference fails the test (document how in a code comment, do not commit the violation).
  Verify: `dotnet test tests/Shop.ArchitectureTests`
- [x] **P0.4 Verification scripts.** `scripts/verify.sh`, `scripts/get-token.sh`, `scripts/smoke.sh` (stub that prints "not implemented before phase 5" and exits 0 until P5), following TESTING.md sections 1 to 3, including `verify-status.json` and Gate A item 7 wired to P0.5.
  Verify: `./scripts/verify.sh --gate A --phase 0` exits 0 and writes `verify-status.json`
- [x] **P0.5 Harness-neutral agent docs.** `scripts/check-agent-docs.sh` already exists (added with the neutral docs) and enforces `docs/HARNESSES.md` section 2: `AGENTS.md` is the source of truth, every adapter in section 1 exists and is a pointer (under 25 lines, links `AGENTS.md`, no lists/tables/code blocks), no tracked vendor agent config (`.claude/settings*.json`, `.mcp.json`, `.cursor/mcp.json`, ...). Wire it into `scripts/verify.sh` as Gate A item 7 and extend it whenever an adapter is added. Plain bash and git only - the check itself must not need a specific harness.
  Verify: `./scripts/check-agent-docs.sh` exits 0; paste an extra rule line into `CLAUDE.md`, confirm it exits non-zero, then revert.

**Gate 0:** Gate A green on the empty skeleton, including items 6 and 7.

---

## Phase 1 - Infrastructure (profile `core`)

- [x] **P1.1 Compose file and env.** `deploy/docker-compose.yml` with profiles from INFRA.md, network, volumes, healthchecks, `deploy/.env.example`. Fill in pinned image tags in `docs/INFRA.md`. Start with profile `core` services only; others may be stubbed behind their profiles and finished in later phases.
  Verify: `docker compose -f deploy/docker-compose.yml --profile core config -q`
- [x] **P1.2 PostgreSQL init.** `deploy/postgres/init/01-init.sh` per INFRA section 4.
  Verify: after `up --wait`, `psql` as `catalog_app` can read `catalog` tables and gets permission denied on `cart.*` (scenario S10).
- [x] **P1.3 Keycloak realm.** `deploy/keycloak/shop-realm.json` per INFRA section 5, working healthcheck.
  Verify: `./scripts/get-token.sh alice` prints a JWT whose `iss` is `http://localhost:8180/realms/shop`, `aud` contains `shop-api`, `roles` contains `customer`; same for `admin` with role `admin`.
- [x] **P1.4 RabbitMQ.** vhost `shop` and credentials from env; management UI reachable.
  Verify: `curl -u <user>:<pass> http://localhost:15672/api/vhosts` lists `shop`.

**Gate 1:** `docker compose --profile core up -d --wait` succeeds from a clean volume state, and all four Verify checks pass.

---

## Phase 2 - Core host and Catalog

- [x] **P2.1 Core host wiring.** `Shop.Core` hosts modules, applies BuildingBlocks, adds the `migrate` and `seed` commands. Module registration pattern in place with an empty Catalog module.
  Verify: `dotnet run --project src/Shop.Core -- migrate` succeeds against `core` profile.
- [x] **P2.2 Catalog persistence and API.** Entities, EF Core migrations, endpoints from CONTRACTS section 2 (Catalog), admin-only writes, Problem Details errors, Redis read cache with eviction on update.
  Verify: integration tests for each endpoint including 401/403/404 paths.
- [x] **P2.3 Catalog publishes events.** `ProductUpserted` / `ProductDeleted` via the transactional outbox, with `Version` incrementing. Contract snapshot tests for the message shapes.
  Verify: integration test: creating a product results in a message in a test queue bound to `shop.events`, and no message when the transaction rolls back.
- [x] **P2.4 Seed.** `seed` command per CONTRACTS section 3.
  Verify: running `seed` twice yields 20 products and 20 distinct published upserts for the first run.

**Gate 2:** `./scripts/verify.sh --phase 2` green in [46610706710](https://github.com/thangma/microshop/actions/runs/46610706710) (`infra.yml` dispatch with `gate=both`: A1-A7 and B1-B8 in one run).

---

## Phase 3 - Cart

- [x] **P3.1 Cart persistence and API.** Tables, endpoints from CONTRACTS (Cart), `ICatalogQueries` in `Shop.Modules.Catalog.PublicApi` used for price lookup, discount calculation (`WELCOME10`, `SAVE50K`) with unit tests covering boundaries (subtotal 299,999 and 300,000 for `SAVE50K`).
  Verify: unit tests for discount rules; integration tests for add/update/remove/discount.
- [x] **P3.2 Checkout.** Idempotent `POST /cart/checkout`: re-price from Catalog, set cart `CheckingOut`, store idempotency key, publish `CheckoutRequested` via outbox, return 202 with `orderId`.
  Verify: integration tests: S5 (same key twice), empty cart returns 422, modification during `CheckingOut` returns 409.
- [x] **P3.3 Cart reacts to order outcome.** Handle `OrderConfirmed` (clear) and `OrderCancelled` (reopen), idempotent.
  Verify: integration tests with replayed messages.

**Gate 3:** `./scripts/verify.sh --phase 3` green.

---

## Phase 4 - Ordering, Payment mock and the saga (the core learning)

- [x] **P4.1 Messages.** Add all messages from CONTRACTS section 1 to `Shop.Messages`, with snapshot tests.
  Verify: contract tests pass.
- [x] **P4.2 Catalog stock reservation.** Handlers for `ReserveStock` (all-or-nothing), `ReleaseStock`, `OrderConfirmed`; reservation table with unique `(order_id, product_id)`; admin stock endpoint.
  Verify: unit + integration tests including replay of each message.
- [x] **P4.3 Payment service.** `Shop.Services.Payment` with `AuthorizePayment`, `VoidPayment`, mock behavior endpoints, own schema and outbox. Dockerfile.
  Verify: integration tests for each mock mode.
- [x] **P4.4 Ordering and saga.** Order aggregate and saga exactly as ARCHITECTURE section 7 (states, 120 s payment timeout, 300 s saga timeout, void on late authorization). Order read endpoints. Make timeouts configurable so tests can use seconds.
  Verify: saga unit tests for every transition row; integration tests S1, S2, S3, S4, S6.
- [x] **P4.5 Failure resilience.** Scenario S7 (broker outage during checkout) as an integration or E2E test.
  Verify: S7 passes.

**Gate 4:** `./scripts/verify.sh --phase 4` green, with S1 to S7 passing.

---

## Phase 5 - Gateway and BFFs

- [x] **P5.1 BFF Web and BFF Mobile.** Endpoints per CONTRACTS (BFF sections), typed `HttpClient` with resilience (timeout, retry, circuit breaker), token forwarding, graceful degradation when Recommendation is down.
  Verify: integration tests with stubbed downstreams, including the degradation case.
- [x] **P5.2 Gateway.** YARP routes `/bff/web/**` and `/bff/mobile/**`, JWT validation, rate limiting (fixed window per client), correlation header passthrough.
  Verify: tests: 401 without token, 429 after exceeding limit, routing to the right BFF.
- [x] **P5.3 Containers for apps.** Dockerfiles and compose profile `apps` for gateway, core, bffs, payment.
  Verify: `docker compose --profile core --profile apps up -d --build --wait` is healthy.
- [x] **P5.4 Smoke script.** Implement `scripts/smoke.sh` per TESTING section 6 and the E2E project for S1, S2, S9.
  Verify: `./scripts/smoke.sh` exits 0.

**Gate 5:** `./scripts/verify.sh --phase 5` green (Gate B includes the smoke test).

---

## Phase 6 - Search and Recommendation

- [x] **P6.1 Search service.** Consume `ProductUpserted`/`ProductDeleted` (ignore stale `Version`), index into OpenSearch `products`, query endpoint, plus `Search__Backend=postgres` fallback using PostgreSQL full-text search.
  Verify: integration test with OpenSearch container: S8 search part (within 5 s).
- [x] **P6.2 Recommendation service.** `IEmbeddingProvider` with `ollama` and deterministic `fake` implementations, pgvector storage, consume product and `OrderConfirmed` events, similarity endpoint.
  Verify: integration tests with the `fake` provider; manual note in PROGRESS for the Ollama path.
- [x] **P6.3 Compose profiles `search` and `ai`.** Including Ollama model pull step and `vm.max_map_count` note.
  Verify: `up --wait` with `--profile search --profile ai` succeeds; S8 passes through the gateway.

**Gate 6:** `./scripts/verify.sh --phase 6` green.

---

## Phase 7 - Observability

- [x] **P7.1 Collector and backends.** otel-collector, Prometheus, Tempo, Loki, Grafana provisioned from files.
  Verify: `up --wait --profile obs` healthy; Grafana datasources report OK via API.
- [x] **P7.2 Instrumentation completeness.** Traces cross HTTP and RabbitMQ (checkout trace contains gateway, bff-web, core, payment spans); logs carry `trace_id`; Wolverine and RabbitMQ metrics exported.
  Verify: smoke run, then query Tempo for the trace id: spans from gateway, core and payment present.
- [x] **P7.3 Dashboards.** Provisioned dashboards per INFRA section 6.
  Verify: dashboards load via the Grafana API and show data after a smoke run.

**Gate 7:** `./scripts/verify.sh --phase 7` green, including the Tempo check.

---

## Phase 8 - Storefront (Next.js, minimal)

- [x] **P8.1 Storefront app.** `web/storefront` with Auth.js using Keycloak client `shop-web` (PKCE), pages: home, product detail with recommendations, search, cart, checkout with order status polling, orders list. Talks only to the gateway.
  Verify: `npm run build` and `npm run lint` pass.
- [x] **P8.2 Browser E2E.** One Playwright test: log in as alice, add product, checkout, see order `Confirmed`.
  Verify: Playwright run passes against the full stack.
- [x] **P8.3 Compose.** `storefront` service in profile `apps`.
  Verify: `http://localhost:3000` returns 200 in full mode.

**Gate 8:** `./scripts/verify.sh --phase 8` green.

---

## Phase 9 - Hardening and handover

- [x] **P9.1 Resilience review.** Confirm retry/dead-letter policy, bounded retries, DLQ visible in dashboards; add a runbook section "how to replay a dead-lettered message".
- [x] **P9.2 Documentation.** `README.md` (quick start for infra mode and full mode, URLs and dev credentials, minimal mode for small machines), `docs/RUNBOOK.md` (troubleshooting from INFRA gotchas), `docs/DECISIONS.md` (ADR-lite for deviations recorded in QUESTIONS.md).
- [x] **P9.3 Clean-room run.** From a fresh clone: `cp deploy/.env.example deploy/.env`, full stack up with all profiles, `./scripts/verify.sh` green, then `down -v`.
  Verify: the run above, with `verify-status.json` verdict `pass`.

**Gate 9 (final):** clean-room run green and all scenarios S1 to S10 pass.

## Phase 10 - Kubernetes (requested after Gate 9)

The compose stack is the product; this phase is the same stack behind the Kubernetes API, from the same
images and the same configuration files, with no change under `src/`. The specification is
`docs/KUBERNETES.md`.

- [x] **P10.1 Manifests.** `deploy/k8s`: a `base` (PostgreSQL, Redis, RabbitMQ, Keycloak, the eight
  hosts, the seed Job), the components `obs`, `ai` and `opensearch` that stand in for compose's
  profiles, the overlays `kind` and `full`, and the two scripts that create what is not a manifest -
  `scripts/k8s-secrets.sh` from `deploy/.env` and `scripts/k8s-config.sh` from the files compose mounts.
  Probes from the health endpoints, `resources.limits` from `mem_limit`, no secret in git.
- [x] **P10.2 A cluster and a check.** `scripts/k8s-{images,up,down,verify}.sh` and
  `deploy/k8s/kind-config.yaml`, so `./scripts/k8s-up.sh --kind` builds, loads, applies and waits, and
  `./scripts/k8s-verify.sh` runs the storefront check and `scripts/smoke.sh` through port-forwards.
  `scripts/check-k8s.sh` renders every overlay, validates it with kubeconform and cross-checks the
  references no schema can (`.github/workflows/k8s.yml`).
- [x] **P10.3 Documentation.** `docs/KUBERNETES.md`, a README section, `docs/INFRA.md` section 9,
  `docs/DECISIONS.md` and `docs/QUESTIONS.md` entries.

  Verify (all three): `./scripts/check-k8s.sh` green and the `kind` job of `.github/workflows/k8s.yml`
  green, i.e. the manifests rendered, validated and running the smoke test on a real cluster.

**Gate 10:** `.github/workflows/k8s.yml` green in [47071968857](https://github.com/thangma/microshop/actions/runs/47071968857) - `render` in five seconds (kustomize, kubeconform, references) and `the stack on a kind cluster` in seven minutes (eight images built and loaded, the overlay applied, the smoke test through the gateway, the cluster deleted). Gate 9 was re-run on the same tree in [47069294669](https://github.com/thangma/microshop/actions/runs/47069294669) and stayed green.

**Resolved - GitHub Actions budget (2026-12-03 08:40 UTC).** Every workflow failed for two hours
before its first step: *"The job was not started because recent account payments have failed or your
spending limit needs to be increased"* - the private repository's included compute had been spent by the
phase gates. The repository was made public, where standard runners are free and unlimited, and the
k8s run above is the first thing that started afterwards. Nothing in the code changed for it.

**Follow-ups after Gate 10** - the first day of real use, and what it cost. None of them changes the gate,
which stays Gate 10; each has its row in `docs/PROGRESS.md`.

- [x] **P10.4 The cluster's lessons as checks.** `scripts/k8s-policy.py`, the fourth question of
  `scripts/check-k8s.sh`: `runAsNonRoot` against an image with no `USER`, a CPU request total the node
  cannot hold, a `Job` that writes the database without migrating first, and a repository host whose
  liveness probe counts before it can answer. Three of the four defects that cost a red cluster run were
  visible in the YAML; this is where they are caught now, in the render job, in five seconds.
- [x] **P10.5 One run per branch.** The three workflows key `concurrency` on the branch instead of the ref,
  with `cancel-in-progress` off on `main`. One commit had run `k8s` twice, 33 and 35 minutes, because a
  push and a pull request are two refs.
- [x] **P10.6 A push that has already run the cheap checks.** `scripts/prepush.sh` (Gate A plus the
  manifest check, installable as a pre-push hook) and the `AGENTS.md` section that says why: 51 runs, 378
  minutes and 23 red runs in one day is a pipeline used as a development environment.
- [x] **P10.7 The gateway's host port as a setting.** `GATEWAY_PORT` in `deploy/.env`, followed by
  `scripts/smoke.sh`, because a busy 8080 had been patched into the compose file that the smoke test and
  Gate B both dial on 8080.
