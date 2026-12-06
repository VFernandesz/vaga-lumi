"use client";

import { useState, useTransition } from "react";

/**
 * Signs out.
 *
 * A POST, not a link, because it changes state: a GET that logs you out can be
 * fired by any image tag on any page. The antiforgery token is fetched first and
 * sent in a header, which is what the API's filter checks.
 */
export function SignOutButton() {
  const [pending, startTransition] = useTransition();
  const [failed, setFailed] = useState(false);

  function signOut() {
    startTransition(async () => {
      setFailed(false);

      try {
        const tokenResponse = await fetch("/api/auth/antiforgery", { cache: "no-store" });

        if (!tokenResponse.ok) {
          setFailed(true);
          return;
        }

        const { token } = (await tokenResponse.json()) as { token?: string };

        if (!token) {
          setFailed(true);
          return;
        }

        const response = await fetch("/api/auth/logout", {
          method: "POST",
          headers: { "X-CSRF-TOKEN": token },
        });

        if (!response.ok) {
          setFailed(true);
          return;
        }

        // A full document load, not router.push(). The session no longer exists,
        // and the client router cache still holds server payloads rendered for
        // it — a client-side navigation could show the signed-in view to the next
        // person at the keyboard.
        // eslint-disable-next-line @next/next/no-location-assign-relative-destination
        window.location.assign("/");
      } catch {
        setFailed(true);
      }
    });
  }

  return (
    <span className="flex items-center gap-3">
      <button
        type="button"
        onClick={signOut}
        disabled={pending}
        className="rounded-md border border-slate-300 px-3 py-1.5 text-sm font-medium text-slate-700 hover:bg-slate-50 disabled:opacity-60"
      >
        {pending ? "Saindo…" : "Sair"}
      </button>
      {failed ? (
        <span role="alert" className="text-sm text-rose-600">
          Não foi possível sair. Tente de novo.
        </span>
      ) : null}
    </span>
  );
}
