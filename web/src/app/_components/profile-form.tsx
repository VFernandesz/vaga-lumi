"use client";

import { useState, useTransition } from "react";

import { CSRF_HEADER, fetchAntiforgeryToken } from "@/lib/antiforgery";
import { explainProblem } from "@/lib/problem";
import {
  HIRING_MODELS,
  MAX_SKILLS,
  MAX_WEIGHT,
  MAX_YEARS,
  MIN_WEIGHT,
  SENIORITIES,
  type Profile,
  readProfile,
} from "@/lib/profile";

const ENDPOINT = "/api/me/profile";
const FAILED = "Não foi possível salvar. Tente de novo.";

/** A row being edited. Years is a string because an empty input is not a zero. */
export type Row = { name: string; weight: number; years: string };

type Props = { initial: Profile };

type Outcome = { kind: "saved" } | { kind: "error"; message: string };

/**
 * Edits the whole profile and saves it in one request.
 *
 * The form holds the entire profile because the API replaces it whole: there is
 * no partial save that could leave the screen and the row disagreeing about
 * which skills exist.
 *
 * What comes back from a save replaces the local state, which is the point of
 * the endpoint answering with the profile instead of 204 — type `postgres` and
 * the row becomes `PostgreSQL`, because that is what the server stored.
 */
export function ProfileForm({ initial }: Props) {
  const [seniority, setSeniority] = useState(initial.targetSeniority ?? "");
  const [contracts, setContracts] = useState<string[]>(initial.preferredHiringModels);
  const [rows, setRows] = useState<Row[]>(() => toRows(initial));
  const [updatedAt, setUpdatedAt] = useState(initial.updatedAt);
  const [outcome, setOutcome] = useState<Outcome | null>(null);
  const [pending, startTransition] = useTransition();

  function toggleContract(value: string) {
    setContracts((current) =>
      current.includes(value)
        ? current.filter((entry) => entry !== value)
        : [...current, value],
    );
  }

  function editRow(index: number, change: Partial<Row>) {
    setRows((current) =>
      current.map((row, position) => (position === index ? { ...row, ...change } : row)),
    );
  }

  function save(event: React.FormEvent<HTMLFormElement>) {
    event.preventDefault();

    startTransition(async () => {
      setOutcome(null);

      try {
        const csrf = await fetchAntiforgeryToken();

        if (!csrf) {
          setOutcome({ kind: "error", message: "A sessão expirou. Entre de novo." });
          return;
        }

        const response = await fetch(ENDPOINT, {
          method: "PUT",
          headers: { [CSRF_HEADER]: csrf, "Content-Type": "application/json" },
          body: JSON.stringify(toRequest(seniority, contracts, rows)),
        });

        if (!response.ok) {
          setOutcome({ kind: "error", message: await explainProblem(response, FAILED) });
          return;
        }

        // The server's version wins, spelling included.
        const stored = readProfile(await response.json());

        if (stored) {
          setSeniority(stored.targetSeniority ?? "");
          setContracts(stored.preferredHiringModels);
          setRows(toRows(stored));
          setUpdatedAt(stored.updatedAt);
        }

        setOutcome({ kind: "saved" });
      } catch {
        setOutcome({ kind: "error", message: "Não foi possível falar com a API." });
      }
    });
  }

  return (
    <form onSubmit={save} className="mt-4 flex flex-col gap-6">
      <fieldset className="flex flex-col gap-2">
        <label htmlFor="target-seniority" className="text-sm font-medium text-slate-700">
          Nível que eu busco
        </label>
        <select
          id="target-seniority"
          value={seniority}
          onChange={(event) => setSeniority(event.target.value)}
          className="w-full rounded-md border border-slate-300 px-3 py-2 text-sm"
        >
          <option value="">Sem preferência</option>
          {SENIORITIES.map((entry) => (
            <option key={entry.value} value={entry.value}>
              {entry.label}
            </option>
          ))}
        </select>
      </fieldset>

      <fieldset className="flex flex-col gap-2">
        <legend className="text-sm font-medium text-slate-700">Contratos que me servem</legend>
        <div className="flex flex-wrap gap-4">
          {HIRING_MODELS.map((entry) => (
            <label key={entry.value} className="flex items-center gap-2 text-sm text-slate-700">
              <input
                type="checkbox"
                checked={contracts.includes(entry.value)}
                onChange={() => toggleContract(entry.value)}
                className="size-4 rounded border-slate-300"
              />
              {entry.label}
            </label>
          ))}
        </div>
        <p className="text-xs text-slate-500">
          Nenhum marcado significa sem preferência — não significa nenhum.
        </p>
      </fieldset>

      <fieldset className="flex flex-col gap-3">
        <legend className="text-sm font-medium text-slate-700">Minhas skills</legend>

        {rows.length === 0 ? (
          <p className="text-sm text-slate-500">Nenhuma skill ainda.</p>
        ) : (
          <ul className="flex flex-col gap-2">
            {rows.map((row, index) => (
              // The index is the identity here: a row has no id until it is
              // saved, and keying by name would remount the input on every
              // keystroke and lose the caret.
              <li key={index} className="flex flex-wrap items-end gap-2">
                <span className="flex flex-col gap-1">
                  <label
                    htmlFor={`skill-name-${index}`}
                    className="text-xs text-slate-500"
                  >
                    Skill
                  </label>
                  <input
                    id={`skill-name-${index}`}
                    value={row.name}
                    onChange={(event) => editRow(index, { name: event.target.value })}
                    placeholder="C#"
                    autoComplete="off"
                    spellCheck={false}
                    className="w-44 rounded-md border border-slate-300 px-3 py-2 text-sm"
                  />
                </span>
                <span className="flex flex-col gap-1">
                  <label
                    htmlFor={`skill-weight-${index}`}
                    className="text-xs text-slate-500"
                  >
                    Peso
                  </label>
                  <select
                    id={`skill-weight-${index}`}
                    value={row.weight}
                    onChange={(event) =>
                      editRow(index, { weight: Number(event.target.value) })
                    }
                    className="rounded-md border border-slate-300 px-2 py-2 text-sm"
                  >
                    {weights().map((weight) => (
                      <option key={weight} value={weight}>
                        {weight}
                      </option>
                    ))}
                  </select>
                </span>
                <span className="flex flex-col gap-1">
                  <label
                    htmlFor={`skill-years-${index}`}
                    className="text-xs text-slate-500"
                  >
                    Anos
                  </label>
                  <input
                    id={`skill-years-${index}`}
                    value={row.years}
                    onChange={(event) => editRow(index, { years: event.target.value })}
                    inputMode="numeric"
                    min={0}
                    max={MAX_YEARS}
                    type="number"
                    className="w-20 rounded-md border border-slate-300 px-3 py-2 text-sm"
                  />
                </span>
                <button
                  type="button"
                  onClick={() => setRows(rows.filter((_, position) => position !== index))}
                  className="rounded-md border border-slate-300 px-3 py-2 text-sm text-slate-700 hover:bg-slate-50"
                >
                  Remover
                </button>
              </li>
            ))}
          </ul>
        )}

        <button
          type="button"
          disabled={rows.length >= MAX_SKILLS}
          onClick={() => setRows([...rows, { name: "", weight: 3, years: "" }])}
          className="self-start rounded-md border border-slate-300 px-3 py-1.5 text-sm font-medium text-slate-700 hover:bg-slate-50 disabled:opacity-60"
        >
          Adicionar skill
        </button>
      </fieldset>

      <div className="flex flex-wrap items-center gap-3">
        <button
          type="submit"
          disabled={pending}
          className="rounded-md bg-slate-900 px-3 py-1.5 text-sm font-medium text-white hover:bg-slate-700 disabled:opacity-60"
        >
          {pending ? "Salvando…" : "Salvar perfil"}
        </button>
        {updatedAt ? (
          <span className="text-xs text-slate-500">
            Última alteração em <time dateTime={updatedAt}>{formatDate(updatedAt)}</time>
          </span>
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
      Perfil salvo. As skills aparecem com a grafia que o servidor guardou.
    </p>
  );
}

export function toRows(profile: Profile): Row[] {
  return profile.skills.map((skill) => ({
    name: skill.name,
    weight: skill.weight,
    years: skill.years === null ? "" : String(skill.years),
  }));
}

/**
 * Builds the body.
 *
 * Rows with no name are dropped rather than sent: an empty row is somebody who
 * clicked "add" and changed their mind, and sending it would be a validation
 * error for a field they never filled in. An empty years box becomes null, which
 * is how "not stated" travels — zero would claim no experience.
 */
export function toRequest(seniority: string, contracts: string[], rows: Row[]) {
  return {
    targetSeniority: seniority === "" ? null : seniority,
    preferredHiringModels: contracts,
    skills: rows
      .filter((row) => row.name.trim() !== "")
      .map((row) => ({
        name: row.name,
        weight: row.weight,
        years: row.years.trim() === "" ? null : Number(row.years),
      })),
  };
}

function weights(): number[] {
  return Array.from({ length: MAX_WEIGHT - MIN_WEIGHT + 1 }, (_, step) => MIN_WEIGHT + step);
}

/**
 * Formatted in the browser, where this component runs, but with the locale and
 * time zone pinned — the same reason the settings page pins them.
 */
function formatDate(value: string): string {
  const parsed = new Date(value);

  if (Number.isNaN(parsed.getTime())) {
    return value;
  }

  return new Intl.DateTimeFormat("pt-BR", {
    dateStyle: "short",
    timeStyle: "short",
    timeZone: "America/Sao_Paulo",
  }).format(parsed);
}
