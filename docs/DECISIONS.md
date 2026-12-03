# Decisions

Short ADRs for the choices that a reader of the specs would otherwise have to reverse-engineer.
`docs/QUESTIONS.md` holds the full reasoning (`decision | alternatives | reason`) and is the source of
truth; this file is the index, one entry per decision, in the order the work made them.

Format: **context** - what forced a choice; **decision**; **consequence** - what it costs and what it
buys. An entry here always names the `Q` it abbreviates.

---

## D1 - The verification harness is CI, the product is local (Q1, Q2)

**Context.** "Local only" is a rule about the product: no cloud account, no API key, no paid service.
The authoring environment had no .NET SDK, so a build had to happen somewhere.
**Decision.** `.github/workflows/infra.yml` clones the repository on a hosted runner and runs
`./scripts/verify.sh`, which stays the authoritative gate; `ci.yml` mirrors the fast half of Gate A on
every push.
**Consequence.** Verification evidence exists for a product that never depends on the runner. The
scripts and the docs stay the interface; CI is one more caller.

## D2 - Architecture rules are read from project files, not from loaded assemblies (Q3)

**Context.** CONVENTIONS section 4 is a rule about project references, and a test that loads
assemblies proves what the compiler already enforced.
**Decision.** `tests/Shop.ArchitectureTests` parses every `*.csproj` and `Directory.Packages.props` and
applies the rules as functions over that model, with self-tests that prove each rule can fail.
**Consequence.** A rule can be stated once, checked cheaply, and negated in a test; a rule about a
banned package catches the package instead of its symptoms.

## D3 - The Core host composes modules explicitly and reuses itself for commands (Q5)

**Context.** A modular monolith needs a composition root that does not use assembly scanning to
discover business modules.
**Decision.** `ShopModuleRegistry` names the three modules; `migrate` and `seed` build the same
application the web server builds, start it on an ephemeral port, and run `IModuleMigrations` /
`IModuleSeeder` before exiting.
**Consequence.** One wiring path, so a host that serves and a host that migrates cannot disagree.
Start-up cost per command is a few seconds.

## D4 - Security scanning excludes the dev env template (Q4)

**Context.** `deploy/.env.example` holds dev passwords on purpose; a secret scanner reads them as
leaked credentials.
**Decision.** `.gitguardian.yaml` excludes that file (and the compose file that references it) and
nothing else.
**Consequence.** A real secret in a real file still trips the scan; the template that documents the dev
defaults does not.

## D5 - The message contract is one topic exchange with per-module queues (Q12, Q21)

**Context.** Modules must not know each other's queue names, and a new consumer must not require a
change to the publisher.
**Decision.** `shop.events` is a topic exchange; routing keys are derived from the message namespace
(`<owner>.<message-kebab>`); every consumer declares its own queue and binds only the keys it handles.
A publisher declares its own routes, because routing is per process.
**Consequence.** Adding a consumer is one binding. The cost is that a missing route fails silently at
the publisher - which is why the smoke test runs the two-process topology (Q21).

## D6 - The saga owns the order row, and the deadlines are rows plus a sweep (Q15, Q16)

**Context.** Two writers to `ordering.orders` (a saga and an HTTP endpoint) would be a race; and
timeouts must survive a restart without a scheduler.
**Decision.** `IOrderStore` is the only code that writes the order, and it is called from saga
handlers only. Timeouts are `order_deadline` and `payment_deadline` columns, swept by a timer that
re-arms a finished order for its tombstone window.
**Consequence.** No scheduled-message infrastructure and no lost timer on restart; a timeout fires as
late as one sweep interval.

## D7 - A late authorization is voided, and the saga outlives its decision (Q14)

**Context.** Payment may answer after the order was cancelled for a timeout.
**Decision.** A `PaymentAuthorized` for a cancelled order triggers `VoidPayment`; the saga row stays for
`Ordering:TombstoneSeconds` (60 s) so the late message has something to land on.
**Consequence.** No money is left authorised, and the compensation is observable in the trace; the cost
is one more state to reason about for a minute.

## D8 - S7 takes the broker away from the application, not from the machine (Q17)

**Context.** "RabbitMQ stopped during checkout" can be tested by stopping the container, but the same
fixture serves every other scenario in the run, and restarting a broker mid-suite is slow and untidy.
**Decision.** The test empties the application user's vhost permissions through the management API,
checks out while every publish is refused, restores them in a `finally`, and polls until the order
completes.
**Consequence.** The failure is real (the broker refuses the publisher) and the test is repeatable
inside a shared fixture.

## D9 - Test projects may host an edge project (Q18)

**Context.** CONVENTIONS rule 7 forbids `src/` from referencing the gateway or a BFF; a BFF test has to
host one.
**Decision.** The rule applies to the shipping graph; a project under `tests/` may reference an edge
project.
**Consequence.** The boundary is still provable for `src/`, and the BFFs are testable in-process.

## D10 - The gateway is configured from `Downstreams`, and the cart guard lives there (Q19)

**Context.** Two ways to know where the BFFs are (YARP config file, options) would drift; and cart
endpoints must refuse an anonymous caller before a BFF is reached.
**Decision.** YARP routes and clusters are built from the same `Downstreams` options the BFFs use, and
the gateway holds the `RequireAuthorization` for the cart and order routes.
**Consequence.** One place names a downstream, and an unauthenticated cart call never leaves the edge.

## D11 - The messaging schema is shared and writable by the module roles (Q20)

**Context.** The outbox, the inbox and the saga live in `wolverine_core`; each module writes them with
its own connection and its own role.
**Decision.** `01-init.sh` grants the module roles rights on `wolverine_core` and its future tables,
while business schemas stay isolated (scenario S10 proves both).
**Consequence.** Boundaries stay real where data lives; the shared infrastructure schema is shared
infrastructure. A volume that predates the grant needs `down -v`.

## D12 - Search talks to OpenSearch over HTTP (Q22, Q23)

**Context.** An OpenSearch client package is a large dependency for four calls, and a host without a
DbContext has nothing to enlist in the EF transaction middleware.
**Decision.** `OpenSearchProductIndex` uses `HttpClient` and JSON bodies;
`AddShopMessaging(entityFrameworkTransactions: false)` is how Search turns the middleware off.
**Consequence.** Fewer moving parts and a service that can be read top to bottom; the cost is writing
the four request bodies by hand.

## D13 - Two embedding providers, and a deterministic one for tests (Q25)

**Context.** Ollama is real but heavy (a model pull, ~3 GB), and a test cannot wait for an LLM.
**Decision.** `IEmbeddingProvider` has an Ollama implementation and a `fake` one that hashes words with
SHA-256 into a unit vector; profile `ai` decides which runs, and the fake is the default.
**Consequence.** The demo works on a small machine and the tests are exact; the fake's similarity is
not semantic, which is stated wherever it matters.

## D14 - The smoke test polls what is eventually consistent (Q26)

**Context.** The cart clears when it consumes `OrderConfirmed`, not when the order row changes, so a
single read after the status flips is a race.
**Decision.** Every cross-service fact in `scripts/smoke.sh` is polled with a deadline (order 90 s,
search 10 s, neighbours 60 s, cart 90 s), never a fixed sleep.
**Consequence.** The gate is deterministic on a loaded runner and still fails when the fact never
becomes true.

## D15 - A confirmed order spends its reservation under a row lock (Q27)

**Context.** Wolverine delivers at least once, so `OrderConfirmed` can arrive twice at the same moment;
an unprotected read-then-write spends the stock twice.
**Decision.** `Handle(OrderConfirmed)` locks the order's `Reserved` rows with `SELECT ... FOR UPDATE`
before deciding what to spend; a two-connection test proves it.
**Consequence.** Idempotency is enforced where the race is, not by a harness assumption.

## D16 - One OTLP endpoint for traces, metrics and logs (Q28)

**Context.** The dashboard promises one trace id that ties a checkout's logs and spans together across
process boundaries.
**Decision.** Every host exports all three signals over OTLP to the collector, which routes them to
Tempo, Prometheus and Loki; the Wolverine activity source and meter are wired by wildcard.
**Consequence.** One correlation model, no sidecar per host. B9 proves the chain with a real checkout
rather than a field being present.

## D17 - Three handler attempts, doubling, then the dead-letter queue (Q29)

**Context.** CONVENTIONS section 5 asks for bounded backoff then dead-lettering; leaving that to a
framework default puts the number in a release note.
**Decision.** `Messaging:MaxHandlerAttempts` (3) and `Messaging:HandlerRetrySeconds` (2, doubled per
retry) are validated options applied as one global rule; after the last attempt the message goes to
`wolverine-dead-letter-queue`, which `docs/RUNBOOK.md` section 2 replays.
**Consequence.** The bound is configuration with unit tests, the queue has a documented way out that
the gate exercises, and the dashboard's dead-letter panels have a series behind them.

## D18 - The cluster is plain YAML and kustomize, not a chart (Q33)

**Context.** The stack needs a second deployment story next to compose: same images, same configuration,
no rewriting of anything under `src/`.
**Decision.** `deploy/k8s` holds Deployments, StatefulSets, Services, a Job and a few PVCs, composed by
kustomize: a `base` plus three components (`obs`, `ai`, `opensearch`) that stand in for compose's
profiles, and the overlays `kind` and `full`. The two inputs that cannot be manifests - credentials and
the files compose mounts - are created by `scripts/k8s-{secrets,config}.sh` from `deploy/.env` and the
existing files, so nothing is duplicated.
**Consequence.** Anybody who can read a Deployment can read the whole cluster story, and `kubectl apply
-k` needs no plugin. The cost is that templating beyond patches (values per environment, hooks, release
history) is not here: there are two overlays because there are two environments, and the third one
should be a patch in the same style rather than a reason to introduce Helm.
