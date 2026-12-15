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

export type TailoredResume = {
  id: string;
  status: TailoringStatus;
  baseVersion: number;
  requestedAt: string;
  completedAt: string | null;
  matched: string[];
  keptBullets: number | null;
  droppedBullets: number | null;
  fileSize: number | null;
  failure: string | null;
};

export type ListResult =
  | { kind: "list"; items: TailoredResume[] }
  | { kind: "missing" }
  | { kind: "failed" };

export type RequestFailure = "noResume" | "limit" | "missing" | "failed";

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
    baseVersion: row.baseVersion,
    requestedAt: row.requestedAt,
    completedAt: typeof row.completedAt === "string" ? row.completedAt : null,
    matched,
    keptBullets: typeof row.keptBullets === "number" ? row.keptBullets : null,
    droppedBullets: typeof row.droppedBullets === "number" ? row.droppedBullets : null,
    fileSize: typeof row.fileSize === "number" ? row.fileSize : null,
    failure: typeof row.failure === "string" ? row.failure : null,
  };
}

export function readTailoredList(value: unknown): TailoredResume[] | "unreadable" {
  if (typeof value !== "object" || value === null || !Array.isArray((value as { items?: unknown }).items)) {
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

  return items;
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

  const items = readTailoredList(await response.json());

  return items === "unreadable" ? { kind: "failed" } : { kind: "list", items };
}

/**
 * Asks for a tailored résumé for this job.
 *
 * 202 and 200 are the same answer to the page — a row to watch — since asking
 * while one is still pending returns that one rather than queueing another.
 */
export async function requestTailored(
  slug: string,
  fetchImpl: typeof fetch = fetch,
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
      headers: { [CSRF_HEADER]: token },
      cache: "no-store",
    });
  } catch {
    return failed("failed");
  }

  if (response.status === 404) {
    return failed("missing");
  }

  if (response.status === 409) {
    return failed("noResume");
  }

  if (response.status === 429) {
    return failed("limit", retryAfter(response.headers.get("retry-after")));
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
};

/** One line saying where a generation stands, in the reader's terms. */
export function describeTailored(row: TailoredResume): string {
  if (row.status === "Pending") {
    return "Gerando…";
  }

  if (row.status === "Failed") {
    return `Falhou: ${FAILURES[row.failure ?? ""] ?? "erro desconhecido"}.`;
  }

  const parts = [`a partir da versão ${row.baseVersion}`];

  parts.push(
    row.matched.length === 1
      ? "1 skill da vaga com evidência"
      : `${row.matched.length} skills da vaga com evidência`,
  );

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
