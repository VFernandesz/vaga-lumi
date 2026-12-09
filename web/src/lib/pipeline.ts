/**
 * The pipeline: five stages, how a process ends, and what happened along the
 * way.
 *
 * The vocabulary is the API's, which is the provider's under English names, so
 * nothing here translates meaning — only wording, and only for the screen. The
 * reading half is pure and tested on its own; the writing half is the one call
 * a screen makes, with the antiforgery token the API's filter requires.
 */

import { apiBaseUrl } from "@/lib/api";
import { CSRF_HEADER, fetchAntiforgeryToken } from "@/lib/antiforgery";

const TIMEOUT_MS = 4_000;

/** Mirrors `PipelineStage` in the domain. */
export type PipelineStage = "Saved" | "Applied" | "InProcess" | "Offer" | "Closed";

/**
 * The five stages, in the order the board draws them.
 *
 * `url` is the word a link carries, because `?etapa=processo` is readable to
 * the person sharing it and `?stage=InProcess` is not — the same split the job
 * list already makes between the screen's URL and the API's query string.
 */
export const STAGES = [
  { value: "Saved", label: "Salva", url: "salva" },
  { value: "Applied", label: "Aplicada", url: "aplicada" },
  { value: "InProcess", label: "Em processo", url: "processo" },
  { value: "Offer", label: "Com oferta", url: "oferta" },
  { value: "Closed", label: "Encerrada", url: "encerrada" },
] as const satisfies ReadonlyArray<{ value: PipelineStage; label: string; url: string }>;

/** How a process ended. Only a closed one has an ending. */
export const OUTCOMES = [
  { value: "OfferAccepted", label: "Aceitei a oferta" },
  { value: "OfferDeclined", label: "Recusei a oferta" },
  { value: "NotSelected", label: "Não passei" },
  { value: "NoReply", label: "Sem resposta" },
  { value: "Withdrew", label: "Desisti" },
  { value: "JobClosed", label: "A vaga fechou" },
] as const;

/** What a history row may be, besides a stage change. */
export const EVENT_KINDS = [
  { value: "Note", label: "Nota" },
  { value: "Interview", label: "Entrevista" },
  { value: "TakeHome", label: "Take-home" },
  { value: "FollowUp", label: "Follow-up" },
  { value: "Offer", label: "Oferta" },
] as const;

const STAGE_VALUES: readonly string[] = STAGES.map((stage) => stage.value);

export type PipelineCard = {
  slug: string;
  title: string;
  companyName: string | null;
  /** `Open` or `Closed` — the advert, not the process. */
  jobStatus: string;
  stage: PipelineStage;
  stageSince: string | null;
  outcome: string | null;
  trackedAt: string | null;
  updatedAt: string;
  score: number | null;
  hidden: boolean;
};

export type PipelineColumn = {
  stage: PipelineStage;
  count: number;
  cards: PipelineCard[];
};

export type PipelineBoard = {
  columns: PipelineColumn[];
  total: number;
  shown: number;
  /** Whether there are more processes than the board is showing. */
  truncated: boolean;
};

/** One row of a process's history. */
export type PipelineEvent = {
  kind: string;
  fromStage: string | null;
  toStage: string | null;
  outcome: string | null;
  /** Plain text, written by the reader. Never rendered as Markdown. */
  note: string | null;
  occurredAt: string;
};

export function stageLabel(value: string | null): string | null {
  return STAGES.find((stage) => stage.value === value)?.label ?? value;
}

export function outcomeLabel(value: string | null): string | null {
  return OUTCOMES.find((outcome) => outcome.value === value)?.label ?? value;
}

export function kindLabel(value: string): string {
  return EVENT_KINDS.find((kind) => kind.value === value)?.label ?? value;
}

export function isStage(value: unknown): value is PipelineStage {
  return typeof value === "string" && STAGE_VALUES.includes(value);
}

/**
 * One history row as a line of Portuguese.
 *
 * Pure, so the wording is tested without a browser. A move reads as a move and
 * everything else reads as its kind, which is the one distinction the screen
 * needs: "Aplicada → Em processo" is the process, and "Entrevista" is a thing
 * that happened inside it.
 */
export function describeEvent(event: PipelineEvent): string {
  if (event.kind !== "StageChange") {
    return kindLabel(event.kind);
  }

  if (event.toStage === null) {
    return "Saiu da lista";
  }

  const to = stageLabel(event.toStage) ?? event.toStage;

  if (event.fromStage === null) {
    return `Entrou como ${to}`;
  }

  // An ending corrected without the stage moving: both sides are Encerrada, and
  // an arrow from a thing to itself would read as a bug rather than as a fix.
  if (event.fromStage === event.toStage) {
    return `${to} · ${outcomeLabel(event.outcome) ?? "sem desfecho"}`;
  }

  return `${stageLabel(event.fromStage)} → ${to}`;
}

/** Validated field by field rather than cast, like every response this app reads. */
export function readBoard(body: unknown): PipelineBoard | null {
  if (typeof body !== "object" || body === null) {
    return null;
  }

  const { columns, total, shown, truncated } = body as Record<string, unknown>;

  if (!Array.isArray(columns) || typeof total !== "number" || typeof shown !== "number") {
    return null;
  }

  const read: PipelineColumn[] = [];

  for (const entry of columns) {
    const column = readColumn(entry);

    if (column === null) {
      return null;
    }

    read.push(column);
  }

  return { columns: read, total, shown, truncated: truncated === true };
}

function readColumn(value: unknown): PipelineColumn | null {
  if (typeof value !== "object" || value === null) {
    return null;
  }

  const row = value as Record<string, unknown>;

  if (!isStage(row.stage) || !Array.isArray(row.cards)) {
    return null;
  }

  const cards: PipelineCard[] = [];

  for (const entry of row.cards) {
    const card = readCard(entry);

    if (card === null) {
      return null;
    }

    cards.push(card);
  }

  return {
    stage: row.stage,
    count: typeof row.count === "number" ? row.count : cards.length,
    cards,
  };
}

function readCard(value: unknown): PipelineCard | null {
  if (typeof value !== "object" || value === null) {
    return null;
  }

  const row = value as Record<string, unknown>;

  if (typeof row.slug !== "string" || typeof row.title !== "string" || !isStage(row.stage)) {
    return null;
  }

  return {
    slug: row.slug,
    title: row.title,
    companyName: text(row.companyName),
    jobStatus: typeof row.jobStatus === "string" ? row.jobStatus : "Open",
    stage: row.stage,
    stageSince: text(row.stageSince),
    outcome: text(row.outcome),
    trackedAt: text(row.trackedAt),
    updatedAt: typeof row.updatedAt === "string" ? row.updatedAt : "",
    score: typeof row.score === "number" ? row.score : null,
    hidden: row.hidden === true,
  };
}

/**
 * One history row.
 *
 * A row that cannot be read is dropped rather than failing the page: the
 * history is context beside a job, and losing one line of it is better than
 * losing the advert. The decision itself — the stage — is read strictly, in
 * `interest.ts`, because a wrong answer there is a button that lies.
 */
export function readEvent(value: unknown): PipelineEvent | null {
  if (typeof value !== "object" || value === null) {
    return null;
  }

  const row = value as Record<string, unknown>;

  if (typeof row.kind !== "string" || typeof row.occurredAt !== "string") {
    return null;
  }

  return {
    kind: row.kind,
    fromStage: text(row.fromStage),
    toStage: text(row.toStage),
    outcome: text(row.outcome),
    note: text(row.note),
    occurredAt: row.occurredAt,
  };
}

export function readEvents(value: unknown): PipelineEvent[] {
  if (!Array.isArray(value)) {
    return [];
  }

  return value
    .map(readEvent)
    .filter((event): event is PipelineEvent => event !== null);
}

type Options = {
  cookieHeader?: string;
  fetchImpl?: typeof fetch;
  baseUrl?: string;
};

/**
 * Reads the board from the API.
 *
 * Null means "could not read it", never "empty": an empty board and a broken
 * one look the same on screen otherwise, and one of them is a lie about
 * somebody's job search.
 */
export async function fetchBoard(options: Options = {}): Promise<PipelineBoard | null> {
  const { cookieHeader, fetchImpl = fetch, baseUrl } = options;

  if (!cookieHeader) {
    return null;
  }

  let response: Response;

  try {
    response = await fetchImpl(new URL("/pipeline", apiBaseUrl(baseUrl)), {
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
    return readBoard(await response.json());
  } catch {
    return null;
  }
}

/** What a move asks for. Everything but the stage is optional. */
export type StageChange = {
  stage: PipelineStage;
  outcome?: string | null;
  note?: string | null;
  occurredAt?: string | null;
};

/** What a history row asks for. */
export type NewEvent = {
  kind?: string;
  note: string;
  occurredAt?: string | null;
};

export type WriteFailure = "missing" | "notInPipeline" | "failed";

export type WriteResult<T> =
  | { kind: "done"; value: T }
  | { kind: "failed"; reason: WriteFailure };

/** The body a move sends, with the fields the reader left blank dropped. */
export function stageBody(change: StageChange): Record<string, unknown> {
  return prune({
    stage: change.stage,
    outcome: change.outcome ?? undefined,
    note: change.note ?? undefined,
    occurredAt: change.occurredAt ?? undefined,
  });
}

/** Writes a history row against a process already on the board. */
export async function sendEvent(
  slug: string,
  event: NewEvent,
  fetchImpl: typeof fetch = fetch,
): Promise<WriteResult<PipelineEvent | null>> {
  return writePipeline(
    `/api/jobs/${encodeURIComponent(slug)}/events`,
    "POST",
    prune({
      kind: event.kind,
      note: event.note,
      occurredAt: event.occurredAt ?? undefined,
    }),
    fetchImpl,
    readEvent,
  );
}

/**
 * The one request shape every pipeline write shares.
 *
 * Exported because the move lives in `interest.ts`, where a `JobInterest` is
 * read — the two files point one way, and this is the direction: the pipeline
 * knows nothing about the decision, and the decision borrows the request.
 *
 * Runs in the browser, through the app's own `/api` proxy, so the session
 * cookie is attached by the browser and nothing here handles a token beyond the
 * antiforgery one — which is public by design and useless without the cookie.
 *
 * 409 is its own failure because it has its own fix: the job is not on the
 * board yet, and "save it first" is a different sentence from "try again".
 */
export async function writePipeline<T>(
  path: string,
  method: "PUT" | "POST",
  body: Record<string, unknown>,
  fetchImpl: typeof fetch,
  read: (value: unknown) => T,
): Promise<WriteResult<T>> {
  const token = await fetchAntiforgeryToken(fetchImpl);

  if (token === null) {
    return { kind: "failed", reason: "failed" };
  }

  let response: Response;

  try {
    response = await fetchImpl(path, {
      method,
      headers: { [CSRF_HEADER]: token, "content-type": "application/json" },
      body: JSON.stringify(body),
      cache: "no-store",
    });
  } catch {
    return { kind: "failed", reason: "failed" };
  }

  if (response.status === 404) {
    return { kind: "failed", reason: "missing" };
  }

  if (response.status === 409) {
    return { kind: "failed", reason: "notInPipeline" };
  }

  if (!response.ok) {
    return { kind: "failed", reason: "failed" };
  }

  try {
    return { kind: "done", value: read(await response.json()) };
  } catch {
    return { kind: "failed", reason: "failed" };
  }
}

/**
 * Drops the fields that were not filled in.
 *
 * The API refuses an unknown field and reads an absent one as "not given", so
 * sending `outcome: null` where the form left it blank would be a different
 * request from the one the reader made.
 */
function prune(body: Record<string, unknown>): Record<string, unknown> {
  return Object.fromEntries(
    Object.entries(body).filter(([, value]) => value !== undefined && value !== ""),
  );
}

function text(value: unknown): string | null {
  return typeof value === "string" && value !== "" ? value : null;
}
