import { Suspense } from "react";
import { cookies } from "next/headers";
import Link from "next/link";
import { notFound } from "next/navigation";

import { Advert } from "@/app/_components/advert";
import { JobActions } from "@/app/_components/job-actions";
import { PipelineNoteForm } from "@/app/_components/pipeline-note-form";
import { TailoredResumes } from "@/app/_components/tailored-resumes";
import {
  IMPORTANCES,
  WORK_MODES,
  fetchJob,
  type JobDetail,
  type JobMatchDetail,
  type JobSkill,
} from "@/lib/job";
import { CONTRACTS, LEVELS, scoreBand } from "@/lib/jobs";
import { describeEvent, outcomeLabel, stageLabel, type PipelineEvent } from "@/lib/pipeline";
import { fetchCurrentUser } from "@/lib/session";
import { fetchTailoredOnServer } from "@/lib/tailoring";

export const metadata = {
  title: "Vaga — Vaga.Lumi",
};

type Params = PageProps<"/vagas/[slug]">["params"];

const BANDS: Record<ReturnType<typeof scoreBand>, string> = {
  strong: "bg-emerald-50 text-emerald-800 ring-emerald-200",
  fair: "bg-amber-50 text-amber-800 ring-amber-200",
  weak: "bg-slate-100 text-slate-600 ring-slate-200",
};

const DAY = new Intl.DateTimeFormat("pt-BR", {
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

function label(known: ReadonlyArray<{ value: string; label: string }>, value: string): string {
  return known.find((entry) => entry.value === value)?.label ?? value;
}

function day(value: string | null): string | null {
  if (value === null) {
    return null;
  }

  const date = new Date(value);

  return Number.isNaN(date.getTime()) ? null : DAY.format(date);
}

/** A signed adjustment reads as one: "+10", "−7", "0". */
function signed(value: number): string {
  if (value === 0) {
    return "0";
  }

  return value > 0 ? `+${value}` : `−${Math.abs(value)}`;
}

function Skills({ skills }: { skills: JobSkill[] }) {
  return (
    <ul className="flex flex-wrap gap-2">
      {skills.map((skill) => (
        <li
          key={`${skill.name}-${skill.importance}`}
          className="rounded-md bg-slate-100 px-2 py-1 text-xs text-slate-700"
        >
          {skill.name}
          <span className="ml-1 text-slate-500">{label(IMPORTANCES, skill.importance)}</span>
        </li>
      ))}
    </ul>
  );
}

/**
 * The arithmetic, in front of the reader.
 *
 * The plan's requirement is that a score shows its reason. A number with a
 * hidden formula is one people learn to distrust and then ignore, so the parts
 * are listed and they add up — and when the total was clamped into 0–100, the
 * page says that rather than leaving the sums looking wrong.
 */
function Score({ match }: { match: JobMatchDetail }) {
  const parts = match.skillsScore + match.seniorityAdjustment + match.hiringModelAdjustment;

  return (
    <div className="flex flex-col gap-4">
      <div className="flex items-center gap-3">
        <span
          className={`rounded-md px-3 py-1.5 text-lg font-semibold ring-1 ring-inset ${BANDS[scoreBand(match.value)]}`}
        >
          {match.value}
        </span>
        <span className="text-sm text-slate-600">de 100 contra o seu perfil</span>
      </div>

      <dl className="grid grid-cols-[1fr_auto] gap-x-6 gap-y-1 text-sm">
        <dt className="text-slate-600">Cobertura das skills</dt>
        <dd className="text-right tabular-nums text-slate-900">{match.skillsScore}</dd>

        <dt className="text-slate-600">Ajuste por nível</dt>
        <dd className="text-right tabular-nums text-slate-900">
          {signed(match.seniorityAdjustment)}
        </dd>

        <dt className="text-slate-600">Ajuste por contrato</dt>
        <dd className="text-right tabular-nums text-slate-900">
          {signed(match.hiringModelAdjustment)}
        </dd>

        <dt className="border-t border-slate-200 pt-1 font-medium text-slate-700">Nota</dt>
        <dd className="border-t border-slate-200 pt-1 text-right font-medium tabular-nums text-slate-900">
          {match.value}
        </dd>
      </dl>

      {parts === match.value ? null : (
        <p className="text-xs text-slate-500">
          As partes somam {parts}; a nota é limitada a 0–100.
        </p>
      )}

      {match.skillsUnknown ? (
        <p className="text-xs text-amber-700" role="note">
          O anúncio não lista nenhuma skill que o vocabulário saiba ler, então a cobertura é um
          valor neutro e não uma medição. A nota vem do nível e do contrato.
        </p>
      ) : (
        <div className="flex flex-col gap-3">
          <div className="flex flex-col gap-1">
            <h3 className="text-xs font-medium text-slate-500">Você tem</h3>
            {match.matched.length > 0 ? (
              <Skills skills={match.matched} />
            ) : (
              <p className="text-xs text-slate-500">Nenhuma das skills que a vaga pede.</p>
            )}
          </div>
          <div className="flex flex-col gap-1">
            <h3 className="text-xs font-medium text-slate-500">Falta</h3>
            {match.missing.length > 0 ? (
              <Skills skills={match.missing} />
            ) : (
              <p className="text-xs text-slate-500">Nada: a vaga pede só o que você já tem.</p>
            )}
          </div>
        </div>
      )}

      <p className="text-xs text-slate-500">
        Calculada pela regra v{match.algorithmVersion}
        {day(match.computedAt) === null ? "" : ` · atualizada em ${day(match.computedAt)}`}.
      </p>
    </div>
  );
}

/**
 * What has happened in this process, newest first.
 *
 * The note is the reader's own text and is rendered as text: it goes into a
 * paragraph, never through the Markdown renderer the advert uses, because
 * nothing here asked for formatting and the one thing a history must not do is
 * surprise the person who wrote it.
 */
function History({ events }: { events: PipelineEvent[] }) {
  if (events.length === 0) {
    return (
      <p className="text-sm text-slate-600">
        Nada anotado ainda. O que você escrever aqui fica só nesta instância.
      </p>
    );
  }

  return (
    <ol className="flex flex-col gap-3 border-t border-slate-100 pt-4">
      {events.map((event) => (
        <li key={`${event.occurredAt}-${event.kind}-${event.note ?? ""}`} className="text-sm">
          <p className="flex flex-wrap items-baseline gap-2">
            <span className="font-medium text-slate-700">{describeEvent(event)}</span>
            <span className="text-xs text-slate-500">{day(event.occurredAt)}</span>
          </p>
          {event.note === null ? null : (
            <p className="mt-0.5 whitespace-pre-wrap text-slate-600">{event.note}</p>
          )}
        </li>
      ))}
    </ol>
  );
}

function Facts({ job }: { job: JobDetail }) {
  const facts = [
    job.companyName,
    job.location,
    job.seniority === null ? null : label(LEVELS, job.seniority),
    job.hiringModels.map((model) => label(CONTRACTS, model)).join(" / ") || null,
    job.workMode === null ? null : label(WORK_MODES, job.workMode),
    job.remoteVerified ? "remoto verificado" : null,
    job.hiringInBrazil === "Yes" ? "contrata no Brasil" : null,
    day(job.publishedAt) === null ? null : `publicada em ${day(job.publishedAt)}`,
  ].filter((fact): fact is string => fact !== null);

  return facts.length === 0 ? null : (
    <p className="text-sm text-slate-600">{facts.join(" · ")}</p>
  );
}

async function Detail({ params }: { params: Params }) {
  const { slug } = await params;
  const header = await cookieHeader();
  const user = await fetchCurrentUser({ cookieHeader: header });

  if (!user) {
    return (
      <p className="text-sm text-slate-600">
        É preciso entrar para ver uma vaga.{" "}
        <Link href="/" className="font-medium underline">
          Voltar ao início
        </Link>
        .
      </p>
    );
  }

  // Side by side: the list is small, and waiting for the job first would only
  // add its latency to the page's.
  const [result, tailored] = await Promise.all([
    fetchJob(slug, { cookieHeader: header }),
    fetchTailoredOnServer(slug, { cookieHeader: header }),
  ]);

  if (result.kind === "missing") {
    // A slug nobody has is a 404, and only that: a catalogue this page merely
    // failed to read must not be reported as a dead link.
    notFound();
  }

  if (result.kind === "unavailable") {
    return (
      <p role="alert" className="text-sm text-amber-700">
        Não foi possível ler esta vaga agora. Recarregue a página.
      </p>
    );
  }

  const job = result.job;

  return (
    <div className="flex flex-col gap-6">
      <header className="flex flex-col gap-2">
        <h1 className="text-2xl font-semibold tracking-tight text-slate-900">{job.title}</h1>
        <Facts job={job} />
        {job.status === "Open" ? null : (
          <p className="text-sm font-medium text-slate-500">
            Esta vaga não está mais aberta
            {day(job.closedAt) === null ? "" : ` (fechada em ${day(job.closedAt)})`}.
          </p>
        )}
        <JobActions slug={job.slug} interest={job.interest} />
        {job.interest.hidden ? (
          <p className="text-sm text-slate-500">
            Você ocultou esta vaga, então ela não aparece na{" "}
            <Link href="/vagas" className="font-medium underline">
              lista
            </Link>{" "}
            — mas o link continua valendo, e é aqui que ela volta.
          </p>
        ) : null}
      </header>

      <section className="flex flex-col gap-4 rounded-lg border border-slate-200 bg-white p-5">
        <h2 className="text-sm font-medium text-slate-500">Compatibilidade</h2>
        {job.match === null ? (
          <p className="text-sm text-slate-600">
            Esta vaga ainda não tem nota. Ela é calculada quando o{" "}
            <Link href="/perfil" className="font-medium underline">
              perfil
            </Link>{" "}
            é salvo e a cada rodada de sincronização.
          </p>
        ) : (
          <Score match={job.match} />
        )}
      </section>

      {job.interest.stage === null ? null : (
        <section className="flex flex-col gap-4 rounded-lg border border-slate-200 bg-white p-5">
          <div className="flex flex-wrap items-baseline justify-between gap-2">
            <h2 className="text-sm font-medium text-slate-500">Processo</h2>
            <p className="text-sm text-slate-600">
              {stageLabel(job.interest.stage)}
              {job.interest.outcome === null
                ? ""
                : ` · ${outcomeLabel(job.interest.outcome)}`}
              {day(job.interest.stageSince) === null
                ? ""
                : ` desde ${day(job.interest.stageSince)}`}
            </p>
          </div>

          <PipelineNoteForm slug={job.slug} />

          <History events={job.events} />
        </section>
      )}

      <section className="flex flex-col gap-4 rounded-lg border border-slate-200 bg-white p-5">
        <h2 className="text-sm font-medium text-slate-500">Currículo para esta vaga</h2>
        <TailoredResumes
          slug={job.slug}
          initial={tailored.kind === "list" ? tailored.items : null}
          initialLlmAvailable={tailored.kind === "list" && tailored.llmAvailable}
        />
      </section>

      {job.skills.length === 0 ? null : (
        <section className="flex flex-col gap-3 rounded-lg border border-slate-200 bg-white p-5">
          <h2 className="text-sm font-medium text-slate-500">Skills da vaga</h2>
          <Skills skills={job.skills} />
        </section>
      )}

      <section className="flex flex-col gap-3 rounded-lg border border-slate-200 bg-white p-5">
        <h2 className="text-sm font-medium text-slate-500">Anúncio</h2>
        {job.descriptionMarkdown === null ? (
          <p className="text-sm text-slate-600">
            Esta vaga não trouxe descrição legível. O link abaixo leva ao anúncio original.
          </p>
        ) : (
          <Advert markdown={job.descriptionMarkdown} />
        )}
        <p className="text-xs text-slate-500">
          O anúncio é texto de terceiros: o servidor remove dele HTML e links que esta aplicação
          não seguiria, e o que sobra é renderizado como Markdown, nunca como HTML.
        </p>
      </section>

      {job.applyUrl === null && job.sourceUrl === null ? null : (
        <nav className="flex flex-wrap items-center gap-3" aria-label="Links da vaga">
          {job.applyUrl === null ? null : (
            <a
              href={job.applyUrl}
              target="_blank"
              rel="nofollow noopener noreferrer"
              className="rounded-md bg-slate-900 px-3 py-1.5 text-sm font-medium text-white hover:bg-slate-700"
            >
              Candidatar-se
            </a>
          )}
          {job.sourceUrl === null ? null : (
            <a
              href={job.sourceUrl}
              target="_blank"
              rel="nofollow noopener noreferrer"
              className="rounded-md border border-slate-300 px-3 py-1.5 text-sm font-medium text-slate-700 hover:bg-slate-50"
            >
              Ver o anúncio original
            </a>
          )}
        </nav>
      )}
    </div>
  );
}

function Pending() {
  return <p className="text-sm text-slate-500">consultando a API…</p>;
}

export default function JobPage({ params }: PageProps<"/vagas/[slug]">) {
  return (
    <main className="mx-auto flex min-h-screen max-w-3xl flex-col gap-8 px-6 py-16">
      <p className="text-sm text-slate-600">
        <Link href="/vagas" className="underline">
          ← Vagas
        </Link>
      </p>

      <Suspense fallback={<Pending />}>
        <Detail params={params} />
      </Suspense>
    </main>
  );
}
