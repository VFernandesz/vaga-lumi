import { describe, expect, it, vi } from "vitest";

import { CSRF_HEADER, fetchAntiforgeryToken } from "@/lib/antiforgery";

function respondWith(body: unknown, init: ResponseInit = { status: 200 }) {
  return vi.fn(async () => new Response(JSON.stringify(body), init));
}

describe("fetchAntiforgeryToken", () => {
  it("returns the token the API issued", async () => {
    const fetchImpl = respondWith({ token: "a-real-token" });

    expect(await fetchAntiforgeryToken(fetchImpl as unknown as typeof fetch))
      .toBe("a-real-token");
  });

  it("asks the API through the single origin, uncached", async () => {
    const fetchImpl = respondWith({ token: "a-real-token" });

    await fetchAntiforgeryToken(fetchImpl as unknown as typeof fetch);

    const [url, init] = fetchImpl.mock.calls[0] as unknown as [string, RequestInit];

    expect(url).toBe("/api/auth/antiforgery");
    expect(init.cache).toBe("no-store");
  });

  it.each([
    ["an empty token", { token: "" }],
    ["a token of the wrong type", { token: 42 }],
    ["no token at all", {}],
    ["not an object", "token"],
  ])("returns null for %s rather than sending it as a header", async (_name, body) => {
    const fetchImpl = respondWith(body);

    expect(await fetchAntiforgeryToken(fetchImpl as unknown as typeof fetch)).toBeNull();
  });

  it.each([401, 500])("returns null on %i", async (status) => {
    const fetchImpl = respondWith({ token: "ignored" }, { status });

    expect(await fetchAntiforgeryToken(fetchImpl as unknown as typeof fetch)).toBeNull();
  });

  it("returns null when the request throws", async () => {
    const fetchImpl = vi.fn(async () => {
      throw new Error("offline");
    });

    expect(await fetchAntiforgeryToken(fetchImpl as unknown as typeof fetch)).toBeNull();
  });

  it("names the header the API's filter reads", () => {
    expect(CSRF_HEADER).toBe("X-CSRF-TOKEN");
  });
});
