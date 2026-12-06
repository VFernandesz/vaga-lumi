/**
 * Forwards a browser request to the Vaga.Lumi API.
 *
 * The browser reaches one origin — this app — and `/api/*` is relayed to the API
 * inside the compose network (docs/adr/0004). A route handler rather than a
 * `next.config.ts` rewrite, because the API builds the OAuth `redirect_uri` from
 * the forwarded scheme and host: that header chain is the thing ADR 0004 calls
 * out as the first to get right, so it is set here explicitly instead of left to
 * whatever the framework happens to do.
 */

import { apiBaseUrl } from "@/lib/api";

/**
 * Headers that describe one hop and must not be relayed to the next.
 * `content-length` goes too: the body may be re-framed on the way out.
 */
const HOP_BY_HOP = new Set([
  "connection",
  "keep-alive",
  "proxy-authenticate",
  "proxy-authorization",
  "te",
  "trailer",
  "transfer-encoding",
  "upgrade",
  "host",
  "content-length",
]);

/**
 * `fetch` decodes the body, so relaying the upstream encoding would describe the
 * bytes wrongly and the browser would fail to read a response that arrived fine.
 */
const DROPPED_FROM_RESPONSE = new Set([
  ...HOP_BY_HOP,
  "content-encoding",
]);

/** Methods with no body to forward. */
const BODYLESS = new Set(["GET", "HEAD"]);

/**
 * Where a request for `/api/<path>` is sent.
 *
 * This is a deliberate full passthrough of the API surface: anything the API
 * routes, the browser can ask for. So the property that matters is not which
 * path is reached — it is that the request never leaves the API origin, which
 * `new URL` guarantees by resolving against the base.
 *
 * The segments arrive already split and percent-decoded by Next. Each is
 * re-encoded on its own so a segment cannot smuggle in a `?` and add a query
 * the caller did not send, and `.`/`..` are dropped so a path that URL
 * normalisation would rewrite never reaches the API or the logs.
 */
export function buildTargetUrl(segments: string[], search: string, baseUrl?: string): URL {
  const base = apiBaseUrl(baseUrl);
  const path = segments
    .filter((segment) => segment.length > 0 && segment !== "." && segment !== "..")
    .map((segment) => encodeURIComponent(segment))
    .join("/");

  const target = new URL(`/${path}`, base.endsWith("/") ? base : `${base}/`);
  target.search = search;

  return target;
}

/**
 * The headers to send upstream.
 *
 * `x-forwarded-*` prefers what arrived: if this app is itself behind a proxy that
 * terminates TLS, that proxy knows the browser's scheme and this process does
 * not. Only when nothing arrived are they derived from the incoming request,
 * which is the plain `docker compose up` case.
 */
export function buildRequestHeaders(incoming: Headers, requestUrl: URL): Headers {
  const headers = new Headers();

  for (const [name, value] of incoming) {
    if (!HOP_BY_HOP.has(name.toLowerCase())) {
      headers.set(name, value);
    }
  }

  headers.set(
    "x-forwarded-proto",
    incoming.get("x-forwarded-proto") ?? requestUrl.protocol.replace(":", ""),
  );
  headers.set(
    "x-forwarded-host",
    incoming.get("x-forwarded-host") ?? incoming.get("host") ?? requestUrl.host,
  );

  return headers;
}

/**
 * The headers to send back to the browser.
 *
 * `Set-Cookie` is copied entry by entry: several cookies can arrive in one
 * response — the session and the antiforgery cookie do — and folding them into a
 * single comma-joined header loses all but the first for the browser.
 */
export function buildResponseHeaders(upstream: Headers): Headers {
  const headers = new Headers();

  for (const [name, value] of upstream) {
    if (!DROPPED_FROM_RESPONSE.has(name.toLowerCase()) && name.toLowerCase() !== "set-cookie") {
      headers.set(name, value);
    }
  }

  for (const cookie of upstream.getSetCookie()) {
    headers.append("set-cookie", cookie);
  }

  return headers;
}

export async function proxyToApi(
  request: Request,
  segments: string[],
  options: { fetchImpl?: typeof fetch; baseUrl?: string } = {},
): Promise<Response> {
  const { fetchImpl = fetch, baseUrl } = options;

  const requestUrl = new URL(request.url);
  const target = buildTargetUrl(segments, requestUrl.search, baseUrl);

  let upstream: Response;

  try {
    upstream = await fetchImpl(target, {
      method: request.method,
      headers: buildRequestHeaders(request.headers, requestUrl),
      body: BODYLESS.has(request.method) ? undefined : request.body,
      // The API answers the login route with a redirect to GitHub, and the
      // callback with a redirect back. Following them here would resolve them
      // server-side and the browser would never see them — nor set the cookies
      // that come with them.
      redirect: "manual",
      cache: "no-store",
      // Required by undici whenever a stream is sent as the body.
      duplex: "half",
    } as RequestInit);
  } catch {
    // Why an internal service failed is not the browser's business, and the
    // message can carry the internal hostname and port.
    return new Response(null, { status: 502 });
  }

  return new Response(upstream.body, {
    status: upstream.status,
    statusText: upstream.statusText,
    headers: buildResponseHeaders(upstream.headers),
  });
}
