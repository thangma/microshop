import Link from "next/link";
import { auth } from "@/lib/auth";
import { callGateway, GatewayError } from "@/lib/gateway";
import { formatDate, formatMoney } from "@/lib/format";
import type { OrderPage } from "@/lib/types";

export const dynamic = "force-dynamic";

/** The customer's orders, newest first. */
export default async function OrdersPage() {
  const session = await auth();

  if (!session?.accessToken) {
    return (
      <>
        <h1>Orders</h1>
        <p className="notice">Sign in to see your orders.</p>
      </>
    );
  }

  let page: OrderPage = { items: [], total: 0, page: 1, pageSize: 20 };
  let failure: string | null = null;

  try {
    page = await callGateway<OrderPage>("/bff/web/orders", { asCustomer: true });
  } catch (error) {
    failure = error instanceof GatewayError ? error.message : "The orders did not answer.";
  }

  return (
    <>
      <h1>Orders</h1>

      {failure ? <p className="notice error">{failure}</p> : null}

      {page.items.length === 0 ? (
        <p className="empty">No orders yet.</p>
      ) : (
        <table>
          <thead>
            <tr>
              <th>Order</th>
              <th>Placed</th>
              <th>Status</th>
              <th>Total</th>
            </tr>
          </thead>
          <tbody>
            {page.items.map((order) => (
              <tr key={order.orderId}>
                <td>
                  <Link href={`/orders/${order.orderId}`}>{order.orderId.slice(0, 8)}</Link>
                </td>
                <td>{formatDate(order.createdAt)}</td>
                <td>
                  <span className={`status ${order.status}`}>{order.status}</span>
                </td>
                <td>{formatMoney(order.total, order.currency)}</td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
    </>
  );
}
