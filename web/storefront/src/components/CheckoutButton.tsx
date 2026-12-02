"use client";

import { useActionState } from "react";
import { checkout, type ActionState } from "@/app/actions";
import { useId } from "react";

const initial: ActionState = {};

/** The checkout form. The idempotency key is taken once per render, so a double submit is one order. */
export function CheckoutButton({ disabled }: { disabled: boolean }) {
  const [state, action, pending] = useActionState(checkout, initial);
  const idempotencyKey = useId();

  return (
    <form action={action}>
      <input type="hidden" name="idempotencyKey" value={idempotencyKey} />
      <button type="submit" disabled={disabled || pending}>
        {pending ? "Placing the order..." : "Check out"}
      </button>
      {state.error ? <p className="notice error">{state.error}</p> : null}
    </form>
  );
}
