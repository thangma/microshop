# Shop

A local-first learning demo of a 2026-style e-commerce backend: a .NET modular monolith (Catalog,
Cart, Ordering), a few extracted services (Payment mock, Search, Recommendation), a YARP gateway with
two BFFs, a Next.js storefront, and RabbitMQ + Wolverine for the transactional outbox, idempotent
consumers and an order saga.

Everything runs in Docker on your machine. No cloud account, no API key, no paid license.

**Status:** complete. All forty tasks of [`docs/PLAN.md`](docs/PLAN.md) are done - phases 0 to 10,
which includes the Kubernetes stack - and all eleven gates are green: Gate 9 is a clean-room run from a
fresh clone, Gate 10 is the same stack on a real `kind` cluster. `docs/PROGRESS.md` has one line per
task with the run that proved it.

## What you can do with it

Open <http://localhost:3000>, sign in as `alice` / `alice`, add a coffee to the cart, check out, and
watch the order page until it says **Confirmed**: behind that click a checkout command goes through the
gateway and a BFF, the Cart module turns the cart into an `CheckoutRequested` event in its outbox, the
Ordering saga reserves stock through Catalog and authorises payment through the Payment mock, and the
confirmation comes back to Catalog, Cart and Recommendation. The whole story is in
[`docs/ARCHITECTURE.md`](docs/ARCHITECTURE.md); the trace of your own click is in Grafana.

## Ten minutes, from clone to a confirmed order

[`docs/DEMO.md`](docs/DEMO.md) is the step-by-step version of this page for someone who has just cloned
the repository: the preflight, the two `.env` lines that keep a first build small enough to fit in ten
minutes, the checkout in a browser, the trace of that click in Grafana, and the teardown. Start there if
you want to see it work before you read the design.

The commands below are the same stack with the full feature set - OpenSearch and a real embedding model
included, which is why they take longer on a first run.

## Requirements

- Docker with Compose v2 (the stack pulls pinned images; no build tool is needed for the full mode).
- `.NET 10 SDK` (`global.json` pins it) only if you run the apps from your IDE instead of containers.
- bash (WSL2 or Git Bash on Windows) for the scripts.
- Node 22 only if you work on `web/storefront` outside its container.

## Quick start

```bash
cp deploy/.env.example deploy/.env      # dev defaults, git-ignored
docker compose -f deploy/docker-compose.yml --profile core --profile apps \
    --profile search --profile ai --profile obs up -d --build --wait
./scripts/smoke.sh                      # the whole checkout through the gateway, in a terminal
```

On Linux, raise the map count first, or OpenSearch dies a few seconds after it starts:

```bash
sudo sysctl -w vm.max_map_count=262144
```

`up --wait` returns only when every container is healthy, which for the `ai` profile includes
downloading and loading the embedding model (~270 MB, once per volume).

### Infra mode - the daily loop

Datastores in Docker, the .NET apps from your IDE or `dotnet watch`, so a breakpoint works:

```bash
docker compose -f deploy/docker-compose.yml --profile core up -d --wait
dotnet run --project src/Shop.Core                     # 5100, and the same for the other hosts
```

Apps started this way read `appsettings.Development.json` and use `localhost` URLs (`docs/INFRA.md`
section 3). The Core host also runs the migrations: `dotnet run --project src/Shop.Core -- migrate`.

### Full mode - everything in containers

Add `--profile apps` to the command above; it brings the gateway, both BFFs, Payment, Search,
Recommendation and the storefront, all built from this checkout. This is what the phase gates run and
what [`scripts/verify.sh`](scripts/verify.sh) drives.

### Minimal mode - a small machine

`search` (OpenSearch, ~1.5 GB) and `ai` (Ollama with a model, ~3 GB) are the expensive profiles, and
nothing else needs them:

```bash
# in deploy/.env
SEARCH_BACKEND=postgres        # full-text search in PostgreSQL instead of OpenSearch
EMBEDDINGS_PROVIDER=fake       # deterministic hashing embeddings instead of Ollama

docker compose -f deploy/docker-compose.yml --profile core --profile apps up -d --build --wait
```

That is about 3 GB of RAM for Docker and the same HTTP surface (`docs/INFRA.md` section 7 has the
budget of each profile). Drop `--profile apps` too and only the datastores start (~1.5 GB).

### Kubernetes mode - the same stack on a cluster

The manifests in `deploy/k8s` run the whole stack on Kubernetes, from the same images and the same
configuration files. On kind, in four commands:

```bash
cp deploy/.env.example deploy/.env
./scripts/k8s-up.sh --kind        # cluster, images, apply, wait
./scripts/k8s-verify.sh           # storefront, then the smoke test through port-forwards
./scripts/k8s-down.sh --kind      # namespace and cluster, volumes included
```

`deploy/k8s/overlays/kind` is what a laptop-sized cluster carries (Search on PostgreSQL, the fake
embedder, the observability stack); `deploy/k8s/overlays/full` adds OpenSearch and the model.
[`docs/KUBERNETES.md`](docs/KUBERNETES.md) maps every compose service to its object, lists what differs,
and says how the manifests are verified (`.github/workflows/k8s.yml`: kustomize render, kubeconform, and
a kind run with the smoke test).

Compose is still the default: the gates in `docs/TESTING.md` describe it, and Gate 10
(`.github/workflows/k8s.yml`) is the cluster's own - `render` validates the manifests, `kind` runs the
smoke test on a real one.

## URLs and dev credentials

| What | URL | Sign in |
|---|---|---|
| Storefront | <http://localhost:3000> | `alice` / `alice` (customer), `admin` / `admin` (admin + customer) |
| Gateway (the only API entry point) | <http://localhost:8080>, or `GATEWAY_PORT` | Bearer token from Keycloak |
| BFF for the web app / for mobile | <http://localhost:5101>, <http://localhost:5102> | - |
| Core, Payment, Search, Recommendation | <http://localhost:5100>, 5103, 5104, 5105 | - |
| Keycloak | <http://localhost:8180> | `admin` / `shop-dev-keycloak-admin` |
| RabbitMQ management | <http://localhost:15672> | `shop-app` / `shop-dev-rabbit` |
| OpenSearch | <http://localhost:9200> | - |
| Ollama | <http://localhost:11434> | - |
| Grafana | <http://localhost:3001> | `admin` / `shop-dev-grafana` |
| Prometheus | <http://localhost:9090> | - |
| Tempo / Loki (behind Grafana usually) | <http://localhost:3200>, <http://localhost:3100> | - |

The passwords are the dev values in `deploy/.env.example`; change them in `deploy/.env` if you like.
The gateway is the one port whose host side is a setting - `GATEWAY_PORT` in `deploy/.env`, default 8080 -
because it is the only one this project's own scripts dial: `scripts/smoke.sh` follows it, and a busy 8080
costs a line in that file rather than a patch to `deploy/docker-compose.yml`.
A token for `curl` is one command: `./scripts/get-token.sh alice` prints one, and
`./scripts/get-token.sh admin` prints one with the `admin` role.

## Verification

```bash
./scripts/verify.sh                     # both gates for the highest phase in progress
./scripts/verify.sh --phase 9           # the final gate: everything
./scripts/verify.sh --gate A            # static and in-process only (no Docker runtime)
./scripts/prepush.sh                    # the cheap half before a push: Gate A + the manifest rules
```

`scripts/prepush.sh` is not a gate - it never closes a phase - but it is what keeps a pipeline from
being the first thing that reads your code: four minutes of build, formatter and tests, five seconds of
manifest rules, and `--install` puts it in `.git/hooks/pre-push`.

Gate A is the build, the formatter, the unit/integration/architecture tests, the banned-package and
compose-config checks; Gate B starts the stack and checks identity, the broker, the database
boundaries, `/health/ready` on every app, the smoke test through the gateway, the observability
pipeline and the storefront in a browser. Both write `verify-status.json`; `docs/TESTING.md` explains
every step and the ten scenarios (S1-S10) they cover.

Tear it down, volumes included, when you are done - that is what the clean-room run in
`docs/PLAN.md` P9.3 does:

```bash
docker compose -f deploy/docker-compose.yml \
    --profile core --profile apps --profile search --profile ai --profile obs down -v
```

## When something is wrong

[`docs/RUNBOOK.md`](docs/RUNBOOK.md): what the messaging layer guarantees, how to replay a
dead-lettered message, and the failures this stack is known to produce (a full disk on a CI runner, an
OpenSearch that needs `vm.max_map_count`, a Keycloak issuer that differs inside and outside the
network, a volume that predates a grant change).

## Layout

- `docs/` - the specs: architecture, conventions, contracts, infrastructure, testing, plan, runbook,
  decisions, Kubernetes. [`docs/DEMO.md`](docs/DEMO.md) is the hands-on tour; start at
  [`docs/ARCHITECTURE.md`](docs/ARCHITECTURE.md).
- `src/` - the .NET solution (`Shop.sln`).
- `tests/` - architecture, module, service and end-to-end tests.
- `web/storefront` - the Next.js storefront and its Playwright test.
- `deploy/` - Docker Compose stack, Keycloak realm, PostgreSQL init, observability config, and
  `deploy/k8s` for the Kubernetes manifests.
- `scripts/` - build, verification and repair entry points.

## Working on this repository

Contributors and AI agents start at **[`AGENTS.md`](AGENTS.md)** - the single source of truth for how
work is chosen, verified and recorded, and for the non-negotiable rules. Harness-specific entry files
(`CLAUDE.md`, `GEMINI.md`, `.github/copilot-instructions.md`, ...) are pointers to it; see
[`docs/HARNESSES.md`](docs/HARNESSES.md). Decisions that deviate from the specs, and why, are in
[`docs/QUESTIONS.md`](docs/QUESTIONS.md), summarised as short ADRs in
[`docs/DECISIONS.md`](docs/DECISIONS.md).
