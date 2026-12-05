# Testing and verification

Two gates decide whether work is done. Both are run by `./scripts/verify.sh`.

CI (`.github/workflows/ci.yml`) mirrors Gate A items 1, 2, 3 and 7 on a clean runner for every push, on any
branch, so a branch can be verified without an open pull request and the checks are reproduced outside one
developer's machine. `scripts/verify.sh` remains the authoritative gate: it runs everything, CI runs a subset.
A green check is a precondition for merging, not something to re-run afterwards.

## 1. Gate A: static and in-process

Must all pass:
1. `dotnet restore` and `dotnet build Shop.sln -warnaserror`
2. `dotnet format Shop.sln --verify-no-changes`
3. `dotnet test Shop.sln --filter "Category!=E2E"` (unit, integration with Testcontainers, architecture)
4. Banned-package check: `Directory.Packages.props` and all `*.csproj` contain none of `MassTransit`, `MediatR`, `AutoMapper`, `FluentAssertions` (8+).
5. `docker compose -f deploy/docker-compose.yml config -q` for every profile combination.
6. No file named `.env` is tracked by git.
7. Harness neutrality: `./scripts/check-agent-docs.sh` passes. Every agent adapter listed in `docs/HARNESSES.md` section 1 exists, is under 25 lines, and links to `AGENTS.md` without restating rules; no tracked file is a vendor agent config (`.claude/settings*.json`, `.mcp.json`, `.cursor/mcp.json`, ...). Harness-specific setup belongs in local, untracked config.

## 2. Gate B: runtime

The steps are numbered in the order `./scripts/verify.sh --gate B` runs them:

- `B1` Start the profiles required by the current phase with `up -d --wait`; every container must become healthy within 5 minutes.
- `B2` Each running .NET app answers `GET /health/ready` with 200 (application containers start in Phase 5; the Core host itself is checked by `B6`). Each app is polled for 90 s rather than asked once: a container that restarted - `search` reindexes the catalogue on startup - answers a minute later, and `up --wait` in `B1` already treats that as normal. A service that never comes back still fails, and the log now names what it answered and what it logged.
- `B3` Database boundaries: `./scripts/check-db-boundaries.sh` (scenario S10 of `docs/TESTING.md` section 5).
- `B4` Identity: `./scripts/check-keycloak.sh` proves the realm issues tokens with the right issuer, audience and roles, that the access token lifespan is 15 minutes, and that `shop-web` requires PKCE and refuses password grants.
- `B5` Broker: `./scripts/check-rabbitmq.sh` proves the vhost `shop` exists, that the configured user may configure/write/read in it, that the management UI is served, and that `deploy/.env` points the apps at the same vhost and credentials.
- `B6` Core host: `./scripts/check-core-host.sh` runs `migrate` twice against the dev stack (exit 0, module registry reported, Wolverine's tables present) and then starts the host on `http://127.0.0.1:5100` to check `/health/live` and `/health/ready`. From Phase 2 on; before that it is skipped with a reason, and `B2` is skipped as well because no application container exists yet.
- `B7` RabbitMQ management API: no queue whose name ends with a dead-letter suffix has messages, unless the current scenario intentionally produced them and cleaned up.
- `B8` `./scripts/smoke.sh` (from Phase 5 on; skipped with a reason before that).
- `B9` After Phase 7: a Tempo query for the smoke-test trace id returns spans from at least gateway, core, payment.

## 2b. Gate 9: the clean-room run

The final gate is not another step, it is the same two gates run where nothing has been built
before: a fresh clone, `cp deploy/.env.example deploy/.env`, every profile up, `./scripts/verify.sh`,
and then `down -v`. It answers the question a README cannot: does this repository, as committed,
produce a working stack on a machine that has never seen it?

```bash
git clone https://github.com/thangma/microshop.git && cd microshop
cp deploy/.env.example deploy/.env
sudo sysctl -w vm.max_map_count=262144           # Linux, for the search profile
./scripts/verify.sh                              # both gates for the highest phase: A1-A8, B1-B10
docker compose -f deploy/docker-compose.yml \
    --profile core --profile apps --profile search --profile ai --profile obs down -v
```

The evidence is `verify-status.json` with `"verdict": "pass"`, and the run is reproducible:
`gh workflow run infra.yml -f phase=9 -f gate=both` does exactly the sequence above on a clean hosted
runner - fresh clone, the env from the example, all five profiles, both gates, `down -v` in the
teardown step - and publishes the verdict as an annotation.

### Where each scenario is proved

Gate 9 also means S1 to S10 of section 5 pass. They are not a separate suite: each one is a step of
the gates above, and this is the map from the scenario to the check that would fail if it broke.

| Scenario | Proved by | Runs in |
|---|---|---|
| S1 happy path | `OrderFlowTests.S1_…`, `StackScenarios.S1_…` and `scripts/smoke.sh` | A3, `dotnet test tests/Shop.E2E`, B8 |
| S2 declined payment | `OrderFlowTests.S2_…`, `StackScenarios.S2_…`, smoke (mock in `fail`) | A3, E2E, B8 |
| S3 payment timeout | `OrderFlowTests.S3_…` (3 s timeouts in the fixture, not 120 s) | A3 |
| S4 quantity above stock | `OrderFlowTests.S4_…` | A3 |
| S5 same `Idempotency-Key` twice | `CartTests.Checkout_SameKeyTwice_ReturnsTheSameOrderAndPublishesOnce` | A3 |
| S6 same `CheckoutRequested` twice | `OrderFlowTests.S6_…` | A3 |
| S7 broker down during checkout | `OrderFlowTests.S7_…` (vhost permissions revoked, then restored) | A3 |
| S8 product in search and as a neighbour | `Shop.Services.Search.Tests`, `Shop.Services.Recommendation.Tests`, smoke | A3, B8 |
| S9 unauthenticated and wrong role | `scripts/smoke.sh` (anonymous cart 401, customer creating a product 403) and `StackScenarios.S9_…` | B8, E2E |
| S10 module role isolation | `./scripts/check-db-boundaries.sh` | B3 |

Nothing in that table is asserted by a check that skips itself: `A3`, `B3`, `B8` and `B9` run on every
phase gate from the phase that introduced them, and the two `StackScenarios` facts are covered twice -
once by the smoke script in Gate B, once by the xUnit facts a reader can run by hand.

## 3. `scripts/verify.sh` contract

- Usage: `./scripts/verify.sh [--gate A|B] [--phase N]`. Without flags: both gates for the highest phase marked in progress.
- Runs checks in order, continues after a failure to collect all failures, exits non-zero if anything failed.
- Writes `verify-status.json` in the repo root (git-ignored):

```json
{
  "timestamp": "2026-12-01T10:00:00Z",
  "phase": 4,
  "gateA": { "passed": true, "failures": [], "skippedChecks": [] },
  "gateB": {
    "applied": true,
    "passed": false,
    "failures": ["B2 /health/ready on every app of phase 4"],
    "skippedChecks": ["B8 end-to-end smoke: smoke starts in Phase 5"]
  },
  "steps": [
    { "gate": "A", "status": "pass", "label": "A1 build (warnings are errors)" },
    { "gate": "B", "status": "fail", "label": "B2 /health/ready on every app of phase 4" }
  ],
  "verdict": "fail"
}
```

- `failures` lists checks that ran and failed. `skippedChecks` lists checks that cannot apply yet, always with a reason.
- `steps` lists every check that ran with its verdict (`pass`, `fail`, `skip`) and the same labels, in execution order. `.github/workflows/infra.yml` republishes them as annotations, so a Gate B run is auditable even where the action logs are not reachable.
- Skipping is only allowed where the thing being checked does not exist yet: `A5` until `deploy/docker-compose.yml` exists, `B8` before Phase 5. A check that could run is never skipped - a missing tool (docker, for example) is a failure, not a skip.
- `gateB.applied` is `false` when the phase has no runtime yet (Phase 0). `verdict` is `pass` only when Gate A passed and Gate B either passed or was not applicable.

- Reviewers, CI and any supervising process read this file; never write it by hand. The file must be reproducible by re-running the same command, whatever agent or harness produced it.

### 3b. `scripts/prepush.sh` - the cheap half, before a push

```bash
./scripts/prepush.sh              # Gate A and the manifest check
./scripts/prepush.sh --install    # and install it as .git/hooks/pre-push
```

Not a gate. It never closes a phase, it writes no `verify-status.json`, and its green is not evidence for
`docs/PLAN.md` - it exists so that the failures a pipeline would find are found first: the solution builds,
the formatter is quiet, the tests pass (`verify.sh --gate A`), and the manifests still hold the four rules
`scripts/k8s-policy.py` encodes. Gate B, the cluster job and the clean-room run stay where they are.

Because it is not a gate it also does not inherit the gates' rule that a missing tool is a failure: a
laptop without the .NET SDK, or without `kustomize`, gets `SKIPPED` and the reason, and the summary says
how many checks did not happen. What it must never do is report a check it did not run as a pass.

## 4. Test levels

| Level | Scope | Tools |
|---|---|---|
| Unit | domain logic: discount calculation, saga transitions, stock reservation rules | xUnit, Shouldly |
| Architecture | rules from CONVENTIONS section 4 | NetArchTest.Rules |
| Integration | one module or service with real PostgreSQL, RabbitMQ (and Redis, OpenSearch where used) | Testcontainers |
| Contract | each message round-trips through the serializer; snapshot of JSON shape per message in `tests/Shop.Messages.Tests/snapshots` | xUnit, Shouldly |
| E2E | full stack through the gateway | `Shop.E2E` (xUnit, category `E2E`) and `scripts/smoke.sh` |

The architecture tests need a negative proof: a test (or documented one-off check) that adding a forbidden project reference makes them fail.

## 5. Required scenarios (E2E and/or integration)

| ID | Scenario | Expected result |
|---|---|---|
| S1 | Happy path: add item, checkout, payment mock in `success` | Order reaches `Confirmed`; stock decreased; cart empty; `OrderConfirmed` consumed by Catalog, Cart, Recommendation |
| S2 | Payment mock in `fail` | Order `Cancelled` with `PaymentFailed`; stock back to previous value; cart reopened |
| S3 | Payment mock in `timeout` | After 120 s order `Cancelled` with `PaymentTimeout`; stock released; late `PaymentAuthorized` (if mode flips) causes `VoidPayment` |
| S4 | Requested quantity above stock | Order `Cancelled` with `OutOfStock`; no reservation rows remain |
| S5 | Same `Idempotency-Key` sent twice | Same `orderId`, exactly one order, one reservation set |
| S6 | Same `CheckoutRequested` delivered twice (replay) | One order, no error, no duplicate side effects |
| S7 | RabbitMQ stopped during checkout, started again | Outbox delivers after restart; order completes; no message lost |
| S8 | Product created via admin API | Appears in Search within 5 s; recommendation endpoint returns neighbors once embedded |
| S9 | Unauthenticated or wrong-role calls | 401 or 403 as declared in CONTRACTS |
| S10 | Module role isolation | `catalog_app` cannot read `cart.*` (permission denied) |

Use short polling with a timeout (for example 20 s, 250 ms interval), never fixed sleeps.

## 6. Smoke script (`scripts/smoke.sh`, Phase 5 onward)

1. Obtain tokens for `alice` and `admin` from Keycloak via `scripts/get-token.sh`.
2. Through the gateway only: admin creates a product; alice lists products, adds it to the cart, applies `WELCOME10`, checks out with an `Idempotency-Key`.
3. Poll `GET /bff/web/orders/{id}` until `Confirmed` (tolerate 404 for the first seconds).
4. Switch payment mock to `fail`, repeat, expect `Cancelled`; switch back to `success`.
5. S8 through the gateway: the created product is answerable from `GET /bff/web/search?q=` within 10 s, a similar product is created, and `GET /bff/web/products/{id}` lists at least one neighbour that is not the product itself (60 s, because the neighbour needs an embedding).
6. Print each step with PASS/FAIL, exit non-zero on first failure, restore mock mode in a trap.

A cross-service fact is *eventually* true, so every step that observes one polls with a deadline: the order (90 s), the search hit (10 s), the neighbours (60 s) and the cart (90 s, because the cart clears or reopens when it consumes `OrderConfirmed`/`OrderCancelled`, not when the order row changes) - `docs/QUESTIONS.md` Q26.

`tests/Shop.E2E` holds the same three scenarios as xUnit facts (S1, S2, S9) for a reader who would rather
debug them in an IDE: `dotnet test tests/Shop.E2E` against the same running stack (`SHOP_E2E_GATEWAY`,
`SHOP_E2E_PAYMENT`, `SHOP_E2E_KEYCLOAK` override the `localhost` defaults). They carry
`Category=E2E`, so Gate A skips them and nothing pretends they ran when the stack is not up.

## 7. Evidence

For each completed task the progress line in `docs/PROGRESS.md` must include the verify command and its result (pass, or the number of tests passed). For phase gates, attach the content of `verify-status.json`.
