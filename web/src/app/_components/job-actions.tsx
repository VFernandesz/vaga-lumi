"use client";

import { useRouter } from "next/navigation";
import { useState, useTransition } from "react";

import {
  sendInterest,
  sendStage,
  toggleOf,
  type JobInterest,
} from "@/lib/interest";
import { OUTCOMES, STAGES, type PipelineStage, type WriteFailure } from "@/lib/pipeline";

type Props = {
  slug: string;
  interest: JobInterest;
  /**
   * Whether hiding this job takes it off the screen it is on.
   *
   * True on the list, where a hidden job leaves the page it was drawn on, and
   * false on the job's own page, which stays readable after being hidden. It
   * only decides the wording of the undo: the call is the same either way.
   */
  leavesTheList?: boolean;
};

const MESSAGES: Record<WriteFailure, string> = {
  // Trying again cannot work, so it is not offered. A sync round can drop a job
  // between the page being drawn and a button being pressed.
  missing: "Esta vaga não está mais no catálogo.",
  notInPipeline: "Salve a vaga antes de mexer no processo.",
  failed: "Não foi possível salvar. Tente de novo.",
};

/**
 * Saving a job, moving its process, and hiding it — from either screen.
 *
 * The only client component in the job screens, and it is one because these are
 * the only things on them that change state. What it draws comes from the
 * server; what the API answers replaces it, so a control never shows a state
 * nobody recorded. `router.refresh()` then re-renders the server component
 * around it, which is what makes a hidden job leave the list it was in and a
 * moved card land in its new column.
 */
export function JobActions({ slug, interest, leavesTheList = false }: Props) {
  const router = useRouter();
  const [state, setState] = useState(interest);
  const [failure, setFailure] = useState<WriteFailure | null>(null);
  const [pending, startTransition] = useTransition();

  function decide(what: "tracked" | "hidden") {
    startTransition(async () => {
      setFailure(null);

      const result = await sendInterest(slug, toggleOf(state, what));

      if (result.kind === "failed") {
        setFailure(result.reason);
        return;
      }

      setState(result.interest);

      // The screen around this was rendered against the old decision: the list
      // has to drop a job just hidden, and the page has to stop offering to
      // hide one already hidden.
      router.refresh();
    });
  }

  function move(stage: PipelineStage, outcome?: string | null) {
    startTransition(async () => {
      setFailure(null);

      const result = await sendStage(slug, { stage, outcome });

      if (result.kind === "failed") {
        setFailure(result.reason);
        return;
      }

      setState(result.value);
      router.refresh();
    });
  }

  return (
    <div className="flex flex-wrap items-center gap-2">
      {state.stage === null ? (
        <button
          type="button"
          onClick={() => decide("tracked")}
          disabled={pending}
          className="rounded-md border border-slate-300 px-3 py-1.5 text-sm font-medium text-slate-700 hover:bg-slate-50 disabled:opacity-60"
        >
          Salvar
        </button>
      ) : (
        <>
          <label className="flex items-center gap-1.5 text-sm text-slate-700">
            <span className="sr-only">Etapa</span>
            <select
              value={state.stage}
              onChange={(event) => move(event.target.value as PipelineStage)}
              disabled={pending}
              aria-label="Etapa"
              className="rounded-md border border-sky-300 bg-sky-50 px-2 py-1.5 text-sm font-medium text-sky-900 disabled:opacity-60"
            >
              {STAGES.map((stage) => (
                <option key={stage.value} value={stage.value}>
                  {stage.label}
                </option>
              ))}
            </select>
          </label>

          {state.stage === "Closed" ? (
            <select
              value={state.outcome ?? ""}
              onChange={(event) => move("Closed", event.target.value || null)}
              disabled={pending}
              aria-label="Desfecho"
              className="rounded-md border border-slate-300 px-2 py-1.5 text-sm text-slate-700 disabled:opacity-60"
            >
              <option value="">Sem desfecho</option>
              {OUTCOMES.map((outcome) => (
                <option key={outcome.value} value={outcome.value}>
                  {outcome.label}
                </option>
              ))}
            </select>
          ) : null}

          <button
            type="button"
            onClick={() => decide("tracked")}
            disabled={pending}
            className="rounded-md border border-slate-300 px-3 py-1.5 text-sm font-medium text-slate-700 hover:bg-slate-50 disabled:opacity-60"
          >
            Tirar da lista
          </button>
        </>
      )}

      <button
        type="button"
        onClick={() => decide("hidden")}
        disabled={pending}
        aria-pressed={state.hidden}
        className="rounded-md border border-slate-300 px-3 py-1.5 text-sm font-medium text-slate-700 hover:bg-slate-50 disabled:opacity-60"
      >
        {state.hidden ? "Mostrar de novo" : hideLabel(leavesTheList)}
      </button>

      {failure === null ? null : (
        <span role="alert" className="text-sm text-rose-600">
          {MESSAGES[failure]}
        </span>
      )}

      {state.sync === "Failed" ? (
        <span className="text-sm text-amber-700">{NOT_FORWARDED}</span>
      ) : null}
    </div>
  );
}

/**
 * Shown when the decision was recorded here and will not reach the provider.
 *
 * Only for `Failed`, never for `Pending`: a decision on its way resolves itself
 * within the poll interval, and a badge on every freshly hidden job would be
 * noise that teaches people to ignore the one that matters.
 *
 * It does not offer a retry. The reasons a delivery is abandoned are a job the
 * provider no longer knows, a request it refuses, and an attempt budget spent
 * on an outage — pressing a button again fixes none of them.
 */
const NOT_FORWARDED = "Oculta só aqui: não foi possível avisar a Rebase.";

/**
 * What the hide button says.
 *
 * Spelled out on the list because the job disappears from it, and a button that
 * removes what you are looking at should say so before you press it.
 */
function hideLabel(leavesTheList: boolean): string {
  return leavesTheList ? "Ocultar da lista" : "Ocultar";
}
