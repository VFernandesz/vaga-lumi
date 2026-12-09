import { Suspense } from "react";
import { cookies } from "next/headers";
import Link from "next/link";

import {
  STAGES,
  fetchBoard,
  outcomeLabel,
  type PipelineBoard,
  type PipelineCard,
  type PipelineColumn,
} from "@/lib/pipeline";
import { scoreBand } from "@/lib/jobs";
import { fetchCurrentUser } from "@/lib/session";

export const metadata = {
  title: "Processos — Vaga.Lumi",
};

const BANDS: Record<ReturnType<typeof scoreBand>, string> = {
  strong: "bg-emerald-50 text-emerald-800 ring-emerald-200",
  fair: "bg-amber-50 text-amber-800 ring-amber-200",
  weak: "bg-slate-100 text-slate-600 ring-slate-200",
};

const DAY = new Intl.DateTimeFormat("pt-BR", {
  day: "2-digit",
  month: "2-digit",
  timeZone: "America/Sao_Paulo",
});

async function cookieHeader() {
  const store = await cookies();

  return store
    .getAll()
    .map((cookie) => `${cookie.name}=${cookie.value}`)
    .join("; ");
}

function day(value: string | null): string | null {
  if (value === null) {
    return null;
  }

  const date = new Date(value);

  return Number.isNaN(date.getTime()) ? null : DAY.format(date);
}

function stageLabelOf(stage: string): string {
  return STAGES.find((entry) => entry.value === stage)?.label ?? stage;
}

/**
 * One card.
 *
 * The whole card is a link to the job, because everything worth doing to a
 * process — moving it, writing in it, reading the advert again — is on that
 * page. A board with its own controls would be a second place where the same
 * decision is made, and the two would drift.
 */
function Card({ card }: { card: PipelineCard }) {
  return (
    <li>
      <Link
        href={`/vagas/${encodeURIComponent(card.slug)}`}
        className="flex flex-col gap-1.5 rounded-md border border-slate-200 bg-white p-3 hover:border-slate-300"
      >
        <span className="flex items-start justify-between gap-2">
          <span className="text-sm font-medium text-slate-800">{card.title}</span>
          {card.score === null ? null : (
            <span
              className={`shrink-0 rounded-full px-2 py-0.5 text-xs font-semibold ring-1 ring-inset ${
                BANDS[scoreBand(card.score)]
              }`}
            >
              {card.score}
            </span>
          )}
        </span>

        {card.companyName === null ? null : (
          <span className="text-xs text-slate-600">{card.companyName}</span>
        )}

        <span className="flex flex-wrap items-center gap-x-2 gap-y-1 text-xs text-slate-500">
          {day(card.stageSince) === null ? null : <span>desde {day(card.stageSince)}</span>}
          {card.outcome === null ? null : (
            <span className="text-slate-600">{outcomeLabel(card.outcome)}</span>
          )}
          {card.jobStatus === "Open" ? null : <span>anúncio fechado</span>}
          {card.hidden ? <span>oculta na lista</span> : null}
        </span>
      </Link>
    </li>
  );
}

/**
 * One column, always drawn.
 *
 * An empty column stays on the board: "nenhuma oferta" is information, and a
 * board whose columns come and go as processes move is one nobody learns the
 * shape of.
 */
function Column({ column }: { column: PipelineColumn }) {
  return (
    <section className="flex min-w-60 flex-1 flex-col gap-3">
      <h2 className="flex items-baseline justify-between gap-2 text-sm font-medium text-slate-500">
        {stageLabelOf(column.stage)}
        <span className="text-xs tabular-nums">{column.cards.length}</span>
      </h2>

      {column.cards.length === 0 ? (
        <p className="rounded-md border border-dashed border-slate-200 p-3 text-xs text-slate-400">
          Vazia
        </p>
      ) : (
        <ol className="flex flex-col gap-2">
          {column.cards.map((card) => (
            <Card key={card.slug} card={card} />
          ))}
        </ol>
      )}
    </section>
  );
}

function Board({ board }: { board: PipelineBoard }) {
  return (
    <>
      {board.truncated ? (
        <p role="alert" className="text-sm text-amber-700">
          Mostrando {board.shown} de {board.total} processos.
        </p>
      ) : null}

      <div className="flex flex-col gap-6 md:flex-row md:items-start md:gap-4 md:overflow-x-auto">
        {board.columns.map((column) => (
          <Column key={column.stage} column={column} />
        ))}
      </div>
    </>
  );
}

/**
 * The board itself.
 *
 * Reading cookies makes this request-scoped, so it is never prerendered: one
 * person's job search must not be cached into the next visitor's page.
 */
async function Pipeline() {
  const header = await cookieHeader();
  const user = await fetchCurrentUser({ cookieHeader: header });

  if (!user) {
    return (
      <p className="text-sm text-slate-600">
        É preciso entrar para ver os seus processos.{" "}
        <Link href="/" className="font-medium underline">
          Voltar ao início
        </Link>
        .
      </p>
    );
  }

  const board = await fetchBoard({ cookieHeader: header });

  if (board === null) {
    // Not an empty board: "nenhum processo" about a pipeline this page merely
    // failed to read would be a lie about somebody's job search.
    return (
      <p role="alert" className="text-sm text-amber-700">
        Não foi possível ler os seus processos agora. Recarregue a página.
      </p>
    );
  }

  if (board.total === 0) {
    return (
      <p className="text-sm text-slate-600">
        Nenhuma vaga salva ainda. Salve uma na{" "}
        <Link href="/vagas" className="font-medium underline">
          lista
        </Link>{" "}
        e ela aparece aqui, em &ldquo;Salva&rdquo;.
      </p>
    );
  }

  return <Board board={board} />;
}

function Pending() {
  return <p className="text-sm text-slate-500">Carregando…</p>;
}

export default function PipelinePage() {
  return (
    <main className="mx-auto flex min-h-screen max-w-6xl flex-col gap-8 px-6 py-16">
      <header className="flex flex-col gap-2">
        <h1 className="text-3xl font-semibold tracking-tight">Processos</h1>
        <p className="text-slate-600">
          <Link href="/" className="underline">
            Vaga.Lumi
          </Link>
        </p>
        <p className="text-sm text-slate-600">
          As colunas vivas mostram primeiro quem está esperando há mais tempo — é o que costuma
          precisar de um empurrão. A encerrada mostra as mais recentes. Por enquanto a etapa vale
          só aqui: ainda não vai para o painel da Rebase.
        </p>
      </header>

      <Suspense fallback={<Pending />}>
        <Pipeline />
      </Suspense>
    </main>
  );
}
