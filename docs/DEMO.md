# Ten minutes, from `git clone` to a confirmed order

This is the shortest path from an empty directory to a shop that took a real order, on one machine,
with Docker and nothing else. It is a script, not an overview: every command below is one you can
paste, and every "you should see" is something the stack actually prints.

The ten minutes are the *human* clock. The machine part - building eight images - runs unattended in
the middle of it, which is why minute 2 to 7 tells you what to read while it happens.

## The clock

| Minute | You | You should see |
|---|---|---|
| 0 | Check the machine has what it needs | Docker, Compose v2, ~6 GB free RAM, ~8 GB free disk |
| 1 | Clone, copy `.env`, switch to minimal mode | two lines changed in `deploy/.env` |
| 2-7 | Start the stack, then read while it builds | `up --wait` returns with every container healthy |
| 8 | Buy a coffee in the browser | the order page says **Confirmed** |
| 9 | Open the trace of that click | one trace spanning gateway, BFF, Core and Payment |
| 10 | The same checkout from a terminal, then tear down | 21 `PASS` lines, then `down -v` |

## 0. What the machine needs

- Docker Engine or Docker Desktop with **Compose v2**.
- **About 6 GB of free RAM for Docker** in the mode below, and **about 8 GB of free disk**. The full
  mode needs roughly 4.5 GB of RAM more (`docs/INFRA.md` section 7 has the per-profile budget).
- One command to know whether you are in the right place:

```bash
docker version --format '{{.Server.Version}}' && docker compose version && docker info --format '{{.MemTotal}}'
```

That last number is bytes of memory the Docker VM can use: `6442450944` is 6 GB. On macOS or Windows
raise it in Docker Desktop's settings if it is lower.

Nothing else is required: no .NET SDK, no Node, no cloud account, no API key. The images are pulled
pinned and built from this checkout.

## 1. Clone and configure (one minute)

```bash
git clone https://github.com/thangma/microshop.git
cd microshop
cp deploy/.env.example deploy/.env          # dev defaults, git-ignored
```

Now open `deploy/.env` and change **two lines**. This is what keeps the first build inside ten minutes:
it drops OpenSearch (~1.5 GB) and Ollama with its 270 MB model (~3 GB), and leaves the same HTTP
surface.

```ini
SEARCH_BACKEND=postgres        # full-text search in PostgreSQL instead of OpenSearch
EMBEDDINGS_PROVIDER=fake       # deterministic hashing embeddings instead of Ollama
```

Check it took:

```bash
grep -E '^(SEARCH_BACKEND|EMBEDDINGS_PROVIDER)=' deploy/.env
```

If your machine is big and you would rather see the real thing - OpenSearch, a real embedding model,
the recogniser that actually needs them - leave the file alone, add `--profile search --profile ai`
to the command below, and expect a model download before the stack reports healthy.

## 2-7. Start it, and read while it builds

```bash
docker compose -f deploy/docker-compose.yml \
    --profile core --profile apps --profile obs up -d --build --wait
```

`--build` compiles the eight application images from source; `--wait` returns only when every
container with a healthcheck is healthy, and returns non-zero with the reason if one is not. On a
first run this is the longest step, and it is unattended on purpose.

While it builds, three things are worth the five minutes:

1. **[`docs/ARCHITECTURE.md`](ARCHITECTURE.md) section "the checkout"** - the path a click takes:
   gateway, BFF, the Cart module's outbox, the `CheckoutRequested` event, the Ordering saga reserving
   stock and authorising payment, the confirmation fanning back out.
2. **`deploy/docker-compose.yml`** - what is actually starting: five profiles, and the healthcheck and
   `mem_limit` of every service. The profiles are the whole reason this fits on a laptop.
3. **[`docs/CONTRACTS.md`](CONTRACTS.md)** - the message names and payloads you are about to see in the
   trace: `CheckoutRequested`, `StockReserved`, `PaymentAuthorised`, `OrderConfirmed`.

A measured anchor, so the wait has a scale: on a 4-vCPU GitHub runner with no Docker layer cache, this
same build plus *every* check of the final gate took **10 minutes 24 seconds**
([run 47069294669](https://github.com/thangma/microshop/actions/runs/47069294669)). On kind, building
the same eight images, creating a cluster, applying and running the smoke test took **7 minutes 24
seconds** ([run 47071968857](https://github.com/thangma/microshop/actions/runs/47071968857)). Your
laptop is neither of those machines; a second run is much faster because the layer cache is warm.

When it returns:

```bash
docker compose -f deploy/docker-compose.yml --profile core --profile apps --profile obs ps
```

Every service should be `Up (healthy)` or `Up (running)` - `tempo` and `loki` report `Up` only, their
images carry no shell to healthcheck with, and `docs/INFRA.md` section 4 says so.

## 8. Buy a coffee in a browser

Open <http://localhost:3000>.

1. The home page lists coffee under **Featured**, seeded on first boot by the Catalog module.
2. **Sign in** - the page leaves for Keycloak's own login form, at <http://localhost:8180>. That
   redirect is the point: the storefront never sees the password.
3. Sign in as **`alice` / `alice`** and you land back on the shop, signed in.
4. Click a product, **Add to cart**, then the **Cart** link.
5. In the box labelled **Discount code** type **`WELCOME10`** and press **Apply code** - the total
   drops by 10%. Two codes are seeded: `WELCOME10` (10% off anything) and `SAVE50K` (50,000 VND off a
   subtotal of 300,000 or more), so add a bag of beans if you want to see the second one accepted.
6. **Check out.** Your browser lands on `/orders/<uuid>`, and the page polls until the saga settles it.
   Within a second or two the status becomes **Confirmed**; **All orders** lists it.

What happened behind that click, in the order the trace will show it:

- the storefront called the BFF through the gateway with alice's token; the gateway checked the role;
- the Cart module wrote the order request and its `CheckoutRequested` event **in one transaction**
  (the outbox), and returned immediately - the browser never waits for a saga;
- Wolverine delivered the event to the Ordering module, whose saga asked Catalog to reserve stock and
  the Payment service to authorise the charge;
- the confirmation went back out to Catalog (stock), Cart (empty the cart) and Recommendation (new
  signal), each of them idempotent, so a redelivery is harmless.

A **Cancelled** order is not a broken demo: it means the payment mock was left in `fail` mode by an
earlier run. `./scripts/smoke.sh` always restores it, and `curl -s localhost:5103/api/v1/payment/mock/behavior`
shows the current mode.

## 9. The trace of your own click

Grafana is at <http://localhost:3001>, **`admin` / `shop-dev-grafana`** (the dev values from
`deploy/.env.example`).

- **Explore → `Tempo` → Search**, service `shop-gateway`, last 15 minutes → the newest trace is your
  checkout. Open it: spans from `shop-gateway`, `shop-bff-web`, `shop-core`, `shop-payment`, plus the
  Catalog, Cart, Ordering, Search and Recommendation activities underneath them.
- Click a span and use **Logs for this span**: the Loki datasource is linked by `trace_id`, so the log
  lines of that one request appear without a query.
- **Dashboards → Shop - request rate, errors and duration** shows the same click as a rate and a
  duration; **Shop - outbox, queues and dead letters** shows the outbox backlog drain after it.

From a terminal, the same question asked as an assertion:

```bash
python3 scripts/tempo-trace-report.py http://localhost:3200
```

It prints the services in each recent trace and `match=True` when a single trace carries gateway, BFF,
Core and Payment - which is what `B9` of the gate checks.

## 10. The same checkout without a browser, then clean up

```bash
./scripts/smoke.sh
```

Twenty-one `PASS` lines, each one a claim about the running stack. The interesting ones:

```text
PASS  1. tokens for alice and admin
PASS  4. admin created product smoke-... (...) through the gateway
PASS  5. S8: 'smoke-...' is in search (1 item(s)) within 10 s
PASS 12. alice checked out (..., Idempotency-Key ...)
PASS 13. the order reached Confirmed
PASS 16. the payment mock is in fail mode
PASS 18. the order reached Cancelled with PaymentFailed
PASS 21. the payment mock is back in success mode
```

The second half runs the *failing* path on purpose: the payment mock is switched to `fail`, a checkout
ends `Cancelled`, the stock it reserved is returned, and the cart is reopened with the item in it. That
is the saga proving it compensates.

`./scripts/stack-state.sh` prints what a stuck checkout leaves behind - queue depths and the rows the
saga, the reservation, the cart and the outbox are supposed to write.

Tear it down, volumes included (the next run starts from an empty database and re-seeds):

```bash
docker compose -f deploy/docker-compose.yml \
    --profile core --profile apps --profile obs down -v
```

## If it does not work

| What you see | What it is | Fix |
|---|---|---|
| `up --wait` returns non-zero naming a container | that container's healthcheck failed | `docker compose ... logs --tail=50 <service>`; `docs/RUNBOOK.md` section 3 |
| The shop loads but panels say `503 downstream-unavailable` | Core is still warming up (EF model, first Redis connection) and the BFF's 5 s timeout expired | wait ten seconds and reload; `docs/QUESTIONS.md` Q26 |
| Order stays **Pending**, never settles | a message nobody consumes - the outbox or a queue | `./scripts/stack-state.sh` says which queue has no consumer; `docs/RUNBOOK.md` section 4 |
| Port already in use (`bind: address already in use`) | something else owns 3000, 8080, 8180, 5432, 6379 or 5672 | stop it; for the gateway add `GATEWAY_PORT=8081` to `deploy/.env` and `scripts/smoke.sh` follows it |
| `no space left on device` | Docker's disk image is full | `docker system prune -a --volumes` and give Docker more disk |
| OpenSearch dies seconds after start | `vm.max_map_count` too low - **full mode only** | `sudo sysctl -w vm.max_map_count=262144` |
| Grafana is empty | the trace takes a moment to flush, or you are on the wrong time range | wait ~10 s, widen to "last 15 minutes"; `docs/RUNBOOK.md` section 5 |

## What this demo does not have

It is a learning demo, and the honest list of what is missing matters more than the list of what
works: **no real payment** (a mock with a switchable `fail` mode), no e-mail, no shipping, no admin
back office beyond the API, one machine rather than a cluster, and development credentials that are
published in `deploy/.env.example` on purpose. Data lives in Docker volumes - `down -v` is the reset.

## Where to go next

- **Prove it to yourself the way CI does**: `./scripts/verify.sh --phase 9` runs both gates - the
  build, formatter, tests and architecture rules, then the runtime checks, the smoke test, the
  observability pipeline and a Playwright browser test. `docs/TESTING.md` explains every step.
- **Read the design**: [`docs/ARCHITECTURE.md`](ARCHITECTURE.md) then
  [`docs/CONTRACTS.md`](CONTRACTS.md); decisions and their trade-offs are in
  [`docs/QUESTIONS.md`](QUESTIONS.md) and [`docs/DECISIONS.md`](DECISIONS.md).
- **Run it on Kubernetes**: `docs/KUBERNETES.md` - the same stack, the same images, four commands on
  kind.
- **Break it on purpose**: `docs/RUNBOOK.md` shows how to replay a dead-lettered message, and the
  failure modes this stack is known to produce.
