import Link from "next/link";
import { callGateway } from "@/lib/gateway";
import { formatMoney } from "@/lib/format";
import type { Home } from "@/lib/types";

// Prices, stock and the featured list are read on every request: a cached home page is a shop that
// shows yesterday's catalogue.
export const dynamic = "force-dynamic";

export default async function HomePage() {
  let home: Home;
  let failure: string | null = null;

  try {
    home = await callGateway<Home>("/bff/web/home");
  } catch (error) {
    home = { featured: [], categories: [] };
    failure = error instanceof Error ? error.message : "The catalogue did not answer.";
  }

  return (
    <>
      <h1>Shop</h1>
      <p className="lede">Coffee, equipment and beans, served through the gateway.</p>

      {failure ? <p className="notice error">{failure}</p> : null}

      {home.categories.length > 0 ? (
        <p>
          {home.categories.map((category) => (
            <Link key={category} href={`/search?category=${encodeURIComponent(category)}`}>
              {category}{" "}
            </Link>
          ))}
        </p>
      ) : null}

      <h2>Featured</h2>
      {home.featured.length === 0 ? (
        <p className="empty">The catalogue has nothing to show yet.</p>
      ) : (
        <div className="grid">
          {home.featured.map((product) => (
            <article className="card" key={product.productId}>
              <h3>
                <Link href={`/products/${product.productId}`}>{product.name}</Link>
              </h3>
              <p className="meta">{product.category}</p>
              <p className="price">{formatMoney(product.price, product.currency)}</p>
            </article>
          ))}
        </div>
      )}
    </>
  );
}
