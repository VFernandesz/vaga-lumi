"use client";

import { useRouter } from "next/navigation";
import { useState, useTransition } from "react";

import { EVENT_KINDS, sendEvent, type WriteFailure } from "@/lib/pipeline";

const MESSAGES: Record<WriteFailure, string> = {
  missing: "Esta vaga não está mais no catálogo.",
  notInPipeline: "Salve a vaga antes de escrever no histórico.",
  failed: "Não foi possível salvar. Tente de novo.",
};

/** The limit the API and the domain both enforce. Declared so the field can say so. */
const MAX_LENGTH = 2_000;

/**
 * Writing down what happened in a process.
 *
 * Only on the job's own page, where there is room for it and where the history
 * it feeds is drawn right underneath. The date is optional and defaults to now,
 * because the common case is writing something down as it happens and the
 * useful exception is remembering an interview two days later.
 */
export function PipelineNoteForm({ slug }: { slug: string }) {
  const router = useRouter();
  const [note, setNote] = useState("");
  const [kind, setKind] = useState<string>(EVENT_KINDS[0].value);
  const [day, setDay] = useState("");
  const [failure, setFailure] = useState<WriteFailure | null>(null);
  const [pending, startTransition] = useTransition();

  function submit(event: React.FormEvent) {
    event.preventDefault();

    if (note.trim() === "") {
      return;
    }

    startTransition(async () => {
      setFailure(null);

      const result = await sendEvent(slug, { kind, note, occurredAt: instantOf(day) });

      if (result.kind === "failed") {
        setFailure(result.reason);
        return;
      }

      setNote("");
      setDay("");

      // The history under this form was rendered by the server; the new row is
      // only there after it renders again.
      router.refresh();
    });
  }

  return (
    <form onSubmit={submit} className="flex flex-col gap-3">
      <label className="flex flex-col gap-1 text-sm text-slate-700">
        <span className="font-medium">O que aconteceu</span>
        <textarea
          value={note}
          onChange={(event) => setNote(event.target.value)}
          maxLength={MAX_LENGTH}
          rows={3}
          disabled={pending}
          className="rounded-md border border-slate-300 px-3 py-2 text-sm disabled:opacity-60"
          placeholder="Conversa com o time, pedido de take-home, resposta do recrutador…"
        />
      </label>

      <div className="flex flex-wrap items-end gap-3">
        <label className="flex flex-col gap-1 text-sm text-slate-700">
          <span className="font-medium">Tipo</span>
          <select
            value={kind}
            onChange={(event) => setKind(event.target.value)}
            disabled={pending}
            className="rounded-md border border-slate-300 px-2 py-1.5 text-sm disabled:opacity-60"
          >
            {EVENT_KINDS.map((entry) => (
              <option key={entry.value} value={entry.value}>
                {entry.label}
              </option>
            ))}
          </select>
        </label>

        <label className="flex flex-col gap-1 text-sm text-slate-700">
          <span className="font-medium">Quando</span>
          <input
            type="date"
            value={day}
            onChange={(event) => setDay(event.target.value)}
            disabled={pending}
            className="rounded-md border border-slate-300 px-2 py-1.5 text-sm disabled:opacity-60"
          />
        </label>

        <button
          type="submit"
          disabled={pending || note.trim() === ""}
          className="rounded-md border border-slate-300 px-3 py-1.5 text-sm font-medium text-slate-700 hover:bg-slate-50 disabled:opacity-60"
        >
          Anotar
        </button>

        {failure === null ? null : (
          <span role="alert" className="text-sm text-rose-600">
            {MESSAGES[failure]}
          </span>
        )}
      </div>
    </form>
  );
}

/**
 * The instant a chosen day means.
 *
 * Midday rather than midnight, and in the browser's own zone. A date input
 * gives a bare `2026-12-09`, which as UTC midnight is the evening of the 8th in
 * São Paulo — so the history would show a note dated the day before the one
 * that was picked. Midday is far enough from both edges that no offset moves it
 * across a date line.
 */
function instantOf(day: string): string | null {
  if (day === "") {
    return null;
  }

  const chosen = new Date(`${day}T12:00:00`);

  return Number.isNaN(chosen.getTime()) ? null : chosen.toISOString();
}
