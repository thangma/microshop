"use server";

import { revalidatePath } from "next/cache";
import { redirect } from "next/navigation";
import { GatewayError, callGateway } from "@/lib/gateway";
import type { Cart, CheckoutResult } from "@/lib/types";

/**
 * The cart and checkout mutations, as server actions: a form posts, the action calls the gateway with
 * the session's token, and the page re-renders from the cart the backend just answered with. Nothing
 * on this side does arithmetic on money - the cart is priced where it is stored (CONTRACTS 2).
 */

/** The outcome of an action, as the page that shows it needs it. */
export type ActionState = { error?: string; orderId?: string };

/** Sets one line's quantity; zero removes it, exactly like `PUT /bff/web/cart/items/{id}`. */
export async function updateCartItem(_previous: ActionState, form: FormData): Promise<ActionState> {
  const productId = String(form.get("productId") ?? "");
  const quantity = Number(form.get("quantity") ?? 0);

  if (!productId || Number.isNaN(quantity) || quantity < 0) {
    return { error: "The quantity is not a number." };
  }

  try {
    await callGateway<Cart>(`/bff/web/cart/items/${productId}`, {
      method: "PUT",
      body: { quantity },
      asCustomer: true,
    });
  } catch (error) {
    return { error: await describe(error) };
  }

  revalidatePath("/cart");

  return {};
}

/** Adds a product from a product page, keeping the quantity the form asked for. */
export async function addToCart(_previous: ActionState, form: FormData): Promise<ActionState> {
  const productId = String(form.get("productId") ?? "");
  const quantity = Number(form.get("quantity") ?? 1);

  if (!productId) {
    return { error: "No product was given." };
  }

  try {
    await callGateway<Cart>(`/bff/web/cart/items/${productId}`, {
      method: "PUT",
      body: { quantity },
      asCustomer: true,
    });
  } catch (error) {
    return { error: await describe(error) };
  }

  revalidatePath("/cart");

  return {};
}

/** Applies a discount code to the cart; an empty code clears it. */
export async function applyDiscount(_previous: ActionState, form: FormData): Promise<ActionState> {
  const code = String(form.get("code") ?? "").trim();

  try {
    await callGateway<Cart>("/bff/web/cart/discount", {
      method: "POST",
      body: { code: code.length === 0 ? null : code },
      asCustomer: true,
    });
  } catch (error) {
    return { error: await describe(error) };
  }

  revalidatePath("/cart");

  return {};
}

/**
 * Checks out and sends the browser to the order page, which is where the status is followed.
 *
 * The `Idempotency-Key` is generated here, once per submission: a double click must not create two
 * orders, and the BFF forwards the header to Core (docs/CONTRACTS.md section 2). A failure keeps the
 * customer on the cart with the reason Core gave.
 */
export async function checkout(_previous: ActionState, form: FormData): Promise<ActionState> {
  const key = String(form.get("idempotencyKey") ?? "");

  try {
    const result = await callGateway<CheckoutResult>("/bff/web/cart/checkout", {
      method: "POST",
      headers: { "idempotency-key": key },
      asCustomer: true,
    });

    revalidatePath("/cart");
    revalidatePath("/orders");

    redirect(`/orders/${result.orderId}`);
  } catch (error) {
    // `redirect` throws to unwind the render, so it must not be turned into an error message.
    if (isRedirect(error)) {
      throw error;
    }

    return { error: await describe(error) };
  }
}

/** A failure the customer can read: the gateway's own words, or the fact that they are not signed in. */
async function describe(error: unknown): Promise<string> {
  if (error instanceof GatewayError) {
    return error.status === 401 ? "Sign in to use the cart." : error.message;
  }

  return error instanceof Error ? error.message : "Something went wrong.";
}

/** Next signals `redirect()` with a special error that must travel up untouched. */
function isRedirect(error: unknown): boolean {
  return error instanceof Error && error.message === "NEXT_REDIRECT";
}
