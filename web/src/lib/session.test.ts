import { describe, expect, it, vi } from "vitest";

import { fetchCurrentUser } from "@/lib/session";

const COOKIE = "vagalumi.session=abc";
const BASE = "http://api:8080";

function respond(body: string | null, init: ResponseInit = {}): typeof fetch {
  return vi.fn(async () => new Response(body, init)) as unknown as typeof fetch;
}

describe("fetchCurrentUser", () => {
  it("returns the e-mail the API reports", async () => {
    const user = await fetchCurrentUser({
      cookieHeader: COOKIE,
      fetchImpl: respond(JSON.stringify({ email: "person@example.com" }), { status: 200 }),
      baseUrl: BASE,
    });

    expect(user).toEqual({ email: "person@example.com" });
  });

  it("passes the browser's cookie along, which is the only way the API knows the caller", async () => {
    const fetchImpl = vi.fn(async () => new Response("{}", { status: 401 }));

    await fetchCurrentUser({
      cookieHeader: COOKIE,
      fetchImpl: fetchImpl as unknown as typeof fetch,
      baseUrl: BASE,
    });

    const [, init] = fetchImpl.mock.calls[0] as unknown as [URL, RequestInit];
    expect(new Headers(init.headers).get("cookie")).toBe(COOKIE);
  });

  it("does not call the API at all when there is no cookie", async () => {
    const fetchImpl = vi.fn(async () => new Response("{}"));

    const user = await fetchCurrentUser({
      fetchImpl: fetchImpl as unknown as typeof fetch,
      baseUrl: BASE,
    });

    expect(user).toBeNull();
    expect(fetchImpl).not.toHaveBeenCalled();
  });

  it("reads a 401 as signed out", async () => {
    expect(
      await fetchCurrentUser({
        cookieHeader: COOKIE,
        fetchImpl: respond(null, { status: 401 }),
        baseUrl: BASE,
      }),
    ).toBeNull();
  });

  // Offering the signed-in view while the API is down would show actions that
  // cannot work, and would look like a session that exists.
  it("reads an unreachable API as signed out", async () => {
    const fetchImpl = vi.fn(async () => {
      throw new TypeError("fetch failed");
    });

    expect(
      await fetchCurrentUser({
        cookieHeader: COOKIE,
        fetchImpl: fetchImpl as unknown as typeof fetch,
        baseUrl: BASE,
      }),
    ).toBeNull();
  });

  it.each([
    ["not json at all", "garbage"],
    ["a payload with no email", JSON.stringify({ user: "x" })],
    ["an email that is not a string", JSON.stringify({ email: 42 })],
    ["an empty email", JSON.stringify({ email: "" })],
    ["null", "null"],
  ])("returns null for %s", async (_name, body) => {
    expect(
      await fetchCurrentUser({
        cookieHeader: COOKIE,
        fetchImpl: respond(body, { status: 200 }),
        baseUrl: BASE,
      }),
    ).toBeNull();
  });
});
