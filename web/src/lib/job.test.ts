import { describe, expect, it, vi } from "vitest";

import { fetchJob, readJob, safeUrl } from "@/lib/job";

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

const STORED = {
  slug: "backend-dev",
  title: "Backend Developer",
  companyName: "Acme",
  companySlug: "acme",
  location: "Remoto — Brasil",
  hiringInBrazil: "Yes",
  isRemote: true,
  workMode: "Remote",
  remoteVerified: true,
  seniority: "Mid",
  skills: [
    { name: ".NET", importance: "Core" },
    { name: "Kubernetes", importance: "Bonus" },
  ],
  hiringModels: ["Pj"],
  status: "Open",
  publishedAt: "2026-12-06T12:00:00+00:00",
  closedAt: null,
  sourceUrl: "https://example.test/jobs/backend-dev",
  applyUrl: "https://example.test/apply",
  descriptionMarkdown: "# Vaga\n\nTexto.",
  match: {
    value: 73,
    skillsScore: 70,
    seniorityAdjustment: 10,
    hiringModelAdjustment: -7,
    skillsUnknown: false,
    algorithmVersion: 1,
    computedAt: "2026-12-08T12:00:00+00:00",
    matched: [{ name: ".NET", importance: "Core" }],
    missing: [{ name: "Kubernetes", importance: "Bonus" }],
  },
  interest: NOTHING_DECIDED,
  events: [],
};

function respondWith(body: unknown, init: ResponseInit = { status: 200 }) {
  return vi.fn(async () => new Response(JSON.stringify(body), init));
}

function fetchWith(body: unknown, init?: ResponseInit) {
  return fetchJob("backend-dev", {
    cookieHeader: COOKIE,
    fetchImpl: respondWith(body, init) as unknown as typeof fetch,
    baseUrl: BASE,
  });
}

describe("safeUrl", () => {
  it.each([
    "https://example.test/apply",
    "http://example.test/apply",
    "https://example.test/apply?utm=1#top",
  ])("keeps an absolute web address: %s", (value) => {
    expect(safeUrl(value)).toBe(new URL(value).toString());
  });

  it.each([
    // Would execute on click. The advert's links go through the server's Markdown
    // sanitiser; these two fields do not, and this is the only thing between them
    // and an href.
    "javascript:alert(1)",
    "JavaScript:alert(1)",
    "data:text/html,<script>alert(1)</script>",
    "vbscript:msgbox(1)",
    // Would resolve against this origin and point a reader at our own routes.
    "/me/credentials/rebase",
    "//evil.test/apply",
    "apply",
    "",
    "   ",
  ])("refuses what it will not put in an href: %j", (value) => {
    expect(safeUrl(value)).toBeNull();
  });

  it.each([null, undefined, 42, {}, ["https://example.test"]])(
    "refuses a value that is not a string: %j",
    (value) => {
      expect(safeUrl(value)).toBeNull();
    },
  );
});

describe("readJob", () => {
  it("reads a job the API answered with", () => {
    expect(readJob(STORED)).toEqual(STORED);
  });

  it("reads the reader's own decision", () => {
    const job = readJob({
      ...STORED,
      interest: {
        tracked: false,
        stage: null,
        stageSince: null,
        outcome: null,
        trackedAt: null,
        hidden: true,
        hiddenAt: "x",
        sync: "Failed",
        syncFailure: "JobUnknown",
      },
    });

    expect(job?.interest).toEqual({
      tracked: false,
      stage: null,
      stageSince: null,
      outcome: null,
      trackedAt: null,
      hidden: true,
      hiddenAt: "x",
      sync: "Failed",
      syncFailure: "JobUnknown",
    });
  });

  /** As with the score: present but unreadable fails the page. */
  it("refuses a job whose decision it cannot read", () => {
    expect(readJob({ ...STORED, interest: { tracked: 1, hidden: 0 } })).toBeNull();
  });

  it("reads a job with nothing but a title and a slug", () => {
    expect(readJob({ slug: "a", title: "A" })).toEqual({
      slug: "a",
      title: "A",
      companyName: null,
      companySlug: null,
      location: null,
      hiringInBrazil: "Unknown",
      isRemote: false,
      workMode: null,
      remoteVerified: false,
      seniority: null,
      skills: [],
      hiringModels: [],
      status: "Open",
      publishedAt: null,
      closedAt: null,
      sourceUrl: null,
      applyUrl: null,
      descriptionMarkdown: null,
      match: null,
      interest: NOTHING_DECIDED,
      events: [],
    });
  });

  it("drops a link it would not render", () => {
    const job = readJob({ ...STORED, applyUrl: "javascript:alert(1)", sourceUrl: "/settings" });

    expect(job?.applyUrl).toBeNull();
    expect(job?.sourceUrl).toBeNull();
  });

  it("keeps a score the advert could not justify", () => {
    const job = readJob({ ...STORED, match: { ...STORED.match, skillsUnknown: true } });

    expect(job?.match?.skillsUnknown).toBe(true);
  });

  it.each([
    null,
    "a job",
    {},
    { title: "no slug" },
    { slug: "a", title: "A", match: { value: 70 } },
    { slug: "a", title: "A", match: { ...STORED.match, computedAt: 7 } },
  ])("refuses a body it cannot trust: %j", (body) => {
    expect(readJob(body)).toBeNull();
  });

  it("drops a skill with no name rather than the whole job", () => {
    const job = readJob({ ...STORED, skills: [{ importance: "Core" }, { name: "Go" }] });

    expect(job?.skills).toEqual([{ name: "Go", importance: "Listed" }]);
  });
});

describe("fetchJob", () => {
  it("reads a job", async () => {
    await expect(fetchWith(STORED)).resolves.toEqual({ kind: "found", job: STORED });
  });

  it("reports a job nobody has as missing, not as a failure", async () => {
    await expect(fetchWith({}, { status: 404 })).resolves.toEqual({ kind: "missing" });
  });

  it.each([400, 401, 403, 500, 502])("reports a failure for %i", async (status) => {
    await expect(fetchWith({}, { status })).resolves.toEqual({ kind: "unavailable" });
  });

  it("sends the slug escaped, with the session and nothing else", async () => {
    const fetchImpl = respondWith(STORED);

    await fetchJob("c++/dev", {
      cookieHeader: COOKIE,
      fetchImpl: fetchImpl as unknown as typeof fetch,
      baseUrl: BASE,
    });

    const [url, init] = fetchImpl.mock.calls[0] as unknown as [URL, RequestInit];

    // Escaped, so a slash in a slug cannot become another path segment.
    expect(url.toString()).toBe(`${BASE}/jobs/c%2B%2B%2Fdev`);
    expect(init.headers).toEqual({ cookie: COOKIE });
    expect(init.cache).toBe("no-store");
  });

  it("asks for nothing without a cookie", async () => {
    const fetchImpl = respondWith(STORED);

    await expect(
      fetchJob("backend-dev", {
        cookieHeader: "",
        fetchImpl: fetchImpl as unknown as typeof fetch,
        baseUrl: BASE,
      }),
    ).resolves.toEqual({ kind: "unavailable" });
    expect(fetchImpl).not.toHaveBeenCalled();
  });

  it("reports a failure when the request itself fails", async () => {
    await expect(
      fetchJob("backend-dev", {
        cookieHeader: COOKIE,
        fetchImpl: vi.fn(async () => {
          throw new Error("timed out");
        }) as unknown as typeof fetch,
        baseUrl: BASE,
      }),
    ).resolves.toEqual({ kind: "unavailable" });
  });

  it("reports a failure when the body is not a job", async () => {
    await expect(
      fetchJob("backend-dev", {
        cookieHeader: COOKIE,
        fetchImpl: vi.fn(async () => new Response("not json")) as unknown as typeof fetch,
        baseUrl: BASE,
      }),
    ).resolves.toEqual({ kind: "unavailable" });
  });
});
