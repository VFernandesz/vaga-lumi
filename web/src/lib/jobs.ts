/**
 * The job list: the filters a URL carries, and the page the API answers with.
 *
 * The screen's URL is in Portuguese (`?nota=70&nivel=pleno`) and the API's query
 * string is in English (`?minScore=70&level=Mid`). The translation lives here,
 * in one direction only: the URL is the source of truth for what is on screen,
 * and this file turns it into a request.
 *
 * The two sides also disagree on purpose about a word they do not know. The API
 * refuses it — a machine reader must not be handed a different answer than the
 * one it asked for — while this file drops it and shows the filter as unset,
 * because a shared link with a typo in it should still open, and a person can
 * see which filters are active. The API is still the one enforcing the bounds.
 */

import { apiBaseUrl } from "@/lib/api";
import { readInterest, type JobInterest } from "@/lib/interest";
import { STAGES } from "@/lib/pipeline";
import { HIRING_MODELS, SENIORITIES } from "@/lib/profile";

const TIMEOUT_MS = 4_000;

/** Mirrors `JobListQuery` in the application layer. */
export const MIN_SCORE = 0;
export const MAX_SCORE = 100;
export const DEFAULT_PAGE_SIZE = 20;
export const MAX_PAGE = 1_000;

/**
 * The word a URL carries for each seniority, since "pleno" is not what the API
 * calls `Mid`. Only the URL word lives here: the labels stay where the profile
 * screen already keeps them, so the two screens cannot drift apart.
 */
const LEVEL_WORDS: Record<string, string> = {
  Junior: "junior",
  Mid: "pleno",
  Senior: "senior",
  Staff: "staff",
  Leadership: "lideranca",
};

export const LEVELS = SENIORITIES.map((level) => ({
  ...level,
  url: LEVEL_WORDS[level.value] ?? level.value.toLowerCase(),
}));

/** `Pj` is `pj` in a URL, so these need no table. */
export const CONTRACTS = HIRING_MODELS.map((model) => ({
  ...model,
  url: model.value.toLowerCase(),
}));

/** The status words this screen puts in a URL, paired with the API's own. */
export const SITUATIONS = [
  { value: "abertas", api: "open", label: "Abertas" },
  { value: "fechadas", api: "closed", label: "Fechadas" },
  { value: "todas", api: "all", label: "Todas" },
] as const;

/** What the screen shows as selected, and what the request is built from. */
export type JobFilters = {
  minScore: number | null;
  skill: string | null;
  seniority: string | null;
  hiringModel: string | null;
  /**
   * A pipeline stage, as the API spells it.
   *
   * The reader's own decision rather than anything the catalogue knows, which
   * is why it is worth having beside the board: "em processo e ainda aberta"
   * is a question about both halves, and the board cannot ask the other one.
   */
  stage: string | null;
  /** One of `SITUATIONS`. Never null: a missing one means open, as the API's does. */
  situation: string;
  /**
   * Whether the jobs this reader hid are in the list.
   *
   * The one filter whose default removes something the reader did not name on
   * this visit — they named it when they hid it. `?ocultas=1` brings them back,
   * which is what keeps hiding a filter rather than a deletion.
   */
  includeHidden: boolean;
  page: number;
};

export const DEFAULT_FILTERS: JobFilters = {
  minScore: null,
  skill: null,
  seniority: null,
  hiringModel: null,
  stage: null,
  situation: "abertas",
  includeHidden: false,
  page: 1,
};

export type JobMatch = {
  value: number;
  /** The advert listed no readable skill, so the number is not a measurement. */
  skillsUnknown: boolean;
  matched: string[];
  missing: string[];
};

export type Job = {
  slug: string;
  title: string;
  companyName: string | null;
  location: string | null;
  seniority: string | null;
  hiringModels: string[];
  status: string;
  publishedAt: string | null;
  /** Null for a job nobody has scored: no profile yet, or it arrived since. */
  match: JobMatch | null;
  /** Never null: a job nobody decided anything about is two falses. */
  interest: JobInterest;
};

export type JobPage = {
  items: Job[];
  total: number;
  page: number;
  pageSize: number;
};

/** What the URL carries, as Next hands it over. */
export type RawSearchParams = Record<string, string | string[] | undefined>;

/**
 * Reads the filters out of a URL.
 *
 * Anything unusable becomes unset rather than an error: an unknown seniority, a
 * score that is not a number or is out of range, a page below one. A repeated
 * parameter takes its first value, which is what a form would have sent.
 */
export function parseFilters(params: RawSearchParams): JobFilters {
  return {
    minScore: readScore(single(params.nota)),
    skill: readSkill(single(params.skill)),
    seniority: readFrom(LEVELS, single(params.nivel)),
    hiringModel: readFrom(CONTRACTS, single(params.contrato)),
    stage: readFrom(STAGES, single(params.etapa)),
    situation: readSituation(single(params.situacao)),
    includeHidden: readFlag(single(params.ocultas)),
    page: readPageNumber(single(params.pagina)),
  };
}

/** The API's query string for these filters. Absent means unset, as it does there. */
export function toApiQuery(filters: JobFilters): string {
  const query = new URLSearchParams();

  if (filters.minScore !== null) {
    query.set("minScore", String(filters.minScore));
  }

  if (filters.skill !== null) {
    query.set("skill", filters.skill);
  }

  if (filters.seniority !== null) {
    query.set("level", filters.seniority);
  }

  if (filters.hiringModel !== null) {
    query.set("contract", filters.hiringModel);
  }

  if (filters.stage !== null) {
    query.set("stage", filters.stage);
  }

  query.set("status", apiStatus(filters.situation));

  if (filters.includeHidden) {
    query.set("includeHidden", "true");
  }

  if (filters.page > 1) {
    query.set("page", String(filters.page));
  }

  return query.toString();
}

/**
 * The screen's own URL for these filters, with one value replaced.
 *
 * Used for the pager and for clearing a filter, so a link never has to be built
 * by string concatenation somewhere else — and so changing a filter always
 * returns to page one, since page four of a different search is not a place
 * anybody asked to be.
 */
export function toScreenQuery(filters: JobFilters, changes: Partial<JobFilters> = {}): string {
  const merged = { ...filters, ...changes };
  const page = "page" in changes ? merged.page : 1;
  const query = new URLSearchParams();

  if (merged.minScore !== null) {
    query.set("nota", String(merged.minScore));
  }

  if (merged.skill !== null) {
    query.set("skill", merged.skill);
  }

  if (merged.seniority !== null) {
    query.set("nivel", urlWord(LEVELS, merged.seniority));
  }

  if (merged.hiringModel !== null) {
    query.set("contrato", urlWord(CONTRACTS, merged.hiringModel));
  }

  if (merged.stage !== null) {
    query.set("etapa", urlWord(STAGES, merged.stage));
  }

  if (merged.situation !== DEFAULT_FILTERS.situation) {
    query.set("situacao", merged.situation);
  }

  if (merged.includeHidden) {
    query.set("ocultas", "1");
  }

  if (page > 1) {
    query.set("pagina", String(page));
  }

  const text = query.toString();

  return text === "" ? "/vagas" : `/vagas?${text}`;
}

/**
 * How confident the score is worth sounding.
 *
 * A band, not a verdict: the number is explainable and never hides a job, so
 * this only decides how loudly a card presents it. The thresholds are the ones
 * ADR 0015 describes as a useful match (70) and a partial one (40).
 */
export function scoreBand(value: number): "strong" | "fair" | "weak" {
  if (value >= 70) {
    return "strong";
  }

  return value >= 40 ? "fair" : "weak";
}

/** How many pages the total divides into, at least one. */
export function pageCount(page: JobPage): number {
  return Math.max(1, Math.ceil(page.total / page.pageSize));
}

type Options = {
  cookieHeader?: string;
  fetchImpl?: typeof fetch;
  baseUrl?: string;
};

/**
 * Reads one page from the API.
 *
 * Null means "could not read it", never "empty": the screen says so rather than
 * presenting an empty catalogue, which is the one wrong answer a job list must
 * not give.
 */
export async function fetchJobs(
  filters: JobFilters,
  options: Options = {},
): Promise<JobPage | null> {
  const { cookieHeader, fetchImpl = fetch, baseUrl } = options;

  if (!cookieHeader) {
    return null;
  }

  const url = new URL("/jobs", apiBaseUrl(baseUrl));
  url.search = toApiQuery(filters);

  let response: Response;

  try {
    response = await fetchImpl(url, {
      headers: { cookie: cookieHeader },
      cache: "no-store",
      signal: AbortSignal.timeout(TIMEOUT_MS),
    });
  } catch {
    return null;
  }

  if (!response.ok) {
    return null;
  }

  try {
    return readPage(await response.json());
  } catch {
    return null;
  }
}

/** Validated rather than cast, like every other response this app reads. */
export function readPage(body: unknown): JobPage | null {
  if (typeof body !== "object" || body === null) {
    return null;
  }

  const { items, total, page, pageSize } = body as Record<string, unknown>;

  if (
    !Array.isArray(items) ||
    typeof total !== "number" ||
    typeof page !== "number" ||
    typeof pageSize !== "number"
  ) {
    return null;
  }

  const jobs: Job[] = [];

  for (const entry of items) {
    const job = readJob(entry);

    if (job === null) {
      return null;
    }

    jobs.push(job);
  }

  return { items: jobs, total, page, pageSize };
}

function readJob(entry: unknown): Job | null {
  if (typeof entry !== "object" || entry === null) {
    return null;
  }

  const row = entry as Record<string, unknown>;

  if (typeof row.slug !== "string" || typeof row.title !== "string") {
    return null;
  }

  // A score that is there but unreadable is not the same as no score: saying
  // "sem nota" about a job that has one would be the wrong answer, so the whole
  // page is refused and the screen says it could not read it.
  let match: JobMatch | null = null;

  if (row.match !== undefined && row.match !== null) {
    match = readMatch(row.match);

    if (match === null) {
      return null;
    }
  }

  // Same reasoning as the score, and the stakes are a button: a card offering to
  // follow a job the reader already follows is a wrong answer, not a missing one.
  const interest = readInterest(row.interest);

  if (interest === "unreadable") {
    return null;
  }

  return {
    slug: row.slug,
    title: row.title,
    companyName: text(row.companyName),
    location: text(row.location),
    seniority: text(row.seniority),
    hiringModels: Array.isArray(row.hiringModels)
      ? row.hiringModels.filter((value): value is string => typeof value === "string")
      : [],
    status: typeof row.status === "string" ? row.status : "Open",
    publishedAt: text(row.publishedAt),
    match,
    interest,
  };
}

function readMatch(value: unknown): JobMatch | null {
  if (typeof value !== "object" || value === null) {
    return null;
  }

  const row = value as Record<string, unknown>;

  if (typeof row.value !== "number") {
    return null;
  }

  return {
    value: row.value,
    skillsUnknown: row.skillsUnknown === true,
    matched: names(row.matched),
    missing: names(row.missing),
  };
}

function names(value: unknown): string[] {
  return Array.isArray(value)
    ? value.filter((entry): entry is string => typeof entry === "string")
    : [];
}

function text(value: unknown): string | null {
  return typeof value === "string" && value !== "" ? value : null;
}

function single(value: string | string[] | undefined): string | undefined {
  return Array.isArray(value) ? value[0] : value;
}

function readScore(value: string | undefined): number | null {
  if (value === undefined || value.trim() === "") {
    return null;
  }

  const score = Number(value);

  return Number.isInteger(score) && score >= MIN_SCORE && score <= MAX_SCORE ? score : null;
}

/**
 * A canonical key as the server spells them, so only what a key may contain is
 * passed on. Lower case, unaccented, and short — anything else would be refused
 * by the API, and dropping it here keeps a mistyped link opening.
 */
function readSkill(value: string | undefined): string | null {
  if (value === undefined) {
    return null;
  }

  const skill = value.trim().toLowerCase();

  return /^[a-z0-9][a-z0-9 .+#-]{0,79}$/.test(skill) ? skill : null;
}

/**
 * A page number the API would accept. Anything else becomes the first page, and
 * a number past the API's last page is clamped to it rather than refused: a
 * hand-edited URL should land somewhere, not on an error.
 */
function readPageNumber(value: string | undefined): number {
  if (value === undefined) {
    return 1;
  }

  const page = Number(value);

  if (!Number.isInteger(page) || page < 1) {
    return 1;
  }

  return Math.min(page, MAX_PAGE);
}

/**
 * The API's name for a word in the URL.
 *
 * Both spellings are accepted — `?nivel=pleno`, which is what this screen
 * writes, and `?nivel=Mid`, which is what the API itself answers to — so a link
 * built from either half of the vocabulary opens.
 */
function readFrom(
  known: ReadonlyArray<{ value: string; url: string }>,
  value: string | undefined,
): string | null {
  if (value === undefined) {
    return null;
  }

  const word = value.trim().toLowerCase();
  const match = known.find((entry) => entry.url === word || entry.value.toLowerCase() === word);

  return match?.value ?? null;
}

/**
 * A flag in the screen's own URL: present and not an explicit no means yes.
 *
 * `?ocultas=1`, `?ocultas=true` and a bare `?ocultas` all mean the same thing,
 * because all three are what somebody hand-editing a link would write. `0` and
 * `false` mean no, so a link can also carry the default explicitly.
 */
function readFlag(value: string | undefined): boolean {
  if (value === undefined) {
    return false;
  }

  const word = value.trim().toLowerCase();

  return word !== "0" && word !== "false" && word !== "nao" && word !== "não";
}

function readSituation(value: string | undefined): string {
  if (value === undefined) {
    return DEFAULT_FILTERS.situation;
  }

  const match = SITUATIONS.find(
    (entry) => entry.value === value.trim().toLowerCase(),
  );

  return match?.value ?? DEFAULT_FILTERS.situation;
}

function urlWord(known: ReadonlyArray<{ value: string; url: string }>, value: string): string {
  return known.find((entry) => entry.value === value)?.url ?? value.toLowerCase();
}

function apiStatus(situation: string): string {
  return SITUATIONS.find((entry) => entry.value === situation)?.api ?? "open";
}
