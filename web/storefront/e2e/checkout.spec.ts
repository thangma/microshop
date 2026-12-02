import { expect, test } from "@playwright/test";

/**
 * P8.2: sign in as alice, add a product, check out, and see the order `Confirmed`.
 *
 * Alice and her password come from the realm (deploy/keycloak/shop-realm.json), which is dev data and
 * the same account `scripts/smoke.sh` uses for the API. That matters here: the smoke test runs before
 * this one and leaves lines in alice's cart and orders for her to see, so the test counts what it
 * finds instead of assuming the shop is untouched.
 */
test("alice signs in, buys a coffee, and sees the order confirmed", async ({ page }) => {
  await page.goto("/");

  // The catalogue must be there before anything else: an empty home page means the gateway answered
  // nothing, and the rest of the test would fail for that reason rather than its own.
  await expect(page.getByRole("heading", { name: "Featured" })).toBeVisible();
  const firstProduct = page.locator(".card h3 a").first();
  await expect(firstProduct).toBeVisible();

  // --- sign in through Keycloak's own form -----------------------------------------------------
  await page.getByRole("button", { name: "Sign in" }).click();
  await expect(page.locator("#username")).toBeVisible();
  await page.locator("#username").fill("alice");
  await page.locator("#password").fill("alice");
  await page.locator("#kc-login").click();

  await expect(page.getByRole("button", { name: "Sign out" })).toBeVisible();

  // --- the product page, and the cart ---------------------------------------------------------
  await firstProduct.click();
  await expect(page.getByRole("button", { name: "Add to cart" })).toBeVisible();
  await page.getByRole("button", { name: "Add to cart" }).click();

  await page.getByRole("link", { name: "Cart" }).click();
  await expect(page.getByRole("heading", { name: "Cart" })).toBeVisible();

  const lines = page.locator("tbody tr");
  const before = await lines.count();

  expect(before, "the cart should hold the product that was just added").toBeGreaterThan(0);

  // --- checkout, and the order's own page ------------------------------------------------------
  await page.getByRole("button", { name: "Check out" }).click();
  await expect(page).toHaveURL(/\/orders\/[0-9a-f-]{36}$/);

  const orderId = /\/orders\/([0-9a-f-]{36})$/.exec(page.url())?.[1] ?? "";

  expect(orderId, "the checkout should redirect to the order it created").toMatch(/^[0-9a-f-]{36}$/);

  // The order page polls until the saga settles it; `Confirmed` is the pass, `Cancelled` is a
  // failure worth reading, so the assertion names both and then pins the one that means success.
  const status = page.locator("span.status");

  await expect(status).toHaveText(/Confirmed|Cancelled/);
  await expect(status).toHaveText("Confirmed");

  // The list sees it too, which is what makes the storefront's own page worth testing.
  await page.getByRole("link", { name: "All orders" }).click();
  await expect(page.getByRole("heading", { name: "Orders" })).toBeVisible();
  await expect(page.locator(`a[href="/orders/${orderId}"]`)).toBeVisible();
});
