# Contracts

Single source of truth for message names, payloads and HTTP endpoints. If code and this file disagree, fix one of them in the same commit.

## 1. Messages

Conventions
- Defined as C# `record` types in `Shop.Messages`, namespace `Shop.Messages.<Owner>`. Events are in the publisher's namespace; commands are in the receiving owner's namespace.
- Serialized as System.Text.Json (camelCase). Ids are `Guid`, money is `decimal`, currency is ISO-like string (`VND`).
- Every message that belongs to an order carries `OrderId`, which is also the correlation id.

```csharp
namespace Shop.Messages.Catalog;
public sealed record ProductUpserted(Guid ProductId, string Sku, string Name, string Description,
    string Category, decimal Price, string Currency, int Version);
public sealed record ProductDeleted(Guid ProductId, int Version);
public sealed record StockReserved(Guid OrderId);
public sealed record StockReservationFailed(Guid OrderId, string Reason, IReadOnlyList<Guid> ProductIds);
public sealed record StockReleased(Guid OrderId);
// commands handled by Catalog
public sealed record ReserveStock(Guid OrderId, IReadOnlyList<StockLine> Lines);
public sealed record StockLine(Guid ProductId, int Quantity);
public sealed record ReleaseStock(Guid OrderId);

namespace Shop.Messages.Cart;
public sealed record CheckoutRequested(Guid OrderId, Guid CartId, string CustomerId,
    IReadOnlyList<CheckoutLine> Lines, string? DiscountCode,
    decimal Subtotal, decimal DiscountAmount, decimal Total, string Currency);
public sealed record CheckoutLine(Guid ProductId, int Quantity, decimal UnitPrice);

namespace Shop.Messages.Ordering;
public sealed record OrderConfirmed(Guid OrderId, string CustomerId, IReadOnlyList<OrderedLine> Lines);
public sealed record OrderCancelled(Guid OrderId, string CustomerId, string Reason);
public sealed record OrderedLine(Guid ProductId, int Quantity);

namespace Shop.Messages.Payment;
public sealed record PaymentAuthorized(Guid OrderId, Guid PaymentId, decimal Amount);
public sealed record PaymentFailed(Guid OrderId, string Reason);
// commands handled by Payment
public sealed record AuthorizePayment(Guid OrderId, string CustomerId, decimal Amount, string Currency);
public sealed record VoidPayment(Guid OrderId);
```

`OrderCancelled.Reason` values: `OutOfStock`, `PaymentFailed`, `PaymentTimeout`, `SagaTimeout`.

### Routing keys and queues

`shop.events` is a topic exchange. The routing key of a message is `<owner>.<message-kebab>`, derived from its namespace (`Shop.Messages.Catalog.StockReserved` -> `catalog.stock-reserved`; commands carry the namespace of the module that handles them, so `ReserveStock` is `catalog.reserve-stock`). Each consumer owns one queue and binds only the keys it handles:

| Queue | Bound keys |
|---|---|
| `cart` | `ordering.order-confirmed`, `ordering.order-cancelled` |
| `catalog` | `catalog.reserve-stock`, `catalog.release-stock`, `ordering.order-confirmed` |
| `ordering` | `cart.checkout-requested`, `catalog.stock-reserved`, `catalog.stock-reservation-failed`, `catalog.stock-released`, `payment.payment-authorized`, `payment.payment-failed` |
| `payment` | `payment.authorize-payment`, `payment.void-payment` |
| `search` | `catalog.product-upserted`, `catalog.product-deleted` |

`ordering-timers` is a Wolverine *local* queue, not a broker queue: it is where `OrderPaymentTimeout` and `OrderSagaTimeout` come back after the deadline sweep fires them (`docs/QUESTIONS.md` Q16).

The block above is also executable: `tests/Shop.Messages.Tests` keeps one JSON file per message under `snapshots/` and fails on a renamed property, a changed parameter order, a dropped field, a new message without a snapshot, or a snapshot that no longer round-trips. Changing a payload therefore means changing this file and the snapshot in the same commit.

### Who publishes and consumes

| Message | Kind | Publisher | Consumers |
|---|---|---|---|
| `ProductUpserted` | event | Catalog | Search, Recommendation |
| `ProductDeleted` | event | Catalog | Search, Recommendation |
| `CheckoutRequested` | event | Cart | Ordering |
| `ReserveStock` | command | Ordering | Catalog |
| `StockReserved` | event | Catalog | Ordering |
| `StockReservationFailed` | event | Catalog | Ordering |
| `AuthorizePayment` | command | Ordering | Payment |
| `PaymentAuthorized` | event | Payment | Ordering |
| `PaymentFailed` | event | Payment | Ordering |
| `ReleaseStock` | command | Ordering | Catalog |
| `StockReleased` | event | Catalog | Ordering |
| `VoidPayment` | command | Ordering | Payment |
| `OrderConfirmed` | event | Ordering | Catalog, Cart, Recommendation |
| `OrderCancelled` | event | Ordering | Cart |

### Broker topology (RabbitMQ, vhost `shop`)

- Events: topic exchange `shop.events`, routing key `<owner>.<event-kebab>` (for example `catalog.product-upserted`).
- Each consumer owns its queue: `<consumer>.<owner>.<event-kebab>` (for example `search.catalog.product-upserted`), bound to the exchange.
- Commands travel through the same topic exchange as events, under the key of the module that handles them, and land in that module's queue (`docs/QUESTIONS.md` Q12): there is no separate command exchange.
- Every queue has a dead-letter queue. Use Wolverine's native dead-letter handling and record the real queue names in `docs/INFRA.md` once created.
- Queues are durable; messages are persistent.

### Behavior rules per message

- `ProductUpserted` carries a monotonically increasing `Version`. Consumers ignore a message whose `Version` is lower than or equal to what they already stored.
- `ReserveStock` is all-or-nothing: if any line cannot be reserved, reserve nothing and publish `StockReservationFailed`.
- `ReserveStock`, `ReleaseStock`, `AuthorizePayment`, `VoidPayment` are idempotent per `OrderId`.
- `OrderConfirmed` handled by Catalog moves the reservation to `Committed` and decreases `on_hand`; a replay does nothing.

## 2. HTTP API (behind the gateway)

All paths below the gateway require a valid bearer token unless marked public. Errors are RFC 9457 Problem Details.

### Core: Catalog
| Method | Path | Auth | Notes |
|---|---|---|---|
| GET | `/api/v1/catalog/products?category=&page=&pageSize=` | public | paged list |
| GET | `/api/v1/catalog/products/{id}` | public | 404 if missing |
| POST | `/api/v1/catalog/products` | admin | creates, publishes `ProductUpserted` |
| PUT | `/api/v1/catalog/products/{id}` | admin | updates, `Version` + 1 |
| DELETE | `/api/v1/catalog/products/{id}` | admin | publishes `ProductDeleted` |
| PUT | `/api/v1/catalog/products/{id}/stock` | admin | body `{ "onHand": 10 }` |

### Core: Cart (customer from token `sub`)
| Method | Path | Notes |
|---|---|---|
| GET | `/api/v1/cart` | creates an empty cart on first access |
| PUT | `/api/v1/cart/items/{productId}` | body `{ "quantity": 2 }`; 0 removes; 409 if cart is `CheckingOut` |
| DELETE | `/api/v1/cart/items/{productId}` | |
| POST | `/api/v1/cart/discount` | body `{ "code": "WELCOME10" }`; 422 `invalid-discount` if unknown |
| POST | `/api/v1/cart/checkout` | header `Idempotency-Key` required; 202 with `{ "orderId": "..." }`; 422 `empty-cart`; same key returns the same `orderId` |

### Core: Ordering (customer sees only own orders)
| Method | Path | Notes |
|---|---|---|
| GET | `/api/v1/orders` | paged, newest first |
| GET | `/api/v1/orders/{id}` | 404 until the order is created (eventual consistency, clients poll) |

Order response: `{ orderId, status: Pending|Confirmed|Cancelled, cancelReason, lines[{productId, quantity, unitPrice}], subtotal, discountAmount, total, currency, createdAt }`.

### Search service
| Method | Path | Notes |
|---|---|---|
| GET | `/api/v1/search/products?q=&category=&page=&pageSize=` | public; returns `{ items[{productId, sku, name, price, currency, score}], total }`. `pageSize` is clamped to 100, `q` and `category` are optional |

### Recommendation service
| Method | Path | Notes |
|---|---|---|
| GET | `/api/v1/recommendations/products/{productId}?limit=5` | public; similar products by embedding distance |

### Payment service (mock control)
| Method | Path | Auth | Notes |
|---|---|---|---|
| GET | `/api/v1/payment/mock/behavior` | admin | current behavior |
| PUT | `/api/v1/payment/mock/behavior` | admin | body `{ "mode": "success|fail|timeout|random", "failRate": 0.3, "delayMs": 500 }` |
| GET | `/api/v1/payment/payments/{orderId}` | admin | state: `Authorized|Failed|Voided` |

Mock modes: `success` authorizes after `delayMs`; `fail` publishes `PaymentFailed(Reason="MockDeclined")`; `timeout` never answers; `random` fails with probability `failRate`.

### BFF Web (`/bff/web/**`)
Aggregating: `GET /bff/web/home` (featured products from Catalog + categories), `GET /bff/web/products/{id}` (product + up to 5 recommendations; recommendation failure degrades to an empty list, not an error).
Pass-through (same request and response as Core/Search): `GET /bff/web/products`, `GET /bff/web/search`, `POST|PUT|DELETE /bff/web/products...` (admin, the catalogue's admin surface), `GET|PUT|DELETE /bff/web/cart...`, `POST /bff/web/cart/checkout`, `GET /bff/web/orders`, `GET /bff/web/orders/{id}`.

### BFF Mobile (`/bff/mobile/**`)
`GET /bff/mobile/home` and `GET /bff/mobile/products/{id}` return trimmed payloads (id, name, price, thumbnail-less). Also `GET|PUT /bff/mobile/cart...`, `POST /bff/mobile/cart/checkout`, `GET /bff/mobile/orders/{id}`.

### Health (all services, not behind the gateway)
`GET /health/live`, `GET /health/ready`.

## 3. Product seed data

`dotnet run --project src/Shop.Core -- seed` inserts 20 products across 4 categories (`Coffee`, `Equipment`, `Accessories`, `Beans`), prices in VND, stock between 5 and 50, and publishes `ProductUpserted` for each. Re-running is safe (upsert by `Sku`): an existing SKU is left exactly as it is, so a second run creates and publishes nothing.
