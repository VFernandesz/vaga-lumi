import { describe, expect, it, vi } from "vitest";

import {
  describePeriod,
  fetchResume,
  fetchResumeHistory,
  formatMonth,
  isMonth,
  readHistory,
  readResume,
} from "@/lib/resume";

const BASE = "http://api.test:8080";
const COOKIE = "vagalumi.session=abc";

const STORED = {
  version: 2,
  isCurrent: true,
  createdAt: "2026-12-09T12:00:00+00:00",
  header: {
    fullName: "Ana Souza",
    headline: "Backend developer",
    location: "Rio de Janeiro",
    email: "ana@example.com",
    phone: null,
  },
  summary: "Backend em .NET",
  experience: [
    {
      company: "Acme",
      role: "Desenvolvedora",
      start: "2024-03",
      end: null,
      bullets: [{ text: "Migrei o monólito", skills: ["csharp", "postgresql"] }],
    },
  ],
  education: [
    { institution: "UFRJ", course: "Ciência da Computação", start: "2014-02", end: "2018-12" },
  ],
  skills: [
    { key: "csharp", displayName: "C#" },
    { key: "postgresql", displayName: "PostgreSQL" },
  ],
};

const HISTORY = {
  versions: [
    {
      version: 2,
      fullName: "Ana Souza",
      headline: "Backend developer",
      experienceCount: 1,
      skillCount: 2,
      isCurrent: true,
      createdAt: "2026-12-09T12:00:00+00:00",
    },
  ],
  total: 2,
  page: 1,
  pageSize: 20,
};

function respondWith(body: unknown, init: ResponseInit = { status: 200 }) {
  return vi.fn(async () => new Response(JSON.stringify(body), init));
}

function fetchWith(body: unknown, init?: ResponseInit) {
  return fetchResume({
    cookieHeader: COOKIE,
    fetchImpl: respondWith(body, init) as unknown as typeof fetch,
    baseUrl: BASE,
  });
}

describe("fetchResume", () => {
  it("reads a stored résumé", async () => {
    await expect(fetchWith(STORED)).resolves.toEqual({ kind: "resume", resume: STORED });
  });

  /**
   * The distinction the whole module exists for: 404 means there is nothing to
   * read yet, which earns an empty form. Anything else means the read failed,
   * and a form there would be a save waiting to overwrite a stored résumé.
   */
  it("tells nothing-saved-yet apart from a failed read", async () => {
    await expect(fetchWith({}, { status: 404 })).resolves.toEqual({ kind: "none" });
    await expect(fetchWith({}, { status: 500 })).resolves.toEqual({ kind: "unknown" });
    await expect(fetchWith({}, { status: 401 })).resolves.toEqual({ kind: "unknown" });
  });

  it("asks for nothing without a cookie", async () => {
    const fetchImpl = respondWith(STORED);

    await expect(
      fetchResume({ fetchImpl: fetchImpl as unknown as typeof fetch, baseUrl: BASE }),
    ).resolves.toEqual({ kind: "unknown" });

    expect(fetchImpl).not.toHaveBeenCalled();
  });

  it("reports nothing when the API cannot be reached", async () => {
    const fetchImpl = vi.fn(async () => {
      throw new Error("connect ECONNREFUSED");
    });

    await expect(
      fetchResume({
        cookieHeader: COOKIE,
        fetchImpl: fetchImpl as unknown as typeof fetch,
        baseUrl: BASE,
      }),
    ).resolves.toEqual({ kind: "unknown" });
  });

  it("reports nothing when the body is not a résumé", async () => {
    await expect(fetchWith({ version: 1 })).resolves.toEqual({ kind: "unknown" });
  });
});

describe("readResume", () => {
  it("keeps every section", () => {
    const resume = readResume(STORED);

    expect(resume?.header.fullName).toBe("Ana Souza");
    expect(resume?.header.phone).toBeNull();
    expect(resume?.experience[0].bullets[0].skills).toEqual(["csharp", "postgresql"]);
    expect(resume?.education[0].end).toBe("2018-12");
    expect(resume?.skills.map((skill) => skill.displayName)).toEqual(["C#", "PostgreSQL"]);
  });

  it("reads a résumé with nothing but a name", () => {
    const resume = readResume({
      version: 1,
      isCurrent: true,
      createdAt: "2026-12-09T12:00:00+00:00",
      header: { fullName: "Ana" },
      summary: null,
      experience: [],
      education: [],
      skills: [],
    });

    expect(resume?.header.headline).toBeNull();
    expect(resume?.summary).toBeNull();
    expect(resume?.experience).toEqual([]);
  });

  /**
   * All-or-nothing on purpose: skipping an unreadable job would show a résumé
   * with a job missing and let the next save store it that way.
   */
  it("refuses the whole résumé when one entry is unusable", () => {
    expect(
      readResume({
        ...STORED,
        experience: [STORED.experience[0], { company: "Globex", role: "Dev" }],
      }),
    ).toBeNull();
  });

  it.each([
    ["not an object", 42],
    ["null", null],
    ["no header", { ...STORED, header: null }],
    ["a nameless header", { ...STORED, header: { headline: "Dev" } }],
    ["no version", { ...STORED, version: "2" }],
    ["sections that are not lists", { ...STORED, skills: null }],
  ])("refuses %s", (_what, body) => {
    expect(readResume(body)).toBeNull();
  });
});

describe("readHistory", () => {
  it("reads a page of versions", () => {
    expect(readHistory(HISTORY)).toEqual(HISTORY);
  });

  it("reads an empty history", () => {
    expect(readHistory({ versions: [], total: 0, page: 1, pageSize: 20 })?.total).toBe(0);
  });

  it.each([
    ["no versions list", { total: 0, page: 1, pageSize: 20 }],
    ["no total", { versions: [], page: 1, pageSize: 20 }],
    ["an unusable line", { versions: [{ version: 1 }], total: 1, page: 1, pageSize: 20 }],
  ])("refuses %s", (_what, body) => {
    expect(readHistory(body)).toBeNull();
  });
});

describe("fetchResumeHistory", () => {
  it("reads the history", async () => {
    await expect(
      fetchResumeHistory({
        cookieHeader: COOKIE,
        fetchImpl: respondWith(HISTORY) as unknown as typeof fetch,
        baseUrl: BASE,
      }),
    ).resolves.toEqual(HISTORY);
  });

  it("reports nothing when the API refuses", async () => {
    await expect(
      fetchResumeHistory({
        cookieHeader: COOKIE,
        fetchImpl: respondWith(HISTORY, { status: 401 }) as unknown as typeof fetch,
        baseUrl: BASE,
      }),
    ).resolves.toBeNull();
  });
});

describe("formatMonth", () => {
  it("shows a month the way this country writes one", () => {
    expect(formatMonth("2024-03")).toBe("03/2024");
    expect(formatMonth("2018-12")).toBe("12/2018");
  });

  /**
   * Unchanged rather than guessed at. A value this function cannot read came
   * from the server, so showing it as it is leaves something to recognise —
   * where `Invalid Date` would leave nothing.
   */
  it("leaves a value it cannot read alone", () => {
    expect(formatMonth("2024")).toBe("2024");
    expect(formatMonth("")).toBe("");
  });

  it("does not build a date, which would move the month across a time zone", () => {
    expect(formatMonth("2024-01")).toBe("01/2024");
  });
});

describe("describePeriod", () => {
  it("names the job somebody is still in", () => {
    expect(describePeriod("2024-03", null)).toBe("03/2024 — atual");
  });

  it("names a job that ended", () => {
    expect(describePeriod("2014-02", "2018-12")).toBe("02/2014 — 12/2018");
  });
});

describe("isMonth", () => {
  it("takes the yyyy-MM form", () => {
    expect(isMonth("2024-03")).toBe(true);
    expect(isMonth("2024-12")).toBe(true);
    expect(isMonth("2024-01")).toBe(true);
  });

  it.each(["2024-3", "03/2024", "2024-03-01", "2024-00", "2024-13", "", " 2024-03", "abcd-ef"])(
    "refuses %o",
    (value) => {
      expect(isMonth(value)).toBe(false);
    },
  );
});
