import { proxyToApi } from "@/lib/proxy-api";

/**
 * Relays `/api/*` to the API. See src/lib/proxy-api.ts for why this is a route
 * handler and not a rewrite.
 *
 * Every method is spelled out rather than exported from a loop: an unlisted
 * method answers 405 from Next, which is the safe default. A `TRACE` or an
 * unexpected verb never reaches the API.
 */
type Context = { params: Promise<{ path: string[] }> };

async function handle(request: Request, context: Context): Promise<Response> {
  const { path } = await context.params;

  return proxyToApi(request, path);
}

export const GET = handle;
export const HEAD = handle;
export const POST = handle;
export const PUT = handle;
export const PATCH = handle;
export const DELETE = handle;

// No route segment config here. The app runs with cacheComponents, under which a
// route handler is per-request unless it opts in with "use cache" — and
// "force-dynamic" is rejected outright. This proxy must never be cached: one
// user's response served to another is exactly what a shared cache would do.
