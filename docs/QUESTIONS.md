# Questions and decisions

`decision | alternatives | reason`, per the rule in `AGENTS.md`. Newest last.

## Q1 - CI on GitHub Actions, in a "local only" repository

**Decision.** `.github/workflows/ci.yml` runs Gate A items 1, 2 and 7 (restore, `dotnet build -warnaserror`, `dotnet format --verify-no-changes`, `scripts/check-agent-docs.sh`) on `ubuntu-latest`, on every push to `main` and every pull request.

**Alternatives.** Local-only verification; a self-hosted runner; no CI at all.

**Reason.** "Local only" in `AGENTS.md` means the *product* must run without a cloud account, API key or paid license - no Azure/AWS/GCP SDK, no hosted SaaS at runtime. CI is not part of the product: it downloads the SDK pinned by `global.json` and runs the same commands a developer runs, adding no runtime dependency and no secret. It also gives agents working in restricted sandboxes (no .NET SDK, no NuGet reachability) a way to produce real verification output instead of claiming a build passed. `./scripts/verify.sh` stays authoritative: CI mirrors part of it, it does not replace it. If CI minutes are a problem, the workflow can be disabled without changing anything else in the repo.

## Q2 - P0.1 verified in CI, not locally

**Decision.** P0.1 is ticked on the strength of CI run 46572067823 (build, format and agent-doc checks green on a clean runner) because the authoring environment had no .NET SDK and no reachable SDK/NuGet download host.

**Alternatives.** Leave the task unticked until someone builds locally; commit the skeleton without any verification.

**Reason.** The verify command itself ran, unchanged, on a clean machine with the pinned SDK - that is stronger evidence than an unverifiable local claim, and the alternative (ticking without any run) would have violated "never weaken verification to get green". The gap is documented in `docs/PROGRESS.md` so no one mistakes it for a local run.

## Q3 - Architecture tests read project files, not loaded assemblies

**Decision.** `tests/Shop.ArchitectureTests` parses every `*.csproj` under `src/` and `tests/` (project and package references) and `Directory.Packages.props`, then applies CONVENTIONS section 4 as pure functions over that model.

**Alternatives.** `NetArchTest.Rules` or reflection over loaded assemblies, with a project reference to every project.

**Reason.** A boundary violation in this solution is a `<ProjectReference>`; checking the declaration catches it at the exact place a developer would add it, and it cannot be hidden behind a type that is only reachable through a package. It also keeps the test project out of the graph it polices - a project that references every module to inspect them would itself be the worst offender for rule 6 - and it keeps the architecture test build fast. `NetArchTest.Rules` stays on the allowed list for the type-level rules that will matter once modules have types (for example "no entity type escapes its module").

## Q4 - Secret scanning ignores the dev env template

**Decision.** `.gitguardian.yaml` excludes `deploy/.env.example` and `deploy/docker-compose.yml` from secret scanning. Every other path stays scanned.

**Alternatives.** Remove the dev values and make the template placeholders; disable the GitGuardian check; rename the variables.

**Reason.** The repo's rule is that dev defaults live only in `deploy/.env.example`, which by definition means that file contains values that look like passwords (`POSTGRES_PASSWORD=...`, `Rabbit__Password=...`) and that must be usable after `cp .env.example .env`. Placeholder values would break the quick start, and the compose file trips the same detector because it interpolates `${POSTGRES_PASSWORD:?...}`. The exception is scoped to those two files and documented next to the rule it protects; a real credential committed anywhere else is still caught.

## Q5 - How the Core host composes modules and runs its commands

**Decision.** `ShopModuleRegistry` in `src/Shop.Core/Hosting` lists the modules explicitly; `migrate` and `seed` build the same application the web server builds, start it on `http://127.0.0.1:0`, run every `IModuleMigrations` / `IModuleSeeder` registration, stop it and exit; a command failure is an unhandled exception, so a partly applied migration can never be reported as success.

**Alternatives.** An assembly scan for `IShopModule`; a separate lightweight `HostApplicationBuilder` just for the commands; connecting to PostgreSQL directly in `migrate` instead of starting Wolverine; preferring a fixed port for commands.

**Reason.** An explicit list makes the process composition one readable file and keeps a half-finished module out of the host by omission rather than by convention. Reusing the real host means options validation, Hospital-style health wiring and Wolverine's own outbox schema are created by exactly the code path that runs in production - a command that only opens a `NpgsqlConnection` would prove much less. The ephemeral port is what makes that safe while the dev server is running.

**Consequence for Gate B.** Application containers only exist from Phase 5 (the `apps` compose profile), so `B2` (`/health/ready` on every app) is skipped with a reason before that and the Core host itself is covered by `B6`, which runs `migrate` twice against the dev stack and then starts the host and probes both health endpoints.

## Q6 - Catalog persistence details P2.2 had to decide

**Decision.** The product representation is `{ id, sku, name, description, category, price, currency, version, onHand, createdAt, updatedAt }`; `PUT /products/{id}` cannot change the SKU (a duplicate SKU is `409 duplicate-sku`, an unknown id `404 product-not-found`, a bad body `400 invalid-request` with an `errors` object, paging mistakes `400 invalid-paging`); `PUT /products/{id}/stock` answers `204`. Stock lives in `catalog.stock(product_id, on_hand)` as `docs/ARCHITECTURE.md` section 4 says, next to `catalog.products`. Timestamps are `timestamptz` (`created_at`, `updated_at`), money is `numeric(18,2)` with `currency` defaulting to `VND`, ids are `Guid.CreateVersion7()`.

**Alternatives.** Returning the raw entity (leaks the schema), a separate `ProductStock` endpoint, `200` with the product for the stock update, storing stock as a column on `products`.

**Reason.** `docs/CONTRACTS.md` section 2 names the routes and the admin/public split but not the product body, so the shape above is the smallest set that the Cart and Search contracts later need (`productId`, `sku`, `name`, `price`, `currency`, plus `onHand` for the stock endpoint). Keeping the SKU immutable makes the unique index a real invariant instead of a race, and the separate `stock` table is where Phase 3's reservations will point.

**Known follow-up.** The initial migration is written by hand because the authoring sandbox has no SDK (`docs/QUESTIONS.md` Q2), and it ships without a model snapshot: the integration tests apply it to a real PostgreSQL container, which proves the schema, but the next developer to run `dotnet ef migrations add` should first run `dotnet ef migrations add InitialCatalog --project src/Shop.Modules.Catalog --output-dir Migrations` on a clean database to generate the snapshot, then delete the duplicate migration.

**Gate B consequence.** `B6` now also asserts that `catalog.products`, `catalog.stock` and the EF history table exist after `migrate`, and the module roles gained `CREATE` on the `shop` database (see `docs/INFRA.md` section 4) because PostgreSQL checks that privilege before it checks whether the schema already exists.

## Q7 - How Catalog publishes product events (P2.3)

**Decision.** `ProductUpserted` and `ProductDeleted` live in `src/Shop.Messages/Catalog/ProductEvents.cs` and are published by `[Transactional]` handlers, not by the endpoints. `CatalogDbContext` is registered with `AddDbContextWithWolverineIntegration` (outbox schema `wolverine_core`), `AddShopMessaging` turns on `UseEntityFrameworkCoreTransactions()`, `IShopModule.ConfigureMessaging` is the new hook where a module adds its handler assembly and maps its messages to the `shop.events` exchange, and the endpoints validate a request, call `IMessageBus.InvokeAsync` and then update the cache. `ProductDeleted` carries the last version plus one, and a stock change publishes nothing because stock is not part of either event.

**Alternatives.** Publishing from the endpoint and saving the DbContext separately (a dual write, exactly what the outbox exists to prevent); `IDbContextOutbox<T>` resolved into the endpoint; an `IHostedService` polling an events table we maintain ourselves; making the write endpoints publish by returning cascading messages from minimal-API handlers.

**Reason.** The handler is the only place where the Wolverine middleware can wrap the state change and the publish in one transaction, and keeping validation in the endpoint means a rejected request never reaches the bus. One shared exchange keeps consumers free of publisher knowledge, and naming the exchange in `MessagingOptions` means the host and the tests agree on it. Version-plus-one on deletion gives consumers a monotonic number per product without keeping a row alive just to remember it.

**Consequence for tests.** The integration tests bind their own durable queue to `shop.events` through the RabbitMQ management API, because RabbitMQ 4 refuses transient non-exclusive queues unless the feature is explicitly permitted, and because the management API is the same surface Gate B uses. Each test drains what it does not care about: a queue carries message bodies only, so an old `ProductUpserted` deserializes happily into `ProductDeleted`. Wolverine's conventional discovery also only picks up types whose name ends in `Handler`, which is why the class is `CatalogWriteHandler` and not `CatalogWriteHandlers`.

## Q8 - How `seed` stays repeatable (P2.4)

**Decision.** `CatalogSeeder` (an `IModuleSeeder`, registered by the Catalog module and run by `dotnet run --project src/Shop.Core -- seed`) holds the 20 products of `docs/CONTRACTS.md` section 3 with stable SKUs and creates them through `CreateProductCommand` on the bus - the same path the API uses. A SKU that already exists is left untouched, so the first run creates 20 products and publishes 20 `ProductUpserted`, and the second run creates and publishes nothing.

**Alternatives.** Inserting rows with the `DbContext` directly (no events, and a second write path to keep correct); a real upsert that overwrites existing rows and republishes every event; `COPY`/SQL seed files executed by `migrate` (data in a schema migration, and no events).

**Reason.** Going through the command means the seeder cannot drift from the API: validation, duplicate handling, `Version` and the outbox publish are the production code. Not overwriting an existing SKU is what makes the command safe to run against an environment where someone has edited prices, and it keeps the verification statement - 20 distinct upserts on the first run - literally true. The seed data is code (`CatalogSeedData`) rather than a SQL file so the tests can assert against exactly what the command writes.

**Gate B consequence.** `B6` now also runs `seed` twice against the dev stack and asserts that the first run reports 20 created, the second reports 0 created, and `catalog.products` holds 20 rows with 20 distinct SKUs. The workflow also republishes each `ok` line of a scripted Gate B step as a notice, so a green run shows what it checked.

## Q9 - Cart shape, pricing and the checkout freeze (P3.1)

**Decision.** One cart row per customer (`ux_carts_customer_id`), created on the first `GET /api/v1/cart`; `cart_items` holds a price *snapshot* (`unit_price`, `sku`, `name`, `currency`) taken from `ICatalogQueries` and refreshed whenever the customer touches the line. The cart response is `{ cartId, status, items[{productId, sku, name, unitPrice, quantity, lineTotal, currency}], subtotal, discountCode, discountAmount, total, currency, itemCount }`. `WELCOME10` is 10 percent rounded half away from zero to two decimals, `SAVE50K` is 50,000 VND off and only applies from a 300,000 VND subtotal; neither can take a cart below zero, and a code whose threshold is no longer met contributes 0 while staying applied. `PUT`/`DELETE`/`POST discount` answer `409 cart-checking-out` while the cart is `CheckingOut`, an unknown product is `404 product-not-found`, an unknown code `422 invalid-discount`, and a body outside 0..99 is `400 invalid-request` with field errors.

**Alternatives.** A cart per session (a logged-out session has no `sub`), no price snapshot (read Catalog on every response, losing the "price when added" a cart is supposed to show), clearing the discount code when the subtotal drops below its threshold (surprising after removing one line), recomputing money in the client.

**Reason.** The contract fixes the routes and the `CheckingOut` behaviour but not the body or the arithmetic, so the shape above is the smallest one Cart, the BFFs and Ordering all need. Snapshotting the price and re-pricing at checkout (P3.2) is the split `docs/ARCHITECTURE.md` section 4 describes: the cart shows what the customer saw, the order carries what Catalog says now. Keeping the code applied with a zero amount means removing a line and adding it back restores the discount instead of silently dropping the customer's choice.

**Consequence for EF.** `SaveAndLoadAsync` clears the change tracker and re-reads the cart before building the response: EF's navigation fixup already maintains `cart.Items`, and writing to that list by hand counted a line twice (356,000 instead of 178,000 in the first CI run).

**Gate B consequence.** `B6` now also asserts the four `cart.*` tables exist after `migrate` and that `seed` left exactly two discount codes.

## Q10 - What checkout guarantees (P3.2)

**Decision.** `POST /api/v1/cart/checkout` requires `Idempotency-Key` (`400 invalid-request` without it), runs one `[Transactional]` handler and answers `202` with `{ orderId }`. Inside that transaction: re-price every line from `ICatalogQueries` (the line snapshots are what the customer saw, the message carries today's prices), read the discount rule again against the re-priced subtotal, set the cart to `CheckingOut`, insert the idempotency key (`cart.idempotency_keys`, unique key per customer -> `order_id`) and publish `CheckoutRequested`. A repeated key answers `202` with the stored `orderId` and publishes nothing, even after the cart is frozen. A missing cart and an empty cart are both `422 empty-cart`; a line whose product disappeared is `422 invalid-cart` with the product id. The cart DbContext now uses `AddDbContextWithWolverineIntegration` with the `wolverine_core` outbox schema, exactly like Catalog.

**Alternatives.** Generating the `OrderId` in Ordering (then a retried checkout cannot answer with a stable id), treating a repeat key as `409` (the contract says the same key returns the same `orderId`), publishing before the transaction commits, keeping the snapshot price as the order price (it would let a stale price become an order).

**Reason.** The idempotency key is the only thing standing between a client retry and a second order, so it has to be written in the same transaction as the freeze and the publish - that is the whole point of the outbox. Generating the id in Cart means the saga's correlation id exists before any consumer runs, so a retry after a broker hiccup still correlates to one order.

**Known deviation (closed by Q12).** `docs/CONTRACTS.md` section 1 describes `shop.events` as a *topic* exchange with routing keys `<owner>.<event-kebab>` and one queue per consumer. Today it is declared as a fanout exchange with no routing keys: there is one publisher and no consumer yet, so a binding without a key is enough, and the tests bind that way. The swap to topic (plus routing keys and per-consumer bindings) belongs to the phase that introduces the first real consumer queue (Ordering in P4, Search/Recommendation in P5/P6); messages do not change, only the bindings do.

## Q11 - Why the cart's order-outcome handlers need no bookkeeping (P3.3)

**Decision.** `OrderOutcomeHandler` reacts to `OrderConfirmed` by removing the lines, clearing the discount code and setting the cart back to `Open`, and to `OrderCancelled` by setting it to `Open`. Both handlers early-return when there is nothing to do: no cart for that customer, or a cart already in the state the message asks for. Neither stores a "last processed message" marker, and the idempotency key from checkout is never deleted.

**Alternatives.** An inbox table keyed by `(message id, handler)`; deleting the idempotency key when the order finishes; wiping the cart on `OrderCancelled` too (simpler, but the customer loses what they were buying).

**Reason.** Both handlers write an absolute state, not a delta, so replaying them is harmless by construction - the second delivery finds the target state and returns. That is stronger than a marker table, because it also survives a message that is replayed days later against a cart that has moved on. Keeping the idempotency key is what makes a late client retry still answer with the original order id (S5) even after the cart was cleared; deleting it would turn a retry into a second order.

**Consequence for tests.** The two integration tests invoke each handler twice through the real bus (`IMessageBus.InvokeAsync`) and assert the cart is unchanged after the replay, including a replayed `OrderConfirmed` followed by a checkout retry with the same key still answering the original `orderId`.

## Q12 - The exchange is a topic exchange now, and stock is reserved under a row lock (P4.2)

**Decision.** `shop.events` is declared as a topic exchange by `MessagingConventions.PublishToShopEvents` and by the first consumer queue. Routing keys are derived from the message namespace (`<owner>.<message-kebab>`), and every module owns one queue bound to exactly the keys it handles: Catalog listens on `catalog` for `catalog.reserve-stock`, `catalog.release-stock` and `ordering.order-confirmed`. `ReserveStock` locks the order's stock rows (`select ... for update`), reads the units still `Reserved`, and reserves all lines or none. `catalog.reservations` keeps its rows after the hold ends, with `state` moving `Reserved` -> `Committed` or `Released`. `OrderConfirmed` evicts the cached product because `ProductDto.onHand` changes.

**Alternatives.** Keeping the fanout exchange from Q10 and letting every queue receive every message (a consumer then has to cope with message types it has no handler for, and its dead-letter queue fills up); trusting the availability check without a lock (two simultaneous orders can both pass and oversell the last unit); deleting reservation rows on commit/release (drops the audit trail and makes the row count the only evidence that something was reserved); giving `StockReservationFailed` no product list (the order could not explain why it failed).

**Reason.** The fanout deviation was only defensible while nothing consumed; the moment Ordering and Catalog consume, the routing key is what keeps a queue from receiving messages its module cannot deserialize. The lock is the smallest thing that makes the check safe: the reservation table cannot express "on_hand - reserved" as a constraint, so the read has to happen under a lock that orders the concurrent reservations. Keeping the rows lets a reviewer see that a cancelled order released exactly what it held, and it makes the replay rule trivial - `Reserved` is the only state a handler still acts on.

## Q13 - The payment service migrates on start-up, and its behavior lives in memory (P4.3)

**Decision.** `Shop.Services.Payment` applies `PaymentDbContext`'s migration in `Program.cs` (`PaymentService.MigrateAsync`) before it starts serving, instead of exposing a `migrate` command like `Shop.Core`. The mock behavior (`mode`, `failRate`, `delayMs`) is a singleton in memory, changed through `PUT /api/v1/payment/mock/behavior`; the payments themselves are rows in `payment.payments`, written in the same transaction as the outgoing event. `AuthorizePayment` waits `delayMs` inside the handler, and `timeout` mode writes nothing and publishes nothing.

**Alternatives.** A `migrate` verb like Core (consistent, but Core needs one because several modules share a process and the gate drives the verb; a single-schema service that starts with `up --wait` cannot depend on an operator running a command first); storing the behavior in the database (survives restarts, but then a `fail` mode left behind by a demo breaks the next test run and the next demo); answering `PaymentFailed` in `timeout` mode (the saga's timeout would never fire, and S3 is precisely about that timeout); sleeping outside the handler (the delay would not be part of the transaction and the message would be acked before the answer).

**Reason.** A mock gateway exists to be steered from outside, and start-up migration keeps `docker compose up --wait` honest: the container is healthy only when its schema is ready. The behavior being in memory is the same reasoning seen from the other side - it is test state, not business data, so it must not outlive the process. The delay sits inside the handler on purpose: with the outbox, "answer after 800 ms" and "the row and the event commit together" have to be one step, otherwise a crash between them would leave a payment nobody was told about.


## Q14 - A late authorization is voided, and the finished saga outlives the decision (P4.4)

**Decision.** The saga writes the final status of the order (`Confirmed`, `Cancelled`) and then keeps its own row for `Ordering:TombstoneSeconds` (60 s by default) instead of calling `MarkCompleted()` right away. The order deadline on the order row is re-armed for that window, so `OrderDeadlineSweeper` publishes `OrderSagaTimeout` when it closes and the handler deletes the saga. While the window is open, a `PaymentAuthorized` for an order in `Releasing` or `Cancelled` is answered with `VoidPayment`, so a charge that was in flight when the order ended is undone instead of confirming an order that no longer exists. `Handle(OrderConfirmed)` on a saga the window already closed is `NotFound` and does nothing.

**Alternatives.** `MarkCompleted()` as soon as the outcome is written (the row is gone before the late message arrives, and `NotFound` cannot tell a cancelled order from a confirmed one - voiding there would refund a customer whose order was confirmed); leaving the row forever and letting a late payment void itself (it never stops growing); having Cart or Payment decide whether an order is late (they cannot see `ordering.orders`, and a second writer of the order's fate is exactly what Q15 rules out).

**Reason.** The late authorization is the one case where the *absence* of state is the wrong answer: "confirm" and "void" are both plausible outcomes of the same message, so the saga has to still know which order it was. A bounded tombstone buys that knowledge for a window that is far longer than a payment round trip and still bounded, and re-using the order timer to delete it means one mechanism instead of two. The window is configuration, not a constant, so S3 can work in seconds.

## Q15 - The saga is the only writer of `ordering.orders` (P4.4)

**Decision.** `IOrderStore` (`CreateAsync`, `ArmOrderAsync`, `ArmPaymentAsync`, `SetStatusAsync`, `DueAsync`, `ClearAsync`) is the only code that touches `ordering.orders` and `ordering.order_lines`, and it is called from inside the saga's handlers only. `Start` creates the row, `SetStatusAsync` writes an absolute status (`Pending` -> `Confirmed`/`Cancelled`) with the cancel reason, and no endpoint, projection or other handler writes it. `OrderHandler` and `OrderStatusHandler` from P4.3 are deleted.

**Alternatives.** The saga deciding and a separate `OrderConfirmed`/`OrderCancelled` consumer writing the row (two handlers of the same message racing for the same transaction: the first CI run of P4.4 dead-lettered `OrderConfirmed` in Cart with `expected to affect 1 row(s), but actually affected 0 row(s)`); writing the status from the HTTP layer of another module (a module reading and writing another module's schema, which the architecture tests reject); keeping the status only in the saga state and deriving it on demand (the order JSON is a read model with its own table and index, and the saga row is deleted after the tombstone window, so the order status would disappear with it).

**Reason.** A message that arrives twice is normal here, so the writer of a row must be a single place with absolute writes - the same rule Q11 applies to the cart, moved one step up: the saga already holds every fact the status depends on (which decision, why, when), and writing it there makes "the order says what the saga decided" a property of one transaction. The read side stays a plain query (`GET /api/v1/orders`, `GET /api/v1/orders/{id}`), so nothing has to know that a saga exists.

## Q16 - The two timeouts are deadlines on the order row plus a sweep, not scheduled messages (P4.4)

**Decision.** `ordering.orders` carries `order_deadline` and `payment_deadline`. `Start` writes the first (`Ordering:SagaTimeoutSeconds`, 300 s), `StockReserved` writes the second (`Ordering:PaymentTimeoutSeconds`, 120 s), and a finished order re-arms the first for the tombstone window of Q14. `OrderDeadlineSweeper`, a `BackgroundService` inside the Ordering module, asks `IOrderStore.DueAsync` every 250 ms, clears the deadline it is about to fire and publishes `OrderPaymentTimeout`/`OrderSagaTimeout` to the local queue `ordering-timers`. The two messages are plain records that carry no delay; nothing in the workflow depends on a scheduler.

**Alternatives.** Wolverine's own saga timeouts - either a `TimeoutMessage`-derived record returned from `Start`/`Handle` or `IMessageContext.ScheduleAsync` from a small `IOrderTimers` port. Both were implemented and both failed identically: the order stayed `Pending` past its deadline, `wolverine_incoming_envelopes` never contained a timeout message, no row had an `execution_time` and `wolverine_outgoing_envelopes` stayed empty, so the message was scheduled nowhere and dropped silently. Publishing the same message by hand worked on the first try (`Cancelled` + `Released` reservation), which is what narrowed the problem from "the handler is wrong" to "the delayed send never happens". A separate scheduler service would add a process to the compose file for two timers.

**Reason.** The deadline is state the order has anyway, and the row is already the authority for the status (Q15): a timer that lives in the row survives a restart, is visible in a `select`, and cannot be lost by an outbox that never wrote it. The sweep is the smallest thing that turns a deadline into a message, and a failing sweep logs and keeps ticking instead of stopping the host. `DueAsync` and `ClearAsync` run in the sweep's own scope, and clearing before publishing means a publish that throws cannot put the order in a loop that fires every 250 ms.

**Known cost.** A sweep costs one indexed query per 250 ms per host (`ix_orders_order_deadline`, `ix_orders_payment_deadline`), and two hosts would both fire - accepted for `DurabilityMode.Solo`, and the first timer to arrive wins because the handler is idempotent and the second publish finds the deadline already cleared.

## Q17 - S7 takes the broker away from the application, not away from the machine (P4.5)

**Decision.** S7 (`OrderFlowTests.S7_…`) empties the vhost permissions of the application's broker user through the management API (`PUT /api/permissions/%2F/shop-app`), checks out while every publish is refused, restores the permissions in a `finally`, and asserts the order still reaches `Confirmed` with the stock spent once and the cart emptied. `docs/TESTING.md` says "RabbitMQ stopped during checkout, started again".

**Alternatives.** Stopping and restarting the `RabbitMqContainer` - implemented first, and it does not work in this suite: after `docker start` RabbitMQ did not answer the management API again inside a minute (S7 failed with "the broker did not answer again within 60 s of a restart"), and because the fixture is shared, the four scenarios that ran after it failed with `404` and `Connection refused` on a host whose connection was gone. Retrying the restart for minutes would make the suite slow and still leave "the broker is down" and "the outbox never drained" indistinguishable. Stopping the broker in Gate B instead (compose) was the other candidate, but the scenario is about the *outbox of the application*, not about the stack coming back.

**Reason.** Both failures are the same thing to the client: the channel refuses the publish, the message stays in `wolverine_outgoing_envelopes`, and nothing is lost. Revoking permissions is deterministic, leaves the broker healthy for the rest of the suite, and it is reversible in the same request. The real restart path is covered where it belongs - Gate B `B1`/`B7` bring the compose stack up from nothing, and P9.3's clean-room run brings the whole stack up and down again.

**Known gap.** A broker that disappears for minutes, with the container restarted underneath the host, is verified manually (compose `restart` of the `rabbitmq` service) rather than in this test; if it becomes flaky in CI, the honest fix is a dedicated fixture that owns its own broker, not a longer wait.

## Q18 - A test project may host an edge project, and the BFFs carry their own resilience (P5.1)

**Decision.** Rule 7 of CONVENTIONS ("nothing references `Shop.Gateway` or `Shop.Bff.*`") now applies to the shipping graph only: no project under `src/` may reference an edge project, and a project under `tests/` may, because hosting an edge project in-process is how its endpoints are tested. `tests/Shop.Bff.Tests` references both BFFs and runs each one through `WebApplicationFactory` with `TestAuthenticationHandler` and an in-memory `StubDownstream`, which is what makes the degradation case testable at all. The BFFs get their HTTP behaviour from `Shop.BuildingBlocks.Http` - typed clients per downstream, a `DownstreamForwarding` pass-through that keeps status and body, `TokenForwardingHandler`, and a `ResilienceHandler` (timeout, bounded retry, circuit breaker) written in this repo rather than pulled from a resilience package.

**Alternatives.** Keeping rule 7 absolute and testing the BFFs only in `Shop.E2E` against the real stack: the degradation case ("Recommendation is down") cannot be produced there without stopping a container mid-request, and an E2E test could not tell a degraded answer from a slow one. One test project per BFF: `WebApplicationFactory<T>` needs the entry-point `Program` type, and two top-level-statement hosts in one assembly collide in the global namespace - solved here with the `WebBffApplication`/`MobileBffApplication` marker classes so one project can host both. `Microsoft.Extensions.Http.Resilience` (Polly): the obvious library, and the reason it is not used is practical rather than aesthetic - this task ran in a sandbox with no nuget.org access, CONVENTIONS pins exact versions, and guessing a version that may not exist would fail the build for a reason unrelated to the design. Hand-rolling also puts the retry rule where a reader can see it: a `POST` is retried only when it carries `Idempotency-Key`, which is exactly the checkout contract.

**Reason.** The rule exists so the dependency graph of the deployed system has edges only below the BFFs; a test project is not deployed, and the alternative is testing the edge from the outside only. The resilience policy is the *feature* of a BFF (its failure mode is a slow or dead downstream), so it is written explicitly with numbers that a unit test can set per case (`DownstreamResilienceTests`: retry, retry limit, no retry without the key, timeout, open circuit) instead of a policy DSL that has to be trusted.

**Consequence for CONTRACTS.** The Recommendation response shape and the aggregating BFF payloads are written down in CONTRACTS section 2, because a BFF parses them as JSON: it references no module or service assembly, so a renamed field has to be a CONTRACTS change.

## Q19 - The gateway is configured from the `Downstreams` section, and the cart guard sits in the gateway (P5.2)

**Decision.** `src/Shop.Gateway` gets its two destinations from the same `Downstreams` options the BFFs use (`Downstreams__BffWeb`, `Downstreams__BffMobile`), through `IOptions`, and builds the YARP `RouteConfig`/`ClusterConfig` pairs in `GatewayProxyConfig` instead of loading a YARP-shaped `appsettings.json` (`ReverseProxy:Routes/Clusters`). The rate limit reads `GatewayOptions` through `IOptions` inside the policy factory. The customer guard for `/cart` and `/orders` is a middleware in the gateway itself (`Gateway.RequiresCustomer`), running after authentication and authorization and before the proxy.

**Alternatives.** YARP's own configuration file: it duplicates every address the stack already declares in `docs/INFRA.md` section 3 and in compose, and a second place to rename a BFF is a second place to forget. Reading the options eagerly at registration time (the first version): it works in production and fails in every test, because `WebApplicationFactory` adds its configuration sources after `Program` has called `AddShopGateway` - the clusters came out with no address and YARP refused to start ("No address found for destination 'bff-web'"). Leaving the guard to the BFFs: a request to a customer route would then be forwarded first and refused second, which spends a proxy hop, a rate-limit permit and a downstream circuit on a request that cannot succeed; the BFF still checks the policy, so the gateway is an early refusal rather than the only one.

**Reason.** One section of configuration describes the topology, and every host reads only the subset it needs (the validator skips blank addresses, and the gateway throws only when *its* two are missing). Options are resolved lazily, so a host - and the test fixture - may add configuration at any point before the first request. The guard is a `RequiresCustomer(path)` predicate rather than a route table, so the same rule holds for `/bff/web/cart`, `/bff/mobile/cart` and the order paths without listing them twice.

**Pin.** `Yarp.ReverseProxy` 2.3.0 (MIT, the version the upstream repository tags as newest; CONVENTIONS section 2 already names YARP as the gateway library).

## Q20 - The shared messaging schema is writable by every module role (phase-5 gate)

**Decision.** `deploy/postgres/init/01-init.sh` grants `SELECT, INSERT, UPDATE, DELETE` on every table of `wolverine_core` (and `USAGE, SELECT` on its sequences) to `catalog_app`, `cart_app` and `ordering_app`, and the same rights are attached to future tables through `ALTER DEFAULT PRIVILEGES` for all four roles that may create them. `scripts/check-db-boundaries.sh` asserts the privileges as part of Gate B step `B3`.

**Alternatives.** One messaging connection for the whole Core host (a single `core_app` role used by every module): it removes the grant question, and it breaks the rule this project spends a whole scenario (`S10`) proving - a module that can write another module's schema can also read it, and the boundary becomes a convention instead of a permission. A private `wolverine_<module>` schema per module: three outbox/inbox/saga schemas inside one PostgreSQL database, three sets of tables to migrate and a saga that would still live in one of them; the extra isolation buys nothing, because the shared schema holds no business data.

**Reason.** The saga, the outbox and the inbox live in `wolverine_core` and a handler writes them **with its own connection** (`[Transactional(typeof(CatalogDbContext))]`, `AddDbContextWithWolverineIntegration`). `USAGE` on the schema is not a right to touch a table somebody else created, and the tables are created by whoever runs first (`core_app`), long after the init script. The failure mode is invisible in the test suite: the integration tests connect to Testcontainers as a superuser, so only a container run shows it. It did - `catalog.reserve-stock` was dead-lettered and every checkout stayed `Pending` - which is why the check now lives in `B3`, next to the boundary assertions it must not weaken.

**Consequence for dev machines.** The grants are applied by the init script, i.e. on first boot of an empty volume. A stack whose volume predates this change keeps the old grants; `docker compose ... down -v` then `up --wait` recreates it (recorded in `docs/INFRA.md` section 8).

## Q21 - Ordering declares the routes of the commands it sends to another process (phase-5 gate)

**Decision.** `OrderingModule.ConfigureMessaging` calls `options.PublishToShopEvents<AuthorizePayment>()` and `options.PublishToShopEvents<VoidPayment>()`, so both commands are published to `shop.events` under `payment.authorize-payment` / `payment.void-payment` and land in the `payment` queue through the binding the Payment service declares.

**Alternatives.** `ToRabbitQueue("payment")` - publishing straight into the queue bypasses the topic exchange that `docs/CONTRACTS.md` section 1 documents for every message, and it would make the queue name a second source of truth. Declaring the route only in the Payment service (the previous state): routing rules are **per process**, and the Payment service declaring where its own commands go says nothing about the Core host that publishes them.

**Reason.** A message with no route is dropped with one log line, so nothing failed loudly: the saga reserved the stock, wrote `Pending`, and stopped. The test suite could not catch it either - `tests/Shop.Modules.Ordering.Tests` hosts the Core modules **and** Payment's handlers in one process, so Wolverine found a local handler for `AuthorizePayment` and never needed a route to the broker. The guard is therefore the smoke test (`B8`), which runs the real two-process topology through the gateway; a unit test cannot see a route that only matters across processes.

**Consequence for CONTRACTS.** No payload or endpoint changed: both commands are already listed with their routing keys. What is new is the rule that the *publisher* declares the route, which is now stated in `docs/CONVENTIONS.md` section 5.

## Q22 - Search talks to OpenSearch over HTTP, not through a client package (P6.1)

**Decision.** `OpenSearchProductIndex` uses an `HttpClient` and the four REST calls the service actually needs: create the index, index a document with `version_type=external_gte`, delete it the same way, and run one `_search`. The request bodies are JSON strings built with `System.Text.Json`.

**Alternatives.** `OpenSearch.Client` (the sanctioned client in CONVENTIONS section 2): it adds a dependency whose version has to match the cluster, and every call it makes here is a four-line JSON document. A typo in a field name would be caught by the compiler with a client and by a test with JSON - and there is a test that indexes, queries, renames and deletes against a real cluster.

**Reason.** The index is written by two callers (product upsert, product delete) and read by one query. Wrapping that in a typed client buys little and costs a version pin the repository cannot verify offline. `external_gte` is what implements the "ignore a stale version" rule of CONTRACTS section 1: the cluster refuses an older version, so a replayed or reordered event is a no-op - the same guarantee the SQL fallback gets from its `WHERE version < excluded.version`.

**Consequence.** The OpenSearch tests start a real `opensearchproject/opensearch` container, which needs `vm.max_map_count=262144`; both workflows set it before the tests run, and INFRA section 8 records the same line for a Linux host.

## Q23 - A host without a DbContext turns the EF transaction middleware off (P6.1)

**Decision.** `AddShopMessaging` takes `entityFrameworkTransactions` (default `true`); Search passes `false`. Every other host keeps the middleware.

**Reason.** The middleware exists so a handler's state change and its outgoing messages commit in one transaction. Search owns no relational state in the OpenSearch mode - it writes an index - so there is nothing to enlist, and a chain that asks for a transaction it cannot get is at best wasted work. The first version of the diagnosis blamed this middleware for the handler never running; that was wrong (see Q24), but the flag is still the honest description of the host.

**Consequence.** A service that later gains a DbContext must flip the flag, and the outbox/inbox tables it uses are Wolverine's own, which work either way.

## Q24 - What a Wolverine handler must look like here, learned the hard way (P6.1)

**Decision.** Handlers are `public static` classes whose **type name ends with `Handler`**, with `public static` methods named `Handle` whose first parameter is the message. Services a handler needs are singletons.

**Evidence.** The first version of `ProductIndexer` was a `sealed` instance class named `ProductIndexer` taking `IProductIndex`. Wolverine logged `Wolverine found no handlers`, the queue was bound and consumed every message, and each one was acked and dropped with `No known handler for Shop.Messages.Catalog.ProductUpserted` - four red CI runs and three dead ends before the evidence pointed at discovery rather than routing (bindings were correct, queue counters showed `publish=3/deliver_get=3/ack=3`). Renaming the type was what turned discovery on. The second failure was reported honestly by Wolverine: `Frame chain is being re-arranged, tried to set MessageFrame as the 'Next' property on GetServiceFromScopedContainerFrame`, which is what happens when the handler's dependency comes from the scoped container - the fix is the singleton registration of `IProductIndex`.

**Alternatives.** Keeping an instance handler and registering it explicitly: Wolverine cannot take a static class as a type argument (`IncludeType<T>()` does not compile for one), so the convention is the only lever. A scoped index built per message: it holds no per-message state, and an `HttpClient` plus a connection pool are both designed to be shared.

**Consequence for tests.** A missing handler is invisible at the queue: the listener still acks. Both the S8 tests and the smoke test therefore assert the *index*, never the queue depth, and the test fixture prints the host's own log lines, the queue counters and the inbox count in the assertion message.

## Q25 - Two embedding providers, and the two ways the real one fails (P6.2)

**Decision.** `IEmbeddingProvider` has two implementations. `Embeddings__Provider=fake` (the default in tests and on a machine without profile `ai`) hashes each lowercased word of the text with SHA-256, adds `+1` or `-1` - decided by another bit of the same digest - into that word's bucket, and normalises the result. `Embeddings__Provider=ollama` posts the text to `/api/embeddings` with `nomic-embed-text` and 768 dimensions.

**Alternatives.** Running the real model in tests: it needs profile `ai`, a model pull and minutes on a CPU, and it makes an expectation like "the keycaps product is the nearest neighbour" a statement about a model rather than about the query. A constant or random vector for the fake: with one vector for everything, every product is equally near every product, so a broken `ORDER BY`, a missing `WHERE product_id <> @product_id` or an inverted distance would all pass. A random vector is not reproducible across processes, which the two hosts of a test run must be.

**Reason.** The fake has to be *word-sensitive* for the tests to mean anything. The S8 test asks for the neighbours of a mechanical keyboard and expects the keycaps first and a garden watering can last - in the 64-dimension vector the tests use, those similarities are 0.615 and 0.049, both computed from the same hash function, so the assertion is arithmetic, not taste. The tie-break test gives two products the *same* text, which makes their vectors identical and leaves the popularity term as the only thing that can order them: that test fails if the fake is not deterministic.

**Two failure modes are guarded where they happen.** `/api/embeddings` loads the model into memory on the first call after a restart, so the named client's timeout is `Ollama__TimeoutSeconds` (120 s), not the 15 s the OpenSearch client uses. And the vector column is created with the configured width, so a model change without a matching `Embeddings__Dimensions` would otherwise fail inside PostgreSQL with a cast error that names neither number; `OllamaEmbeddingProvider` compares the length the model returned with the configured width and throws naming both.

**Consequence.** The width is baked into `reco.product_vectors` (`CREATE TABLE IF NOT EXISTS` will not alter it), so switching model or provider on a volume that already holds vectors needs `docker compose ... down -v`, exactly like the grant change of Q20. The manual note in PROGRESS records the real-model path, which no automated test covers.

## Q26 - The smoke test polls the cart instead of reading it once (P6.3)

**Decision.** After the order reaches `Confirmed`, and again after `Cancelled`, `scripts/smoke.sh` polls `GET /bff/web/cart` until it holds the expected number of items (`poll_cart`), instead of reading it once and asserting.

**Alternatives.** Reading the cart immediately: that is what the script did, and the first full phase-6 stack lost the race - the order carried `Confirmed` while the cart was still `CheckingOut` with its two items. Waiting on the broker instead (an inbox row, a queue depth) would test the transport, not what a customer sees.

**Reason.** `OrderConfirmed` and `OrderCancelled` reach Cart through the broker, and the order's own status is written by Ordering before that message is consumed anywhere. A confirmed order and a cleared cart are therefore *eventually* consistent, not atomically consistent, and the window is wider the busier the stack is - the phase-6 stack runs OpenSearch, Ollama holding a model and two more services on four cores, which is exactly when the assertion fired. Nothing in the design claims the two happen together, so the test must not require it.

**Consequence.** Every cross-service assertion in the smoke script now has a deadline and a reason: the order (as before), the search hit (10 s per S8), the neighbours (60 s, they need an embedding) and the cart (`POLL_SECONDS`, 90 s). The failure message keeps the last body it saw, so a timeout still says what the cart actually contained.

## Q27 - A confirmed order spends its reservation under a row lock (P6.3)

**Decision.** `Handle(OrderConfirmed, ...)` (and `Handle(ReleaseStock, ...)`, for symmetry) locks the order's `Reserved` rows with `SELECT ... FOR UPDATE` before deciding what to spend.

**Evidence.** The combined phase-A-then-B gate failed the smoke test with `the stock did not decrease by 2: onHand is 21, expected 23` while `orders: Confirmed=1` and no reservations were left. One order of two units had taken four off the shelf. The handler read the holds, saw `Reserved`, decremented `on_hand`, and set them `Committed` - and a second, overlapping delivery of the same `OrderConfirmed` read the same `Reserved` rows before the first transaction committed and did it all again. Wolverine is at-least-once: a slow ack under load (the phase-6 stack runs OpenSearch, Ollama and seven app containers on four cores) is enough to deliver the message twice, and two deliveries on two connections are two transactions.

**Alternatives.** Relying on "a replay does nothing", which is true for a replay that *follows* the first delivery and false for one that overlaps it - the comment in the handler described the sequential case only. A unique event id in an inbox would stop a redelivery of the same envelope; it would not stop two different envelopes for the same order (the saga can confirm once, but the guard should not depend on that). `UPDATE ... WHERE state = 'Reserved' RETURNING` would work too, but the handler needs the quantities per product before it can price the movement, so the lock is the smaller change.

**Consequence.** The behaviour the docs already promised is now what the code does, and a test proves it: `OrderConfirmed_TwoDeliveriesAtOnce_SpendTheUnitsOnce` runs the handler twice on two connections with their own transactions and asserts `on_hand` fell by two, not four. `ReserveStock` has the same shape and the same risk, but a duplicate reservation insert collides on the `(order_id, product_id)` primary key, so it dead-letters instead of overselling; it is left as it is.

## Q28 - The Wolverine meter is matched by wildcard, and logs go out over OTLP (P7.2)

**Decision.** `AddShopTelemetry` matches Wolverine with `AddMeter("Wolverine*")` and `AddSource("Wolverine")`, and the hosts export their logs through the same OTLP endpoint as their traces and metrics (`ILoggingBuilder.AddOpenTelemetry`), rather than through a second agent.

**Alternatives.** `AddMeter("Wolverine")` reads as the obvious name and matches nothing: Wolverine names its meter `Wolverine:{ServiceName}`, so the only exact value would be `Wolverine:shop-core`, and that list would have to be maintained per host. Exporting logs through Promtail or Filebeat would add a container and a mount per host and would still have to join on a trace id that OTLP already carries for free.

**Reason.** The trace of a checkout crosses process boundaries twice: over HTTP (gateway to BFF to core) and over the broker (core to payment, through an `Envelope`). ASP.NET and `HttpClient` instrumentation cover the first hop; the `Wolverine` activity source is what carries the context through the second, so without `AddSource("Wolverine")` the payment spans of a checkout belong to a trace of their own and the "one trace" the dashboards promise cannot exist. The same is true for the metrics: `wolverine-messages-sent`, `-succeeded`, `-execution-time` and `-dead-letter-queue` are the numbers behind the outbox and dead-letter panels of INFRA section 6.

**Consequence.** Loki's native OTLP ingestion files an OTLP record's trace context as the structured metadata `trace_id`, so nothing has to be appended to the message: the query is a metadata filter, `{service_name="shop-core"} | trace_id="<id>"`, which is what the Tempo datasource's trace-to-logs link and B9 both use. A first attempt had the collector's `transform` processor write `trace_id=<id>` into the body - the OTTL statement was rejected (`Concat` wants its delimiter, and the statement was otherwise unnecessary), and removing it also removed a processor from the hot path of every log line. B9 verifies the correlation with the trace id of a real checkout rather than checking that a field exists at all, and it also asserts that Prometheus holds at least one `wolverine_*` series and that one trace contains spans from gateway, bff-web, core and payment.

## Q29 - Three handler attempts, doubling, then the dead-letter queue (P9.1)

**Decision.** Every host installs one global failure rule in `AddShopMessaging`
(`FailurePolicies.UseBoundedRetries`): a handler that throws is retried `Messaging:MaxHandlerAttempts`
times (default 3) with a cooldown of `Messaging:HandlerRetrySeconds` (default 2 s) that doubles per
retry, and after the last attempt the message goes to Wolverine's `wolverine-dead-letter-queue`. Both
values are options, validated at start (1-5 attempts, 1-60 s).

**Alternatives.** Leaving Wolverine's defaults alone gives the same shape in practice (its own bound is
three attempts), but the number would live in a framework release note rather than in
`deploy/.env.example`, `docs/INFRA.md` section 3 and the runbook, and nothing would fail if a future
version changed it. An unbounded `RetryWithCooldown` was rejected outright: CONVENTIONS section 5 says
never retry forever, and a poisoning message would hold a queue's consumer slot indefinitely.
`Requeue` was the other candidate for the retry action; it frees the consumer while the message waits,
but it also reorders it behind the rest of the queue, and a saga step that will fail again five
seconds later gains nothing from that here.

**Reason.** CONVENTIONS section 5 asks for exactly this: bounded exponential backoff, then
dead-letter, never retry forever and never swallow. The cooldown is inline, so the longest a poison
message can hold its queue is roughly six seconds at the default settings - short enough that the
smoke test and the saga deadlines (120 s) never notice.

**Consequence.** `FailurePolicies.RetryDelays` is a pure function with unit tests, so the bound is
arithmetic rather than a claim; the validator rejects a configuration outside it; B7 fails the gate
while any dead-letter queue holds a message *and* requires the queue to exist, and runs
`scripts/replay-dead-letter.sh` in dry-run against the live broker, so the documented way out of the
queue is exercised every gate. B9 asserts the broker's dead-letter depth is scraped, which is what the
`shop-messaging` dashboard panel reads.

## Q30 - The broker exports per-queue metrics, and the formatter owns `var` (P9.1, follow-up)

**Decision.** `deploy/rabbitmq/20-shop.conf` sets `prometheus.return_per_object_metrics = true`, mounted
into the image's own `/etc/rabbitmq/conf.d`. It is a file rather than an environment variable because
the image reads that directory itself (it ships two files there), so nothing else about the broker's
configuration changes.

**Alternatives.** Querying the aggregate `rabbitmq_queues` series and dropping the per-queue panels:
it would make the dead-letter panel a number that cannot say *which* queue, which is the only question
an operator has. Leaving the panel as it was, showing "No data" forever, was the third option and the
one the gate caught.

**Reason.** `rabbitmq_prometheus` returns only the global aggregate unless that setting is on, so the
`shop-messaging` dashboard's "Queue depth per queue" and "Dead-letter depth (broker side)" panels had
nothing to read - P7.3 asserted that the dashboard *exists*, which it did. B9 now asserts the series
behind the dead-letter panel, which is what turned a plausible dashboard into a checked one.

**Consequence.** A stack whose RabbitMQ volume predates this file needs `down -v` only if the setting
must reach an existing node; the file is read at start, so `docker compose ... up -d rabbitmq` is
enough. And `int i = 0;` is not what the formatter wants: `dotnet format` reports IDE0007 as an error
under this repository's `.editorconfig`, so the retry arithmetic uses `var` like the rest of `src/`.

## Q31 - The vhost outage S7 creates takes the listeners down too (P9.1, phase-9 gate)

**Decision.** S7 still runs the outage by emptying the application user's vhost permissions, and after
the restore it waits for the `ordering` queue to report a consumer again, then gives the sender a nudge
publish, polling the order in twenty-second slices for three minutes.

**Alternatives.** Killing the container stayed rejected (Q17: RabbitMQ did not come back inside a
minute). Making the assertion "the message is somewhere" instead of "the order completes" would have
weakened the scenario into a tautology. Simply raising the deadline was the third attempt, and it did
not help: the test failed three runs in a row at 90 s, then again at 150 s, which is what showed the
problem was not patience.

**Reason.** Revoking the permissions closes the application's channels, and Wolverine's *listeners* are
on those channels: while they are down, a message the outbox publishes sits in the queue with nobody
reading it, and from the HTTP side that is indistinguishable from a message that was never delivered.
The host log said so and nothing else did - "Unexpected channel shutdown for RabbitMqSender ... Wolverine
will attempt to restart" - and the two are only distinguishable from the broker's own view.

**Consequence.** The test now asserts the recovery instead of racing it, and a failure starts with what
the durability tables hold (envelopes waiting, envelopes abandoned), the consumer count and the queue
states, because a CI annotation is truncated at the end and those three cases need three different
fixes. The scenario's meaning is unchanged: the outage happens, the order completes afterwards, the
stock drops and the cart empties.

## Q32 - A memory limit tight enough to restart a service is a gate that fails for no reason

**Decision.** `search` runs with 512 MB, `payment` and `reco` with 384 MB, and B2 polls each app's
`/health/ready` for 90 s instead of asking once.

**Alternatives.** Leaving the 256 MB limits and retrying B2 alone would have hidden a real OOM kill
behind patience. Shrinking the startup reindex to fit 256 MB trades a compose value for startup
behaviour nobody asked to change. Treating a restarted container as a failed gate is the third option
and it is what the Clean-room run for phase 9 hit: `shop-search-1` reported *Up 3 minutes* while every
other container reported five, so it had restarted, and B2's single request landed in the gap - the
gate said "B2 failed" and nothing else.

**Reason.** The limits were picked as round numbers, not measured: at the end of that run the .NET
services sat at 81% (`payment`), 89% (`search`) and 94% (`reco`) of a 256 MB cap, which is not
headroom, it is a countdown. The BFFs and the gateway use a fifth of theirs.

**Consequence.** `search` reindexing the catalogue after a deploy no longer risks the kernel killing it
mid-scan, and a restart during a gate costs ninety seconds rather than a red run. Readiness is still
required: a container that keeps crashing still fails B2, and the failure now prints the status it
answered and its last twenty log lines. The failure report also gained `RestartCount`, `OOMKilled` and
the exit code per container, because uptime alone cannot tell an OOM kill from a crash.

## Q33 - Plain manifests under kustomize, and what is not a manifest (P10)

**Decision.** `deploy/k8s` is plain Kubernetes YAML composed by kustomize - one `base`, three components
standing in for the compose profiles, two overlays - with the Secret built from `deploy/.env` and the
file-backed ConfigMaps built from the files compose already mounts.

**Alternatives.** Helm was the obvious one and it buys nothing here: one environment (kind) is what CI
proves and the second (`full`) is a patch away, so the templating, the values files and the release
history would be machinery around two YAML documents. Duplicating the realm, the init script and the
dashboard JSON into ConfigMaps inside `deploy/k8s` was the other temptation: it renders with a plain
`kubectl kustomize` and no script, but it puts two copies of a file that changes into the repository, and
the copy that stops being updated is the one nobody reads. Kustomize's own `configMapGenerator` cannot
reach outside its directory without switching the load restrictor off, which is a flag every caller would
have to remember.

**Reason.** The rule the repository already follows is that a file lives in one place and the tooling
points at it (`deploy/docker-compose.yml` mounts `deploy/keycloak/shop-realm.json`). Two idempotent
scripts keep that true for the cluster, and `kubectl apply -k` stays a command anybody can run.

**Consequence.** `kubectl apply -k deploy/k8s/overlays/kind` on its own starts every pod, and two of them
wait for a ConfigMap that a script creates; `scripts/k8s-up.sh` runs the scripts first and says so. A
`check-k8s.sh` cross-check fails the build when a manifest mounts a ConfigMap nothing creates, which is
what keeps the two halves honest.

## Q34 - A ten-minute demo document, and what it refuses to promise

**Decision.** `docs/DEMO.md` is a minute-by-minute script from `git clone` to a confirmed order, and it
opens in *minimal mode*: the reader changes `SEARCH_BACKEND=postgres` and `EMBEDDINGS_PROVIDER=fake` in
`deploy/.env` before the first `up`, which trades OpenSearch (~1.5 GB) and the Ollama model (~3 GB) for
the same HTTP surface.

**Alternatives.** Writing the demo around the full profile set was the honest-looking option, and it
makes the promise false: a first run then includes a 270 MB model pull that blocks `--wait`, on a machine
nobody has measured. A second alternative was to publish per-step timings; the repository has no laptop
to measure them on.

**Reason.** The demo has to be true for a stranger on an unknown machine, and the only timings this
project can defend are the two CI runs that exist: the full gate on a 4-vCPU runner in 10 m 24 s and the
kind job in 7 m 24 s. So the document schedules the *human* minutes, puts the build in the middle as an
unattended step with something to read, and quotes the CI numbers as a scale rather than a stopwatch. The
full-profile command stays one paragraph away, with its cost stated.

**Consequence.** The demo's path is the one `docs/INFRA.md` section 7 calls minimal mode, and it is not
the path the phase gates run - Gate B uses every profile. The document says so where it matters, and the
"what this demo does not have" section lists the mock payment, the missing e-mail and shipping, the single
machine and the published dev credentials, because a demo that hides those teaches the wrong thing.

## Q35 - What a cluster can teach in five seconds (Gate 10, follow-up)

**Decision.** `scripts/k8s-policy.py` runs inside `scripts/check-k8s.sh` and refuses four things before a
cluster is involved: `runAsNonRoot` on a pod whose image declares no `USER` and names no `runAsUser`; a CPU
request total the node cannot schedule (less 400m for the cluster's own pods, `K8S_NODE_CPU` override); a
`Job` that holds database credentials without a `migrate` init container; and a container built from this
repository with a liveness probe and no `startupProbe`. It carries its own YAML reader, ~200 lines, because
the machine that has to run it before a push may not have PyYAML.

**Alternatives.** Adding rules to `kubeconform`'s schema validation was the first thought and it cannot
work: every one of the four is a cross-document or cross-file statement (a manifest plus a Dockerfile, a
sum over all pods, a Job plus core's init container) and a schema sees one document. Running the replay
that proves the rules - `git show` of the broken revisions - inside CI was the second: it would check that
the checker still works by parsing files that no longer exist on disk except through git, which is a test
of git. It was done once by hand instead, and the numbers are in `docs/KUBERNETES.md` section 7.

**Reason.** Three of the four defects that cost a red cluster run were visible without a cluster; the
render job runs in five seconds and the cluster job in seven minutes. The check is worth exactly that
difference, and it is cheap to add another rule the next time a run teaches one - which is the real point:
the lessons stop being prose in a troubleshooting section and become assertions.

**Consequence.** The budget rule compares a total against a node and a scheduler bins pods one by one, so
fragmentation still needs the cluster; the document says so rather than implying the render job makes the
cluster job redundant. The parser handles the subset kustomize emits (block and flow collections, quoted
scalars, literal blocks, anchors) and says so; it was verified against PyYAML on all 31 files under
`deploy/k8s`, which is what keeps a home-grown reader honest.


## Q36 - One run per branch, and the cheap checks before a push (process)

**Decision.** Three workflows key their concurrency on the branch (`${{ github.head_ref || github.ref_name }}`)
instead of the ref, `cancel-in-progress` is off on `main`, and `scripts/prepush.sh` runs Gate A plus the
manifest check before a push (installable as a pre-push hook). `AGENTS.md` gains a section that states the
cost of the loop and the four rules that follow from it.

**Alternatives.** Leaving the loop as it was and accepting the bill: one day of phase work cost 51 runs,
378 minutes and 23 red runs, with ten commits running the same workflow twice (33 and 35 minutes of
duplicate cluster work on two of them) because a push is `refs/heads/x` and a pull request is
`refs/pull/N/merge`, so `cancel-in-progress` never saw them as the same work. Making the cluster job run
only on a ready pull request was the other option and it is a real one - it halves the gate's surface -
but it trades coverage for minutes, and this repository's rule is that verification is not weakened for
convenience.

**Reason.** Duplicate runs are pure waste, a cancelled superseded run is not; a missing local check is what
turns a pipeline into a linter. Keying on the branch removes the duplication without removing a single
assertion, and the pre-push script moves the failures that need no cluster (compiler, formatter, tests,
manifest rules) to where they cost seconds.

**Consequence.** A push to a branch that is already running cancels the older run, which is the intended
behaviour and is visible in the Actions tab; `main` is exempt so the record of what shipped always
finishes. `prepush.sh` reports a missing toolchain as `SKIPPED` with the reason rather than as a pass, so a
laptop without the .NET SDK still knows what it did not check.

## Q37 - The gateway's host port is a variable, because someone already needed it to be (P10.5, follow-up)

**Decision.** `deploy/docker-compose.yml` publishes the gateway on `${GATEWAY_PORT:-8080}:8080`,
`deploy/.env.example` declares `GATEWAY_PORT=8080`, and `scripts/smoke.sh` resolves its target as
`GATEWAY_URL`, then `GATEWAY_PORT` from the environment or `deploy/.env`, then 8080.

**Alternatives.** Editing the compose line to `8081:8080` and leaving it - which is what happened first, in
a commit on `main` - moves a local preference into the file every other machine reads: `scripts/smoke.sh`,
Gate B and the README all say 8080, so the gate that runs the smoke test would have gone red on a machine
where 8080 is free. Making every script discover the port from `docker compose port gateway 8080` was the
other option: it is exact, and it needs a running stack before the script that checks the stack can start.

**Reason.** One port is enough. The gateway is the only published port this project's own tooling dials -
the storefront and the BFFs are reached through it, the datastores are reached by containers - so making
exactly that one configurable covers the real case (a busy 8080) without turning every documented URL into
a variable.

**Consequence.** A machine that wants 8081 puts it in the git-ignored `deploy/.env`; the committed
`.env.example` stays 8080 so `docs/INFRA.md`, the README and the gates keep agreeing. `GATEWAY_URL` still
overrides everything, which is what `scripts/k8s-verify.sh` and Gate B rely on when they point the same
script at a port-forward.
