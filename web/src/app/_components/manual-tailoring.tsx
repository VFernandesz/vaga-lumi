"use client";

import { useState, useTransition } from "react";

import {
  answerAfterRefusal,
  fetchManualPrompt,
  promptFailureMessage,
  requestManual,
  requestMessage,
  type ManualPrompt,
  type TailoredResume,
} from "@/lib/tailoring";

/**
 * The manual mode: the prompt to paste into the person's own assistant, and a
 * box for the answer to come back through.
 *
 * Nothing is created on the server until the answer is sent, so closing the
 * panel after copying leaves no trace. The fingerprint stays here, never in the
 * text: an assistant cannot be trusted to repeat it, and the person never needs
 * to see it. When the server says the copy went stale, the prompt is fetched
 * again and the pasted answer is dropped: sent with the new fingerprint it
 * would pass, though it was written for lines that have changed.
 *
 * The caller fetches the first prompt when the person asks for the panel, so
 * the panel opens with something to copy.
 */
export function ManualTailoring({
  slug,
  initialPrompt,
  onQueued,
}: {
  slug: string;
  initialPrompt: ManualPrompt;
  onQueued: (row: TailoredResume) => void;
}) {
  const [prompt, setPrompt] = useState<ManualPrompt | null>(initialPrompt);
  const [answer, setAnswer] = useState("");
  const [message, setMessage] = useState<string | null>(null);
  const [copied, setCopied] = useState(false);
  const [pending, startTransition] = useTransition();

  async function load() {
    const result = await fetchManualPrompt(slug);

    if (result.kind === "ready") {
      setPrompt({ prompt: result.prompt, fingerprint: result.fingerprint });
      setCopied(false);
    } else {
      setPrompt(null);
      setMessage(promptFailureMessage(result.reason));
    }
  }

  async function copy() {
    if (prompt === null) {
      return;
    }

    try {
      await navigator.clipboard.writeText(prompt.prompt);
      setCopied(true);
    } catch {
      setMessage("Não foi possível copiar sozinho. Selecione o texto acima e copie à mão.");
    }
  }

  function submit() {
    if (prompt === null || answer.trim().length === 0) {
      return;
    }

    startTransition(async () => {
      setMessage(null);

      const result = await requestManual(slug, answer, prompt.fingerprint);

      if (result.kind === "queued") {
        setAnswer("");
        onQueued(result.row);
        return;
      }

      setMessage(requestMessage(result));
      setAnswer((current) => answerAfterRefusal(result.reason, current));

      if (result.reason === "selectionChanged") {
        await load();
      }
    });
  }

  return (
    <div className="flex flex-col gap-3 rounded-md border border-slate-200 p-3">
      <p className="text-sm text-slate-600">
        Cole no seu assistente — Claude, ChatGPT ou outro — e cole a resposta abaixo.
      </p>

      <textarea
        readOnly
        value={prompt?.prompt ?? ""}
        placeholder={prompt === null ? "Montando o texto…" : undefined}
        aria-label="Texto para colar no seu assistente"
        rows={8}
        className="w-full rounded-md border border-slate-300 bg-slate-50 p-2 font-mono text-xs text-slate-800"
      />

      <div>
        <button
          type="button"
          onClick={() => void copy()}
          disabled={prompt === null}
          className="rounded-md border border-slate-300 px-3 py-1.5 text-sm font-medium text-slate-900 hover:bg-slate-50 disabled:opacity-60"
        >
          {copied ? "Copiado" : "Copiar"}
        </button>
      </div>

      <textarea
        value={answer}
        onChange={(event) => setAnswer(event.target.value)}
        aria-label="Resposta do seu assistente"
        placeholder="Cole aqui a resposta do assistente"
        rows={8}
        className="w-full rounded-md border border-slate-300 p-2 font-mono text-xs text-slate-800"
      />

      <div className="flex flex-wrap items-center gap-3">
        <button
          type="button"
          onClick={submit}
          disabled={pending || prompt === null || answer.trim().length === 0}
          className="rounded-md bg-slate-900 px-3 py-1.5 text-sm font-medium text-white hover:bg-slate-700 disabled:opacity-60"
        >
          Gerar PDF
        </button>
        {message === null ? null : (
          <p role="alert" className="text-sm text-amber-700">
            {message}
          </p>
        )}
      </div>
    </div>
  );
}
