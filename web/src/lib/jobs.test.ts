import { describe, expect, it, vi } from "vitest";

import {
  DEFAULT_FILTERS,
  fetchJobs,
  MAX_PAGE,
  pageCount,
  parseFilters,
  readPage,
  scoreBand,
  toApiQuery,
  toScreenQuery,
  type JobFilters,
} from "@/lib/jobs";

/** A job nobody has decided anything about, as the API sends it. */
const NOTHING_DECIDED = {
  tracked: false,
  stage: null,
  stageSince: null,
  outcome: null,
  trackedAt: null,
  hidden: false,
  hiddenAt: null,
  sync: "Settled",
  syncFailure: null,
};

const BASE = "http://api.test:8080";
const COOKIE = "vagalumi.session=abc";

const ROW = {
  slug: "backend-dev-acme",
  title: "Backend Developer",
  companyName: "Acme",
  location: "Remoto — Brasil",
  seniority: "Mid",
  hiringModels: ["Pj"],
  status: "Open",
  publishedAt: "2026-12-01T09:00:00+00:00",
  match: {
    value: 72,
    skillsUnknown: false,
    matched: ["C#", "PostgreSQL"],
    missing: ["Kubernetes"],
  },
  interest: NOTHING_DECIDED,
};

const PAGE = { items: [ROW], total: 1, page: 1, pageSize: 20 };

function respondWith(body: unknown, init: ResponseInit = { status: 200 }) {
  return vi.fn(async () => new Response(JSON.stringify(body), init));
}

function filters(changes: Partial<JobFilters> = {}): JobFilters {
  return { ...DEFAULT_FILTERS, ...changes };
}

describe("parseFilters", () => {
  it("reads every filter a URL can carry", () => {
    expect(
      parseFilters({
        nota: "70",
        skill: "dotnet",
        nivel: "pleno",
        contrato: "pj",
        etapa: "processo",
        situacao: "todas",
        ocultas: "1",
        pagina: "3",
      }),
    ).toEqual({
      minScore: 70,
      skill: "dotnet",
      seniority: "Mid",
      hiringModel: "Pj",
      stage: "InProcess",
      situation: "todas",
      includeHidden: true,
      page: 3,
    });
  });

  it("defaults an empty URL to open jobs on the first page", () => {
    expect(parseFilters({})).toEqual(DEFAULT_FILTERS);
  });

  it.each(["plenno", "", "   ", "Mid-level"])(
    "shows no seniority filter for a word it does not know: %j",
    (nivel) => {
      expect(parseFilters({ nivel }).seniority).toBeNull();
    },
  );

  it.each(["101", "-1", "70.5", "muito", ""])("drops a score it cannot use: %j", (nota) => {
    expect(parseFilters({ nota }).minScore).toBeNull();
  });

  it.each([
    ["0", 0],
    ["100", 100],
  ])("keeps a score on the boundary: %j", (nota, expected) => {
    expect(parseFilters({ nota }).minScore).toBe(expected);
  });

  it.each(["0", "-2", "x", ""])("falls back to the first page for %j", (pagina) => {
    expect(parseFilters({ pagina }).page).toBe(1);
  });

  it("clamps a page past the API's last one instead of being refused", () => {
    expect(parseFilters({ pagina: "5000" }).page).toBe(MAX_PAGE);
  });

  it("falls back to open jobs for a status word it does not know", () => {
    expect(parseFilters({ situacao: "arquivadas" }).situation).toBe("abertas");
  });

  it("takes the first value when a parameter repeats", () => {
    // What a form would have sent, and what the API's binder would have read.
    expect(parseFilters({ nivel: ["senior", "junior"] }).seniority).toBe("Senior");
  });

  it("reads a filter written in a different case", () => {
    const parsed = parseFilters({ nivel: "SENIOR", contrato: " pj ", skill: "DotNet" });

    expect(parsed.seniority).toBe("Senior");
    expect(parsed.hiringModel).toBe("Pj");
    expect(parsed.skill).toBe("dotnet");
  });

  it.each(["", "  ", "<script>", "café", "a".repeat(81)])(
    "drops a skill that could not be a key: %j",
    (skill) => {
      expect(parseFilters({ skill }).skill).toBeNull();
    },
  );
});

describe("toApiQuery", () => {
  it("translates the filters into the API's own words", () => {
    expect(
      toApiQuery(
        filters({
          minScore: 70,
          skill: "dotnet",
          seniority: "Mid",
          hiringModel: "Pj",
          situation: "fechadas",
          page: 2,
        }),
      ),
    ).toBe("minScore=70&skill=dotnet&level=Mid&contract=Pj&status=closed&page=2");
  });

  it("asks only for what the filters say", () => {
    expect(toApiQuery(DEFAULT_FILTERS)).toBe("status=open");
  });

  it("asks for every status when the screen does", () => {
    expect(toApiQuery(filters({ situation: "todas" }))).toBe("status=all");
  });

  it("sends a floor of zero rather than dropping it", () => {
    // `minScore=0` keeps unscored jobs out, which is not the same as no filter.
    expect(toApiQuery(filters({ minScore: 0 }))).toBe("minScore=0&status=open");
  });

  it("asks for the hidden jobs only when the screen does", () => {
    expect(toApiQuery(filters({ includeHidden: true }))).toBe("status=open&includeHidden=true");
    expect(toApiQuery(filters({ includeHidden: false }))).toBe("status=open");
  });
});

describe("parseFilters, on the hidden jobs", () => {
  /**
   * All three are what somebody hand-editing a link would write, and a bare
   * `?ocultas` is what a form would send for a checkbox with no value.
   */
  it.each(["1", "true", "sim", ""])("reads ?ocultas=%s as yes", (value) => {
    expect(parseFilters({ ocultas: value }).includeHidden).toBe(true);
  });

  /** So a link can also carry the default explicitly. */
  it.each(["0", "false", "nao", "não", "FALSE"])("reads ?ocultas=%s as no", (value) => {
    expect(parseFilters({ ocultas: value }).includeHidden).toBe(false);
  });

  it("leaves them out when the URL says nothing", () => {
    expect(parseFilters({}).includeHidden).toBe(false);
  });
});

describe("toScreenQuery", () => {
  it("keeps the URL in Portuguese", () => {
    expect(
      toScreenQuery(filters({ minScore: 70, skill: "dotnet", seniority: "Mid", page: 1 })),
    ).toBe("/vagas?nota=70&skill=dotnet&nivel=pleno");
  });

  it("carries the hidden jobs in the screen's own word", () => {
    expect(toScreenQuery(filters({ includeHidden: true }))).toBe("/vagas?ocultas=1");
  });

  it("writes a bare path when nothing is filtered", () => {
    expect(toScreenQuery(DEFAULT_FILTERS)).toBe("/vagas");
  });

  it("leaves the default status out of the URL", () => {
    expect(toScreenQuery(filters({ situation: "abertas" }))).toBe("/vagas");
  });

  it("carries the filters into another page", () => {
    expect(toScreenQuery(filters({ minScore: 70, page: 1 }), { page: 3 })).toBe(
      "/vagas?nota=70&pagina=3",
    );
  });

  it("returns to the first page when a filter changes", () => {
    // Page four of a different search is not a place anybody asked to be.
    expect(toScreenQuery(filters({ page: 4, minScore: 70 }), { minScore: 90 })).toBe(
      "/vagas?nota=90",
    );
  });

  it("clears a filter it is given as null", () => {
    expect(toScreenQuery(filters({ minScore: 70, skill: "dotnet" }), { skill: null })).toBe(
      "/vagas?nota=70",
    );
  });

  it("writes the Portuguese word for a contract", () => {
    expect(toScreenQuery(filters({ hiringModel: "Pj", situation: "todas" }))).toBe(
      "/vagas?contrato=pj&situacao=todas",
    );
  });

  it("escapes a value instead of pasting it into the URL", () => {
    expect(toScreenQuery(filters({ skill: "c++" }))).toBe("/vagas?skill=c%2B%2B");
  });
});

describe("scoreBand", () => {
  it.each([
    [100, "strong"],
    [70, "strong"],
    [69, "fair"],
    [40, "fair"],
    [39, "weak"],
    [0, "weak"],
  ])("puts %i in the %s band", (value, expected) => {
    expect(scoreBand(value)).toBe(expected);
  });
});

describe("pageCount", () => {
  it.each([
    [0, 1],
    [1, 1],
    [20, 1],
    [21, 2],
    [41, 3],
  ])("divides %i jobs into %i page(s)", (total, expected) => {
    expect(pageCount({ items: [], total, page: 1, pageSize: 20 })).toBe(expected);
  });
});

describe("readPage, on a decision", () => {
  it("reads the decision beside each job", () => {
    const page = readPage({
      items: [
        {
          ...ROW,
          interest: {
            tracked: true,
            stage: "Saved" as const,
            stageSince: "2026-12-08T12:00:00+00:00",
            outcome: null,
            trackedAt: "2026-12-08T12:00:00+00:00",
            hidden: false,
            hiddenAt: null,
            sync: "Settled",
            syncFailure: null,
          },
        },
      ],
      total: 1,
      page: 1,
      pageSize: 20,
    });

    expect(page?.items[0]?.interest).toEqual({
      tracked: true,
      stage: "Saved" as const,
      stageSince: "2026-12-08T12:00:00+00:00",
      outcome: null,
      trackedAt: "2026-12-08T12:00:00+00:00",
      hidden: false,
      hiddenAt: null,
      sync: "Settled",
      syncFailure: null,
    });
  });

  /**
   * The same rule the score follows: a decision that is there but unreadable
   * fails the page, because a card offering to follow a job already followed is
   * a wrong answer rather than a missing one.
   */
  it("refuses the whole page for a decision it cannot read", () => {
    expect(
      readPage({ items: [{ ...ROW, interest: "yes" }], total: 1, page: 1, pageSize: 20 }),
    ).toBeNull();
  });
});

describe("readPage", () => {
  it("reads a page the API answered with", () => {
    expect(readPage(PAGE)).toEqual(PAGE);
  });

  it("reads a job nobody has scored", () => {
    const page = readPage({ ...PAGE, items: [{ ...ROW, match: null }] });

    expect(page?.items[0].match).toBeNull();
  });

  it("reads a job with nothing but a title and a slug", () => {
    expect(readPage({ items: [{ slug: "a", title: "A" }], total: 1, page: 1, pageSize: 20 })).toEqual(
      {
        items: [
          {
            slug: "a",
            title: "A",
            companyName: null,
            location: null,
            seniority: null,
            hiringModels: [],
            status: "Open",
            publishedAt: null,
            match: null,
            interest: NOTHING_DECIDED,
          },
        ],
        total: 1,
        page: 1,
        pageSize: 20,
      },
    );
  });

  it.each([
    null,
    "a page",
    {},
    { items: [], total: "1", page: 1, pageSize: 20 },
    { items: {}, total: 1, page: 1, pageSize: 20 },
    { items: [{ title: "no slug" }], total: 1, page: 1, pageSize: 20 },
    { items: [{ slug: "a", title: "A", match: { skillsUnknown: false } }], total: 1, page: 1, pageSize: 20 },
  ])("refuses a body it cannot trust: %j", (body) => {
    expect(readPage(body)).toBeNull();
  });

  it("keeps a score the advert could not justify", () => {
    const page = readPage({
      ...PAGE,
      items: [{ ...ROW, match: { value: 40, skillsUnknown: true, matched: [], missing: [] } }],
    });

    expect(page?.items[0].match).toEqual({
      value: 40,
      skillsUnknown: true,
      matched: [],
      missing: [],
    });
  });
});

describe("fetchJobs", () => {
  it("reads a page", async () => {
    await expect(
      fetchJobs(DEFAULT_FILTERS, {
        cookieHeader: COOKIE,
        fetchImpl: respondWith(PAGE) as unknown as typeof fetch,
        baseUrl: BASE,
      }),
    ).resolves.toEqual(PAGE);
  });

  it("sends the filters and the session, and nothing else", async () => {
    const fetchImpl = respondWith(PAGE);

    await fetchJobs(filters({ minScore: 70, skill: "dotnet" }), {
      cookieHeader: COOKIE,
      fetchImpl: fetchImpl as unknown as typeof fetch,
      baseUrl: BASE,
    });

    const [url, init] = fetchImpl.mock.calls[0] as unknown as [URL, RequestInit];

    expect(url.toString()).toBe(`${BASE}/jobs?minScore=70&skill=dotnet&status=open`);
    expect(init.headers).toEqual({ cookie: COOKIE });
    expect(init.cache).toBe("no-store");
  });

  it("asks for nothing without a cookie", async () => {
    const fetchImpl = respondWith(PAGE);

    await expect(
      fetchJobs(DEFAULT_FILTERS, {
        cookieHeader: "",
        fetchImpl: fetchImpl as unknown as typeof fetch,
        baseUrl: BASE,
      }),
    ).resolves.toBeNull();
    expect(fetchImpl).not.toHaveBeenCalled();
  });

  it.each([400, 401, 403, 500])("reports a failure rather than an empty list: %i", async (status) => {
    await expect(
      fetchJobs(DEFAULT_FILTERS, {
        cookieHeader: COOKIE,
        fetchImpl: respondWith({}, { status }) as unknown as typeof fetch,
        baseUrl: BASE,
      }),
    ).resolves.toBeNull();
  });

  it("reports a failure when the request itself fails", async () => {
    await expect(
      fetchJobs(DEFAULT_FILTERS, {
        cookieHeader: COOKIE,
        fetchImpl: vi.fn(async () => {
          throw new Error("timed out");
        }) as unknown as typeof fetch,
        baseUrl: BASE,
      }),
    ).resolves.toBeNull();
  });

  it("reports a failure when the body is not the page it expected", async () => {
    await expect(
      fetchJobs(DEFAULT_FILTERS, {
        cookieHeader: COOKIE,
        fetchImpl: vi.fn(async () => new Response("not json")) as unknown as typeof fetch,
        baseUrl: BASE,
      }),
    ).resolves.toBeNull();
  });
});
