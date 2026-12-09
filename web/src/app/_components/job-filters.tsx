import Link from "next/link";

import {
  CONTRACTS,
  DEFAULT_FILTERS,
  LEVELS,
  MAX_SCORE,
  MIN_SCORE,
  SITUATIONS,
  type JobFilters as Filters,
} from "@/lib/jobs";
import { STAGES } from "@/lib/pipeline";

const FIELD =
  "rounded-md border border-slate-300 bg-white px-2 py-1.5 text-sm text-slate-900 " +
  "focus:border-slate-500 focus:outline-none";

const LABEL = "flex flex-col gap-1 text-xs font-medium text-slate-500";

/**
 * The filters, as a plain GET form.
 *
 * Submitting writes the values into the URL and the page reads them back, so a
 * search can be bookmarked, shared and reloaded, and the back button returns to
 * the previous one. That is also why there is no client-side state here: the
 * URL is the state, and this component has no JavaScript at all.
 *
 * An untouched field submits empty, which both this app and the API read as
 * "no filter" rather than as an error.
 */
export function JobFilters({ filters }: { filters: Filters }) {
  const filtered =
    filters.minScore !== null ||
    filters.skill !== null ||
    filters.seniority !== null ||
    filters.hiringModel !== null ||
    filters.stage !== null ||
    filters.situation !== DEFAULT_FILTERS.situation ||
    filters.includeHidden;

  return (
    <form method="get" action="/vagas" className="flex flex-wrap items-end gap-3">
      <label className={LABEL}>
        Nota mínima
        <input
          type="number"
          name="nota"
          min={MIN_SCORE}
          max={MAX_SCORE}
          step={1}
          inputMode="numeric"
          defaultValue={filters.minScore ?? ""}
          placeholder="qualquer"
          className={`${FIELD} w-28`}
        />
      </label>

      <label className={LABEL}>
        Skill
        <input
          type="text"
          name="skill"
          maxLength={80}
          defaultValue={filters.skill ?? ""}
          placeholder="dotnet"
          autoCapitalize="none"
          spellCheck={false}
          className={`${FIELD} w-36`}
        />
      </label>

      <label className={LABEL}>
        Nível
        <select name="nivel" defaultValue={pick(filters.seniority, LEVELS)} className={FIELD}>
          <option value="">Qualquer</option>
          {LEVELS.map((level) => (
            <option key={level.url} value={level.url}>
              {level.label}
            </option>
          ))}
        </select>
      </label>

      <label className={LABEL}>
        Contrato
        <select
          name="contrato"
          defaultValue={pick(filters.hiringModel, CONTRACTS)}
          className={FIELD}
        >
          <option value="">Qualquer</option>
          {CONTRACTS.map((contract) => (
            <option key={contract.url} value={contract.url}>
              {contract.label}
            </option>
          ))}
        </select>
      </label>

      <label className={LABEL}>
        Etapa
        <select name="etapa" defaultValue={pick(filters.stage, STAGES)} className={FIELD}>
          <option value="">Qualquer</option>
          {STAGES.map((stage) => (
            <option key={stage.url} value={stage.url}>
              {stage.label}
            </option>
          ))}
        </select>
      </label>

      <label className={LABEL}>
        Situação
        <select name="situacao" defaultValue={filters.situation} className={FIELD}>
          {SITUATIONS.map((situation) => (
            <option key={situation.value} value={situation.value}>
              {situation.label}
            </option>
          ))}
        </select>
      </label>

      {/* A checkbox, so an unchecked box submits nothing at all and the URL stays
          clean — which is also what makes "ocultas" absent mean "not included"
          without this form having to write the default into every link. */}
      <label className="flex items-center gap-2 py-1.5 text-xs font-medium text-slate-500">
        <input
          type="checkbox"
          name="ocultas"
          value="1"
          defaultChecked={filters.includeHidden}
          className="size-4 rounded border-slate-300 text-slate-900 focus:ring-slate-500"
        />
        Incluir ocultas
      </label>

      <button
        type="submit"
        className="rounded-md bg-slate-900 px-3 py-1.5 text-sm font-medium text-white hover:bg-slate-700"
      >
        Filtrar
      </button>

      {filtered ? (
        <Link
          href="/vagas"
          className="px-1 py-1.5 text-sm font-medium text-slate-600 underline hover:text-slate-900"
        >
          Limpar
        </Link>
      ) : null}
    </form>
  );
}

/** The URL word for a stored value, so the select reopens on what is filtered. */
function pick(value: string | null, known: ReadonlyArray<{ value: string; url: string }>): string {
  if (value === null) {
    return "";
  }

  return known.find((entry) => entry.value === value)?.url ?? "";
}
