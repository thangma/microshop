import Link from "next/link";
import { callGateway } from "@/lib/gateway";
import { formatMoney } from "@/lib/format";
import type { SearchResponse } from "@/lib/types";

export const dynamic = "force-dynamic";

/** `GET /bff/web/search`, which is the Search service behind the gateway, not the catalogue. */
export default async function SearchPage({
  searchParams,
}: {
  searchParams: Promise<{ q?: string; category?: string; page?: string }>;
}) {
  const params = await searchParams;
  const q = params.q?.trim() ?? "";
  const category = params.category?.trim() ?? "";
  const page = Math.max(Number(params.page ?? "1") || 1, 1);

  const query = new URLSearchParams({ page: String(page), pageSize: "20" });

  if (q) {
    query.set("q", q);
  }

  if (category) {
    query.set("category", category);
  }

  let result: SearchResponse = { items: [], total: 0 };
  let failure: string | null = null;

  try {
    result = await callGateway<SearchResponse>(`/bff/web/search?${query.toString()}`);
  } catch (error) {
    failure = error instanceof Error ? error.message : "The search did not answer.";
  }

  return (
    <>
      <h1>Search</h1>
      <form className="inline" action="/search" method="get">
        <input type="search" name="q" defaultValue={q} placeholder="coffee" aria-label="Search" />
        <button type="submit">Search</button>
      </form>

      {failure ? <p className="notice error">{failure}</p> : null}

      <h2>
        {result.total} {result.total === 1 ? "result" : "results"}
        {category ? ` in ${category}` : ""}
        {q ? ` for "${q}"` : ""}
      </h2>

      {result.items.length === 0 ? (
        <p className="empty">Nothing matched.</p>
      ) : (
        <div className="grid">
          {result.items.map((hit) => (
            <article className="card" key={hit.productId}>
              <h3>
                <Link href={`/products/${hit.productId}`}>{hit.name}</Link>
              </h3>
              <p className="meta">{hit.sku}</p>
              <p className="price">{formatMoney(hit.price, hit.currency)}</p>
            </article>
          ))}
        </div>
      )}

      {result.total > result.items.length ? (
        <p>
          {page > 1 ? (
            <Link href={{ pathname: "/search", query: { q, category, page: page - 1 } }}>
              Previous page
            </Link>
          ) : null}{" "}
          {result.items.length === 20 ? (
            <Link href={{ pathname: "/search", query: { q, category, page: page + 1 } }}>
              Next page
            </Link>
          ) : null}
        </p>
      ) : null}
    </>
  );
}
