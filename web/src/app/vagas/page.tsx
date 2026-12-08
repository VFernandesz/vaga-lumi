import { Suspense } from "react";
import { cookies } from "next/headers";
import Link from "next/link";

import { JobActions } from "@/app/_components/job-actions";
import { JobFilters } from "@/app/_components/job-filters";
import {
  CONTRACTS,
  LEVELS,
  fetchJobs,
  pageCount,
  parseFilters,
  scoreBand,
  toApiQuery,
  toScreenQuery,
  type Job,
  type JobFilters as Filters,
} from "@/lib/jobs";
import { fetchCurrentUser } from "@/lib/session";

type SearchParams = PageProps<"/vagas">["searchParams"];

export const metadata = {
  title: "Vagas — Vaga.Lumi",
};

const BANDS: Record<ReturnType<typeof scoreBand>, string> = {
  strong: "bg-emerald-50 text-emerald-800 ring-emerald-200",
  fair: "bg-amber-50 text-amber-800 ring-amber-200",
  weak: "bg-slate-100 text-slate-600 ring-slate-200",
};

const PUBLISHED = new Intl.DateTimeFormat("pt-BR", {
  day: "2-digit",
  month: "2-digit",
  year: "numeric",
  timeZone: "America/Sao_Paulo",
});

async function cookieHeader() {
  const store = await cookies();

  return store
    .getAll()
    .map((cookie) => `${cookie.name}=${cookie.value}`)
    .join("; ");
}

/** The API's enum name turned into the word the rest of the screen uses. */
function label(known: ReadonlyArray<{ value: string; label: string }>, value: string): string {
  return known.find((entry) => entry.value === value)?.label ?? value;
}

function published(value: string | null): string | null {
  if (value === null) {
    return null;
  }

  const date = new Date(value);

  return Number.isNaN(date.getTime()) ? null : PUBLISHED.format(date);
}

/**
 * The score, with the reason beside it.
 *
 * Never a bare number: a score whose skills the advert did not list says so,
 * and so does a job nobody has scored yet. Both are honest answers; a number
 * with nothing behind it would not be.
 */
function Score({ job }: { job: Job }) {
  if (job.match === null) {
    return (
      <span className="rounded-md bg-slate-100 px-2 py-1 text-xs font-medium text-slate-500 ring-1 ring-slate-200 ring-inset">
        sem nota
      </span>
    );
  }

  return (
    <span
      className={`rounded-md px-2 py-1 text-xs font-semibold ring-1 ring-inset ${BANDS[scoreBand(job.match.value)]}`}
    >
      {job.match.value}
    </span>
  );
}

function Reason({ job }: { job: Job }) {
  if (job.match === null) {
    return (
      <p className="text-xs text-slate-500">
        Ainda sem nota: ela é calculada quando o perfil é salvo e a cada rodada de sincronização.
      </p>
    );
  }

  if (job.match.skillsUnknown) {
    return (
      <p className="text-xs text-slate-500">
        O anúncio não lista skills, então a nota vem só do nível e do contrato.
      </p>
    );
  }

  return (
    <p className="text-xs text-slate-600">
      {job.match.matched.length > 0 ? (
        <>
          tem: <span className="text-slate-800">{job.match.matched.join(", ")}</span>
        </>
      ) : (
        <>tem: nenhuma das suas skills</>
      )}
      {job.match.missing.length > 0 ? (
        <>
          {" · falta: "}
          <span className="text-slate-800">{job.match.missing.join(", ")}</span>
        </>
      ) : null}
    </p>
  );
}

function Card({ job }: { job: Job }) {
  const date = published(job.publishedAt);
  const facts = [
    job.companyName,
    job.location,
    job.seniority === null ? null : label(LEVELS, job.seniority),
    job.hiringModels.map((model) => label(CONTRACTS, model)).join(" / ") || null,
    date === null ? null : `publicada em ${date}`,
  ].filter((fact): fact is string => fact !== null);

  return (
    <li className="flex flex-col gap-2 rounded-lg border border-slate-200 bg-white p-4">
      <div className="flex items-start justify-between gap-3">
        <h3 className="text-base font-medium">
          <Link
            href={`/vagas/${encodeURIComponent(job.slug)}`}
            className="text-slate-900 underline decoration-slate-300 underline-offset-2 hover:decoration-slate-900"
          >
            {job.title}
          </Link>
        </h3>
        <Score job={job} />
      </div>
      {facts.length > 0 ? <p className="text-sm text-slate-600">{facts.join(" · ")}</p> : null}
      <Reason job={job} />
      {job.status !== "Open" ? (
        <p className="text-xs font-medium text-slate-500">Esta vaga não está mais aberta.</p>
      ) : null}
      {job.interest.hidden ? (
        <p className="text-xs font-medium text-slate-500">
          Você ocultou esta vaga — ela só aparece com &ldquo;incluir ocultas&rdquo; marcado.
        </p>
      ) : null}
      <JobActions slug={job.slug} interest={job.interest} leavesTheList />
    </li>
  );
}

function Pager({ filters, pages }: { filters: Filters; pages: number }) {
  if (pages < 2) {
    return null;
  }

  return (
    <nav className="flex items-center justify-between gap-3 text-sm" aria-label="Paginação">
      {filters.page > 1 ? (
        <Link
          href={toScreenQuery(filters, { page: filters.page - 1 })}
          className="rounded-md border border-slate-300 px-3 py-1.5 font-medium text-slate-700 hover:bg-slate-50"
        >
          Anterior
        </Link>
      ) : (
        <span />
      )}

      <span className="text-slate-500">
        página {filters.page} de {pages}
      </span>

      {filters.page < pages ? (
        <Link
          href={toScreenQuery(filters, { page: filters.page + 1 })}
          className="rounded-md border border-slate-300 px-3 py-1.5 font-medium text-slate-700 hover:bg-slate-50"
        >
          Próxima
        </Link>
      ) : (
        <span />
      )}
    </nav>
  );
}

/**
 * The list itself.
 *
 * Reading cookies makes this request-scoped, so it is never prerendered: one
 * person's scores must not be cached into the next visitor's page.
 */
async function JobList({ filters }: { filters: Filters }) {
  const header = await cookieHeader();
  const user = await fetchCurrentUser({ cookieHeader: header });

  if (!user) {
    return (
      <p className="text-sm text-slate-600">
        É preciso entrar para ver o catálogo.{" "}
        <Link href="/" className="font-medium underline">
          Voltar ao início
        </Link>
        .
      </p>
    );
  }

  const page = await fetchJobs(filters, { cookieHeader: header });

  if (page === null) {
    // Not an empty list: "nenhuma vaga" about a catalogue this page merely
    // failed to read is the one answer a job list must never give.
    return (
      <p role="alert" className="text-sm text-amber-700">
        Não foi possível ler o catálogo agora. Recarregue a página.
      </p>
    );
  }

  if (page.items.length === 0) {
    return (
      <p className="text-sm text-slate-600">
        Nenhuma vaga com esses filtros.{" "}
        {filters.page > 1 ? (
          <>
            Talvez a página tenha passado do fim da lista —{" "}
            <Link href={toScreenQuery(filters, { page: 1 })} className="font-medium underline">
              volte à primeira
            </Link>
            .
          </>
        ) : (
          <>A sincronização roda às 6h e às 18h.</>
        )}
      </p>
    );
  }

  return (
    <div className="flex flex-col gap-4">
      <p className="text-sm text-slate-500">
        {page.total} {page.total === 1 ? "vaga" : "vagas"}
      </p>
      <ul className="flex flex-col gap-3">
        {page.items.map((job) => (
          <Card key={job.slug} job={job} />
        ))}
      </ul>
      <Pager filters={filters} pages={pageCount(page)} />
    </div>
  );
}

function Pending() {
  return <p className="text-sm text-slate-500">consultando a API…</p>;
}

/**
 * Everything that depends on the query string.
 *
 * It sits inside `Suspense` because reading `searchParams` is request-scoped:
 * accessed in the page itself it would block the whole route from being
 * prerendered, so the header and this section's shell would wait for a request
 * they do not need.
 */
async function Filtered({ searchParams }: { searchParams: SearchParams }) {
  const filters = parseFilters(await searchParams);

  return (
    <>
      <section className="flex flex-col gap-5 rounded-lg border border-slate-200 bg-white p-5">
        <h2 className="text-sm font-medium text-slate-500">Filtros</h2>
        <JobFilters filters={filters} />
        <p className="text-sm text-slate-600">
          A nota ordena a lista e nunca esconde uma vaga: filtrar por nota mínima é uma escolha
          sua, e as vagas sem nota ficam no fim. Vagas ocultadas por você saem da lista, mas não do
          catálogo — marque &ldquo;incluir ocultas&rdquo; para revê-las. Os filtros ficam na URL,
          então esta busca pode ser salva nos favoritos ou compartilhada.
        </p>
      </section>

      {/* Keyed by the request: changing a filter shows the pending line again
          instead of leaving the previous page's results on screen. */}
      <Suspense key={toApiQuery(filters)} fallback={<Pending />}>
        <JobList filters={filters} />
      </Suspense>
    </>
  );
}

export default function JobsPage({ searchParams }: PageProps<"/vagas">) {
  return (
    <main className="mx-auto flex min-h-screen max-w-3xl flex-col gap-8 px-6 py-16">
      <header className="flex flex-col gap-2">
        <h1 className="text-3xl font-semibold tracking-tight">Vagas</h1>
        <p className="text-slate-600">
          <Link href="/" className="underline">
            Vaga.Lumi
          </Link>
        </p>
      </header>

      <Suspense fallback={<Pending />}>
        <Filtered searchParams={searchParams} />
      </Suspense>
    </main>
  );
}
