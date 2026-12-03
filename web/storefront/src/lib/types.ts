/**
 * The shapes the storefront reads, mirroring docs/CONTRACTS.md section 2. They are the BFF's, not
 * Core's: the storefront talks to one origin and never to a service behind it.
 */

/** One product as the BFF Web lists it (`WebProductSummary`). */
export type ProductSummary = {
  productId: string;
  sku: string;
  name: string;
  category: string;
  price: number;
  currency: string;
};

/** `GET /bff/web/home`. */
export type Home = {
  featured: ProductSummary[];
  categories: string[];
};

/** A product page: the product and up to five neighbours, empty when Recommendation is down. */
export type ProductPage = {
  product: ProductDetail;
  recommendations: ProductSummary[];
};

/** The `ProductDto` of the catalogue, as the product page receives it. */
export type ProductDetail = {
  id: string;
  sku: string;
  name: string;
  description: string;
  category: string;
  price: number;
  currency: string;
  onHand: number;
};

/** `GET /bff/web/products`: a page of the catalogue. */
export type ProductPageOfCatalogue = {
  items: ProductDetail[];
  total: number;
  page: number;
  pageSize: number;
};

/** One search hit (`ProductSearchItem`). */
export type SearchItem = {
  productId: string;
  sku: string;
  name: string;
  price: number;
  currency: string;
  score: number;
};

/** `GET /bff/web/search`. */
export type SearchResponse = { items: SearchItem[]; total: number };

/** One cart line (`CartItemDto`). */
export type CartItem = {
  productId: string;
  sku: string;
  name: string;
  unitPrice: number;
  quantity: number;
  lineTotal: number;
  currency: string;
};

/** `GET /bff/web/cart`: money is derived from the lines on every read. */
export type Cart = {
  cartId: string;
  status: string;
  items: CartItem[];
  subtotal: number;
  discountCode: string | null;
  discountAmount: number;
  total: number;
  currency: string;
  itemCount: number;
};

/** One order line (`OrderLineDto`). */
export type OrderLine = { productId: string; quantity: number; unitPrice: number };

/** `GET /bff/web/orders/{id}`: `status` is `Pending`, `Confirmed` or `Cancelled`. */
export type Order = {
  orderId: string;
  status: string;
  cancelReason: string | null;
  lines: OrderLine[];
  subtotal: number;
  discountAmount: number;
  total: number;
  currency: string;
  createdAt: string;
};

/** `GET /bff/web/orders`: newest first. */
export type OrderPage = { items: Order[]; total: number; page: number; pageSize: number };

/** The body of `POST /bff/web/cart/checkout`. */
export type CheckoutResult = { orderId: string };
