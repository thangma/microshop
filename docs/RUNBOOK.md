# Runbook

What to do when the stack is up and something is wrong. `docs/INFRA.md` explains how the stack is
put together; this file is the operator's side of it - symptoms, the check that confirms them, and
the repair. Everything here is a command you can run on the machine that runs the compose file.

Sections 1 and 2 are the resilience review of P9.1; sections 3 onwards are the troubleshooting
section P9.2 adds, drawn from the gotchas in `docs/INFRA.md` section 8.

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

