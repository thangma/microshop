import Link from "next/link";
import { CartLineControls } from "@/components/CartLineControls";
import { CheckoutButton } from "@/components/CheckoutButton";
import { DiscountForm } from "@/components/DiscountForm";
import { auth } from "@/lib/auth";
import { callGateway, GatewayError } from "@/lib/gateway";
import { formatMoney } from "@/lib/format";
import type { Cart } from "@/lib/types";

export const dynamic = "force-dynamic";

/** The cart, priced by the backend: this page formats money, it never adds it up. */
export default async function CartPage() {
  const session = await auth();

  if (!session?.accessToken) {
    return (
      <>
        <h1>Cart</h1>
        <p className="notice">Sign in to use the cart.</p>
      </>
    );
  }

  let cart: Cart | null = null;
  let failure: string | null = null;

  try {
    cart = await callGateway<Cart>("/bff/web/cart", { asCustomer: true });
  } catch (error) {
    failure =
      error instanceof GatewayError ? error.message : "The cart did not answer.";
  }

  return (
    <>
      <h1>Cart</h1>

      {failure ? <p className="notice error">{failure}</p> : null}

      {cart && cart.items.length === 0 ? (
        <>
          <p className="empty">Your cart is empty.</p>
          <Link href="/search">Browse the catalogue</Link>
        </>
      ) : null}

      {cart && cart.items.length > 0 ? (
        <>
          <table>
            <thead>
              <tr>
                <th>Product</th>
                <th>Unit price</th>
                <th>Quantity</th>
                <th>Line total</th>
              </tr>
            </thead>
            <tbody>
              {cart.items.map((item) => (
                <tr key={item.productId}>
                  <td>
                    <Link href={`/products/${item.productId}`}>{item.name}</Link>
                  </td>
                  <td>{formatMoney(item.unitPrice, item.currency)}</td>
                  <td>
                    <CartLineControls productId={item.productId} quantity={item.quantity} />
                  </td>
                  <td>{formatMoney(item.lineTotal, item.currency)}</td>
                </tr>
              ))}
            </tbody>
          </table>

          <div className="totals">
            <div>
              Subtotal: <span className="price">{formatMoney(cart.subtotal, cart.currency)}</span>
            </div>
            {cart.discountAmount > 0 ? (
              <div>
                Discount {cart.discountCode}:{" "}
                <span className="price">-{formatMoney(cart.discountAmount, cart.currency)}</span>
              </div>
            ) : null}
            <div>
              Total: <span className="price">{formatMoney(cart.total, cart.currency)}</span>
            </div>
          </div>

          <h2>Discount code</h2>
          <DiscountForm code={cart.discountCode} />

          <h2>Checkout</h2>
          <CheckoutButton disabled={cart.status !== "Open"} />
        </>
      ) : null}
    </>
  );
}
