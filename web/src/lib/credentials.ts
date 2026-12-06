/**
 * Reads whether a Rebase token is stored, from the server.
 *
 * Same shape as `session.ts` and for the same reasons: it runs inside the
 * compose network, so it asks the API directly, and a server-side `fetch` has no
 * cookie jar, so the browser's cookie is passed along by hand.
 *
 * What comes back never includes the token. The API has no route that returns
 * one, so there is nothing here to be careful with — which is the point.
 */

import { apiBaseUrl } from "@/lib/api";

const TIMEOUT_MS = 2_000;

export type RebaseCredentialStatus = {
  configured: boolean;
  lastValidatedAt: string | null;
};

type Options = {
  cookieHeader?: string;
  fetchImpl?: typeof fetch;
  baseUrl?: string;
};

export async function fetchRebaseCredentialStatus(
  options: Options = {},
): Promise<RebaseCredentialStatus | null> {
  const { cookieHeader, fetchImpl = fetch, baseUrl } = options;

  if (!cookieHeader) {
    return null;
  }

  let response: Response;

  try {
    response = await fetchImpl(new URL("/me/credentials/rebase", apiBaseUrl(baseUrl)), {
      headers: { cookie: cookieHeader },
      cache: "no-store",
      signal: AbortSignal.timeout(TIMEOUT_MS),
    });
  } catch {
    // Unknown, not "no token". The screen says so rather than inviting the user
    // to paste a token over one that may already be there.
    return null;
  }

  if (!response.ok) {
    return null;
  }

  try {
    const body: unknown = await response.json();

    if (typeof body !== "object" || body === null || !("configured" in body)) {
      return null;
    }

    if (typeof body.configured !== "boolean") {
      return null;
    }

    const lastValidatedAt =
      "lastValidatedAt" in body && typeof body.lastValidatedAt === "string"
        ? body.lastValidatedAt
        : null;

    return { configured: body.configured, lastValidatedAt };
  } catch {
    return null;
  }
}
