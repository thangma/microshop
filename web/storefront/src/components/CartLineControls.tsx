"use client";

import { useActionState } from "react";
import { updateCartItem, type ActionState } from "@/app/actions";

const initial: ActionState = {};

/** One line's quantity form, plus the button that sets it to zero and so removes the line. */
export function CartLineControls({ productId, quantity }: { productId: string; quantity: number }) {
  const [state, action, pending] = useActionState(updateCartItem, initial);

  return (
    <form action={action} className="inline">
      <input type="hidden" name="productId" value={productId} />
      <input
        aria-label="Quantity"
        type="number"
        name="quantity"
        min={0}
        max={99}
        defaultValue={quantity}
        style={{ width: "4.5rem" }}
      />
      <button className="secondary" type="submit" disabled={pending}>
        {pending ? "Saving..." : "Update"}
      </button>
      {state.error ? <span className="meta">{state.error}</span> : null}
    </form>
  );
}
