import { Suspense } from "react";
import { cookies } from "next/headers";
import Link from "next/link";

import { ProfileForm } from "@/app/_components/profile-form";
import { fetchProfile } from "@/lib/profile";
import { fetchCurrentUser } from "@/lib/session";

export const metadata = {
  title: "Perfil — Vaga.Lumi",
};

async function cookieHeader() {
  const store = await cookies();

  return store
    .getAll()
    .map((cookie) => `${cookie.name}=${cookie.value}`)
    .join("; ");
}

/**
 * The profile section.
 *
 * Reading cookies makes this request-scoped, so it is never prerendered — which
 * matters here as much as on the settings page: a cached shell would show one
 * person's skills to the next visitor.
 */
async function ProfileSection() {
  const header = await cookieHeader();
  const user = await fetchCurrentUser({ cookieHeader: header });

  if (!user) {
    return (
      <p className="mt-3 text-sm text-slate-600">
        É preciso entrar para montar o perfil.{" "}
        <Link href="/" className="font-medium underline">
          Voltar ao início
        </Link>
        .
      </p>
    );
  }

  const profile = await fetchProfile({ cookieHeader: header });

  if (!profile) {
    // Not an empty form: saving one would overwrite a profile this page merely
    // failed to read.
    return (
      <p role="alert" className="mt-3 text-sm text-amber-700">
        Não foi possível ler o perfil, então não dá para editá-lo sem risco de apagar o que já
        está lá. Recarregue a página.
      </p>
    );
  }

  return <ProfileForm initial={profile} />;
}

function Pending() {
  return <p className="mt-3 text-sm text-slate-500">consultando a API…</p>;
}

export default function ProfilePage() {
  return (
    <main className="mx-auto flex min-h-screen max-w-2xl flex-col justify-center gap-8 px-6 py-16">
      <header className="flex flex-col gap-2">
        <h1 className="text-3xl font-semibold tracking-tight">Perfil</h1>
        <p className="text-slate-600">
          <Link href="/" className="underline">
            Vaga.Lumi
          </Link>
        </p>
      </header>

      <section className="rounded-lg border border-slate-200 bg-white p-5">
        <h2 className="text-sm font-medium text-slate-500">Skills e preferências</h2>
        <Suspense fallback={<Pending />}>
          <ProfileSection />
        </Suspense>
        <p className="mt-6 text-sm text-slate-600">
          O peso diz quanto cada skill conta na nota de uma vaga, de 1 a 5. Grafias diferentes da
          mesma skill são normalizadas: <span className="font-medium">postgres</span> e{" "}
          <span className="font-medium">PostgreSQL</span> são a mesma coisa, e por isso as duas
          juntas são recusadas — cada uma traria um peso. Nenhuma skill é descartada por ser
          desconhecida; ela só não ganha sinônimos.
        </p>
      </section>
    </main>
  );
}
