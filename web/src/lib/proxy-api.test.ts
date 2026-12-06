import { describe, expect, it, vi } from "vitest";

import {
  buildRequestHeaders,
  buildResponseHeaders,
  buildTargetUrl,
  proxyToApi,
} from "@/lib/proxy-api";

const BASE = "http://api:8080";

describe("buildTargetUrl", () => {
  it("puts the segments under the API base and keeps the query string", () => {
    const target = buildTargetUrl(["auth", "login"], "?returnUrl=%2Fvagas", BASE);

    expect(target.toString()).toBe("http://api:8080/auth/login?returnUrl=%2Fvagas");
  });

  it("ignores empty segments", () => {
    expect(buildTargetUrl(["auth", "", "me"], "", BASE).pathname).toBe("/auth/me");
  });

  // A segment is attacker-controlled: it is whatever came after /api/ in the URL.
  // The proxy is a full passthrough of the API surface, so the guarantee is not
  // about which path is reached but that the origin never changes.
  it("cannot be walked out of the API origin", () => {
    for (const segments of [
      ["..", "..", "etc", "passwd"],
      ["..", "..", ".."],
      ["%2e%2e", "admin"],
    ]) {
      expect(buildTargetUrl(segments, "", BASE).origin).toBe("http://api:8080");
    }
  });

  it("drops dot segments, so no path is rewritten by normalisation on the way", () => {
    expect(buildTargetUrl(["..", "auth", ".", "me"], "", BASE).pathname).toBe("/auth/me");
  });

  it("encodes a segment so it cannot add a path or a query of its own", () => {
    const target = buildTargetUrl(["auth/../../admin"], "", BASE);

    expect(target.pathname).toBe("/auth%2F..%2F..%2Fadmin");

    const sneaky = buildTargetUrl(["me?admin=1"], "", BASE);

    expect(sneaky.search).toBe("");
    expect(sneaky.pathname).toBe("/me%3Fadmin%3D1");
  });

  it("works whether or not the configured base ends in a slash", () => {
    expect(buildTargetUrl(["auth", "me"], "", "http://api:8080/").pathname).toBe("/auth/me");
    expect(buildTargetUrl(["auth", "me"], "", "http://api:8080").pathname).toBe("/auth/me");
  });
});

describe("buildRequestHeaders", () => {
  // The API builds the OAuth redirect_uri from these, so getting them wrong sends
  // the user back to the wrong place after GitHub.
  it("derives the forwarded scheme and host from the request when none arrived", () => {
    const headers = buildRequestHeaders(
      new Headers({ host: "localhost:3000", accept: "application/json" }),
      new URL("http://localhost:3000/api/auth/login"),
    );

    expect(headers.get("x-forwarded-proto")).toBe("http");
    expect(headers.get("x-forwarded-host")).toBe("localhost:3000");
    expect(headers.get("accept")).toBe("application/json");
  });

  it("keeps what an outer proxy already reported", () => {
    const headers = buildRequestHeaders(
      new Headers({
        host: "web:3000",
        "x-forwarded-proto": "https",
        "x-forwarded-host": "vagalumi.example",
      }),
      new URL("http://web:3000/api/auth/login"),
    );

    // The outer proxy terminated TLS; this process only ever sees http.
    expect(headers.get("x-forwarded-proto")).toBe("https");
    expect(headers.get("x-forwarded-host")).toBe("vagalumi.example");
  });

  it("does not relay the host or hop-by-hop headers", () => {
    const headers = buildRequestHeaders(
      new Headers({
        host: "localhost:3000",
        connection: "keep-alive",
        "content-length": "12",
      }),
      new URL("http://localhost:3000/api/auth/me"),
    );

    expect(headers.get("host")).toBeNull();
    expect(headers.get("connection")).toBeNull();
    expect(headers.get("content-length")).toBeNull();
  });

  it("relays the cookie header, which is how the session reaches the API", () => {
    const headers = buildRequestHeaders(
      new Headers({ host: "localhost:3000", cookie: "vagalumi.session=abc" }),
      new URL("http://localhost:3000/api/auth/me"),
    );

    expect(headers.get("cookie")).toBe("vagalumi.session=abc");
  });
});

describe("buildResponseHeaders", () => {
  // Login sets the session cookie and the antiforgery cookie in one response.
  // Folding them into one header would lose all but the first.
  it("keeps every Set-Cookie separately", () => {
    const upstream = new Headers();
    upstream.append("set-cookie", "vagalumi.session=a; Path=/; HttpOnly; Secure; SameSite=Lax");
    upstream.append("set-cookie", "vagalumi.antiforgery=b; Path=/; Secure; SameSite=Lax");

    const headers = buildResponseHeaders(upstream);

    expect(headers.getSetCookie()).toHaveLength(2);
    expect(headers.getSetCookie()[0]).toContain("vagalumi.session=a");
    expect(headers.getSetCookie()[1]).toContain("vagalumi.antiforgery=b");
  });

  it("preserves the cookie attributes that make the session safe", () => {
    const upstream = new Headers();
    upstream.append("set-cookie", "vagalumi.session=a; Path=/; HttpOnly; Secure; SameSite=Lax");

    const [cookie] = buildResponseHeaders(upstream).getSetCookie();

    expect(cookie).toContain("HttpOnly");
    expect(cookie).toContain("Secure");
    expect(cookie).toContain("SameSite=Lax");
  });

  it("keeps Location, so a redirect still reaches the browser", () => {
    const headers = buildResponseHeaders(
      new Headers({ location: "https://github.com/login/oauth/authorize?client_id=x" }),
    );

    expect(headers.get("location")).toBe(
      "https://github.com/login/oauth/authorize?client_id=x",
    );
  });

  // fetch already decoded the body, so relaying the encoding describes the bytes
  // wrongly and the browser fails on a response that arrived intact.
  it("drops content-encoding and content-length", () => {
    const headers = buildResponseHeaders(
      new Headers({ "content-encoding": "gzip", "content-length": "42", "content-type": "application/json" }),
    );

    expect(headers.get("content-encoding")).toBeNull();
    expect(headers.get("content-length")).toBeNull();
    expect(headers.get("content-type")).toBe("application/json");
  });
});

describe("proxyToApi", () => {
  it("forwards the method and the target path", async () => {
    const fetchImpl = vi.fn(async () => new Response(null, { status: 204 }));

    await proxyToApi(
      new Request("http://localhost:3000/api/auth/logout", { method: "POST" }),
      ["auth", "logout"],
      { fetchImpl: fetchImpl as unknown as typeof fetch, baseUrl: BASE },
    );

    const [url, init] = fetchImpl.mock.calls[0] as unknown as [URL, RequestInit];
    expect(url.toString()).toBe("http://api:8080/auth/logout");
    expect(init.method).toBe("POST");
  });

  // The login route answers 302 to GitHub. Following it here would resolve it
  // server-side and the browser would never be sent anywhere.
  it("does not follow redirects and passes the Location through", async () => {
    const fetchImpl = vi.fn(
      async () =>
        new Response(null, {
          status: 302,
          headers: { location: "https://github.com/login/oauth/authorize?client_id=x" },
        }),
    );

    const response = await proxyToApi(
      new Request("http://localhost:3000/api/auth/login"),
      ["auth", "login"],
      { fetchImpl: fetchImpl as unknown as typeof fetch, baseUrl: BASE },
    );

    const [, init] = fetchImpl.mock.calls[0] as unknown as [URL, RequestInit];
    expect(init.redirect).toBe("manual");
    expect(response.status).toBe(302);
    expect(response.headers.get("location")).toBe(
      "https://github.com/login/oauth/authorize?client_id=x",
    );
  });

  it("sends no body on a GET", async () => {
    const fetchImpl = vi.fn(async () => new Response("{}", { status: 200 }));

    await proxyToApi(new Request("http://localhost:3000/api/auth/me"), ["auth", "me"], {
      fetchImpl: fetchImpl as unknown as typeof fetch,
      baseUrl: BASE,
    });

    const [, init] = fetchImpl.mock.calls[0] as unknown as [URL, RequestInit];
    expect(init.body).toBeUndefined();
  });

  it("answers 502 without a body when the API cannot be reached", async () => {
    const fetchImpl = vi.fn(async () => {
      throw new TypeError("fetch failed");
    });

    const response = await proxyToApi(
      new Request("http://localhost:3000/api/auth/me"),
      ["auth", "me"],
      { fetchImpl: fetchImpl as unknown as typeof fetch, baseUrl: BASE },
    );

    expect(response.status).toBe(502);
    expect(await response.text()).toBe("");
  });

  it("does not leak the internal host when the API is unreachable", async () => {
    const fetchImpl = vi.fn(async () => {
      throw new TypeError("connect ECONNREFUSED 172.18.0.3:8080");
    });

    const response = await proxyToApi(
      new Request("http://localhost:3000/api/auth/me"),
      ["auth", "me"],
      { fetchImpl: fetchImpl as unknown as typeof fetch, baseUrl: BASE },
    );

    const body = await response.text();
    expect(body).not.toContain("172.18");
    expect(body).not.toContain("8080");
    expect(response.headers.get("x-upstream")).toBeNull();
  });

  it("relays the status the API chose, including 401", async () => {
    const fetchImpl = vi.fn(async () => new Response(null, { status: 401 }));

    const response = await proxyToApi(
      new Request("http://localhost:3000/api/auth/me"),
      ["auth", "me"],
      { fetchImpl: fetchImpl as unknown as typeof fetch, baseUrl: BASE },
    );

    expect(response.status).toBe(401);
  });
});
