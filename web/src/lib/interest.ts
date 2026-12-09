/**
 * Following and hiding a job.
 *
 * Four actions, two pairs, each pair an action and its undo. The API models them
 * as `PUT` and `DELETE` on a sub-resource of the job, which is why nothing here
 * sends a body: the state is the method and the URL, so there is nothing a
 * client can get half right and nothing to retry wrongly.
 *
 * The reading half is pure and tested on its own; the writing half is the one
 * call a screen makes, with the antiforgery token the API's filter requires.
 */

import { CSRF_HEADER, fetchAntiforgeryToken } from "@/lib/antiforgery";
import {
  isStage,
  stageBody,
  writePipeline,
  type PipelineStage,
  type StageChange,
  type WriteResult,
} from "@/lib/pipeline";

/**
 * Whether the provider has been told what this reader decided.
 *
 * One value for the stage and the hiding together, because that is how they are
 * delivered: a pass brings the whole row in line, so there is one queue, one
 * failure and one answer to "did it get there".
 *
 * `Failed` is the one a screen has to show. A job saved here and missing from
 * "Minhas vagas", or hidden here and still showing in the Rebase panel, is a
 * difference the reader will notice, and a button that said nothing about it
 * would have lied.
 *
 * The history is not forwarded. A note is an event rather than a state, so it
 * needs bookkeeping of its own; until then the history is local and complete.
 */
export type InterestSync = "Settled" | "Pending" | "Failed";

const SYNC_STATES: readonly InterestSync[] = ["Settled", "Pending", "Failed"];

/** What this reader has decided about a job. The same shape the API sends. */
export type JobInterest = {
  /** Whether the job is in the pipeline, which is `stage` being set. */
  tracked: boolean;
  /** Where the process is, or `null` for a job that is not in the pipeline. */
  stage: PipelineStage | null;
  /** When the current stage began, which may be a date the reader back-dated. */
  stageSince: string | null;
  /** How it ended. Only ever set together with `Closed`. */
  outcome: string | null;
  /** When the job entered the pipeline, which does not reset when it moves. */
  trackedAt: string | null;
  hidden: boolean;
  hiddenAt: string | null;
  sync: InterestSync;
  /** Why the last attempt to tell the provider failed, or `null`. */
  syncFailure: string | null;
};

/** A job nobody has decided anything about, which is also an undone decision. */
export const NO_INTEREST: JobInterest = {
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

/**
 * The four actions, named as the screen talks about them.
 *
 * `track`/`untrack` and `hide`/`unhide`. Nothing here is a one-way door: hiding
 * a job has to be reversible or the list becomes a place where things disappear.
 */
export type InterestAction = "track" | "untrack" | "hide" | "unhide";

type Call = { method: "PUT" | "DELETE"; path: string };

const CALLS: Record<InterestAction, Pick<Call, "method"> & { resource: string }> = {
  track: { method: "PUT", resource: "tracking" },
  untrack: { method: "DELETE", resource: "tracking" },
  hide: { method: "PUT", resource: "hidden" },
  unhide: { method: "DELETE", resource: "hidden" },
};

/**
 * The request one action becomes.
 *
 * Pure, so the mapping is tested without a network: a wrong method here would
 * turn "seguir" into "deixar de seguir", which is the kind of mistake a button
 * that looks like it worked would hide.
 *
 * The slug is encoded. It comes from the API rather than from a reader, but it
 * reaches a URL, and a path that trusted it would be one `../` away from being a
 * call to another route.
 */
export function interestCall(slug: string, action: InterestAction): Call {
  const { method, resource } = CALLS[action];

  return { method, path: `/api/jobs/${encodeURIComponent(slug)}/${resource}` };
}

/** The action that undoes what is currently true, for a button that toggles. */
export function toggleOf(interest: JobInterest, what: "tracked" | "hidden"): InterestAction {
  if (what === "tracked") {
    return interest.tracked ? "untrack" : "track";
  }

  return interest.hidden ? "unhide" : "hide";
}

/**
 * Validated field by field rather than cast, like every response this app reads.
 *
 * The same three answers `readMatch` gives, for the same reasons. Absent is "no
 * decision", which is what an older server or a trimmed response means and what
 * an undone decision looks like anyway. Present but malformed is `"unreadable"`
 * and fails the whole page: a button offering to follow a job the reader already
 * follows is a wrong answer, not a missing one.
 */
export function readInterest(value: unknown): JobInterest | "unreadable" {
  if (value === undefined || value === null) {
    return NO_INTEREST;
  }

  if (typeof value !== "object") {
    return "unreadable";
  }

  const row = value as Record<string, unknown>;

  if (typeof row.tracked !== "boolean" || typeof row.hidden !== "boolean") {
    return "unreadable";
  }

  // As strict as the two booleans above, and for the same reason: a missing
  // `sync` defaulted to `"Settled"` would be the screen claiming a delivery
  // that may never have happened, which is the one thing this field exists to
  // stop it doing.
  if (!isSync(row.sync)) {
    return "unreadable";
  }

  // As strict as the booleans, and for the same reason: a stage this app does
  // not know would be drawn as "not in the pipeline", which is a wrong answer
  // about where somebody's process stands rather than a missing one.
  const stage = row.stage ?? null;

  if (stage !== null && !isStage(stage)) {
    return "unreadable";
  }

  return {
    tracked: row.tracked,
    stage,
    stageSince: text(row.stageSince),
    outcome: text(row.outcome),
    trackedAt: text(row.trackedAt),
    hidden: row.hidden,
    hiddenAt: text(row.hiddenAt),
    sync: row.sync,
    syncFailure: text(row.syncFailure),
  };
}

function isSync(value: unknown): value is InterestSync {
  return SYNC_STATES.includes(value as InterestSync);
}

/**
 * What to say about the forwarding, or nothing.
 *
 * Silent for an ordinary `Pending`: a decision on its way resolves itself within
 * the poll interval, and a badge on every freshly saved job would be noise that
 * teaches people to ignore the one that matters.
 *
 * Two things are worth saying. `Failed` means this instance has stopped trying,
 * and nothing offers a retry alongside it — a job the provider no longer knows,
 * a request it refuses and a spent attempt budget are fixed by none of them. A
 * full list is the exception that has to be named while still `Pending`: it
 * never becomes `Failed`, because waiting is the right response and the decision
 * is perfectly good, but waiting alone will not fix it either. Nobody would
 * guess that from silence.
 *
 * Checked before `sync` on purpose. A full list is reported as pending, so a
 * function that asked about `sync` first would say nothing at all.
 */
export function syncNote(interest: JobInterest): string | null {
  if (interest.syncFailure === "ListFull") {
    return "Sua lista na Rebase está cheia: tire uma vaga de lá para esta subir.";
  }

  if (interest.sync === "Failed") {
    return "Registrado só aqui: não foi possível avisar a Rebase.";
  }

  return null;
}

/**
 * Why a decision did not take effect, as the screen says it.
 *
 * `"missing"` is its own answer: the catalogue no longer has this job, which a
 * sync round can cause between the page being drawn and a button being pressed.
 * Telling the reader to try again would be wrong — trying again cannot work.
 */
export type InterestFailure = "missing" | "failed";

export type InterestResult =
  | { kind: "done"; interest: JobInterest }
  | { kind: "failed"; reason: InterestFailure };

/**
 * Sends one decision.
 *
 * Runs in the browser, through the app's own `/api` proxy, so the session cookie
 * is attached by the browser and nothing here handles a token beyond the
 * antiforgery one — which is public by design and useless without the cookie.
 *
 * The API answers with the resulting state, which is what the caller shows:
 * asking again would be a second round trip for something already in hand, and
 * would be answerable differently if the two requests raced.
 */
export async function sendInterest(
  slug: string,
  action: InterestAction,
  fetchImpl: typeof fetch = fetch,
): Promise<InterestResult> {
  const token = await fetchAntiforgeryToken(fetchImpl);

  if (token === null) {
    return { kind: "failed", reason: "failed" };
  }

  const { method, path } = interestCall(slug, action);

  let response: Response;

  try {
    response = await fetchImpl(path, {
      method,
      headers: { [CSRF_HEADER]: token },
      cache: "no-store",
    });
  } catch {
    return { kind: "failed", reason: "failed" };
  }

  if (response.status === 404) {
    return { kind: "failed", reason: "missing" };
  }

  if (!response.ok) {
    return { kind: "failed", reason: "failed" };
  }

  let interest: JobInterest | "unreadable";

  try {
    interest = readInterest(await response.json());
  } catch {
    return { kind: "failed", reason: "failed" };
  }

  return interest === "unreadable"
    ? { kind: "failed", reason: "failed" }
    : { kind: "done", interest };
}

function text(value: unknown): string | null {
  return typeof value === "string" && value !== "" ? value : null;
}

/**
 * Moves a process, and reads back the decision the move left behind.
 *
 * Shares the request with the rest of the pipeline's writes and the answer with
 * the four decision routes: the API replies with the same interest shape either
 * way, so a screen that has just moved a card can draw it without asking again.
 */
export async function sendStage(
  slug: string,
  change: StageChange,
  fetchImpl: typeof fetch = fetch,
): Promise<WriteResult<JobInterest>> {
  const result = await writePipeline(
    `/api/jobs/${encodeURIComponent(slug)}/stage`,
    "PUT",
    stageBody(change),
    fetchImpl,
    readInterest,
  );

  if (result.kind === "failed") {
    return result;
  }

  return result.value === "unreadable"
    ? { kind: "failed", reason: "failed" }
    : { kind: "done", value: result.value };
}
