import { defineConfig, devices } from "@playwright/test";

/**
 * The browser test of docs/TESTING.md section 6: one customer, one order, all the way through the
 * shop. It runs against the stack the compose file starts - nothing here boots a server - so the
 * `baseURL` is the storefront's published port and `STOREFRONT_URL` is the only knob.
 */
export default defineConfig({
  testDir: "./e2e",
  // A checkout is a saga: stock is reserved and payment authorised before the order says
  // `Confirmed`, so the test waits up to two minutes rather than a web page's four seconds.
  timeout: 180_000,
  expect: { timeout: 120_000 },
  fullyParallel: false,
  workers: 1,
  retries: 0,
  forbidOnly: !!process.env.CI,
  reporter: [["list"]],
  use: {
    baseURL: process.env.STOREFRONT_URL ?? "http://localhost:3000",
    trace: "retain-on-failure",
    screenshot: "only-on-failure",
    video: "off",
  },
  projects: [{ name: "chromium", use: { ...devices["Desktop Chrome"] } }],
});
