import Link from "next/link";

/** A product or an order that is not there: the API said 404, so this page says so too. */
export default function NotFound() {
  return (
    <>
      <h1>Not found</h1>
      <p className="lede">This product or order does not exist.</p>
      <Link href="/">Back to the shop</Link>
    </>
  );
}
