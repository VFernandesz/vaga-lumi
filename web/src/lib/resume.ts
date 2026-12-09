/**
 * Reads the base résumé and its history from the server.
 *
 * Same shape as `profile.ts` and for the same reasons: it runs inside the
 * compose network, so it asks the API directly, and a server-side `fetch` has no
 * cookie jar, so the browser's cookie is passed along by hand. Everything that
 * comes back is validated rather than cast — a response in an unexpected shape
 * would otherwise reach the form as `undefined` fields, render as empty inputs,
 * and be saved over what somebody spent an evening typing.
 *
 * The one thing this module does that the profile's does not is tell "nothing
 * saved yet" apart from "could not read it". The API answers 404 for the first
 * one, and the difference decides whether the page may show an editable form at
 * all: a blank form over a résumé that merely failed to load is how an evening's
 * typing gets replaced by one empty save.
 */

import { apiBaseUrl } from "@/lib/api";

const TIMEOUT_MS = 2_000;

/** Mirrors the domain's bounds, so the form stops what the API would refuse. */
export const NAME_MAX_LENGTH = 120;
export const HEADLINE_MAX_LENGTH = 160;
export const LOCATION_MAX_LENGTH = 120;
export const EMAIL_MAX_LENGTH = 254;
export const PHONE_MAX_LENGTH = 40;
export const SUMMARY_MAX_LENGTH = 1_200;
export const BULLET_MAX_LENGTH = 400;
export const MAX_EXPERIENCE = 25;
export const MAX_EDUCATION = 10;
export const MAX_BULLETS = 12;
export const MAX_BULLET_SKILLS = 10;
export const MAX_SKILLS = 60;

export type ResumeHeader = {
  fullName: string;
  headline: string | null;
  location: string | null;
  email: string | null;
  phone: string | null;
};

/** One line, with the canonical keys the server tagged it with. */
export type ResumeBullet = { text: string; skills: string[] };

/** A period is two `yyyy-MM` strings; `end` is null for the job somebody is in. */
export type ResumeExperience = {
  company: string;
  role: string;
  start: string;
  end: string | null;
  bullets: ResumeBullet[];
};

export type ResumeEducation = {
  institution: string;
  course: string;
  start: string;
  end: string | null;
};

export type ResumeSkill = { key: string; displayName: string };

export type Resume = {
  version: number;
  isCurrent: boolean;
  createdAt: string;
  header: ResumeHeader;
  summary: string | null;
  experience: ResumeExperience[];
  education: ResumeEducation[];
  skills: ResumeSkill[];
};

/** One line of the history: enough to recognise a version by, without the document. */
export type ResumeVersionSummary = {
  version: number;
  fullName: string;
  headline: string | null;
  experienceCount: number;
  skillCount: number;
  isCurrent: boolean;
  createdAt: string;
};

export type ResumeHistory = {
  versions: ResumeVersionSummary[];
  total: number;
  page: number;
  pageSize: number;
};

/**
 * What the page learns when it asks for the current résumé.
 *
 * Three answers rather than a nullable one. `none` is a person who has not
 * written a résumé yet and gets an empty form; `unknown` is a read that failed
 * and gets a message, because a form is a save waiting to happen.
 */
export type ResumeRead =
  | { kind: "resume"; resume: Resume }
  | { kind: "none" }
  | { kind: "unknown" };

type Options = {
  cookieHeader?: string;
  fetchImpl?: typeof fetch;
  baseUrl?: string;
};

export async function fetchResume(options: Options = {}): Promise<ResumeRead> {
  const { cookieHeader, fetchImpl = fetch, baseUrl } = options;

  if (!cookieHeader) {
    return { kind: "unknown" };
  }

  let response: Response;

  try {
    response = await fetchImpl(new URL("/me/resume", apiBaseUrl(baseUrl)), {
      headers: { cookie: cookieHeader },
      cache: "no-store",
      signal: AbortSignal.timeout(TIMEOUT_MS),
    });
  } catch {
    return { kind: "unknown" };
  }

  // The one status that is an answer rather than a failure.
  if (response.status === 404) {
    return { kind: "none" };
  }

  if (!response.ok) {
    return { kind: "unknown" };
  }

  try {
    const resume = readResume(await response.json());

    return resume === null ? { kind: "unknown" } : { kind: "resume", resume };
  } catch {
    return { kind: "unknown" };
  }
}

export async function fetchResumeHistory(
  options: Options = {},
): Promise<ResumeHistory | null> {
  const { cookieHeader, fetchImpl = fetch, baseUrl } = options;

  if (!cookieHeader) {
    return null;
  }

  try {
    const response = await fetchImpl(
      new URL("/me/resume/versions", apiBaseUrl(baseUrl)),
      {
        headers: { cookie: cookieHeader },
        cache: "no-store",
        signal: AbortSignal.timeout(TIMEOUT_MS),
      },
    );

    return response.ok ? readHistory(await response.json()) : null;
  } catch {
    return null;
  }
}

/** Null when the body is not a résumé, which is different from an empty one. */
export function readResume(body: unknown): Resume | null {
  if (typeof body !== "object" || body === null) {
    return null;
  }

  const row = body as Record<string, unknown>;
  const header = readHeader(row.header);

  if (
    header === null ||
    typeof row.version !== "number" ||
    typeof row.isCurrent !== "boolean" ||
    typeof row.createdAt !== "string"
  ) {
    return null;
  }

  const experience = readList(row.experience, readExperience);
  const education = readList(row.education, readEducation);
  const skills = readList(row.skills, readSkill);

  if (experience === null || education === null || skills === null) {
    return null;
  }

  return {
    version: row.version,
    isCurrent: row.isCurrent,
    createdAt: row.createdAt,
    header,
    summary: typeof row.summary === "string" ? row.summary : null,
    experience,
    education,
    skills,
  };
}

export function readHistory(body: unknown): ResumeHistory | null {
  if (typeof body !== "object" || body === null) {
    return null;
  }

  const row = body as Record<string, unknown>;
  const versions = readList(row.versions, readSummary);

  if (
    versions === null ||
    typeof row.total !== "number" ||
    typeof row.page !== "number" ||
    typeof row.pageSize !== "number"
  ) {
    return null;
  }

  return { versions, total: row.total, page: row.page, pageSize: row.pageSize };
}

/**
 * A month as the screen shows it: `2024-03` becomes `03/2024`.
 *
 * Formatted by hand rather than through `Intl`, because the value has no day and
 * building a `Date` from it would invent one — in a time zone that can push it
 * into the month before.
 */
export function formatMonth(value: string): string {
  if (!isMonth(value)) {
    return value;
  }

  const [year, month] = value.split("-");

  return `${month}/${year}`;
}

/** `03/2024 — atual` for a job somebody is still in. */
export function describePeriod(start: string, end: string | null): string {
  return `${formatMonth(start)} — ${end === null ? "atual" : formatMonth(end)}`;
}

/** The `yyyy-MM` form the API takes, checked the same way it checks it. */
export function isMonth(value: string): boolean {
  if (!/^\d{4}-\d{2}$/.test(value)) {
    return false;
  }

  const month = Number(value.slice(5));

  return month >= 1 && month <= 12;
}

function readHeader(value: unknown): ResumeHeader | null {
  if (typeof value !== "object" || value === null) {
    return null;
  }

  const row = value as Record<string, unknown>;

  if (typeof row.fullName !== "string") {
    return null;
  }

  return {
    fullName: row.fullName,
    headline: text(row.headline),
    location: text(row.location),
    email: text(row.email),
    phone: text(row.phone),
  };
}

function readExperience(value: unknown): ResumeExperience | null {
  if (typeof value !== "object" || value === null) {
    return null;
  }

  const row = value as Record<string, unknown>;
  const bullets = readList(row.bullets, readBullet);

  if (
    bullets === null ||
    typeof row.company !== "string" ||
    typeof row.role !== "string" ||
    typeof row.start !== "string"
  ) {
    return null;
  }

  return {
    company: row.company,
    role: row.role,
    start: row.start,
    end: text(row.end),
    bullets,
  };
}

function readBullet(value: unknown): ResumeBullet | null {
  if (typeof value !== "object" || value === null) {
    return null;
  }

  const row = value as Record<string, unknown>;

  if (typeof row.text !== "string" || !Array.isArray(row.skills)) {
    return null;
  }

  return {
    text: row.text,
    skills: row.skills.filter((skill: unknown): skill is string => typeof skill === "string"),
  };
}

function readEducation(value: unknown): ResumeEducation | null {
  if (typeof value !== "object" || value === null) {
    return null;
  }

  const row = value as Record<string, unknown>;

  if (
    typeof row.institution !== "string" ||
    typeof row.course !== "string" ||
    typeof row.start !== "string"
  ) {
    return null;
  }

  return {
    institution: row.institution,
    course: row.course,
    start: row.start,
    end: text(row.end),
  };
}

function readSkill(value: unknown): ResumeSkill | null {
  if (typeof value !== "object" || value === null) {
    return null;
  }

  const row = value as Record<string, unknown>;

  return typeof row.key === "string" && typeof row.displayName === "string"
    ? { key: row.key, displayName: row.displayName }
    : null;
}

function readSummary(value: unknown): ResumeVersionSummary | null {
  if (typeof value !== "object" || value === null) {
    return null;
  }

  const row = value as Record<string, unknown>;

  if (
    typeof row.version !== "number" ||
    typeof row.fullName !== "string" ||
    typeof row.experienceCount !== "number" ||
    typeof row.skillCount !== "number" ||
    typeof row.isCurrent !== "boolean" ||
    typeof row.createdAt !== "string"
  ) {
    return null;
  }

  return {
    version: row.version,
    fullName: row.fullName,
    headline: text(row.headline),
    experienceCount: row.experienceCount,
    skillCount: row.skillCount,
    isCurrent: row.isCurrent,
    createdAt: row.createdAt,
  };
}

/**
 * A list where one unusable entry spoils the whole list.
 *
 * Deliberately all-or-nothing, the way the profile's skills are: skipping a bad
 * job would show a résumé missing a job and let the next save store it that way.
 */
function readList<T>(value: unknown, read: (entry: unknown) => T | null): T[] | null {
  if (!Array.isArray(value)) {
    return null;
  }

  const kept: T[] = [];

  for (const entry of value) {
    const one = read(entry);

    if (one === null) {
      return null;
    }

    kept.push(one);
  }

  return kept;
}

function text(value: unknown): string | null {
  return typeof value === "string" ? value : null;
}
