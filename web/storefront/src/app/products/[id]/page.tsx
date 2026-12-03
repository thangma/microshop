import Link from "next/link";
import { notFound } from "next/navigation";
import { AddToCart } from "@/components/AddToCart";
import { callGateway, GatewayError } from "@/lib/gateway";
import { formatMoney } from "@/lib/format";
import type { ProductPage } from "@/lib/types";

export const dynamic = "force-dynamic";

/** The product page: the product, and the neighbours the Recommendation service suggests. */
export default async function ProductPageOf({ params }: { params: Promise<{ id: string }> }) {
  const { id } = await params;

  let page: ProductPage;

  try {
    page = await callGateway<ProductPage>(`/bff/web/products/${id}`);
  } catch (error) {
    if (error instanceof GatewayError && error.status === 404) {
      notFound();
    }

    throw error;
  }

  const product = page.product;

  return (
    <>
      <h1>{product.name}</h1>
      <p className="lede">
        {product.category} &middot; {product.sku}
      </p>
      <p className="price">{formatMoney(product.price, product.currency)}</p>
      <p>{product.description}</p>
      <p className="meta">{product.onHand} in stock</p>

      <AddToCart productId={product.id} />

      <h2>You may also like</h2>
      {page.recommendations.length === 0 ? (
        <p className="empty">No recommendations for this product yet.</p>
      ) : (
        <div className="grid">
          {page.recommendations.map((neighbour) => (
            <article className="card" key={neighbour.productId}>
              <h3>
                <Link href={`/products/${neighbour.productId}`}>{neighbour.name}</Link>
              </h3>
              <p className="meta">{neighbour.category}</p>
              <p className="price">{formatMoney(neighbour.price, neighbour.currency)}</p>
            </article>
          ))}
        </div>
      )}
    </>
  );
}
