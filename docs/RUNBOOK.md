# Runbook

What to do when the stack is up and something is wrong. `docs/INFRA.md` explains how the stack is
put together; this file is the operator's side of it - symptoms, the check that confirms them, and
the repair. Everything here is a command you can run on the machine that runs the compose file.

Sections 1 and 2 are the resilience review of P9.1; sections 3 to 6 are the troubleshooting part of
P9.2, drawn from the gotchas in `docs/INFRA.md` section 8 and from the failures the phase gates
actually produced (each one is in `docs/PROGRESS.md` with the run that found it).

## 1. What the messaging layer guarantees

| Question | Answer | Where |
|---|---|---|
| How often does a handler run before the message is abandoned? | `Messaging:MaxHandlerAttempts`, default 3, validated to 1-5 at start | `src/Shop.BuildingBlocks/Messaging/FailurePolicies.cs` |
| How long between retries? | `Messaging:HandlerRetrySeconds`, default 2, then doubled per retry | same |
| What happens after the last attempt? | The message goes to Wolverine's dead-letter queue, `wolverine-dead-letter-queue` on the `shop` vhost | `docs/INFRA.md` section 4 |
| Can a message be lost between the handler and the queue? | No. Handlers commit their state change and their outgoing messages in one transaction (the outbox), and the inbox de-duplicates redelivery | `docs/CONVENTIONS.md` section 5 |
| Where do abandoned messages show up? | `shop-messaging` dashboard: "Dead letters (the outbox gave up on them)" and "Dead-letter depth (broker side)"; B7 fails the gate while the queue is non-empty | `deploy/grafana/dashboards/messaging.json` |

Two different things are dead-lettered and the dashboard names both: a *handler* that keeps throwing
(Wolverine's error queue, a broker queue) and an *outbox row* Wolverine gave up publishing
(`wolverine_core.wolverine_dead_letters`, counted by `postgres-exporter`). The first is replayed with
the script below. The second is not a message any more; read the row, fix the publisher, and let the
next checkout produce a new event.

## 2. How to replay a dead-lettered message

`./scripts/replay-dead-letter.sh` reads `wolverine-dead-letter-queue` and publishes each message back
to the exchange and routing key it came from (the `x-death` header the broker wrote, or `shop.events`
with the message's own routing key when there is none). It talks to the management API on
`localhost:15672` with the credentials in `deploy/.env`, so the `core` profile has to be up.

It reads first and writes second, and it changes nothing unless you say so:

```bash
./scripts/replay-dead-letter.sh                     # what is in the queue, and where it would go
./scripts/replay-dead-letter.sh --apply             # replay all of it (up to --limit, default 20)
./scripts/replay-dead-letter.sh --apply --limit 5   # a handful first
```

The order of operations matters, and it is the order the runbook asks for:

1. **Find out why.** The message is in the queue because a handler threw the same exception
   `MaxHandlerAttempts` times. The reason is in the dead letter's `Fault`/exception and in the
   service log for the trace id: Grafana → Explore → Loki, `{service_name="shop-core"} | trace_id="…"`.
2. **Fix the handler, or make the message valid.** Replaying into a handler that is still broken puts
   the message straight back, three attempts later.
3. **Replay.** `--apply`. Each message is printed with where it went; a message that cannot be
   published is printed in full so it can be re-published by hand (`POST /api/exchanges/shop/shop.events/publish`
   with the same body).
4. **Confirm.** `./scripts/replay-dead-letter.sh` again, and `./scripts/verify.sh --gate B` - B7 fails
   while any dead-letter queue still holds a message.

If the queue itself is missing, no application has started yet: Wolverine declares it at start-up
(`MessagingOptions.AutoProvision`).

## 3. "It does not start"

Start with the gate, not with the stack: `./scripts/verify.sh --gate B` names the step that failed and
the container that failed it, and `docker compose -f deploy/docker-compose.yml --profile <p> ps` says
which one is not healthy. `docker compose ... logs --tail=100 <service>` says why.

| Symptom | Cause | Fix |
|---|---|---|
| `deploy/.env` missing, or `set X in deploy/.env` from compose | the file is git-ignored and compose needs it | `cp deploy/.env.example deploy/.env` |
| OpenSearch exits a few seconds after starting, `vm.max_map_count [65530] is too low` | the kernel's map count, not OpenSearch | `sudo sysctl -w vm.max_map_count=262144` (Linux; Docker Desktop does it for you) |
| Keycloak stays unhealthy for a minute | it migrates its own schema on first boot | wait - the healthcheck's `start_period` covers it; `docker compose ... logs keycloak` shows progress |
| `up --wait` sits on `ollama` for minutes | profile `ai` pulls the embedding model (~270 MB) on first boot | wait once per volume, or drop `--profile ai` and set `EMBEDDINGS_PROVIDER=fake` |
| A newly added container never becomes healthy and the disk is nearly full | images plus build cache filled the docker root | `docker system df`, then `docker builder prune -af`; the CI runner's version of this is `docs/PROGRESS.md` P8.3 |
| Port already in use (3000, 8080, 8180, 5432, ...) | another stack, or an old one, is up | `docker ps`, then `down -v` the old one; `docs/INFRA.md` section 2 lists every port this project takes |

## 4. "It starts, but the shop does not work"

| Symptom | Cause | Fix |
|---|---|---|
| Storefront answers, but every page is empty and `/bff/web/home` returns 503 | a BFF could not reach the Core, or the Core is still migrating | `./scripts/verify.sh --gate B` (B2, B6) and the `core` log; the BFF's 5 s downstream timeout is `Downstreams:TimeoutSeconds` |
| Sign-in loops back to the login page | the `iss` in the token is not the one the app validates | inside containers discovery uses `keycloak:8080`, the tokens say `localhost:8180`: `Auth__MetadataAddress` and `Auth__ValidIssuer` exist for exactly that (`docs/INFRA.md` section 5) |
| Cart and order pages answer 401 for a signed-in browser | the session has no access token, because the `shop-web` client needs PKCE | sign out and in again; `docker compose ... logs keycloak` shows the rejected flow |
| Checkout returns 422 `empty-cart`, or 503 `downstream-unavailable` | an empty cart, or a Core that is warming up | the storefront shows the first as a message; for the second, retry - the smoke test does the same (Q26) |
| Orders stay `Pending` forever | the saga never got a reply: a queue has no consumer, or a handler dead-lettered | `docs/RUNBOOK.md` section 1 and the `shop-messaging` dashboard; `B7` lists dead-letter queues. A missing queue means the app that owns it is not running |
| Search finds nothing after an admin creates a product | profile `search` is not up, and `Search__Backend` is `opensearch` | `./scripts/verify.sh --gate B` runs `B8`, which waits 10 s for the hit; with `Search__Backend=postgres` the fallback needs the product event, which is also asynchronous |
| Recommendations are empty | the neighbour needs an embedding, and `EMBEDDINGS_PROVIDER=ollama` needs the model | wait up to 60 s (`B8` does), or run with `EMBEDDINGS_PROVIDER=fake` |
| `reco` fails with `type "vector" does not exist` or a permission error | `reco_app` lost `USAGE` on `public` where pgvector lives | a volume that predates the grant: `docker compose ... down -v`, then `up -d --wait` |
| Changing `Embeddings__Dimensions` has no effect, or inserts fail | the pgvector column was created with the old width; `CREATE TABLE IF NOT EXISTS` never alters it | `down -v` and start again (Q25) |
| A module cannot write another module's schema, but a checkout dies with a permission error on `wolverine_core` | the shared messaging schema predates the grant change | `down -v` and start again; `B3` says which privilege is missing (Q20) |

## 5. "The observability stack is up but empty"

| Symptom | Cause | Fix |
|---|---|---|
| Grafana panels say "No data" for everything | nothing has been asked of the stack, or the profile `obs` is not running with the apps | `./scripts/smoke.sh` first; `B9` asserts the collector, the three backends, the datasources and a real trace |
| Traces exist, but a log query for `trace_id="..."` returns nothing | the collector had not flushed, or the services export no logs | `docs/PROGRESS.md` P8.3: `B9` now retries for a minute, and asks Loki for any line at all to tell the two apart |
| `wolverine_*` metrics are missing | the meter is `Wolverine:{ServiceName}`, matched by wildcard | `AddMeter("Wolverine*")` - an exact name matches nothing (Q28) |
| A dashboard is missing after an edit | Grafana is provisioned from files, not from its database | `docker compose ... up -d grafana` re-reads `deploy/grafana/provisioning`; `B9` fails if a dashboard is absent |

## 6. "I changed a volume"

Three things are created once and never altered: the PostgreSQL schemas and grants (first boot of an
empty volume), the pgvector column width, and the RabbitMQ queue types. After changing any of them:

```bash
docker compose -f deploy/docker-compose.yml \
    --profile core --profile apps --profile search --profile ai --profile obs down -v
docker compose -f deploy/docker-compose.yml \
    --profile core --profile apps --profile search --profile ai --profile obs up -d --build --wait
```

`down -v` removes every volume this project created, and nothing outside the `shop` compose project.
