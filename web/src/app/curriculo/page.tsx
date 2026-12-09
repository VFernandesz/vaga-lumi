import { Suspense } from "react";
import { cookies } from "next/headers";
import Link from "next/link";

import { ResumeForm } from "@/app/_components/resume-form";
import { fetchResume, fetchResumeHistory, type ResumeHistory } from "@/lib/resume";
import { fetchCurrentUser } from "@/lib/session";

export const metadata = {
  title: "Currículo — Vaga.Lumi",
};

async function cookieHeader() {
  const store = await cookies();

  return store
    .getAll()
    .map((cookie) => `${cookie.name}=${cookie.value}`)
    .join("; ");
}

/**
 * The base résumé section.
 *
 * Reading cookies makes this request-scoped, so it is never prerendered — which
 * matters here as much as on the profile page: a cached shell would show one
 * person's career to the next visitor.
 */
async function ResumeSection() {
  const header = await cookieHeader();
  const user = await fetchCurrentUser({ cookieHeader: header });

  if (!user) {
    return (
      <p className="mt-3 text-sm text-slate-600">
        É preciso entrar para montar o currículo.{" "}
        <Link href="/" className="font-medium underline">
          Voltar ao início
        </Link>
        .
      </p>
    );
  }

  const read = await fetchResume({ cookieHeader: header });

  // A failed read gets a message, not a form. An empty form saved over a résumé
  // this page merely failed to load is how an evening of typing disappears.
  if (read.kind === "unknown") {
    return (
      <p role="alert" className="mt-3 text-sm text-amber-700">
        Não foi possível ler o currículo, então não dá para editá-lo sem risco de apagar o que já
        está lá. Recarregue a página.
      </p>
    );
  }

  const history =
    read.kind === "resume" ? await fetchResumeHistory({ cookieHeader: header }) : null;

  return (
    <>
      {read.kind === "none" ? (
        <p className="mt-3 text-sm text-slate-600">
          Nenhum currículo salvo ainda. O que for salvo aqui vira a versão 1.
        </p>
      ) : null}
      <ResumeForm initial={read.kind === "resume" ? read.resume : null} />
      {history ? <History history={history} /> : null}
    </>
  );
}

/**
 * The versions, newest first.
 *
 * Read-only for now: a version is frozen, and what one would want from an old
 * one is the PDF that was generated from it — which the next phase item adds.
 */
function History({ history }: { history: ResumeHistory }) {
  if (history.versions.length === 0) {
    return null;
  }

  return (
    <section className="mt-8 border-t border-slate-200 pt-6">
      <h3 className="text-sm font-medium text-slate-700">
        Versões ({history.total})
      </h3>
      <ul className="mt-3 flex flex-col gap-2">
        {history.versions.map((version) => (
          <li key={version.version} className="text-sm text-slate-600">
            <span className="font-medium text-slate-800">v{version.version}</span>
            {version.isCurrent ? <span className="text-emerald-700"> · atual</span> : null}
            {" · "}
            <time dateTime={version.createdAt}>{formatDate(version.createdAt)}</time>
            {" · "}
            {version.experienceCount} experiência(s) · {version.skillCount} skill(s)
          </li>
        ))}
      </ul>
      <p className="mt-3 text-xs text-slate-500">
        Cada alteração vira uma versão, e uma versão nunca muda. Salvar sem editar nada não cria
        versão nenhuma.
      </p>
    </section>
  );
}

/** The locale and time zone are pinned, the same way the settings page pins them. */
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

function Pending() {
  return <p className="mt-3 text-sm text-slate-500">consultando a API…</p>;
}

export default function ResumePage() {
  return (
    <main className="mx-auto flex min-h-screen max-w-2xl flex-col gap-8 px-6 py-16">
      <header className="flex flex-col gap-2">
        <h1 className="text-3xl font-semibold tracking-tight">Currículo</h1>
        <p className="text-slate-600">
          <Link href="/" className="underline">
            Vaga.Lumi
          </Link>
        </p>
      </header>

      <section className="rounded-lg border border-slate-200 bg-white p-5">
        <h2 className="text-sm font-medium text-slate-500">Currículo base</h2>
        <Suspense fallback={<Pending />}>
          <ResumeSection />
        </Suspense>
        <p className="mt-6 text-sm text-slate-600">
          Este é o currículo de onde sai o currículo sob medida de cada vaga. As skills marcadas em
          cada linha são o que permite escolher quais linhas entram — por isso vale marcá-las.
        </p>
      </section>
    </main>
  );
}
