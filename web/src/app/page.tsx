import { Suspense } from "react";
import { connection } from "next/server";

import { fetchApiHealth, type ApiHealth } from "@/lib/api";

const LABELS: Record<ApiHealth, string> = {
  healthy: "respondendo",
  unhealthy: "respondendo com erro",
  unreachable: "sem resposta",
};

const DOTS: Record<ApiHealth, string> = {
  healthy: "bg-emerald-500",
  unhealthy: "bg-amber-500",
  unreachable: "bg-rose-500",
};

async function ApiHealthLine() {
  // Waits for a real request: a nonce exists per request, so this cannot be
  // prerendered at build time.
  await connection();

  const health = await fetchApiHealth();

  return (
    <>
      <span
        aria-hidden="true"
        className={`inline-block size-2.5 shrink-0 rounded-full ${DOTS[health]}`}
      />
      <span>
        API <span className="font-medium">{LABELS[health]}</span>
      </span>
    </>
  );
}

function ApiHealthPending() {
  return (
    <>
      <span className="inline-block size-2.5 shrink-0 animate-pulse rounded-full bg-slate-300" />
      <span className="text-slate-500">consultando a API…</span>
    </>
  );
}

export default function Home() {
  return (
    <main className="mx-auto flex min-h-screen max-w-2xl flex-col justify-center gap-8 px-6 py-16">
      <header className="flex flex-col gap-2">
        <h1 className="text-3xl font-semibold tracking-tight">Vaga.Lumi</h1>
        <p className="text-slate-600">
          Copiloto auto-hospedado para a busca de emprego de quem programa.
        </p>
      </header>

      <section className="rounded-lg border border-slate-200 bg-white p-5">
        <h2 className="text-sm font-medium text-slate-500">Estado da instalação</h2>
        {/* The shell prerenders; the health check streams in when the request arrives. */}
        <p className="mt-3 flex items-center gap-2 text-lg">
          <Suspense fallback={<ApiHealthPending />}>
            <ApiHealthLine />
          </Suspense>
        </p>
        <p className="mt-3 text-sm text-slate-600">
          Esta página consulta a API pelo servidor. O navegador nunca fala com a API, com o
          catálogo da Rebase nem com um provedor de LLM.
        </p>
      </section>

      <p className="text-sm text-slate-500">
        Fase 0 — a fundação está de pé e as funcionalidades ainda não. O catálogo de vagas, a nota
        de compatibilidade e o pipeline chegam nas fases seguintes.
      </p>
    </main>
  );
}
