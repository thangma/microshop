# Conventions

## 1. Platform and tooling

- .NET 10 (LTS). `global.json` pins the SDK. All projects target `net10.0`.
- `Directory.Build.props`: `Nullable=enable`, `ImplicitUsings=enable`, `TreatWarningsAsErrors=true`, `AnalysisLevel=latest-recommended`, `LangVersion=latest`.
- `Directory.Packages.props`: central package management, exact versions, no floating `*`.
- `.editorconfig`: file-scoped namespaces, `var` when type is obvious, `_camelCase` private fields.
- `dotnet format --verify-no-changes` must pass.

## 2. Allowed libraries (default set)

| Need | Use |
|---|---|
| Messaging, outbox, saga | `WolverineFx`, `WolverineFx.RabbitMQ`, `WolverineFx.Postgresql`, `WolverineFx.EntityFrameworkCore` (latest stable 6.x at time of writing; pin) |
| ORM | EF Core + `Npgsql.EntityFrameworkCore.PostgreSQL` |
| Gateway | `Yarp.ReverseProxy` |
| Auth | `Microsoft.AspNetCore.Authentication.JwtBearer` |
| OpenAPI | `Microsoft.AspNetCore.OpenApi` |
| Telemetry | `OpenTelemetry.*` (OTLP exporter, ASP.NET Core, HttpClient, Npgsql, Runtime) |
| Search | `OpenSearch.Client` or `OpenSearch.Net` |
| Redis | `StackExchange.Redis` |
| Vectors | `Pgvector`, `Pgvector.EntityFrameworkCore` |
| Mapping | Mapperly (source generator) or hand-written |
| Validation | `FluentValidation` only if its license is still OSI-approved at the pinned version, else DataAnnotations/hand-written |
| Tests | xUnit, Shouldly, NSubstitute, Testcontainers, `NetArchTest.Rules` |

Banned: MassTransit, MediatR, AutoMapper, FluentAssertions 8+, anything with a commercial or source-available-restricted license.

## 3. Solution structure

- `Shop.Messages`: only `record` types for integration events and commands, namespaced `Shop.Messages.<Publisher>` (for example `Shop.Messages.Catalog`). No logic, no dependencies except BCL.
- `Shop.Modules.<Name>`: implementation of one module. One `DbContext`, schema name equals module name in lower case. Exposes exactly two entry points: `Add<Name>Module(IServiceCollection, IConfiguration)` and `Map<Name>Endpoints(IEndpointRouteBuilder)`.
- `Shop.Modules.<Name>.PublicApi`: interfaces and DTOs other modules may call synchronously (queries only). Create one only when a second module needs it. Today: `Catalog.PublicApi` for Cart.
- `Shop.Services.<Name>`: independently deployed service. May reference only `Shop.Messages` and `Shop.BuildingBlocks`.
- `Shop.BuildingBlocks`: cross-cutting setup, no business logic: `AddShopTelemetry`, `AddShopAuth`, `AddShopMessaging`, `AddShopProblemDetails`, `UseShopProblemDetails`, `AddShopHealth`, `MapShopHealth`. Options classes live next to their extension, bind from configuration, and validate on start through an `IValidateOptions<T>` that a unit test can call directly.

## 4. Dependency rules (enforced by `Shop.ArchitectureTests`)

1. `Shop.Modules.X` must not reference `Shop.Modules.Y` for X different from Y. It may reference `Shop.Modules.Y.PublicApi`.
2. `Shop.Modules.*` must not reference `Shop.Services.*`, `Shop.Gateway`, `Shop.Bff.*`.
3. `Shop.Services.*` must not reference `Shop.Modules.*`, other services, or `Shop.Core`.
4. `Shop.Messages` references nothing from the solution.
5. `Shop.BuildingBlocks` references no module, service or host.
6. Only `Shop.Core` references `Shop.Modules.*` implementation projects.
7. No project under `src/` references `Shop.Gateway` or `Shop.Bff.*`. A test project may reference one, because hosting an edge project in-process is how its endpoints are tested (`tests/Shop.Bff.Tests`, QUESTIONS Q18).
8. No assembly references a banned package (test reads `Directory.Packages.props`).

Visibility: members are `internal` by default; use `public` only where a framework requires it (Wolverine handlers, endpoint types). The tests check references, not visibility.

The tests read the references each `*.csproj` declares under `src/` and `tests/`, plus `Directory.Packages.props`
for rule 8. The boundary lives in the project graph, so the rule is checked where it is declared rather than by
loading assemblies; a violation is proven to fail with an in-memory graph, not by committing one.

## 5. Messaging with Wolverine

- Naming: events are past tense (`ProductUpserted`), commands are imperative (`ReserveStock`). Names and payloads come from `docs/CONTRACTS.md` only.
- Handlers are small classes with `Handle` methods. Return follow-up messages via return values or `OutgoingMessages`; do not call the bus mid-method.
- The **publisher** declares the route of every message it sends, with `PublishToShopEvents<TMessage>()`: routing is per process, so a command handled in another container needs its route in the host that sends it, even when the receiving service also declares one (`docs/QUESTIONS.md` Q21).
- Use the EF Core transactional integration so state change and outbox write commit together. Never publish before the transaction commits.
- Idempotency: (a) rely on Wolverine's durable inbox de-duplication, (b) make the handler safe on replay with a natural key (for example unique `(order_id, product_id)` on reservations). A replay must produce no second side effect and no error.
- Breaking payload change: add `V2` suffix as a new type, run both for one release. Additive optional fields are allowed without a new version.
- Retries: bounded exponential backoff, then dead-letter. Never retry forever. Never swallow exceptions.
- Trace context must propagate through RabbitMQ headers (verify in Tempo, see TESTING).

## 6. Persistence

- One EF Core `DbContext` per module, default schema = module name. Entities are never exposed outside the module.
- Migrations live in the module under `Migrations/`. Apply with `dotnet run --project src/Shop.Core -- migrate` (explicit command). Auto-migrate at startup only when `ASPNETCORE_ENVIRONMENT=Development`.
- Each module uses its own connection string and database role (`ConnectionStrings__Catalog`, `__Cart`, `__Ordering`).
- Money: `decimal` with `numeric(18,2)` plus `Currency` string (default `VND`).
- Ids: `Guid.CreateVersion7()`.
- Timestamps: UTC, `timestamptz`, named `created_at`, `updated_at`.

## 7. HTTP API

- Minimal APIs grouped per module: `/api/v1/<module>/...` as listed in CONTRACTS.
- Errors: RFC 9457 Problem Details, stable `type` URIs like `https://shop.local/problems/out-of-stock`.
- Validate at the edge, return 400 with Problem Details and field errors.
- Every endpoint declares its authorization (`RequireAuthorization`, role policy for admin).
- `CancellationToken` on every async method that can take one.
- OpenAPI document exposed in Development at `/openapi/v1.json`.

## 8. Configuration and secrets

- Options pattern with validation on start (`ValidateOnStart`).
- Environment variable names use `__` for nesting (`Rabbit__Host`). Full list in `docs/INFRA.md`.
- Dev defaults only in `deploy/.env.example`. Never commit `deploy/.env`.

## 9. Observability

- Service name format `shop-<component>`: `shop-core`, `shop-gateway`, `shop-bff-web`, `shop-bff-mobile`, `shop-payment`, `shop-search`, `shop-reco`.
- Logs: JSON to stdout with `trace_id` and `span_id`. No PII, no tokens, no connection strings.
- Metrics via OTLP: ASP.NET Core, HttpClient, runtime, Wolverine (outbox/inbox counts).
- Health: `/health/live` (process up) and `/health/ready` (dependencies reachable).

## 10. Testing conventions

- Names: `Method_Scenario_ExpectedResult`. Rule CA1707 (no underscores in member names) is therefore
  disabled for `tests/**/*.cs` in `.editorconfig`; it stays on for `src/`.
- Traits: `[Trait("Category","Unit")]`, `Integration`, `Architecture`, `E2E`.
- Integration tests use Testcontainers (PostgreSQL with pgvector, RabbitMQ). No shared state between tests.
- Assertions with Shouldly.

## 11. Git

- Conventional Commits: `feat(catalog): ...`, `fix(ordering): ...`, `test:`, `docs:`, `chore:`.
- One task, one commit. Branch per phase: `phase/<n>-<slug>`.
- Never commit generated build output, `.env`, or local data volumes.
