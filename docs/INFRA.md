# Infrastructure (local Docker)

Compose file: `deploy/docker-compose.yml`. Env template: `deploy/.env.example` (copy to `deploy/.env`).

## 1. Dev modes

- **Infra mode (daily work)**: `--profile core` (plus optional profiles) in Docker; .NET apps run from the IDE or `dotnet watch`. Apps use `localhost` URLs from `appsettings.Development.json`.
- **Full mode**: add `--profile apps`; every app runs in a container, URLs use service names via environment overrides.

Each app listens on the port from the table below in both modes (`ASPNETCORE_URLS=http://+:<port>`).

## 2. Services, ports, profiles

| Service | Image (pin exact tag; record below) | Host port | Profile | Healthcheck |
|---|---|---|---|---|

The gateway's host port is the only published port this project's own tooling dials, so it is the one
that is a variable: `GATEWAY_PORT` in `deploy/.env` (`deploy/.env.example` shows it at 8080), and
`scripts/smoke.sh` follows it - an exported `GATEWAY_URL` still wins, which is how Gate B points the
script at a port-forward. A busy 8080 is a line in `deploy/.env`, not a patch to the compose file.
| postgres | `pgvector/pgvector` (PostgreSQL 17) | 5432 | core | `pg_isready -U postgres` |
| redis | `redis` (7.x alpine) | 6379 | core | `redis-cli ping` |
| rabbitmq | `rabbitmq` (4.x management) | 5672, 15672 | core | `rabbitmq-diagnostics -q ping` |
| keycloak | `quay.io/keycloak/keycloak` (26.x) | 8180 (container 8080) | core | ready endpoint on management port 9000 (`KC_HEALTH_ENABLED=true`) |
| opensearch | `opensearchproject/opensearch` | 9200 | search | cluster health green or yellow |
| ollama | `ollama/ollama` | 11434 | ai | `ollama list` succeeds; init step pulls `nomic-embed-text` |
| otel-collector | `otel/opentelemetry-collector-contrib` | 4317, 4318 | obs | collector health extension |
| prometheus | `prom/prometheus` | 9090 | obs | `/-/ready` |
| tempo | `grafana/tempo` | 3200 | obs | `/ready` |
| loki | `grafana/loki` | 3100 | obs | `/ready` |
| grafana | `grafana/grafana` | 3001 (container 3000) | obs | `/api/health` |
| gateway | built from `src/Shop.Gateway` | `GATEWAY_PORT`, default 8080 (container 8080) | apps | `/health/ready` |
| core | built from `src/Shop.Core` | 5100 | apps | `/health/ready` |
| bff-web | built from `src/Shop.Bff.Web` | 5101 | apps | `/health/ready` |
| bff-mobile | built from `src/Shop.Bff.Mobile` | 5102 | apps | `/health/ready` |
| payment | built from `src/Shop.Services.Payment` | 5103 | apps | `/health/ready` |
| search | built from `src/Shop.Services.Search` | 5104 | apps | `/health/ready` |
| reco | built from `src/Shop.Services.Recommendation` | 5105 | apps | `/health/ready` |
| storefront | built from `web/storefront` | 3000 | apps | HTTP 200 on `/` |

Rules for the compose file
- One user-defined network `shop-net`. Named volumes for postgres, rabbitmq, opensearch, ollama, grafana, prometheus, tempo, loki. `docker compose down -v` wipes everything.
- Every service has a `healthcheck`; dependants use `depends_on: condition: service_healthy`. `docker compose up --wait` must succeed.
- Resource limits (`mem_limit`) on OpenSearch (heap `-Xms512m -Xmx512m`, limit 1 GB), Keycloak (limit 768 MB), Ollama (limit configurable via env). The .NET services get room for what they actually do: `core` and `search` 512 MB (search reindexes the catalogue at startup), `payment` and `reco` 384 MB, the BFFs and the gateway 256 MB, which they use about a fifth of. A service at 90% of its limit restarts, and a restart during a gate reads as a service that never became ready.
- App Dockerfiles: multi-stage (`mcr.microsoft.com/dotnet/sdk:10.0` to `aspnet:10.0`), non-root user, `dotnet publish -c Release --no-restore`, no secrets baked in.
- Keycloak image may lack `curl`; implement the healthcheck with bash `/dev/tcp` or the bundled tooling, and verify it works.

Pinned tags (agent fills in during P1.1):

```
postgres:       pgvector/pgvector:0.8.7-pg17
redis:          redis:7.4.12-alpine
rabbitmq:       rabbitmq:4.4.1-management
keycloak:       quay.io/keycloak/keycloak:26.8.2
opensearch:     opensearchproject/opensearch:3.10.1
ollama:         ollama/ollama:0.40.19
otel-collector: otel/opentelemetry-collector-contrib:0.166.0
prometheus:     prom/prometheus:v3.16.0
tempo:          TBD (Phase 7)
loki:           grafana/loki:3.7.11
grafana:        grafana/grafana:12.4.16
```

Tags verified against the registries during P1.1; `tempo` is pinned when P7.1 adds the service.
Compose validates with `--env-file deploy/.env.example`, because `deploy/.env` is git-ignored and absent in CI.

## 3. Environment variables (`deploy/.env.example`, dev values only)

| Variable | Purpose |
|---|---|
| `POSTGRES_USER`, `POSTGRES_PASSWORD` | superuser for init |
| `CORE_DB_PASSWORD`, `CATALOG_DB_PASSWORD`, `CART_DB_PASSWORD`, `ORDERING_DB_PASSWORD`, `PAYMENT_DB_PASSWORD`, `RECO_DB_PASSWORD`, `SEARCH_DB_PASSWORD`, `KEYCLOAK_DB_PASSWORD` | role passwords created by init |
| `RABBITMQ_DEFAULT_USER`, `RABBITMQ_DEFAULT_PASS`, `RABBITMQ_DEFAULT_VHOST=shop` | broker access |
| `KC_BOOTSTRAP_ADMIN_USERNAME`, `KC_BOOTSTRAP_ADMIN_PASSWORD` | Keycloak admin |
| `GRAFANA_ADMIN_PASSWORD` | Grafana admin |

Application settings (environment names use `__`):

| Setting | Meaning | Host default | Container value |
|---|---|---|---|
| `ConnectionStrings__Catalog/Cart/Ordering` | module connection, own role | `localhost:5432` | `postgres:5432` |
| `ConnectionStrings__Messaging` | Wolverine background agents (role `core_app`) | same | same |
| `ConnectionStrings__Payment`, `__Reco` | service DBs | same | same |
| `Rabbit__Host/Port/VirtualHost/User/Password` | broker | `localhost`, 5672, `shop` | `rabbitmq` |
| `Redis__ConnectionString` | cache | `localhost:6379` | `redis:6379` |
| `Auth__MetadataAddress` | OIDC discovery URL | `http://localhost:8180/realms/shop/.well-known/openid-configuration` | `http://keycloak:8080/realms/shop/.well-known/openid-configuration` |
| `Auth__ValidIssuer` | expected `iss` | `http://localhost:8180/realms/shop` | same as host |
| `Auth__Audience` | expected `aud` | `shop-api` | `shop-api` |
| `OpenSearch__Url` | search backend | `http://localhost:9200` | `http://opensearch:9200` |
| `Embeddings__Provider` | `ollama` or `fake` | `fake` | `ollama` (`deploy/.env.example`), `fake` without profile `ai` |
| `Embeddings__Dimensions` | width of the pgvector column; must match the model | `768` | `768` |
| `Ollama__Url`, `Ollama__EmbeddingModel` | embeddings | `http://localhost:11434`, `nomic-embed-text` | `http://ollama:11434` |
| `Ollama__TimeoutSeconds` | how long one embedding may take (the first call loads the model) | `120` | `120` |
| `Otel__Endpoint` | OTLP gRPC | `http://localhost:4317` | `http://otel-collector:4317` |
| `Downstreams__Core/Search/Recommendation/BffWeb/BffMobile` | downstream base URLs (the gateway reads the two BFF ones, a BFF reads the first three) | `http://localhost:<port>` | `http://<service>:8080` |
| `Messaging__MaxHandlerAttempts`, `Messaging__HandlerRetrySeconds` | handler attempts before a message is dead-lettered, and the first retry cooldown (doubled per retry) | `3`, `2` | same |

Queues (declared by the applications on start, `MessagingOptions.AutoProvision`): `catalog`, `cart`,
`ordering`, `payment`, `recommendation`, `search`, plus Wolverine's own
`wolverine-dead-letter-queue`, which is where a handler's message ends after
`Messaging__MaxHandlerAttempts` failed executions - `docs/RUNBOOK.md` section 2 replays it.
`ordering-timers` is a local queue and never reaches the broker (`docs/CONTRACTS.md` section 1).

Broker: the vhost comes from `RABBITMQ_DEFAULT_VHOST` (`shop`) and the user from `RABBITMQ_DEFAULT_USER`, which the image creates on first start with full permissions on that vhost. `./scripts/check-rabbitmq.sh` (Gate B step `B5`) proves the vhost and permissions exist, that the management UI answers on `:15672`, and that `Rabbit__*` above names the same vhost and credentials — a mismatch there only shows up much later as an opaque access-refused from Wolverine.

## 4. PostgreSQL init (`deploy/postgres/init/01-init.sh`)

A shell script (not plain SQL, so it can read env vars) executed by the image on first start. It creates:
- databases `shop` and `keycloak`,
- extension `vector` in `shop`,
- schemas `catalog`, `cart`, `ordering`, `payment`, `reco`, `wolverine_core`, `wolverine_payment`, `wolverine_reco`,
- roles `core_app`, `catalog_app`, `cart_app`, `ordering_app`, `payment_app`, `reco_app`, `keycloak_app`, each with `LOGIN` and a password from env,
- grants: a module role has full rights on its own schema and on `wolverine_core` (module roles) / its service's wolverine schema; nothing on other schemas. `core_app` owns `wolverine_core`.

- `CONNECT` is revoked from `PUBLIC` on both databases; only the roles listed above may connect at all.
- The module roles also get `CREATE` on the `shop` database: each module applies its own migrations and PostgreSQL checks `create schema if not exists` against the database before it looks at the schema. Creating a schema grants no access to data in another module's schema, so scenario S10 still holds.
- Every statement is idempotent (`WHERE NOT EXISTS`, `IF NOT EXISTS`) and a missing password variable aborts the script.

Verification: `./scripts/check-db-boundaries.sh` against the running `core` profile - `catalog_app` writes in `catalog`, is refused on
`cart.*` and cannot connect to the `keycloak` database (scenario S10). It runs as Gate B step B3.

## 5. Keycloak realm (`deploy/keycloak/shop-realm.json`, imported on start)

- Realm `shop`. Access token lifespan 15 minutes.
- Realm roles: `customer`, `admin`.
- Client `shop-web`: public, standard flow with PKCE (S256), redirect `http://localhost:3000/*`, web origin `http://localhost:3000`.
- Client `shop-cli`: public, direct access grants enabled. **Dev and test only** (used by `scripts/get-token.sh` and E2E).
- Both clients have an audience mapper adding `shop-api` to access tokens, and a role mapper exposing realm roles as `roles` claim.
- Users (dev only): `alice` / `alice` with `customer`; `admin` / `admin` with `admin` and `customer`.
- Start command: `start-dev --import-realm` with realm file mounted into `/opt/keycloak/data/import`. Hostname set so that issuer is `http://localhost:8180/realms/shop` (verify the exact hostname options for Keycloak 26 in its docs, including backchannel dynamic so containers can still reach it internally).

Verified by `./scripts/check-keycloak.sh` as Gate B step `B4`: it waits for the discovery document, gets tokens through `./scripts/get-token.sh` and asserts the issuer, the `shop-api` audience, the roles and the 15-minute lifespan, then checks through the public endpoints that `shop-web` requires S256 PKCE and refuses direct grants.

**Issuer gotcha:** inside containers the app fetches OIDC metadata from `keycloak:8080` but tokens carry the issuer `localhost:8180`. In JWT bearer setup use `MetadataAddress` for discovery and set `TokenValidationParameters.ValidIssuer` explicitly. `RequireHttpsMetadata=false` in dev only.

## 6. Observability pipeline (profile `obs`)

Apps send OTLP (traces, metrics **and logs**) to `otel-collector`. Collector exports traces to Tempo, metrics to Prometheus (via its exporter endpoint that Prometheus scrapes, `resource_to_telemetry_conversion` on so the service name becomes a label), logs to Loki over the collector's `otlphttp` exporter - Loki 3 ingests OTLP natively, and the distribution removed its own `loki` exporter in v0.131.0. Loki stores an OTLP record's trace context as the structured metadata `trace_id`, so the log query for a trace is `{service_name="..."} | trace_id="<id>"` - a metadata filter, not a body search, because a `|=` filter cannot see structured metadata.

Prometheus scrapes four things: the collector (`:8889`), the broker's Prometheus plugin (`rabbitmq_prometheus`, `:15692`, queue and dead-letter depth), `postgres-exporter` (`:9187`, the outbox/inbox/dead-letter backlog from `pg_stat_user_tables` via `deploy/postgres-exporter/queries.yaml`), and the three backends themselves.

Grafana is provisioned from files: datasources for Prometheus, Tempo and Loki (trace-to-logs link by `trace_id`, and a Loki derived field that turns the id into a Tempo link), and the dashboards in `deploy/grafana/dashboards` - `shop-golden-signals` (request rate, errors and duration per service) and `shop-messaging` (outbox backlog, queue depth, dead letters).

## 7. Resource budget (approximate)

| Setup | RAM for Docker |
|---|---|
| `core` only | about 1.5 GB |
| `core` + `apps` | about 3 GB |
| + `obs` | + about 1 GB |
| + `search` | + about 1.5 GB |
| + `ai` | + about 3 GB |

Minimal mode for small machines: `core` + `apps`, `Embeddings__Provider=fake`, search falls back to PostgreSQL full-text search only if `Search__Backend=postgres` is set (implement this switch in Phase 6 so the demo works without OpenSearch).

## 8. Known gotchas

- OpenSearch on Linux needs `vm.max_map_count=262144` on the host: `sudo sysctl -w vm.max_map_count=262144`, recorded in README and set by `.github/workflows/infra.yml` before Gate B. Without it the cluster starts and then dies with `max virtual memory areas vm.max_map_count [65530] is too low`.
- The `search` and `ai` profiles are optional on purpose, and the apps that need them say so: with `--profile apps` alone, start the stack with `SEARCH_BACKEND=postgres` and `EMBEDDINGS_PROVIDER=fake`, otherwise `search` cannot create its index and `reco` cannot embed. Gate B from phase 6 on uses the full combination (`core --profile apps --profile search --profile ai`).
- Ollama pulls the embedding model on first boot (`deploy/ollama/start.sh`, ~270 MB), and the container only reports healthy once `ollama list` shows the model: `docker compose --profile ai up --wait` therefore blocks for the length of the pull. `OLLAMA_EMBEDDING_MODEL` and the model the service asks for must be the same name.
- A BFF gives each downstream attempt `Downstreams:TimeoutSeconds` (5 s). A Core that is still warming up - EF model building, the first Redis connection - can exceed that on a loaded machine, and the BFF answers `503 downstream-unavailable`; `scripts/smoke.sh` retries a product creation (with a fresh SKU, so a first attempt that did land cannot collide) instead of failing the gate on it (`docs/QUESTIONS.md` Q26).
- Changing `Embeddings__Dimensions`, or dropping the `reco` volume, is not a migration: `reco.product_vectors` is created with the configured width (`CREATE TABLE IF NOT EXISTS` never alters it), so a width change needs `docker compose ... down -v` (`docs/QUESTIONS.md` Q25).
- On macOS, Docker Desktop gives containers no GPU; Ollama is much faster run natively on the host (`Ollama__Url=http://host.docker.internal:11434` from containers).
- Keycloak takes tens of seconds to become ready; healthcheck needs a generous `start_period`.
- RabbitMQ queue type cannot be changed after creation; delete the volume if topology changes.
- Never use `latest` tags.
- `deploy/postgres/init/01-init.sh` runs on the **first** boot of an empty volume only. A volume created
  before a grant change keeps the old privileges, so `docker compose ... down -v` and `up -d --wait` is
  the fix; `./scripts/check-db-boundaries.sh` (`B3`) says which grant is missing (`docs/QUESTIONS.md` Q20).

## 9. Kubernetes

`deploy/k8s` runs the same stack on a cluster: one namespace, the datastores as StatefulSets, the eight
hosts as Deployments with probes instead of healthchecks, migrations as an init container of `core` and
the seed as a Job. `docs/KUBERNETES.md` is the whole of it, including the two inputs that are not
manifests (`scripts/k8s-secrets.sh` for credentials, `scripts/k8s-config.sh` for the files compose
mounts). Compose stays the default and the gates describe it.
