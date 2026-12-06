"use client";

import { useRef, useState, useTransition } from "react";

import { CSRF_HEADER, fetchAntiforgeryToken } from "@/lib/antiforgery";

const ENDPOINT = "/api/me/credentials/rebase";

type Props = {
  /** Whether a token is already stored, so the form can offer to remove it. */
  configured: boolean;
};

type Outcome = { kind: "saved" | "removed" } | { kind: "error"; message: string };

/**
 * Saves or removes the Rebase token.
 *
 * The field is write-only, matching the API: there is no route that returns a
 * stored token, so the input starts empty even when one is saved, and it is
 * cleared the moment the save succeeds. Nothing here keeps the value — no
 * state that outlives the request, nothing in `localStorage`.
 */
export function RebaseTokenForm({ configured }: Props) {
  const [pending, startTransition] = useTransition();
  const [outcome, setOutcome] = useState<Outcome | null>(null);
  const inputRef = useRef<HTMLInputElement>(null);

  function withToken(run: (token: string) => Promise<void>) {
    startTransition(async () => {
      setOutcome(null);

      try {
        const token = await fetchAntiforgeryToken();

        if (!token) {
          setOutcome({ kind: "error", message: "A sessão expirou. Entre de novo." });
          return;
        }

        await run(token);
      } catch {
        setOutcome({ kind: "error", message: "Não foi possível falar com a API." });
      }
    });
  }

  function save(event: React.FormEvent<HTMLFormElement>) {
    event.preventDefault();

    const value = inputRef.current?.value ?? "";

    withToken(async (csrf) => {
      const response = await fetch(ENDPOINT, {
        method: "PUT",
        headers: { [CSRF_HEADER]: csrf, "Content-Type": "application/json" },
        body: JSON.stringify({ token: value }),
      });

      if (response.ok) {
        // Cleared on success, so the token does not sit in the DOM afterwards.
        if (inputRef.current) {
          inputRef.current.value = "";
        }

        setOutcome({ kind: "saved" });
        // Re-reads the status from the server rather than guessing it here.
        window.location.reload();
        return;
      }

      setOutcome({ kind: "error", message: await explain(response) });
    });
  }

  function remove() {
    withToken(async (csrf) => {
      const response = await fetch(ENDPOINT, {
        method: "DELETE",
        headers: { [CSRF_HEADER]: csrf },
      });

      if (response.ok) {
        setOutcome({ kind: "removed" });
        window.location.reload();
        return;
      }

      setOutcome({ kind: "error", message: await explain(response) });
    });
  }

  return (
    <form onSubmit={save} className="mt-4 flex flex-col gap-3">
      <label htmlFor="rebase-token" className="text-sm font-medium text-slate-700">
        Token pessoal da Rebase
      </label>
      <input
        ref={inputRef}
        id="rebase-token"
        name="rebase-token"
        type="password"
        autoComplete="off"
        spellCheck={false}
        placeholder={configured ? "••••••••  (já salvo)" : "rbj_…"}
        className="rounded-md border border-slate-300 px-3 py-2 font-mono text-sm"
      />
      <div className="flex flex-wrap items-center gap-3">
        <button
          type="submit"
          disabled={pending}
          className="rounded-md bg-slate-900 px-3 py-1.5 text-sm font-medium text-white hover:bg-slate-700 disabled:opacity-60"
        >
          {pending ? "Validando…" : configured ? "Substituir" : "Salvar"}
        </button>
        {configured ? (
          <button
            type="button"
            onClick={remove}
            disabled={pending}
            className="rounded-md border border-slate-300 px-3 py-1.5 text-sm font-medium text-slate-700 hover:bg-slate-50 disabled:opacity-60"
          >
            Remover
          </button>
        ) : null}
      </div>
      {outcome ? <Message outcome={outcome} /> : null}
    </form>
  );
}

function Message({ outcome }: { outcome: Outcome }) {
  if (outcome.kind === "error") {
    return (
      <p role="alert" className="text-sm text-rose-600">
        {outcome.message}
      </p>
    );
  }

  return (
    <p role="status" className="text-sm text-emerald-700">
      {outcome.kind === "saved" ? "Token validado e guardado cifrado." : "Token removido."}
    </p>
  );
}

/**
 * Prefers what the API said over a message invented here.
 *
 * The distinction between "this token is wrong" and "this account cannot read
 * the catalogue" is the whole reason the API answers with two different
 * statuses; flattening them into one friendly sentence would send someone
 * generating new tokens forever.
 */
async function explain(response: Response): Promise<string> {
  try {
    const body: unknown = await response.json();

    if (typeof body === "object" && body !== null) {
      const detail = "detail" in body && typeof body.detail === "string" ? body.detail : null;
      const title = "title" in body && typeof body.title === "string" ? body.title : null;

      if (detail ?? title) {
        return [title, detail].filter(Boolean).join(" ");
      }

      // A validation problem instead of a problem detail: the field is named,
      // and the message never contains the value.
      if ("errors" in body && typeof body.errors === "object" && body.errors !== null) {
        const first = Object.values(body.errors).flat().find((m) => typeof m === "string");

        if (typeof first === "string") {
          return first;
        }
      }
    }
  } catch {
    // Falls through to the generic message below.
  }

  return "Não foi possível salvar. Tente de novo.";
}
