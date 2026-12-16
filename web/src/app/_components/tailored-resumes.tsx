"use client";

import { useCallback, useEffect, useState, useTransition } from "react";

import { ManualTailoring } from "@/app/_components/manual-tailoring";
import {
  POLL_INTERVAL_MS,
  POLL_LIMIT,
  describeTailored,
  fetchManualPrompt,
  fetchTailored,
  hasPending,
  pdfHref,
  promptFailureMessage,
  requestMessage,
  requestTailored,
  upsert,
  type ManualPrompt,
  type RequestMethod,
  type TailoredResume,
} from "@/lib/tailoring";

const DAY_TIME = new Intl.DateTimeFormat("pt-BR", {
  day: "2-digit",
  month: "2-digit",
  hour: "2-digit",
  minute: "2-digit",
  timeZone: "America/Sao_Paulo",
});

function when(value: string): string {
  const date = new Date(value);

  return Number.isNaN(date.getTime()) ? "" : DAY_TIME.format(date);
}

/**
 * The tailored résumés for one job: ask for one, watch it, download it.
 *
 * Drawn with the list the server read, then client-side because it polls: the
 * worker draws the PDF a moment after the request, and the page asks again
 * every few seconds while anything is pending — up to a bound, after which it
 * stops and says so rather than spinning for ever in front of a worker that is
 * down.
 *
 * `initial` is null when the server could not read the list. The button still
 * works then; what failed was a read, and the next poll may succeed.
 *
 * The model button is shown only when the server says a model is configured:
 * a button that can only answer "no model here" is worse than no button. The
 * manual mode needs nothing from the server's configuration, so its button is
 * always there.
 */
export function TailoredResumes({
  slug,
  initial,
  initialLlmAvailable,
}: {
  slug: string;
  initial: TailoredResume[] | null;
  initialLlmAvailable: boolean;
}) {
  const [items, setItems] = useState<TailoredResume[]>(initial ?? []);
  const [llmAvailable, setLlmAvailable] = useState(initialLlmAvailable);
  const [unreadable, setUnreadable] = useState(initial === null);
  const [message, setMessage] = useState<string | null>(null);
  const [polls, setPolls] = useState(0);
  const [manualPrompt, setManualPrompt] = useState<ManualPrompt | null>(null);
  const [pending, startTransition] = useTransition();

  const refresh = useCallback(async () => {
    const result = await fetchTailored(slug);

    if (result.kind === "list") {
      setItems(result.items);
      setLlmAvailable(result.llmAvailable);
      setUnreadable(false);
    }
  }, [slug]);

  const waiting = hasPending(items);

  // Derived, not stored: the page has stalled when something is still pending
  // after every poll it was willing to make.
  const stalled = waiting && polls >= POLL_LIMIT;

  useEffect(() => {
    if (!waiting || polls >= POLL_LIMIT) {
      return;
    }

    const timer = setTimeout(() => {
      setPolls((count) => count + 1);
      void refresh();
    }, POLL_INTERVAL_MS);

    return () => clearTimeout(timer);
  }, [waiting, polls, refresh]);

  function generate(method: RequestMethod) {
    startTransition(async () => {
      setMessage(null);

      const result = await requestTailored(slug, method);

      if (result.kind === "failed") {
        setMessage(requestMessage(result));
        return;
      }

      setPolls(0);
      setItems((current) => upsert(current, result.row));
    });
  }

  function queued(row: TailoredResume) {
    setPolls(0);
    setManualPrompt(null);
    setItems((current) => upsert(current, row));
  }

  function toggleManual() {
    if (manualPrompt !== null) {
      setManualPrompt(null);
      return;
    }

    startTransition(async () => {
      setMessage(null);

      const result = await fetchManualPrompt(slug);

      if (result.kind === "ready") {
        setManualPrompt({ prompt: result.prompt, fingerprint: result.fingerprint });
      } else {
        setMessage(promptFailureMessage(result.reason));
      }
    });
  }

  function retry() {
    setPolls(0);
    void refresh();
  }

  return (
    <div className="flex flex-col gap-4">
      <p className="text-sm text-slate-600">
        Um PDF do seu currículo com as linhas que falam das skills desta vaga primeiro e as que
        falam só de outras deixadas de fora. Por regras, nada é reescrito: só selecionado e
        reordenado.
        {llmAvailable
          ? " Com IA, o modelo configurado reescreve essas linhas para a vaga, sem inventar números nem tecnologias: a linha que não passa na verificação volta ao texto original."
          : null}
        {" "}Com o seu assistente, você copia o texto pronto para o assistente que já usa, cola a
        resposta de volta e ela passa pela mesma verificação — sem chave e sem custo no servidor.
      </p>

      <div className="flex flex-wrap items-center gap-3">
        <button
          type="button"
          onClick={() => generate("rules")}
          disabled={pending || waiting}
          className="rounded-md bg-slate-900 px-3 py-1.5 text-sm font-medium text-white hover:bg-slate-700 disabled:opacity-60"
        >
          {waiting ? "Gerando…" : "Gerar currículo para esta vaga"}
        </button>
        {llmAvailable ? (
          <button
            type="button"
            onClick={() => generate("llm")}
            disabled={pending || waiting}
            className="rounded-md border border-slate-300 px-3 py-1.5 text-sm font-medium text-slate-900 hover:bg-slate-50 disabled:opacity-60"
          >
            Gerar com IA
          </button>
        ) : null}
        <button
          type="button"
          onClick={toggleManual}
          disabled={pending || waiting}
          aria-expanded={manualPrompt !== null}
          className="rounded-md border border-slate-300 px-3 py-1.5 text-sm font-medium text-slate-900 hover:bg-slate-50 disabled:opacity-60"
        >
          Gerar com meu assistente
        </button>
        {message === null ? null : (
          <p role="alert" className="text-sm text-amber-700">
            {message}
          </p>
        )}
      </div>

      {manualPrompt === null ? null : (
        <ManualTailoring slug={slug} initialPrompt={manualPrompt} onQueued={queued} />
      )}

      {stalled ? (
        <p role="status" className="text-sm text-amber-700">
          Está demorando mais que o normal — o worker pode estar parado.{" "}
          <button type="button" onClick={retry} className="font-medium underline">
            Verificar de novo
          </button>
        </p>
      ) : null}

      {unreadable ? (
        <p role="alert" className="text-sm text-amber-700">
          Não foi possível ler os currículos gerados. Recarregue a página.
        </p>
      ) : null}

      {items.length === 0 ? null : (
        <ul className="flex flex-col gap-2 border-t border-slate-100 pt-3" aria-live="polite">
          {items.map((item) => (
            <li key={item.id} className="flex flex-wrap items-baseline justify-between gap-2 text-sm">
              <span className="text-slate-700">
                <span className="mr-2 text-xs text-slate-500">{when(item.requestedAt)}</span>
                {describeTailored(item)}
              </span>
              {item.status === "Ready" ? (
                <a href={pdfHref(item.id)} className="font-medium text-slate-900 underline" download>
                  Baixar PDF
                </a>
              ) : null}
            </li>
          ))}
        </ul>
      )}
    </div>
  );
}
