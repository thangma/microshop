#!/usr/bin/env python3
"""Report what Tempo holds for a checkout, and say whether one trace spans it end to end.

The question B9 asks is the one scenario S10 of docs/TESTING.md describes: the gateway, the BFF,
Core and Payment all appear in the spans of a single trace. Answering "no" is not enough when it
fails, because there are several different ways to get there - no spans from a service at all, a
service that opened a trace of its own, a trace Tempo has not flushed yet - and they need different
fixes. So this prints the shape of what it found: per trace, the services in it; per service, the
newest traces it appears in; and the span names of the best candidate.

The smoke run makes dozens of gateway calls after the checkout (the failing-payment case, the
admin product creation, the cart), so the trace that carries the whole checkout is rarely in the
newest handful - the search therefore goes deep and stops at the first match.

Usage: tempo-trace-report.py <tempo-url> [--limit N]
Exits 0 when one trace carries all four services, 1 when it does not, 2 when Tempo does not answer.
"""

from __future__ import annotations

import json
import sys
import time
import urllib.parse
import urllib.request

REQUIRED = {"shop-gateway", "shop-bff-web", "shop-core", "shop-payment"}
WINDOW_SECONDS = 3600


def fetch(base: str, path: str) -> dict:
    with urllib.request.urlopen(f"{base}{path}", timeout=15) as response:
        return json.load(response)


def search(base: str, tags: str, limit: int) -> list[dict]:
    query = urllib.parse.urlencode(
        {
            "tags": tags,
            "limit": str(limit),
            "start": str(int(time.time()) - WINDOW_SECONDS),
            "end": str(int(time.time())),
        }
    )
    return fetch(base, f"/api/search?{query}").get("traces", [])


def describe(base: str, trace_id: str) -> tuple[set[str], list[str]]:
    """The services and the span names of one trace, as Tempo's JSON describes it."""
    trace = fetch(base, f"/api/traces/{trace_id}")

    services: set[str] = set()
    spans: list[str] = []

    for batch in trace.get("batches", []):
        for attribute in batch.get("resource", {}).get("attributes", []):
            if attribute.get("key") == "service.name":
                services.add(attribute["value"]["stringValue"])

        for scope_span in batch.get("scopeSpans", batch.get("instrumentationLibrarySpans", [])):
            for span in scope_span.get("spans", []):
                name = span.get("name", "?")
                if name not in spans:
                    spans.append(name)

    return services, spans


def main(argv: list[str]) -> int:
    if len(argv) < 2:
        print("usage: tempo-trace-report.py <tempo-url> [--limit N]", file=sys.stderr)
        return 2

    base = argv[1].rstrip("/")
    limit = 100

    if "--limit" in argv:
        limit = int(argv[argv.index("--limit") + 1])

    try:
        gateway_traces = search(base, "service.name=shop-gateway", limit)
        payment_traces = search(base, "service.name=shop-payment", limit)
    except Exception as error:  # noqa: BLE001 - Tempo not answering is a failed check, not a crash
        print(f"tempo did not answer: {error}")
        return 2

    seen: dict[str, set[str]] = {}
    best: tuple[int, str, set[str], list[str]] | None = None
    matching: list[str] = []

    for entry in gateway_traces + payment_traces:
        trace_id = entry.get("traceID")
        if not trace_id or trace_id in seen:
            continue

        try:
            services, spans = describe(base, trace_id)
        except Exception:  # noqa: BLE001 - an unreadable trace is simply not evidence
            continue

        seen[trace_id] = services

        if REQUIRED.issubset(services):
            matching.append(trace_id)
            best = (len(services), trace_id, services, spans)
            break

        if services and (best is None or len(services) > best[0]):
            best = (len(services), trace_id, services, spans)

    print(f"traces={len(seen)} gateway={len(gateway_traces)} payment={len(payment_traces)}")

    for trace_id, services in list(seen.items())[:8]:
        print(f"  {trace_id}: {','.join(sorted(services)) or '(no resource)'}")

    if not payment_traces:
        print("  no trace in Tempo carries a shop-payment span at all")

    if best is not None:
        _, trace_id, services, spans = best
        print(f"  widest trace {trace_id}: {','.join(sorted(services))}")
        print(f"    spans: {','.join(spans[:12])}")

    if matching:
        print(f"  match={matching[0]}")
        return 0

    return 1


if __name__ == "__main__":
    sys.exit(main(sys.argv))
