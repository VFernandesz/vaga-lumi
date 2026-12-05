/**
 * The only module that talks to the Vaga.Lumi API.
 *
 * This runs on the server, never in the browser. `API_BASE_URL` is deliberately
 * not a `NEXT_PUBLIC_*` variable: the browser must reach `web` and nothing else,
 * which is the whole point of the BFF shape described in docs/ARCHITECTURE.md.
 */

const DEFAULT_API_BASE_URL = "http://api:8080";
const HEALTH_TIMEOUT_MS = 2_000;

/**
 * A bounded vocabulary. The API's response body is never rendered as-is, so a
 * surprising payload cannot reach the page even as escaped text.
 */
export type ApiHealth = "healthy" | "unhealthy" | "unreachable";

export function apiBaseUrl(configured: string | undefined = process.env.API_BASE_URL): string {
  const trimmed = configured?.trim();
  return trimmed ? trimmed : DEFAULT_API_BASE_URL;
}

export async function fetchApiHealth(
  options: { fetchImpl?: typeof fetch; baseUrl?: string } = {},
): Promise<ApiHealth> {
  const { fetchImpl = fetch, baseUrl } = options;

  let response: Response;
  try {
    response = await fetchImpl(new URL("/health/live", apiBaseUrl(baseUrl)), {
      cache: "no-store",
      signal: AbortSignal.timeout(HEALTH_TIMEOUT_MS),
    });
  } catch {
    // Swallowed on purpose. Why an internal service failed is not the browser's
    // business, and the message can carry the internal hostname or port.
    return "unreachable";
  }

  if (!response.ok) {
    return "unhealthy";
  }

  const body = (await response.text()).trim();
  return body === "Healthy" ? "healthy" : "unhealthy";
}
