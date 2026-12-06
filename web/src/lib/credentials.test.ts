import { describe, expect, it, vi } from "vitest";

import { fetchRebaseCredentialStatus } from "@/lib/credentials";

const BASE = "http://api.test:8080";
const COOKIE = "vagalumi.session=abc";

function respondWith(body: unknown, init: ResponseInit = { status: 200 }) {
  return vi.fn(async () => new Response(JSON.stringify(body), init));
}

describe("fetchRebaseCredentialStatus", () => {
  it("reports a stored token with the date it last worked", async () => {
    const fetchImpl = respondWith({
      configured: true,
      lastValidatedAt: "2026-12-06T12:00:00+00:00",
    });

    const status = await fetchRebaseCredentialStatus({
      cookieHeader: COOKIE,
      fetchImpl: fetchImpl as unknown as typeof fetch,
      baseUrl: BASE,
    });

    expect(status).toEqual({
      configured: true,
      lastValidatedAt: "2026-12-06T12:00:00+00:00",
    });
  });

  it("reports the absence of a token", async () => {
    const fetchImpl = respondWith({ configured: false, lastValidatedAt: null });

    const status = await fetchRebaseCredentialStatus({
      cookieHeader: COOKIE,
      fetchImpl: fetchImpl as unknown as typeof fetch,
      baseUrl: BASE,
    });

    expect(status).toEqual({ configured: false, lastValidatedAt: null });
  });

  it("passes the browser's cookie along, since a server fetch carries none", async () => {
    const fetchImpl = respondWith({ configured: false, lastValidatedAt: null });

    await fetchRebaseCredentialStatus({
      cookieHeader: COOKIE,
      fetchImpl: fetchImpl as unknown as typeof fetch,
      baseUrl: BASE,
    });

    const [url, init] = fetchImpl.mock.calls[0] as unknown as [URL, RequestInit];

    expect(url.toString()).toBe(`${BASE}/me/credentials/rebase`);
    expect((init.headers as Record<string, string>).cookie).toBe(COOKIE);
    expect(init.cache).toBe("no-store");
  });

  it("skips the call when there is no cookie", async () => {
    const fetchImpl = respondWith({ configured: true, lastValidatedAt: null });

    expect(await fetchRebaseCredentialStatus({
      fetchImpl: fetchImpl as unknown as typeof fetch,
      baseUrl: BASE,
    })).toBeNull();

    expect(fetchImpl).not.toHaveBeenCalled();
  });

  /**
   * Null means "unknown", which the screen shows as an error. Returning
   * `configured: false` on a failed call would invite someone to paste a token
   * over one that is already there.
   */
  it.each([401, 500, 503])("answers unknown on %i rather than guessing", async (status) => {
    const fetchImpl = respondWith({}, { status });

    expect(await fetchRebaseCredentialStatus({
      cookieHeader: COOKIE,
      fetchImpl: fetchImpl as unknown as typeof fetch,
      baseUrl: BASE,
    })).toBeNull();
  });

  it("answers unknown when the API cannot be reached", async () => {
    const fetchImpl = vi.fn(async () => {
      throw new Error("network");
    });

    expect(await fetchRebaseCredentialStatus({
      cookieHeader: COOKIE,
      fetchImpl: fetchImpl as unknown as typeof fetch,
      baseUrl: BASE,
    })).toBeNull();
  });

  it.each([
    ["not an object", "nope"],
    ["a missing flag", { lastValidatedAt: null }],
    ["a flag of the wrong type", { configured: "yes" }],
  ])("rejects %s instead of rendering it", async (_name, body) => {
    const fetchImpl = respondWith(body);

    expect(await fetchRebaseCredentialStatus({
      cookieHeader: COOKIE,
      fetchImpl: fetchImpl as unknown as typeof fetch,
      baseUrl: BASE,
    })).toBeNull();
  });

  it("drops a date of the wrong type but keeps the flag", async () => {
    const fetchImpl = respondWith({ configured: true, lastValidatedAt: 1765027200 });

    expect(await fetchRebaseCredentialStatus({
      cookieHeader: COOKIE,
      fetchImpl: fetchImpl as unknown as typeof fetch,
      baseUrl: BASE,
    })).toEqual({ configured: true, lastValidatedAt: null });
  });
});
