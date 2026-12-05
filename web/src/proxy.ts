import { NextResponse, type NextRequest } from "next/server";

/**
 * Builds a per-request Content-Security-Policy.
 *
 * `strict-dynamic` with a fresh nonce is what makes the policy worth having: it
 * means an injected `<script src>` cannot execute even if it reaches the HTML.
 * Next.js reads the nonce back out of this header and applies it to its own
 * scripts and inline styles, so no tag needs to carry it by hand.
 *
 * `'unsafe-eval'` is development-only — React uses `eval` there to rebuild
 * server-side stacks in the browser. Neither React nor Next.js needs it in
 * production.
 */
function contentSecurityPolicy(nonce: string, isDevelopment: boolean): string {
  return [
    "default-src 'self'",
    `script-src 'self' 'nonce-${nonce}' 'strict-dynamic'${isDevelopment ? " 'unsafe-eval'" : ""}`,
    `style-src 'self' 'nonce-${nonce}'`,
    "img-src 'self' blob: data:",
    "font-src 'self'",
    // The browser talks to this app and nowhere else: not to the API, not to
    // the Rebase catalog, not to an LLM provider.
    "connect-src 'self'",
    "object-src 'none'",
    "base-uri 'self'",
    "form-action 'self'",
    "frame-ancestors 'none'",
  ].join("; ");
}

export function proxy(request: NextRequest) {
  const nonce = Buffer.from(crypto.randomUUID()).toString("base64");
  const policy = contentSecurityPolicy(nonce, process.env.NODE_ENV === "development");

  const requestHeaders = new Headers(request.headers);
  requestHeaders.set("x-nonce", nonce);
  requestHeaders.set("Content-Security-Policy", policy);

  const response = NextResponse.next({ request: { headers: requestHeaders } });
  response.headers.set("Content-Security-Policy", policy);

  return response;
}

export const config = {
  matcher: [
    {
      // Static assets and image optimization output do not need a nonce, and
      // prefetches would burn one without ever rendering.
      source: "/((?!_next/static|_next/image|favicon.ico).*)",
      missing: [
        { type: "header", key: "next-router-prefetch" },
        { type: "header", key: "purpose", value: "prefetch" },
      ],
    },
  ],
};
