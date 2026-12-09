/**
 * One job, as its own page reads it.
 *
 * Separate from `jobs.ts`, which is the list: they share a vocabulary and
 * nothing else, and this one carries the advert.
 */

import { apiBaseUrl } from "@/lib/api";
import { readInterest, type JobInterest } from "@/lib/interest";
import { readEvents, type PipelineEvent } from "@/lib/pipeline";

const TIMEOUT_MS = 4_000;

/** How the job said each skill mattered, in the order the score used. */
export const IMPORTANCES = [
  { value: "Core", label: "essencial" },
  { value: "Listed", label: "pedida" },
  { value: "Bonus", label: "diferencial" },
] as const;

export const WORK_MODES = [
  { value: "Remote", label: "Remoto" },
  { value: "Hybrid", label: "Híbrido" },
  { value: "Onsite", label: "Presencial" },
] as const;

export type JobSkill = {
  name: string;
  /** One of `IMPORTANCES`, or whatever the API said if it ever grows another. */
  importance: string;
};

export type JobMatchDetail = {
  value: number;
  skillsScore: number;
  seniorityAdjustment: number;
  hiringModelAdjustment: number;
  skillsUnknown: boolean;
  algorithmVersion: number;
  computedAt: string;
  matched: JobSkill[];
  missing: JobSkill[];
};

export type JobDetail = {
  slug: string;
  title: string;
  companyName: string | null;
  companySlug: string | null;
  location: string | null;
  hiringInBrazil: string;
  isRemote: boolean;
  workMode: string | null;
  remoteVerified: boolean;
  seniority: string | null;
  skills: JobSkill[];
  hiringModels: string[];
  status: string;
  publishedAt: string | null;
  closedAt: string | null;
  /** Already checked by `safeUrl`: an absolute http(s) address, or null. */
  sourceUrl: string | null;
  applyUrl: string | null;
  /** Sanitised on the server. Rendered as Markdown, never as HTML. */
  descriptionMarkdown: string | null;
  match: JobMatchDetail | null;
  /** Never null: a job nobody decided anything about has no stage and is not hidden. */
  interest: JobInterest;
  /**
   * The newest rows of this process's history, most recent first.
   *
   * Empty for a job that is not in the pipeline, and for one that is but has
   * had nothing said about it. The API caps the window; this page shows it all.
   */
  events: PipelineEvent[];
};

/**
 * Three outcomes, not two.
 *
 * A job that does not exist and a catalogue that could not be read need
 * different pages: one is a 404, the other is "try again". Collapsing them
 * would tell a reader their saved link is dead when the API was merely down.
 */
export type JobResult =
  | { kind: "found"; job: JobDetail }
  | { kind: "missing" }
  | { kind: "unavailable" };

type Options = {
  cookieHeader?: string;
  fetchImpl?: typeof fetch;
  baseUrl?: string;
};

export async function fetchJob(slug: string, options: Options = {}): Promise<JobResult> {
  const { cookieHeader, fetchImpl = fetch, baseUrl } = options;

  if (!cookieHeader || slug === "") {
    return { kind: "unavailable" };
  }

  const url = new URL(`/jobs/${encodeURIComponent(slug)}`, apiBaseUrl(baseUrl));

  let response: Response;

  try {
    response = await fetchImpl(url, {
      headers: { cookie: cookieHeader },
      cache: "no-store",
      signal: AbortSignal.timeout(TIMEOUT_MS),
    });
  } catch {
    return { kind: "unavailable" };
  }

  if (response.status === 404) {
    return { kind: "missing" };
  }

  if (!response.ok) {
    return { kind: "unavailable" };
  }

  let job: JobDetail | null;

  try {
    job = readJob(await response.json());
  } catch {
    return { kind: "unavailable" };
  }

  return job === null ? { kind: "unavailable" } : { kind: "found", job };
}

/**
 * A link this page is willing to render.
 *
 * `sourceUrl` and `applyUrl` are the provider's, and unlike the advert they do
 * not pass through the Markdown sanitiser — they are fields, and this file is
 * what puts them in an `href`. `javascript:` in an href executes on click, and
 * a relative URL would resolve against this origin and point a reader at our
 * own routes, which is the exact destination an advert has no business having.
 * So only an absolute http(s) address survives; anything else is shown as no
 * link at all.
 */
export function safeUrl(value: unknown): string | null {
  if (typeof value !== "string" || value.trim() === "") {
    return null;
  }

  let url: URL;

  try {
    url = new URL(value);
  } catch {
    return null;
  }

  return url.protocol === "http:" || url.protocol === "https:" ? url.toString() : null;
}

/** Validated field by field rather than cast, like every response this app reads. */
export function readJob(body: unknown): JobDetail | null {
  if (typeof body !== "object" || body === null) {
    return null;
  }

  const row = body as Record<string, unknown>;

  if (typeof row.slug !== "string" || typeof row.title !== "string") {
    return null;
  }

  const match = readMatch(row.match);

  if (match === "unreadable") {
    return null;
  }

  const interest = readInterest(row.interest);

  if (interest === "unreadable") {
    return null;
  }

  return {
    slug: row.slug,
    title: row.title,
    companyName: text(row.companyName),
    companySlug: text(row.companySlug),
    location: text(row.location),
    hiringInBrazil: typeof row.hiringInBrazil === "string" ? row.hiringInBrazil : "Unknown",
    isRemote: row.isRemote === true,
    workMode: text(row.workMode),
    remoteVerified: row.remoteVerified === true,
    seniority: text(row.seniority),
    skills: readSkills(row.skills),
    hiringModels: strings(row.hiringModels),
    status: typeof row.status === "string" ? row.status : "Open",
    publishedAt: text(row.publishedAt),
    closedAt: text(row.closedAt),
    sourceUrl: safeUrl(row.sourceUrl),
    applyUrl: safeUrl(row.applyUrl),
    descriptionMarkdown: text(row.descriptionMarkdown),
    match,
    interest,
    events: readEvents(row.events),
  };
}

/**
 * The score, or null for a job nobody scored.
 *
 * `"unreadable"` is the third answer: a match that is present but malformed
 * fails the whole page rather than becoming "sem nota", because showing a
 * scored job as unscored is a wrong answer and not a missing one.
 */
function readMatch(value: unknown): JobMatchDetail | null | "unreadable" {
  if (value === undefined || value === null) {
    return null;
  }

  if (typeof value !== "object") {
    return "unreadable";
  }

  const row = value as Record<string, unknown>;
  const numbers = [
    row.value,
    row.skillsScore,
    row.seniorityAdjustment,
    row.hiringModelAdjustment,
    row.algorithmVersion,
  ];

  if (!numbers.every((entry) => typeof entry === "number") || typeof row.computedAt !== "string") {
    return "unreadable";
  }

  return {
    value: row.value as number,
    skillsScore: row.skillsScore as number,
    seniorityAdjustment: row.seniorityAdjustment as number,
    hiringModelAdjustment: row.hiringModelAdjustment as number,
    skillsUnknown: row.skillsUnknown === true,
    algorithmVersion: row.algorithmVersion as number,
    computedAt: row.computedAt,
    matched: readSkills(row.matched),
    missing: readSkills(row.missing),
  };
}

function readSkills(value: unknown): JobSkill[] {
  if (!Array.isArray(value)) {
    return [];
  }

  const skills: JobSkill[] = [];

  for (const entry of value) {
    if (typeof entry !== "object" || entry === null) {
      continue;
    }

    const row = entry as Record<string, unknown>;

    if (typeof row.name === "string" && row.name !== "") {
      skills.push({
        name: row.name,
        importance: typeof row.importance === "string" ? row.importance : "Listed",
      });
    }
  }

  return skills;
}

function strings(value: unknown): string[] {
  return Array.isArray(value)
    ? value.filter((entry): entry is string => typeof entry === "string")
    : [];
}

function text(value: unknown): string | null {
  return typeof value === "string" && value !== "" ? value : null;
}
