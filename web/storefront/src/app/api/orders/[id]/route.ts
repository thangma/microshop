import { auth } from "@/lib/auth";
import { callGateway, GatewayError } from "@/lib/gateway";
import type { Order } from "@/lib/types";

/**
 * The order page's poller. It exists because the browser must not call the gateway directly: the
 * access token lives in the session cookie on this origin, and the gateway is a compose service the
 * browser cannot resolve.
 */
export async function GET(_request: Request, { params }: { params: Promise<{ id: string }> }) {
  const session = await auth();

  if (!session?.accessToken) {
    return Response.json({ error: "not signed in" }, { status: 401 });
  }

  const { id } = await params;

  try {
    const order = await callGateway<Order>(`/bff/web/orders/${id}`, { asCustomer: true });

    return Response.json({ status: order.status, cancelReason: order.cancelReason });
  } catch (error) {
    const status = error instanceof GatewayError ? error.status : 502;

    return Response.json({ error: "the order could not be read" }, { status });
  }
}
