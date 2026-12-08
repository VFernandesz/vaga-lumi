/**
 * Reads the profile from the server.
 *
 * Same shape as `credentials.ts` and for the same reasons: it runs inside the
 * compose network, so it asks the API directly, and a server-side `fetch` has no
 * cookie jar, so the browser's cookie is passed along by hand.
 *
 * Everything that comes back is validated rather than cast. The API is ours, but
 * a response that arrived in an unexpected shape would otherwise reach the form
 * as `undefined` fields and render as empty inputs — a silent wrong answer where
 * "could not read the profile" is the honest one.
 */

import { apiBaseUrl } from "@/lib/api";

const TIMEOUT_MS = 2_000;

/** Matches `ProfileSkill` in the domain. Short on purpose; see adr/0014. */
export const MIN_WEIGHT = 1;
export const MAX_WEIGHT = 5;
export const MAX_YEARS = 60;
export const MAX_SKILLS = 100;

/**
 * The names the API spells these with, paired with Portuguese labels for the
 * screen. The wire value is the enum name, so the translation lives here and
 * nothing is parsed from a label.
 */
export const SENIORITIES = [
  { value: "Junior", label: "Júnior" },
  { value: "Mid", label: "Pleno" },
  { value: "Senior", label: "Sênior" },
  { value: "Staff", label: "Staff" },
  { value: "Leadership", label: "Liderança" },
] as const;

export const HIRING_MODELS = [
  { value: "Pj", label: "PJ" },
  { value: "Eor", label: "EOR" },
  { value: "Clt", label: "CLT" },
] as const;

export type ProfileSkill = {
  /** The canonical skill, as the server spelled it. */
  key: string;
  /** What to show: the curated spelling, or the text as it was typed. */
  name: string;
  weight: number;
  years: number | null;
};

export type Profile = {
  targetSeniority: string | null;
  preferredHiringModels: string[];
  skills: ProfileSkill[];
  updatedAt: string | null;
};

/** What a profile nobody has filled in looks like, and the form's starting point. */
export const EMPTY_PROFILE: Profile = {
  targetSeniority: null,
  preferredHiringModels: [],
  skills: [],
  updatedAt: null,
};

type Options = {
  cookieHeader?: string;
  fetchImpl?: typeof fetch;
  baseUrl?: string;
};

export async function fetchProfile(options: Options = {}): Promise<Profile | null> {
  const { cookieHeader, fetchImpl = fetch, baseUrl } = options;

  if (!cookieHeader) {
    return null;
  }

  let response: Response;

  try {
    response = await fetchImpl(new URL("/me/profile", apiBaseUrl(baseUrl)), {
      headers: { cookie: cookieHeader },
      cache: "no-store",
      signal: AbortSignal.timeout(TIMEOUT_MS),
    });
  } catch {
    // Unknown, not "empty". The screen says so rather than offering a blank form
    // that would overwrite a stored profile the moment it was saved.
    return null;
  }

  if (!response.ok) {
    return null;
  }

  try {
    return readProfile(await response.json());
  } catch {
    return null;
  }
}

export function readProfile(body: unknown): Profile | null {
  if (typeof body !== "object" || body === null) {
    return null;
  }

  const skills = readSkills(body);

  if (skills === null) {
    return null;
  }

  return {
    targetSeniority: readSeniority(body),
    preferredHiringModels: readHiringModels(body),
    skills,
    updatedAt:
      "updatedAt" in body && typeof body.updatedAt === "string" ? body.updatedAt : null,
  };
}

/**
 * An unknown value becomes none rather than being passed through. The select has
 * a fixed set of options, and a value outside it would render as no selection
 * while still being submitted.
 */
function readSeniority(body: object): string | null {
  if (!("targetSeniority" in body) || typeof body.targetSeniority !== "string") {
    return null;
  }

  return SENIORITIES.some((entry) => entry.value === body.targetSeniority)
    ? body.targetSeniority
    : null;
}

function readHiringModels(body: object): string[] {
  if (!("preferredHiringModels" in body) || !Array.isArray(body.preferredHiringModels)) {
    return [];
  }

  return body.preferredHiringModels.filter(
    (value: unknown): value is string =>
      typeof value === "string" && HIRING_MODELS.some((entry) => entry.value === value),
  );
}

/** Null when the field is unusable, which is different from an empty list. */
function readSkills(body: object): ProfileSkill[] | null {
  if (!("skills" in body) || !Array.isArray(body.skills)) {
    return null;
  }

  const skills: ProfileSkill[] = [];

  for (const entry of body.skills) {
    if (typeof entry !== "object" || entry === null) {
      return null;
    }

    const { key, name, weight, years } = entry as Record<string, unknown>;

    if (typeof key !== "string" || typeof name !== "string" || typeof weight !== "number") {
      return null;
    }

    skills.push({
      key,
      name,
      weight,
      years: typeof years === "number" ? years : null,
    });
  }

  return skills;
}
