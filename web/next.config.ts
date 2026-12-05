import type { NextConfig } from "next";

/**
 * Headers that do not vary per request. The Content-Security-Policy is not here
 * — it carries a per-request nonce and is set in src/proxy.ts.
 *
 * Strict-Transport-Security is deliberately absent: the app is served over HTTP
 * on loopback today. It belongs with the TLS setup in phase 1, where `Secure`
 * cookies will require HTTPS anyway.
 */
const securityHeaders = [
  { key: "X-Content-Type-Options", value: "nosniff" },
  { key: "Referrer-Policy", value: "no-referrer" },
  // Redundant with `frame-ancestors 'none'`, kept for browsers that honour only this.
  { key: "X-Frame-Options", value: "DENY" },
  { key: "Permissions-Policy", value: "camera=(), microphone=(), geolocation=()" },
];

const nextConfig: NextConfig = {
  // Produces .next/standalone, which the Dockerfile runs without node_modules.
  output: "standalone",
  // Drops `X-Powered-By: Next.js`: no free version disclosure.
  poweredByHeader: false,
  cacheComponents: true,
  partialPrefetching: true,
  turbopack: {
    rules: {
      "*.css": {
        loaders: ["@tailwindcss/turbopack"],
        as: "*.css",
      },
    },
  },
  async headers() {
    return [{ source: "/:path*", headers: securityHeaders }];
  },
};

export default nextConfig;
