"use client";

import { useActionState } from "react";
import { addToCart, type ActionState } from "@/app/actions";

const initial: ActionState = {};

/** The product page's one form: a quantity and the button that puts it in the cart. */
export function AddToCart({ productId }: { productId: string }) {
  const [state, action, pending] = useActionState(addToCart, initial);

  return (
    <form action={action} className="inline">
      <input type="hidden" name="productId" value={productId} />
      <input
        aria-label="Quantity"
        type="number"
        name="quantity"
        min={1}
        max={99}
        defaultValue={1}
        style={{ width: "5rem" }}
      />
      <button type="submit" disabled={pending}>
        {pending ? "Adding..." : "Add to cart"}
      </button>
      {state.error ? <span className="meta">{state.error}</span> : null}
    </form>
  );
}
