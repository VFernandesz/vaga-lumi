/**
 * Fetches the antiforgery token the API's filter expects back in a header.
 *
 * Runs in the browser. The cookie half rides along on its own and is `HttpOnly`,
 * so nothing here reads it — this is the other half, handed out by the API to
 * anyone who asks, which is safe precisely because it is useless without the
 * cookie that only the browser can send.
 */
export const CSRF_HEADER = "X-CSRF-TOKEN";

export async function fetchAntiforgeryToken(
  fetchImpl: typeof fetch = fetch,
): Promise<string | null> {
  let response: Response;

  try {
    response = await fetchImpl("/api/auth/antiforgery", { cache: "no-store" });
  } catch {
    return null;
  }

  if (!response.ok) {
    return null;
  }

  try {
    const body: unknown = await response.json();

    // Validated rather than cast: a surprising shape must become null here
    // instead of `undefined` being sent as a header value.
    return typeof body === "object"
      && body !== null
      && "token" in body
      && typeof body.token === "string"
      && body.token.length > 0
      ? body.token
      : null;
  } catch {
    return null;
  }
}
