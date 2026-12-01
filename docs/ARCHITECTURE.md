# Architecture

Target: a local, Docker-based learning demo. Not production hardening.

## 1. Goals and non-goals

**Goals**
- Show a 2026 pragmatic architecture: modular monolith core, a few extracted services, BFFs, async messaging.
- Practice the hard parts: transactional outbox, idempotent consumers, saga with compensation, observability across HTTP and messaging.
- Every external dependency has an on-premise stand-in.

**Non-goals**
- Kubernetes, multi-region, real payment providers, a native mobile app UI (only the Mobile BFF API exists), multi-tenancy, CQRS/event sourcing.

## 2. Context

```
 Browser (Next.js :3000)         Mobile client (out of scope, API only)
          |                                  |
          +----------------+-----------------+
                           v
                  [ YARP gateway :8080 ] -- validates JWT --> [ Keycloak :8180 ]
                     |               |
              /bff/web/**      /bff/mobile/**
                     v               v
                [ BFF Web ]     [ BFF Mobile ]
                     |               |
                     +-------+-------+     HTTP, bearer token forwarded
          +------------------+------------------------+
          v                  v                        v
  [ Core :5100 ]        [ Search :5104 ]      [ Recommendation :5105 ]
  Catalog | Cart | Ordering     |                      |
   PostgreSQL (3 schemas)   OpenSearch           pgvector + Ollama
   Redis (read cache)          ^                      ^
          |                    |                      |
          +------> [ RabbitMQ  exchange shop.events ] +
                         ^            |
                         |            v
                    [ Payment :5103 (mock gateway) ]
```

## 3. Components

| Component | Project | Tech | Responsibility |
|---|---|---|---|
| Gateway | `Shop.Gateway` | YARP | Single entry point, JWT validation, rate limiting, routes `/bff/web/**` and `/bff/mobile/**`. No business logic. |
| BFF Web | `Shop.Bff.Web` | ASP.NET Core minimal API | Aggregates data for the storefront (home, product page). |
| BFF Mobile | `Shop.Bff.Mobile` | ASP.NET Core minimal API | Same data, trimmed payloads. |
| Core | `Shop.Core` + `Shop.Modules.*` | ASP.NET Core, EF Core, Wolverine | Catalog, Cart, Ordering modules in one process. |
| Payment | `Shop.Services.Payment` | ASP.NET Core, Wolverine | Mock payment gateway with controllable behavior. |
| Search | `Shop.Services.Search` | ASP.NET Core, OpenSearch client | Indexes products from events, serves queries. |
| Recommendation | `Shop.Services.Recommendation` | ASP.NET Core, pgvector, Ollama | Similar-product recommendations from embeddings. |
| Keycloak | container | OIDC | Identity provider, realm `shop`. |
| RabbitMQ | container | AMQP | Event and command transport. |
| PostgreSQL | container (`pgvector/pgvector`) | SQL | One server, separate databases and schemas. |
| Redis | container | cache | Read cache only (see 5). |

**Payment** (`src/Shop.Services.Payment`) is the one component that is a service from the start: it owns schema `payment` (`payment.payments`, keyed by `order_id`) and its Wolverine outbox in schema `wolverine_payment`, consumes `AuthorizePayment`/`VoidPayment` from queue `payment`, and publishes `PaymentAuthorized`/`PaymentFailed`. Its behavior is a runtime switch (`GET`/`PUT /api/v1/payment/mock/behavior`, admin): `success` answers after `delayMs`, `fail` answers `PaymentFailed(MockDeclined)`, `timeout` answers nothing at all so the saga's payment timeout is what ends the wait, `random` fails with probability `failRate`. The order id is the primary key of the payment, so a replayed authorization answers with the payment that already exists; `VoidPayment` only moves an `Authorized` payment to `Voided` and publishes nothing. The service applies its migration at start-up and ships its own `Dockerfile` (multi-stage, non-root).

## 4. Modules in Core

**Catalog** - products, stock, reservations.
- Tables: `catalog.products`, `catalog.stock(product_id, on_hand)`, `catalog.reservations(order_id, product_id, quantity, state)` with unique `(order_id, product_id)`; `state` is `Reserved | Committed | Released`.
- Publishes: `ProductUpserted`, `ProductDeleted`, `StockReserved`, `StockReservationFailed`, `StockReleased`.
- Handles: `ReserveStock`, `ReleaseStock`, `OrderConfirmed` (reservation becomes `Committed` and `on_hand` decreases).
- Exposes sync query interface `ICatalogQueries` in `Shop.Modules.Catalog.PublicApi` (used by Cart).
- Redis caches product-by-id reads (TTL 5 min, evicted on update).
- Implemented in `src/Shop.Modules.Catalog`: `catalog.products` and `catalog.stock`, `CatalogDbContext`, an initial migration, the six endpoints of `docs/CONTRACTS.md` section 2 and an `IProductCache` with a Redis implementation (`catalog:product:{id}`, 5 minute TTL, evicted on every write).
- The two product events leave through Wolverine's EF Core transactional outbox: endpoints validate and then invoke a `[Transactional]` handler (`src/Shop.Modules.Catalog/Handlers/CatalogWriteHandler.cs`), so the row, its stock row and the outgoing messages commit together and `ProductUpserted`/`ProductDeleted` reach the `shop.events` exchange. The handler publishes, the middleware saves; no handler calls `SaveChanges` on the outbox path.
- `seed` writes the 20 development products of `docs/CONTRACTS.md` section 3 through that same command (`CatalogSeeder` -> `IModuleSeeder`), so every seeded product publishes through the outbox and a second run is a no-op.
- Stock is a two-phase handshake with Ordering (`src/Shop.Modules.Catalog/Handlers/StockReservationHandler.cs`, three `[Transactional]` handlers). `ReserveStock` takes a `for update` lock on the stock rows of the order, sums the units still `Reserved` for each product and either reserves every line (`StockReserved`) or none of them (`StockReservationFailed` with the products that do not fit). `ReleaseStock` marks the hold `Released`, `OrderConfirmed` marks it `Committed`, decrements `on_hand` and evicts the cached product, because a cached payload carries `onHand`. Rows are keyed by `(order_id, product_id)` and stay behind after the hold ends, so a replay of any of the three messages finds nothing left to do; a reservation for an order that already has rows answers `StockReserved` again instead of reserving twice.

**Cart** - carts, discounts, checkout.
- Tables: `cart.carts`, `cart.cart_items`, `cart.discount_codes`, `cart.idempotency_keys`.
- Carts live in PostgreSQL (not Redis) so that the checkout outbox write is atomic with the cart state change. Redis may cache cart reads.
- Cart status: `Open | CheckingOut`. A `CheckingOut` cart rejects modifications.
- Seed discount codes: `WELCOME10` (10 percent off), `SAVE50K` (50,000 VND off when subtotal is at least 300,000 VND). Currency is VND everywhere.
- Re-prices every line from Catalog at checkout; the total in `CheckoutRequested` is authoritative.
- Publishes `CheckoutRequested`. Handles `OrderConfirmed` (clear cart) and `OrderCancelled` (reopen cart).
- Implemented so far (`src/Shop.Modules.Cart`): the four tables, one cart row per customer created on first access, the five endpoints of `docs/CONTRACTS.md` section 2, prices read through `ICatalogQueries` (`Shop.Modules.Catalog.PublicApi`) and stored as a snapshot per line, and the two discount codes seeded by `CartSeeder`.
- `POST /cart/checkout` runs in a `[Transactional]` handler: it re-prices every line from Catalog, freezes the cart, stores the `Idempotency-Key` (unique key per customer -> `order_id`) and publishes `CheckoutRequested` through the same outbox transaction, so the frozen cart, the key and the message are one commit. The replay of a key answers `202` with the same `orderId` and publishes nothing.
- `OrderConfirmed` clears the cart, drops its discount code and reopens it; `OrderCancelled` only reopens it, so the customer keeps the lines for another attempt. Both handlers are idempotent because the state machine is: clearing an empty open cart and reopening an open cart are no-ops, so a redelivered message changes nothing and never throws. A message for a customer without a cart is ignored.

**Ordering** - order aggregate and the saga.
- Tables: `ordering.orders`, `ordering.order_lines`, saga state in the Wolverine saga storage.
- Order status: `Pending | Confirmed | Cancelled` plus `CancelReason`.
- Handles `CheckoutRequested` (creates the order using the supplied `OrderId`, starts the saga).

**Host composition and commands.** `Shop.Core` is the only host that references module implementations. Composition lives in `src/Shop.Core/Hosting`:
- `ShopModuleRegistry` lists the modules the process serves, explicitly - a module joins the host when it is finished, not because an assembly scan found it.
- `IShopModule` (`Shop.BuildingBlocks.Modules`) is what a module implements: `Name`, `AddServices`, `MapEndpoints`. A module still exposes `Add<Name>Module` / `Map<Name>Endpoints` (CONVENTIONS section 3) and those delegate to it, so a test can compose one module without the host.
- `IModuleMigrations` and `IModuleSeeder` are optional contributions. `dotnet run --project src/Shop.Core -- migrate` runs every registered migration and `-- seed` runs every seeder, both after starting the host so option validation and Wolverine's own schema are exercised exactly as at runtime. A command binds an ephemeral port, so it never collides with a running dev server.

## 5. Data ownership

| Owner | Store | Notes |
|---|---|---|
| Catalog | schema `catalog`, role `catalog_app` | Redis key prefix `catalog:` |
| Cart | schema `cart`, role `cart_app` | Redis key prefix `cart:` (read cache only) |
| Ordering | schema `ordering`, role `ordering_app` | |
| Core messaging | schema `wolverine_core` | Outbox/inbox/saga tables, granted to the three module roles |
| Payment | schema `payment`, role `payment_app`; schema `wolverine_payment` | |
| Recommendation | schema `reco`, role `reco_app`; schema `wolverine_reco` | pgvector extension |
| Search | OpenSearch index `products` | |
| Keycloak | database `keycloak` | |

All schemas live in database `shop` except Keycloak's. Each module connects with its own role that only has rights on its own schema (plus the messaging schema). A boundary violation then fails at the database, not just in review.

## 6. Communication rules

1. Synchronous HTTP only along: client, gateway, BFF, then Core/Search/Recommendation.
2. Inside Core, a module may call another module synchronously only through its `*.PublicApi` project, and only for queries.
3. Everything else is an async message over RabbitMQ, **even between modules in the same process**. This is deliberate: one code path, real at-least-once practice, and extraction later is a deployment change.
4. Every publish happens through the Wolverine transactional outbox, in the same database transaction as the state change.
5. Handlers are idempotent (inbox de-duplication plus natural keys, see CONVENTIONS).
6. `shop.events` is a **topic** exchange. Every message is published under the routing key `<owner>.<message-kebab>` derived from its namespace (`Shop.Messages.Catalog.StockReserved` -> `catalog.stock-reserved`), and every consumer owns one queue named after its module (`catalog`) bound to exactly the keys it handles. `MessagingConventions` (`Shop.BuildingBlocks.Messaging`) implements both sides, so a module never hand-writes a routing key or binds a wildcard.

## 7. Order saga (orchestrated by Ordering)

| Saga state | Input | Action | Next state |
|---|---|---|---|
| (start) | `CheckoutRequested` | create order `Pending`, send `ReserveStock` | AwaitingStock |
| AwaitingStock | `StockReserved` | send `AuthorizePayment`, schedule timeout 120 s | AwaitingPayment |
| AwaitingStock | `StockReservationFailed` | publish `OrderCancelled(OutOfStock)` | Done (Cancelled) |
| AwaitingPayment | `PaymentAuthorized` | publish `OrderConfirmed` | Done (Confirmed) |
| AwaitingPayment | `PaymentFailed` | send `ReleaseStock` | Releasing (reason `PaymentFailed`) |
| AwaitingPayment | timeout | send `ReleaseStock` | Releasing (reason `PaymentTimeout`) |
| Releasing | `StockReleased` | publish `OrderCancelled(reason)` | Done (Cancelled) |
| Releasing or Done | late `PaymentAuthorized` | send `VoidPayment` | unchanged |
| any | duplicate of an already handled message | ignore | unchanged |

Overall saga timeout: 300 s, after which a stuck order is cancelled with reason `SagaTimeout` and stock released.

## 8. Authentication and authorization

- Keycloak realm `shop`, issuer `http://localhost:8180/realms/shop`. Details in `docs/INFRA.md`.
- Gateway validates the JWT (audience `shop-api`) and forwards the bearer token. BFFs, Core and services validate again (defense in depth, same shared setup from `Shop.BuildingBlocks`).
- Roles: `customer` (default), `admin` (product management, payment mock control).
- Customer identity is the token `sub` claim. Never accept a customer id from the request body.

## 9. Extraction path (why the boundaries matter)

To move a module (for example Catalog) out of Core: new host project, new database/schema owner, replace its `PublicApi` calls by an HTTP client with the same interface, change message routing config. Handlers, contracts and tests do not change. If that is not true, a boundary rule was broken.

## 10. Key decisions

- **Modular monolith first**: small team, one deployable, strict internal boundaries, extract only on evidence.
- **Wolverine on RabbitMQ**: MIT-licensed, has transactional outbox, inbox and saga support. MassTransit and MediatR are excluded because of commercial licensing.
- **PostgreSQL roles per module**: cheap, real boundary enforcement.
- **Cart in PostgreSQL**: atomic outbox beats the speed of Redis for a checkout flow.
- **Keycloak**: OIDC standard, so moving to any other OIDC provider only changes configuration.
- **Mock payment with fault injection**: the learning value is in failures, not the happy path.
