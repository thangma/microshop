import type { NextConfig } from "next";

/**
 * The storefront talks to one origin, the gateway (docs/INFRA.md section 2). Browsers never call the
 * gateway directly: every page renders on the server, which is what lets the access token stay in
 * the session cookie instead of in the page.
 */
const nextConfig: NextConfig = {
  reactStrictMode: true,
  // The container runs `next start`; no image optimisation service is available in compose.
  images: { unoptimized: true },
};

export default nextConfig;
