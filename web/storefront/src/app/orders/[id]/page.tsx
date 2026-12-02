import Link from "next/link";
import { notFound } from "next/navigation";
import { OrderStatus } from "@/components/OrderStatus";
import { auth } from "@/lib/auth";
import { callGateway, GatewayError } from "@/lib/gateway";
import { formatDate, formatMoney } from "@/lib/format";
import type { Order } from "@/lib/types";

export const dynamic = "force-dynamic";

/** One order: what it contains, what it costs, and the status the poller follows. */
export default async function OrderPage({ params }: { params: Promise<{ id: string }> }) {
  const session = await auth();

  if (!session?.accessToken) {
    return (
      <>
        <h1>Order</h1>
        <p className="notice">Sign in to see your orders.</p>
      </>
    );
  }

  const { id } = await params;

  let order: Order;

  try {
    order = await callGateway<Order>(`/bff/web/orders/${id}`, { asCustomer: true });
  } catch (error) {
    if (error instanceof GatewayError && error.status === 404) {
      notFound();
    }

    throw error;
  }

  return (
    <>
      <h1>Order {order.orderId.slice(0, 8)}</h1>
      <p className="lede">Placed {formatDate(order.createdAt)}</p>

      <OrderStatus
        orderId={order.orderId}
        initialStatus={order.status}
        initialReason={order.cancelReason}
      />

      <table>
        <thead>
          <tr>
            <th>Product</th>
            <th>Quantity</th>
            <th>Unit price</th>
          </tr>
        </thead>
        <tbody>
          {order.lines.map((line) => (
            <tr key={line.productId}>
              <td>
                <Link href={`/products/${line.productId}`}>{line.productId.slice(0, 8)}</Link>
              </td>
              <td>{line.quantity}</td>
              <td>{formatMoney(line.unitPrice, order.currency)}</td>
            </tr>
          ))}
        </tbody>
      </table>

      <div className="totals">
        <div>
          Subtotal: <span className="price">{formatMoney(order.subtotal, order.currency)}</span>
        </div>
        {order.discountAmount > 0 ? (
          <div>
            Discount: <span className="price">-{formatMoney(order.discountAmount, order.currency)}</span>
          </div>
        ) : null}
        <div>
          Total: <span className="price">{formatMoney(order.total, order.currency)}</span>
        </div>
      </div>

      <p>
        <Link href="/orders">All orders</Link>
      </p>
    </>
  );
}
