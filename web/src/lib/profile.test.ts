import { describe, expect, it, vi } from "vitest";

import { EMPTY_PROFILE, fetchProfile, readProfile } from "@/lib/profile";

const BASE = "http://api.test:8080";
const COOKIE = "vagalumi.session=abc";

const STORED = {
  targetSeniority: "Mid",
  preferredHiringModels: ["Pj", "Eor"],
  skills: [
    { key: "csharp", name: "C#", weight: 5, years: 8 },
    { key: "postgresql", name: "PostgreSQL", weight: 4, years: null },
  ],
  updatedAt: "2026-12-08T12:00:00+00:00",
};

function respondWith(body: unknown, init: ResponseInit = { status: 200 }) {
  return vi.fn(async () => new Response(JSON.stringify(body), init));
}

function fetchWith(body: unknown, init?: ResponseInit) {
  return fetchProfile({
    cookieHeader: COOKIE,
    fetchImpl: respondWith(body, init) as unknown as typeof fetch,
    baseUrl: BASE,
  });
}

describe("fetchProfile", () => {
  it("reads a stored profile", async () => {
    await expect(fetchWith(STORED)).resolves.toEqual(STORED);
  });

  it("reads a profile nobody has filled in", async () => {
    await expect(fetchWith(EMPTY_PROFILE)).resolves.toEqual(EMPTY_PROFILE);
  });

  it("asks for nothing without a cookie", async () => {
    const fetchImpl = respondWith(STORED);

    await expect(
      fetchProfile({ fetchImpl: fetchImpl as unknown as typeof fetch, baseUrl: BASE }),
    ).resolves.toBeNull();

    expect(fetchImpl).not.toHaveBeenCalled();
  });

  it("reports nothing when the API refuses", async () => {
    await expect(fetchWith(STORED, { status: 401 })).resolves.toBeNull();
  });

  it("reports nothing when the API cannot be reached", async () => {
    const fetchImpl = vi.fn(async () => {
      throw new Error("connect ECONNREFUSED");
    });

    await expect(
      fetchProfile({
        cookieHeader: COOKIE,
        fetchImpl: fetchImpl as unknown as typeof fetch,
        baseUrl: BASE,
      }),
    ).resolves.toBeNull();
  });

  it("reports nothing for a body that is not JSON", async () => {
    const fetchImpl = vi.fn(async () => new Response("nope", { status: 200 }));

    await expect(
      fetchProfile({
        cookieHeader: COOKIE,
        fetchImpl: fetchImpl as unknown as typeof fetch,
        baseUrl: BASE,
      }),
    ).resolves.toBeNull();
  });
});

describe("readProfile", () => {
  /**
   * Null, not an empty profile. The two would render the same blank form, and
   * saving it would overwrite a profile the screen simply failed to read.
   */
  it("refuses a body with no skills array", () => {
    expect(readProfile({ targetSeniority: "Mid" })).toBeNull();
    expect(readProfile({ skills: "C#" })).toBeNull();
    expect(readProfile(null)).toBeNull();
    expect(readProfile("nope")).toBeNull();
  });

  it("refuses a skill missing a field the form needs", () => {
    expect(readProfile({ skills: [{ key: "csharp", name: "C#" }] })).toBeNull();
    expect(readProfile({ skills: [{ key: "csharp", weight: 3 }] })).toBeNull();
    expect(readProfile({ skills: [null] })).toBeNull();
  });

  /**
   * A value outside the select's options would render as no selection while
   * still being submitted, so it becomes none here instead.
   */
  it("drops a seniority or a contract it does not know", () => {
    const profile = readProfile({
      targetSeniority: "Arquiteto",
      preferredHiringModels: ["Pj", "Freelance", 7],
      skills: [],
    });

    expect(profile).toEqual({
      targetSeniority: null,
      preferredHiringModels: ["Pj"],
      skills: [],
      updatedAt: null,
    });
  });

  it("keeps a skill with no years as having none", () => {
    const profile = readProfile({ skills: [{ key: "go", name: "Go", weight: 2 }] });

    expect(profile?.skills).toEqual([{ key: "go", name: "Go", weight: 2, years: null }]);
  });
});
