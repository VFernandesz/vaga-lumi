import { describe, expect, it, vi } from "vitest";

import { apiBaseUrl, fetchApiHealth } from "./api";

function respondWith(body: string, init: ResponseInit = {}): typeof fetch {
  return vi.fn(async () => new Response(body, init)) as unknown as typeof fetch;
}

describe("apiBaseUrl", () => {
  it("falls back to the compose service name when unset", () => {
    expect(apiBaseUrl(undefined)).toBe("http://api:8080");
    expect(apiBaseUrl("")).toBe("http://api:8080");
  });

  it("prefers the configured value", () => {
    expect(apiBaseUrl("http://127.0.0.1:8080")).toBe("http://127.0.0.1:8080");
  });

  it("treats a blank value as unset", () => {
    expect(apiBaseUrl("   ")).toBe("http://api:8080");
  });
});

describe("fetchApiHealth", () => {
  it("reports healthy when the API answers Healthy", async () => {
    const fetchImpl = respondWith("Healthy");

    await expect(fetchApiHealth({ fetchImpl, baseUrl: "http://api.test:9000" })).resolves.toBe("healthy");
  });

  it("asks the liveness endpoint of the configured API", async () => {
    const fetchImpl = respondWith("Healthy");

    await fetchApiHealth({ fetchImpl, baseUrl: "http://api.test:9000" });

    const [url] = vi.mocked(fetchImpl).mock.calls[0];
    expect(String(url)).toBe("http://api.test:9000/health/live");
  });

  it("reports unhealthy when the API answers an error status", async () => {
    const fetchImpl = respondWith("Unhealthy", { status: 503 });

    await expect(fetchApiHealth({ fetchImpl, baseUrl: "http://api.test:9000" })).resolves.toBe("unhealthy");
  });

  it("reports unhealthy when the body is not a status it knows", async () => {
    const fetchImpl = respondWith("<html>proxy error</html>");

    await expect(fetchApiHealth({ fetchImpl, baseUrl: "http://api.test:9000" })).resolves.toBe("unhealthy");
  });

  it("reports unreachable when the API cannot be reached", async () => {
    const fetchImpl = vi.fn(async () => {
      throw new TypeError("fetch failed: getaddrinfo ENOTFOUND api");
    }) as unknown as typeof fetch;

    await expect(fetchApiHealth({ fetchImpl, baseUrl: "http://api.test:9000" })).resolves.toBe("unreachable");
  });

  it("never leaks the failure reason to its caller", async () => {
    const secretish = "connect ECONNREFUSED 10.0.0.5:8080";
    const fetchImpl = vi.fn(async () => {
      throw new Error(secretish);
    }) as unknown as typeof fetch;

    const result = await fetchApiHealth({ fetchImpl, baseUrl: "http://api.test:9000" });

    expect(result).toBe("unreachable");
    expect(result).not.toContain("10.0.0.5");
  });
});
