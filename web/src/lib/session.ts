/**
 * Reads who is signed in, from the server.
 *
 * The page asks the API directly rather than through `/api/*`: this runs inside
 * the compose network, so going out to the browser's origin and back would be a
 * round trip for nothing. The browser's cookie has to be passed along by hand —
 * a server-side `fetch` carries no cookie jar.
 */

import { apiBaseUrl } from "@/lib/api";

const TIMEOUT_MS = 2_000;

/**
 * Deliberately only the e-mail. The local user id stays on the server: the page
 * has no use for it, and an id in the markup is an id in a bug report.
 */
export type CurrentUser = { email: string };

type Options = {
  cookieHeader?: string;
  fetchImpl?: typeof fetch;
  baseUrl?: string;
};

export async function fetchCurrentUser(options: Options = {}): Promise<CurrentUser | null> {
  const { cookieHeader, fetchImpl = fetch, baseUrl } = options;

  // No cookie, no session: worth skipping the call, since every anonymous page
  // view would otherwise hit the API to be told the same thing.
  if (!cookieHeader) {
    return null;
  }

  let response: Response;

  try {
    response = await fetchImpl(new URL("/auth/me", apiBaseUrl(baseUrl)), {
      headers: { cookie: cookieHeader },
      cache: "no-store",
      signal: AbortSignal.timeout(TIMEOUT_MS),
    });
  } catch {
    // Treated as signed out. Showing the signed-in view because the API happened
    // to be unreachable would offer actions that cannot work.
    return null;
  }

  if (!response.ok) {
    return null;
  }

  try {
    const body: unknown = await response.json();

    // Validated rather than cast. The value is rendered, so a surprising shape
    // must become null here instead of `undefined` reaching the markup.
    return typeof body === "object"
      && body !== null
      && "email" in body
      && typeof body.email === "string"
      && body.email.length > 0
      ? { email: body.email }
      : null;
  } catch {
    return null;
  }
}
