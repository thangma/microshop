import { auth } from "@/lib/auth";

/**
 * The one door to the backend: the gateway's `/bff/web/**` surface (docs/CONTRACTS.md section 2).
 *
 * Calls happen on the server, never in the browser - the access token stays in the session cookie,
 * and the container reaches the gateway by its compose name (`http://gateway:8080`) which no
 * browser could resolve. `GATEWAY_URL` is the single knob, defaulting to the compose service.
 */
const gatewayUrl = process.env.GATEWAY_URL ?? "http://localhost:8080";

/** A non-2xx answer from the gateway, with the problem body's title when there is one. */
export class GatewayError extends Error {
  constructor(
    message: string,
    readonly status: number,
  ) {
    super(message);
    this.name = "GatewayError";
  }
}

type CallOptions = {
  method?: "GET" | "POST" | "PUT" | "DELETE";
  body?: unknown;
  headers?: Record<string, string>;
  /** Send the signed-in customer's token; without one the call is anonymous. */
  asCustomer?: boolean;
};

/**
 * Calls the gateway and returns the parsed body, or throws `GatewayError`. `cache: "no-store"` is
 * deliberate: every page here shows stock, prices and order statuses, and Next would otherwise serve
 * a build-time snapshot of a shop that has since sold out.
 */
export async function callGateway<T>(path: string, options: CallOptions = {}): Promise<T> {
  const headers: Record<string, string> = { accept: "application/json", ...options.headers };

  if (options.body !== undefined) {
    headers["content-type"] = "application/json";
  }

  if (options.asCustomer) {
    const session = await auth();

    if (!session?.accessToken) {
      throw new GatewayError("You are not signed in.", 401);
    }

    headers.authorization = `Bearer ${session.accessToken}`;
  }

  const response = await fetch(`${gatewayUrl}${path}`, {
    method: options.method ?? "GET",
    headers,
    body: options.body === undefined ? undefined : JSON.stringify(options.body),
    cache: "no-store",
  });

  if (!response.ok) {
    throw new GatewayError(await problemTitle(response), response.status);
  }

  if (response.status === 204) {
    return undefined as T;
  }

  return (await response.json()) as T;
}

/** The title of an RFC 7807 body, or the status line when the answer is not a problem document. */
async function problemTitle(response: Response): Promise<string> {
  try {
    const problem = (await response.json()) as { title?: string; detail?: string };

    return problem.detail ?? problem.title ?? `The request failed with ${response.status}.`;
  } catch {
    return `The request failed with ${response.status}.`;
  }
}
