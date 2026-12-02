"use client";

import { useEffect, useState } from "react";

type Status = { status: string; cancelReason: string | null };

/**
 * Follows an order until it settles. An order is `Pending` until the saga has reserved stock and
 * authorised payment (docs/CONTRACTS.md section 2), which is why the client polls instead of trusting
 * the first answer; the poll stops as soon as the order is `Confirmed` or `Cancelled`.
 */
export function OrderStatus({
  orderId,
  initialStatus,
  initialReason,
}: {
  orderId: string;
  initialStatus: string;
  initialReason: string | null;
}) {
  const [state, setState] = useState<Status>({
    status: initialStatus,
    cancelReason: initialReason,
  });

  useEffect(() => {
    if (state.status !== "Pending") {
      return;
    }

    let cancelled = false;
    const timer = setInterval(async () => {
      try {
        const answer = await fetch(`/api/orders/${orderId}`, { cache: "no-store" });

        if (!answer.ok) {
          return;
        }

        const order = (await answer.json()) as Status;

        if (!cancelled) {
          setState({ status: order.status, cancelReason: order.cancelReason });
        }
      } catch {
        // A failed poll is not an answer: keep the last state and try again on the next tick.
      }
    }, 2000);

    return () => {
      cancelled = true;
      clearInterval(timer);
    };
  }, [orderId, state.status]);

  return (
    <p>
      Status: <span className={`status ${state.status}`}>{state.status}</span>
      {state.cancelReason ? <span className="meta"> ({state.cancelReason})</span> : null}
    </p>
  );
}
