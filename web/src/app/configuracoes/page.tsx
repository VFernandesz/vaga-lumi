import { Suspense } from "react";
import { cookies } from "next/headers";
import Link from "next/link";

import { RebaseTokenForm } from "@/app/_components/rebase-token-form";
import { fetchRebaseCredentialStatus } from "@/lib/credentials";
import { fetchCurrentUser } from "@/lib/session";

export const metadata = {
  title: "Configurações — Vaga.Lumi",
};

async function cookieHeader() {
  const store = await cookies();

  return store
    .getAll()
    .map((cookie) => `${cookie.name}=${cookie.value}`)
    .join("; ");
}

/**
 * The token section.
 *
 * Reading cookies makes this request-scoped, so it is never prerendered — which
 * matters more here than on the front page: a cached shell could tell the next
 * visitor whether somebody else's token is stored.
 */
async function RebaseSection() {
  const header = await cookieHeader();
  const user = await fetchCurrentUser({ cookieHeader: header });

  if (!user) {
    return (
      <p className="mt-3 text-sm text-slate-600">
        É preciso entrar para guardar o token.{" "}
        <Link href="/" className="font-medium underline">
          Voltar ao início
        </Link>
        .
      </p>
    );
  }

  const status = await fetchRebaseCredentialStatus({ cookieHeader: header });

  if (!status) {
    return (
      <p role="alert" className="mt-3 text-sm text-amber-700">
        Não foi possível consultar a API, então não dá para saber se já existe um token guardado.
        Recarregue a página.
      </p>
    );
  }

  return (
    <>
      <p className="mt-3 text-sm text-slate-700">
        {status.configured ? (
          <>
            Token guardado
            {status.lastValidatedAt ? (
              <>
                , validado pela última vez em{" "}
                <time dateTime={status.lastValidatedAt}>
                  {formatDate(status.lastValidatedAt)}
                </time>
              </>
            ) : null}
            .
          </>
        ) : (
          "Nenhum token guardado ainda."
        )}
      </p>
      <RebaseTokenForm configured={status.configured} />
    </>
  );
}

function Pending() {
  return <p className="mt-3 text-sm text-slate-500">consultando a API…</p>;
}

/**
 * Formats on the server with a fixed locale and time zone.
 *
 * Both are pinned on purpose: letting either follow the environment makes the
 * server and the browser render different text for the same instant, which
 * React reports as a hydration mismatch.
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

export default function Settings() {
  return (
    <main className="mx-auto flex min-h-screen max-w-2xl flex-col justify-center gap-8 px-6 py-16">
      <header className="flex flex-col gap-2">
        <h1 className="text-3xl font-semibold tracking-tight">Configurações</h1>
        <p className="text-slate-600">
          <Link href="/" className="underline">
            Vaga.Lumi
          </Link>
        </p>
      </header>

      <section className="rounded-lg border border-slate-200 bg-white p-5">
        <h2 className="text-sm font-medium text-slate-500">Token da Rebase</h2>
        <Suspense fallback={<Pending />}>
          <RebaseSection />
        </Suspense>
        <p className="mt-4 text-sm text-slate-600">
          O token é conferido numa rota protegida da Rebase antes de ser guardado: se não funcionar,
          nada é gravado. O que fica no banco é o texto cifrado, e a API não tem rota que devolva um
          token — nem para você, nem cifrado. Para trocá-lo, cole um novo; para parar de usá-lo,
          remova.
        </p>
      </section>
    </main>
  );
}
