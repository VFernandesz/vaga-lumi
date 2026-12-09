import { Suspense } from "react";
import { cookies } from "next/headers";
import Link from "next/link";
import { connection } from "next/server";

import { SignOutButton } from "@/app/_components/sign-out-button";
import { fetchApiHealth, type ApiHealth } from "@/lib/api";
import { fetchCurrentUser } from "@/lib/session";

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

/**
 * Who is signed in, or the way in.
 *
 * Reading cookies makes this request-scoped, so it cannot be prerendered — the
 * same reason the health line waits for `connection()`.
 */
async function SessionLine() {
  const store = await cookies();
  const cookieHeader = store
    .getAll()
    .map((cookie) => `${cookie.name}=${cookie.value}`)
    .join("; ");

  const user = await fetchCurrentUser({ cookieHeader });

  if (!user) {
    return (
      <span className="flex flex-wrap items-center gap-3">
        <span className="text-slate-600">Ninguém conectado.</span>
        {/*
          A plain <a>, not <Link>. The target is not a page: it is the start of an
          OAuth redirect chain that ends on github.com. <Link> navigates on the
          client and would fetch the route as an RSC payload, so the redirect
          would be resolved without the browser ever leaving this page.
        */}
        {/* eslint-disable-next-line @next/next/no-html-link-for-pages */}
        <a
          href="/api/auth/login"
          className="rounded-md bg-slate-900 px-3 py-1.5 text-sm font-medium text-white hover:bg-slate-700"
        >
          Entrar com o GitHub
        </a>
      </span>
    );
  }

  return (
    <span className="flex flex-wrap items-center gap-3">
      {/* React escapes this. The address is also one the server verified. */}
      <span className="text-slate-700">
        Conectado como <span className="font-medium">{user.email}</span>
      </span>
      <Link
        href="/vagas"
        className="rounded-md border border-slate-300 px-3 py-1.5 text-sm font-medium text-slate-700 hover:bg-slate-50"
      >
        Vagas
      </Link>
      <Link
        href="/perfil"
        className="rounded-md border border-slate-300 px-3 py-1.5 text-sm font-medium text-slate-700 hover:bg-slate-50"
      >
        Perfil
      </Link>
      <Link
        href="/curriculo"
        className="rounded-md border border-slate-300 px-3 py-1.5 text-sm font-medium text-slate-700 hover:bg-slate-50"
      >
        Currículo
      </Link>
      <Link
        href="/configuracoes"
        className="rounded-md border border-slate-300 px-3 py-1.5 text-sm font-medium text-slate-700 hover:bg-slate-50"
      >
        Configurações
      </Link>
      <SignOutButton />
    </span>
  );
}

function SessionPending() {
  return <span className="text-slate-500">verificando a sessão…</span>;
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
        <h2 className="text-sm font-medium text-slate-500">Sessão</h2>
        <p className="mt-3 text-base">
          <Suspense fallback={<SessionPending />}>
            <SessionLine />
          </Suspense>
        </p>
        <p className="mt-3 text-sm text-slate-600">
          A sessão é um cookie <code>HttpOnly</code> que o navegador não consegue ler, e o ticket
          correspondente fica no servidor: sair encerra a sessão para quem tiver uma cópia do
          cookie.
        </p>
      </section>

      <section className="rounded-lg border border-slate-200 bg-white p-5">
        <h2 className="text-sm font-medium text-slate-500">Estado da instalação</h2>
        {/* The shell prerenders; the health check streams in when the request arrives. */}
        <p className="mt-3 flex items-center gap-2 text-lg">
          <Suspense fallback={<ApiHealthPending />}>
            <ApiHealthLine />
          </Suspense>
        </p>
        <p className="mt-3 text-sm text-slate-600">
          O navegador alcança uma única origem, esta. O que vai para <code>/api/*</code> é
          repassado à API pelo servidor, e o endereço dela nunca chega ao navegador — nem o da
          Rebase, nem o de um provedor de LLM.
        </p>
      </section>

      <p className="text-sm text-slate-500">
        Fase 1 — já dá para entrar e a base de dados é isolada por usuário. O catálogo de vagas, a
        nota de compatibilidade e o pipeline chegam nas fases seguintes.
      </p>
    </main>
  );
}
