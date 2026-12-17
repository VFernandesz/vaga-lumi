import { CSRF_HEADER, fetchAntiforgeryToken } from "@/lib/antiforgery";
import { apiBaseUrl } from "@/lib/api";

/**
 * Tailored résumés: one per generation, drawn by the worker in the background.
 *
 * Runs in the browser. The job page asks for one, then polls the list until
 * nothing is pending. The PDF is reached through the API's own route, which
 * checks ownership through the row — the page never builds a file path.
 */

export type TailoringStatus = "Pending" | "Ready" | "Failed";

const STATUSES: readonly TailoringStatus[] = ["Pending", "Ready", "Failed"];

/**
 * How the lines were chosen: by the rules alone, reworded by a model too, or
 * reworded by an answer the person pasted from their own assistant.
 */
export type TailoringMethod = "Rules" | "Llm" | "Manual";

const METHODS: readonly TailoringMethod[] = ["Rules", "Llm", "Manual"];

/** What the page sends: the API reads the method in lower case. */
export type RequestMethod = "rules" | "llm";

export type TailoredResume = {
  id: string;
  status: TailoringStatus;
  method: TailoringMethod;
  baseVersion: number;
  requestedAt: string;
  completedAt: string | null;
  matched: string[];
  keptBullets: number | null;
  droppedBullets: number | null;
  fileSize: number | null;
  failure: string | null;
  model: string | null;
  rewrittenBullets: number | null;
};

/** The list, and whether this server can reword with a model at all. */
export type TailoredList = { items: TailoredResume[]; llmAvailable: boolean };

export type ListResult =
  | ({ kind: "list" } & TailoredList)
  | { kind: "missing" }
  | { kind: "failed" };

export type RequestFailure =
  | "noResume"
  | "limit"
  | "notConfigured"
  | "budget"
  | "selectionChanged"
  | "unreadableAnswer"
  | "answerMismatch"
  | "stillGenerating"
  | "missing"
  | "failed";

/**
 * The API's titles for the refusals that share a status with another one:
 * 409 is also "no résumé", 422 has two causes, 429 is also the daily limit. The titles are fixed
 * strings the API's own tests pin, which makes them the cheapest way to tell
 * the cases apart.
 */
const NOT_CONFIGURED_TITLE = "No model is configured on this server.";
const BUDGET_TITLE = "You have reached today's AI budget.";
const SELECTION_CHANGED_TITLE = "The job or the résumé changed since the prompt was copied.";
const UNREADABLE_ANSWER_TITLE = "The answer is not in the shape asked for.";
const STILL_GENERATING_TITLE = "A generation for this job is still running.";
const ANSWER_MISMATCH_TITLE = "The answer is not about the lines that were sent.";

/** The prompt to paste into one's own assistant, with the fingerprint the answer goes back with. */
export type ManualPrompt = { prompt: string; fingerprint: string };

export type ManualPromptResult =
  | ({ kind: "ready" } & ManualPrompt)
  | { kind: "failed"; reason: "noResume" | "missing" | "failed" };

export type RequestResult =
  | { kind: "queued"; row: TailoredResume }
  | { kind: "failed"; reason: RequestFailure; retryAfterSeconds: number | null };

/** The same budget the job page's own read has. */
const SERVER_TIMEOUT_MS = 4_000;

/** How often the page asks again while something is being drawn. */
export const POLL_INTERVAL_MS = 3000;

/**
 * How many times it asks before giving up and leaving a button to ask again.
 * A minute and a half: the worker draws a PDF in well under a second once it
 * gets to it, so a row pending for longer than this means the worker is down,
 * and polling for ever would only hide that.
 */
export const POLL_LIMIT = 30;

export function listPath(slug: string): string {
  return `/api/jobs/${encodeURIComponent(slug)}/tailored-resumes`;
}

export function promptPath(slug: string): string {
  return `${listPath(slug)}/prompt`;
}

export function pdfHref(id: string): string {
  return `/api/tailored-resumes/${encodeURIComponent(id)}/pdf`;
}

export function hasPending(items: readonly TailoredResume[]): boolean {
  return items.some((item) => item.status === "Pending");
}

/**
 * Reads one row, refusing anything that does not look like one.
 *
 * Strict on the fields the screen branches on: a status this page does not
 * know would be drawn as something it is not, and a missing id would make a
 * download link to nowhere.
 */
export function readTailored(value: unknown): TailoredResume | "unreadable" {
  if (typeof value !== "object" || value === null) {
    return "unreadable";
  }

  const row = value as Record<string, unknown>;

  if (
    typeof row.id !== "string"
    || row.id.length === 0
    || !STATUSES.includes(row.status as TailoringStatus)
    || !METHODS.includes(row.method as TailoringMethod)
    || typeof row.baseVersion !== "number"
    || typeof row.requestedAt !== "string"
  ) {
    return "unreadable";
  }

  const matched = Array.isArray(row.matched)
    ? row.matched.filter((skill): skill is string => typeof skill === "string")
    : [];

  return {
    id: row.id,
    status: row.status as TailoringStatus,
    method: row.method as TailoringMethod,
    baseVersion: row.baseVersion,
    requestedAt: row.requestedAt,
    completedAt: typeof row.completedAt === "string" ? row.completedAt : null,
    matched,
    keptBullets: typeof row.keptBullets === "number" ? row.keptBullets : null,
    droppedBullets: typeof row.droppedBullets === "number" ? row.droppedBullets : null,
    fileSize: typeof row.fileSize === "number" ? row.fileSize : null,
    failure: typeof row.failure === "string" ? row.failure : null,
    model: typeof row.model === "string" ? row.model : null,
    rewrittenBullets: typeof row.rewrittenBullets === "number" ? row.rewrittenBullets : null,
  };
}

/**
 * Reads the list, refusing one that does not say whether a model is available:
 * guessing either way would show a button that cannot work or hide one that can.
 */
export function readTailoredList(value: unknown): TailoredList | "unreadable" {
  if (
    typeof value !== "object"
    || value === null
    || !Array.isArray((value as { items?: unknown }).items)
    || typeof (value as { llmAvailable?: unknown }).llmAvailable !== "boolean"
  ) {
    return "unreadable";
  }

  const items: TailoredResume[] = [];

  for (const entry of (value as { items: unknown[] }).items) {
    const row = readTailored(entry);

    if (row === "unreadable") {
      return "unreadable";
    }

    items.push(row);
  }

  return { items, llmAvailable: (value as { llmAvailable: boolean }).llmAvailable };
}

/** In the browser, through the proxy: what the page polls. */
export async function fetchTailored(
  slug: string,
  fetchImpl: typeof fetch = fetch,
): Promise<ListResult> {
  try {
    return await readListResponse(await fetchImpl(listPath(slug), { cache: "no-store" }));
  } catch {
    return { kind: "failed" };
  }
}

type ServerOptions = {
  cookieHeader?: string;
  fetchImpl?: typeof fetch;
  baseUrl?: string;
};

/** On the server, straight to the API: what the page is first drawn with. */
export async function fetchTailoredOnServer(
  slug: string,
  options: ServerOptions = {},
): Promise<ListResult> {
  const { cookieHeader, fetchImpl = fetch, baseUrl } = options;

  if (!cookieHeader || slug === "") {
    return { kind: "failed" };
  }

  const url = new URL(`/jobs/${encodeURIComponent(slug)}/tailored-resumes`, apiBaseUrl(baseUrl));

  try {
    return await readListResponse(
      await fetchImpl(url, {
        headers: { cookie: cookieHeader },
        cache: "no-store",
        signal: AbortSignal.timeout(SERVER_TIMEOUT_MS),
      }),
    );
  } catch {
    return { kind: "failed" };
  }
}

async function readListResponse(response: Response): Promise<ListResult> {
  if (response.status === 404) {
    return { kind: "missing" };
  }

  if (!response.ok) {
    return { kind: "failed" };
  }

  const list = readTailoredList(await response.json());

  return list === "unreadable" ? { kind: "failed" } : { kind: "list", ...list };
}

/**
 * Asks for a tailored résumé for this job.
 *
 * 202 and 200 are the same answer to the page — a row to watch — since asking
 * while one is still pending returns that one rather than queueing another.
 */
export async function requestTailored(
  slug: string,
  method: RequestMethod,
  fetchImpl: typeof fetch = fetch,
): Promise<RequestResult> {
  return post(slug, { method }, fetchImpl);
}

/**
 * Hands the server an answer pasted from the person's own assistant, with the
 * fingerprint of the prompt it answers, so a copy made before the job or the
 * résumé changed is refused rather than printed against other lines.
 */
export async function requestManual(
  slug: string,
  answer: string,
  fingerprint: string,
  fetchImpl: typeof fetch = fetch,
): Promise<RequestResult> {
  return post(slug, { method: "manual", answer, fingerprint }, fetchImpl);
}

/** The prompt for the manual mode. Reading it creates nothing on the server. */
export async function fetchManualPrompt(
  slug: string,
  fetchImpl: typeof fetch = fetch,
): Promise<ManualPromptResult> {
  const failed = (reason: "noResume" | "missing" | "failed"): ManualPromptResult => ({ kind: "failed", reason });

  try {
    const response = await fetchImpl(promptPath(slug), { cache: "no-store" });

    if (response.status === 404) {
      return failed("missing");
    }

    if (response.status === 409) {
      return failed("noResume");
    }

    if (!response.ok) {
      return failed("failed");
    }

    const body: unknown = await response.json();
    const { prompt, fingerprint } = (typeof body === "object" && body !== null ? body : {}) as Record<string, unknown>;

    return typeof prompt === "string" && typeof fingerprint === "string" && /^[0-9a-f]{16}$/.test(fingerprint)
      ? { kind: "ready", prompt, fingerprint }
      : failed("failed");
  } catch {
    return failed("failed");
  }
}

/**
 * What stays in the answer box after the server refuses a paste.
 *
 * A stale copy empties it. The screen fetches a fresh prompt and fingerprint
 * at that point, and an answer written for the old prompt sent with the new
 * fingerprint would pass the server's comparison — printing lines written for
 * a résumé or a job that has since changed. The person has to ask their
 * assistant again. Any other refusal keeps the answer, which may only need
 * fixing or sending again later.
 */
export function answerAfterRefusal(reason: RequestFailure, answer: string): string {
  return reason === "selectionChanged" ? "" : answer;
}

/** Why the prompt could not be built, in the reader's terms. */
export function promptFailureMessage(reason: Extract<ManualPromptResult, { kind: "failed" }>["reason"]): string {
  switch (reason) {
    case "noResume":
      return "Salve o seu currículo antes: o texto é montado a partir dele.";
    case "missing":
      return "Esta vaga não está mais no catálogo.";
    case "failed":
      return "Não foi possível montar o texto agora. Tente de novo.";
  }
}

async function post(
  slug: string,
  body: Record<string, string>,
  fetchImpl: typeof fetch,
): Promise<RequestResult> {
  const failed = (reason: RequestFailure, retryAfterSeconds: number | null = null): RequestResult => ({
    kind: "failed",
    reason,
    retryAfterSeconds,
  });

  const token = await fetchAntiforgeryToken(fetchImpl);

  if (token === null) {
    return failed("failed");
  }

  let response: Response;

  try {
    response = await fetchImpl(listPath(slug), {
      method: "POST",
      headers: { [CSRF_HEADER]: token, "content-type": "application/json" },
      body: JSON.stringify(body),
      cache: "no-store",
    });
  } catch {
    return failed("failed");
  }

  if (response.status === 404) {
    return failed("missing");
  }

  if (response.status === 409) {
    const title = await problemTitle(response);

    return failed(
      title === NOT_CONFIGURED_TITLE
        ? "notConfigured"
        : title === SELECTION_CHANGED_TITLE
          ? "selectionChanged"
          : title === STILL_GENERATING_TITLE
            ? "stillGenerating"
            : "noResume",
    );
  }

  if (response.status === 422) {
    const title = await problemTitle(response);

    return failed(
      title === UNREADABLE_ANSWER_TITLE
        ? "unreadableAnswer"
        : title === ANSWER_MISMATCH_TITLE
          ? "answerMismatch"
          : "failed",
    );
  }

  if (response.status === 429) {
    const reason = (await problemTitle(response)) === BUDGET_TITLE ? "budget" : "limit";

    return failed(reason, retryAfter(response.headers.get("retry-after")));
  }

  if (!response.ok) {
    return failed("failed");
  }

  try {
    const row = readTailored(await response.json());

    return row === "unreadable" ? failed("failed") : { kind: "queued", row };
  } catch {
    return failed("failed");
  }
}

/** The problem's title, or null when the body is not a problem this page can read. */
async function problemTitle(response: Response): Promise<string | null> {
  try {
    const body: unknown = await response.json();

    return typeof body === "object" && body !== null && typeof (body as { title?: unknown }).title === "string"
      ? (body as { title: string }).title
      : null;
  } catch {
    return null;
  }
}

/** `Retry-After` in seconds, or null when it is missing or not a whole number. */
export function retryAfter(header: string | null): number | null {
  if (header === null || !/^\d+$/.test(header.trim())) {
    return null;
  }

  return Number.parseInt(header.trim(), 10);
}

/** "em 40 minutos", "em 3 horas": when the daily limit lets the next one through. */
export function waitText(seconds: number | null): string {
  if (seconds === null) {
    return "mais tarde";
  }

  if (seconds < 90) {
    return "em instantes";
  }

  const minutes = Math.ceil(seconds / 60);

  if (minutes < 90) {
    return `em ${minutes} minutos`;
  }

  return `em ${Math.ceil(minutes / 60)} horas`;
}

export function requestMessage(result: Extract<RequestResult, { kind: "failed" }>): string {
  switch (result.reason) {
    case "noResume":
      return "Salve o seu currículo antes: o adaptado é recortado dele.";
    case "limit":
      return `Você chegou ao limite do dia. Tente de novo ${waitText(result.retryAfterSeconds)}.`;
    case "notConfigured":
      return "Este servidor não tem um modelo de IA configurado. Gere por regras.";
    case "budget":
      return `Você chegou ao limite de uso da IA de hoje. Tente de novo ${waitText(result.retryAfterSeconds)}, ou gere por regras.`;
    case "selectionChanged":
      return "A vaga ou o currículo mudou depois que você copiou o texto. Copie o texto novo e peça ao assistente outra vez.";
    case "unreadableAnswer":
      return "Não encontrei a resposta no formato pedido. Cole a resposta inteira do assistente.";
    case "stillGenerating":
      return "Ainda há uma geração em andamento para esta vaga. Espere ela terminar e envie a resposta de novo.";
    case "answerMismatch":
      return "A resposta não traz exatamente as linhas do texto copiado. Cole a resposta inteira, da conversa em que você colou este texto.";
    case "missing":
      return "Esta vaga não está mais no catálogo.";
    case "failed":
      return "Não foi possível pedir agora. Tente de novo.";
  }
}

const FAILURES: Record<string, string> = {
  BaseResumeMissing: "a versão do currículo de origem não foi encontrada",
  RenderFailed:
    "o PDF não pôde ser desenhado — em geral é um caractere que a fonte não tem, como um emoji",
  StorageFailed: "o PDF não pôde ser gravado",
  ModelUnavailable: "a IA não respondeu. Tente de novo mais tarde",
  ModelOutputInvalid: "a resposta da IA veio fora do formato e foi descartada",
  Interrupted: "um erro inesperado interrompeu a geração depois de a IA responder. Tente de novo",
  SelectionChanged: "a vaga ou o currículo mudou depois que você colou a resposta. Copie o texto de novo",
};

/** One line saying where a generation stands, in the reader's terms. */
export function describeTailored(row: TailoredResume): string {
  if (row.status === "Pending") {
    return "Gerando…";
  }

  if (row.status === "Failed") {
    return `Falhou: ${FAILURES[row.failure ?? ""] ?? "erro desconhecido"}.`;
  }

  const parts = [
    row.method === "Llm"
      ? `com IA (${row.model ?? "modelo"})`
      : row.method === "Manual"
        ? "com seu assistente"
        : "por regras",
    `a partir da versão ${row.baseVersion}`,
  ];

  parts.push(
    row.matched.length === 1
      ? "1 skill da vaga com evidência"
      : `${row.matched.length} skills da vaga com evidência`,
  );

  if (row.method !== "Rules" && row.rewrittenBullets !== null && row.keptBullets !== null) {
    parts.push(`${row.rewrittenBullets} de ${row.keptBullets} linhas reescritas`);
  }

  if (row.droppedBullets !== null && row.droppedBullets > 0) {
    parts.push(
      row.droppedBullets === 1
        ? "1 linha deixada de fora"
        : `${row.droppedBullets} linhas deixadas de fora`,
    );
  }

  return `Pronto · ${parts.join(" · ")}`;
}

/** Puts a row the API just answered with at the top, replacing an older copy of it. */
export function upsert(items: readonly TailoredResume[], row: TailoredResume): TailoredResume[] {
  return [row, ...items.filter((item) => item.id !== row.id)];
}
