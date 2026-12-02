"use client";

import { useActionState } from "react";
import { applyDiscount, type ActionState } from "@/app/actions";

const initial: ActionState = {};

/** Applies a code such as `WELCOME10`; an empty box clears whatever is on the cart. */
export function DiscountForm({ code }: { code: string | null }) {
  const [state, action, pending] = useActionState(applyDiscount, initial);

  return (
    <form action={action} className="inline">
      <input
        aria-label="Discount code"
        type="text"
        name="code"
        placeholder="WELCOME10"
        defaultValue={code ?? ""}
      />
      <button className="secondary" type="submit" disabled={pending}>
        {pending ? "Applying..." : code ? "Change code" : "Apply code"}
      </button>
      {state.error ? <span className="meta">{state.error}</span> : null}
    </form>
  );
}
