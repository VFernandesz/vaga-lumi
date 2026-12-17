import { describe, expect, it, vi } from "vitest";

import { CSRF_HEADER } from "@/lib/antiforgery";
import {
  describeTailored,
  fetchTailored,
  fetchTailoredOnServer,
  hasPending,
  listPath,
  pdfHref,
  readTailored,
  readTailoredList,
  requestMessage,
  answerAfterRefusal,
  fetchManualPrompt,
  promptFailureMessage,
  requestManual,
  requestTailored,
  retryAfter,
  upsert,
  waitText,
  type TailoredResume,
} from "@/lib/tailoring";

const READY: TailoredResume = {
  id: "0193b1e2-0000-7000-8000-000000000001",
  status: "Ready",
  method: "Rules",
  baseVersion: 3,
  requestedAt: "2026-12-15T12:00:00+00:00",
  completedAt: "2026-12-15T12:00:02+00:00",
  matched: ["postgresql", "csharp"],
  keptBullets: 4,
  droppedBullets: 2,
  fileSize: 32036,
  failure: null,
  model: null,
  rewrittenBullets: null,
};

const REWORDED: TailoredResume = {
  ...READY,
  id: "0193b1e2-0000-7000-8000-000000000003",
  method: "Llm",
  model: "llama3.1:8b",
  rewrittenBullets: 3,
};

const PENDING: TailoredResume = {
  ...READY,
  id: "0193b1e2-0000-7000-8000-000000000002",
  status: "Pending",
  completedAt: null,
  matched: [],
  keptBullets: null,
  droppedBullets: null,
  fileSize: null,
};

/** A fetch that answers the antiforgery route first and the request second. */
function fetchWith(body: unknown, init: ResponseInit = { status: 202 }) {
  return vi.fn<(url: string, init?: RequestInit) => Promise<Response>>(async (url) =>
    url === "/api/auth/antiforgery"
      ? new Response(JSON.stringify({ token: "a-real-token" }), { status: 200 })
      : new Response(body === undefined ? null : JSON.stringify(body), init),
  );
}

describe("paths", () => {
  it("encodes the slug and the id rather than trusting them", () => {
    expect(listPath("a/b?c")).toBe("/api/jobs/a%2Fb%3Fc/tailored-resumes");
    expect(pdfHref("x/../y")).toBe("/api/tailored-resumes/x%2F..%2Fy/pdf");
  });
});

describe("readTailored", () => {
  it("reads a row the API sends", () => {
    expect(readTailored(READY)).toEqual(READY);
    expect(readTailored(REWORDED)).toEqual(REWORDED);
  });

  it("refuses a method it does not know, rather than labelling it as one it does", () => {
    expect(readTailored({ ...READY, method: "Magic" })).toBe("unreadable");
    expect(readTailored({ ...READY, method: undefined })).toBe("unreadable");
  });

  it("refuses a status it does not know, rather than drawing it as something else", () => {
    expect(readTailored({ ...READY, status: "Queued" })).toBe("unreadable");
  });

  it("refuses a row without an id, which would be a download link to nowhere", () => {
    expect(readTailored({ ...READY, id: "" })).toBe("unreadable");
    expect(readTailored({ ...READY, id: 7 })).toBe("unreadable");
  });

  it("keeps only the strings in the matched list", () => {
    expect(readTailored({ ...READY, matched: ["go", 3, null] })).toMatchObject({ matched: ["go"] });
  });

  it("refuses something that is not an object", () => {
    expect(readTailored(null)).toBe("unreadable");
    expect(readTailored("Ready")).toBe("unreadable");
  });
});

describe("readTailoredList", () => {
  it("reads the list", () => {
    expect(readTailoredList({ items: [READY, PENDING], llmAvailable: true })).toEqual({
      items: [READY, PENDING],
      llmAvailable: true,
    });
  });

  it("refuses the whole list when one row is unreadable", () => {
    expect(readTailoredList({ items: [READY, { id: "x" }], llmAvailable: false })).toBe("unreadable");
    expect(readTailoredList({ llmAvailable: false })).toBe("unreadable");
  });

  it("refuses a list that does not say whether a model is available", () => {
    expect(readTailoredList({ items: [READY] })).toBe("unreadable");
    expect(readTailoredList({ items: [READY], llmAvailable: "yes" })).toBe("unreadable");
  });
});

describe("hasPending", () => {
  it("is what keeps the page polling", () => {
    expect(hasPending([READY, PENDING])).toBe(true);
    expect(hasPending([READY])).toBe(false);
    expect(hasPending([])).toBe(false);
  });
});

describe("fetchTailored", () => {
  it("returns the list", async () => {
    const fetchImpl = vi.fn(async () => new Response(JSON.stringify({ items: [READY], llmAvailable: false }), { status: 200 }));

    await expect(fetchTailored("backend-dev", fetchImpl as unknown as typeof fetch)).resolves.toEqual({
      kind: "list",
      items: [READY],
      llmAvailable: false,
    });
  });

  it("tells a job that is gone apart from a read that failed", async () => {
    const missing = vi.fn(async () => new Response(null, { status: 404 }));
    const broken = vi.fn(async () => new Response(null, { status: 500 }));

    await expect(fetchTailored("x", missing as unknown as typeof fetch)).resolves.toEqual({ kind: "missing" });
    await expect(fetchTailored("x", broken as unknown as typeof fetch)).resolves.toEqual({ kind: "failed" });
  });
});

describe("fetchTailoredOnServer", () => {
  it("asks the API directly, carrying the session cookie", async () => {
    const fetchImpl = vi.fn<(url: URL, init?: RequestInit) => Promise<Response>>(
      async () => new Response(JSON.stringify({ items: [READY], llmAvailable: false }), { status: 200 }),
    );

    const result = await fetchTailoredOnServer("backend dev", {
      cookieHeader: "vagalumi.session=abc",
      fetchImpl: fetchImpl as unknown as typeof fetch,
      baseUrl: "http://api:8080",
    });

    expect(result).toEqual({ kind: "list", items: [READY], llmAvailable: false });

    const [url, init] = fetchImpl.mock.calls[0];
    expect(url.toString()).toBe("http://api:8080/jobs/backend%20dev/tailored-resumes");
    expect((init?.headers as Record<string, string>).cookie).toBe("vagalumi.session=abc");
  });

  it("does not call without a session", async () => {
    const fetchImpl = vi.fn();

    await expect(
      fetchTailoredOnServer("backend-dev", { fetchImpl: fetchImpl as unknown as typeof fetch }),
    ).resolves.toEqual({ kind: "failed" });
    expect(fetchImpl).not.toHaveBeenCalled();
  });

  it("fails soft on a network error, so the page still draws", async () => {
    const fetchImpl = vi.fn(async () => {
      throw new Error("down");
    });

    await expect(
      fetchTailoredOnServer("backend-dev", {
        cookieHeader: "c=1",
        fetchImpl: fetchImpl as unknown as typeof fetch,
      }),
    ).resolves.toEqual({ kind: "failed" });
  });
});

describe("requestTailored", () => {
  it("posts with the antiforgery header and returns the row to watch", async () => {
    const fetchImpl = fetchWith(PENDING);

    const result = await requestTailored("backend-dev", "rules", fetchImpl as unknown as typeof fetch);

    expect(result).toEqual({ kind: "queued", row: PENDING });

    const [url, init] = fetchImpl.mock.calls[1];
    expect(url).toBe("/api/jobs/backend-dev/tailored-resumes");
    expect(init?.method).toBe("POST");
    expect((init?.headers as Record<string, string>)[CSRF_HEADER]).toBe("a-real-token");
    expect((init?.headers as Record<string, string>)["content-type"]).toBe("application/json");
    expect(JSON.parse(init?.body as string)).toEqual({ method: "rules" });
  });

  it("names the model method in the body", async () => {
    const fetchImpl = fetchWith(PENDING);

    await requestTailored("backend-dev", "llm", fetchImpl as unknown as typeof fetch);

    expect(JSON.parse(fetchImpl.mock.calls[1][1]?.body as string)).toEqual({ method: "llm" });
  });

  it("tells a server with no model apart from a missing résumé, both being 409", async () => {
    const result = await requestTailored(
      "backend-dev",
      "llm",
      fetchWith({ title: "No model is configured on this server." }, { status: 409 }) as unknown as typeof fetch,
    );

    expect(result).toEqual({ kind: "failed", reason: "notConfigured", retryAfterSeconds: null });
  });

  it("tells the AI budget apart from the daily limit, both being 429", async () => {
    const result = await requestTailored(
      "backend-dev",
      "llm",
      fetchWith(
        { title: "You have reached today's AI budget." },
        { status: 429, headers: { "Retry-After": "600" } },
      ) as unknown as typeof fetch,
    );

    expect(result).toEqual({ kind: "failed", reason: "budget", retryAfterSeconds: 600 });
  });

  it("treats a repeat while pending as the same answer", async () => {
    const result = await requestTailored(
      "backend-dev",
      "rules",
      fetchWith(PENDING, { status: 200 }) as unknown as typeof fetch,
    );

    expect(result).toEqual({ kind: "queued", row: PENDING });
  });

  it("does not send the request without a token", async () => {
    const fetchImpl = vi.fn(async () => new Response(null, { status: 500 }));

    const result = await requestTailored("backend-dev", "rules", fetchImpl as unknown as typeof fetch);

    expect(result).toMatchObject({ kind: "failed", reason: "failed" });
    expect(fetchImpl).toHaveBeenCalledTimes(1);
  });

  it.each([
    [404, "missing"],
    [409, "noResume"],
    [500, "failed"],
  ] as const)("reads %i as %s", async (status, reason) => {
    const result = await requestTailored(
      "backend-dev",
      "rules",
      fetchWith({ title: "x" }, { status }) as unknown as typeof fetch,
    );

    expect(result).toEqual({ kind: "failed", reason, retryAfterSeconds: null });
  });

  it("carries Retry-After on the daily limit", async () => {
    const result = await requestTailored(
      "backend-dev",
      "rules",
      fetchWith({ title: "limit" }, { status: 429, headers: { "Retry-After": "7200" } }) as unknown as typeof fetch,
    );

    expect(result).toEqual({ kind: "failed", reason: "limit", retryAfterSeconds: 7200 });
  });
});

describe("retryAfter", () => {
  it("reads whole seconds only", () => {
    expect(retryAfter("120")).toBe(120);
    expect(retryAfter(" 5 ")).toBe(5);
    expect(retryAfter("Wed, 21 Oct 2026 07:28:00 GMT")).toBeNull();
    expect(retryAfter("-1")).toBeNull();
    expect(retryAfter(null)).toBeNull();
  });
});

describe("waitText", () => {
  it("says the wait in the unit a person would", () => {
    expect(waitText(null)).toBe("mais tarde");
    expect(waitText(30)).toBe("em instantes");
    expect(waitText(600)).toBe("em 10 minutos");
    expect(waitText(7200)).toBe("em 2 horas");
    expect(waitText(23 * 3600 + 1)).toBe("em 24 horas");
  });
});

describe("requestMessage", () => {
  it("says what to do, not only what went wrong", () => {
    expect(requestMessage({ kind: "failed", reason: "noResume", retryAfterSeconds: null })).toContain(
      "Salve o seu currículo",
    );
    expect(requestMessage({ kind: "failed", reason: "limit", retryAfterSeconds: 3600 })).toContain(
      "em 60 minutos",
    );
  });

  it("points to the rules when the model cannot be asked", () => {
    expect(requestMessage({ kind: "failed", reason: "notConfigured", retryAfterSeconds: null })).toBe(
      "Este servidor não tem um modelo de IA configurado. Gere por regras.",
    );
    expect(requestMessage({ kind: "failed", reason: "budget", retryAfterSeconds: 7200 })).toBe(
      "Você chegou ao limite de uso da IA de hoje. Tente de novo em 2 horas, ou gere por regras.",
    );
  });
});

describe("describeTailored", () => {
  it("describes a ready one by what was kept and matched", () => {
    expect(describeTailored(READY)).toBe(
      "Pronto · por regras · a partir da versão 3 · 2 skills da vaga com evidência · 2 linhas deixadas de fora",
    );
  });

  it("leaves out the dropped lines when none were", () => {
    expect(describeTailored({ ...READY, matched: ["go"], droppedBullets: 0 })).toBe(
      "Pronto · por regras · a partir da versão 3 · 1 skill da vaga com evidência",
    );
  });

  it("names the model and counts the lines it reworded", () => {
    expect(describeTailored(REWORDED)).toBe(
      "Pronto · com IA (llama3.1:8b) · a partir da versão 3 · 2 skills da vaga com evidência · 3 de 4 linhas reescritas · 2 linhas deixadas de fora",
    );
    expect(describeTailored({ ...REWORDED, rewrittenBullets: 1 })).toContain("1 de 4 linhas reescritas");
  });

  it("says why a model one failed", () => {
    expect(describeTailored({ ...REWORDED, status: "Failed", failure: "ModelUnavailable" })).toBe(
      "Falhou: a IA não respondeu. Tente de novo mais tarde.",
    );
    expect(describeTailored({ ...REWORDED, status: "Failed", failure: "ModelOutputInvalid" })).toBe(
      "Falhou: a resposta da IA veio fora do formato e foi descartada.",
    );
    expect(describeTailored({ ...REWORDED, status: "Failed", failure: "Interrupted" })).toBe(
      "Falhou: um erro inesperado interrompeu a geração depois de a IA responder. Tente de novo.",
    );
  });

  it("says why one failed, in the reader's terms", () => {
    expect(describeTailored({ ...READY, status: "Failed", failure: "RenderFailed" })).toContain("emoji");
    expect(describeTailored({ ...READY, status: "Failed", failure: "Unheard" })).toBe(
      "Falhou: erro desconhecido.",
    );
  });

  it("says a pending one is being drawn", () => {
    expect(describeTailored(PENDING)).toBe("Gerando…");
  });
});

describe("upsert", () => {
  it("puts the new row on top and drops its older copy", () => {
    expect(upsert([PENDING, READY], { ...PENDING, status: "Ready" }).map((row) => row.status)).toEqual([
      "Ready",
      "Ready",
    ]);
    expect(upsert([READY], PENDING).map((row) => row.id)).toEqual([PENDING.id, READY.id]);
  });
});

const PASTED: TailoredResume = { ...REWORDED, id: "0193b1e2-0000-7000-8000-000000000004", method: "Manual", model: null };

describe("manual mode", () => {
  it("reads a manual row and says it was reworded by the person's assistant", () => {
    expect(readTailored(PASTED)).toEqual(PASTED);
    expect(describeTailored(PASTED)).toContain("com seu assistente");
    expect(describeTailored(PASTED)).toContain("3 de 4 linhas reescritas");
  });

  it("explains a row whose job changed after the paste", () => {
    expect(describeTailored({ ...PENDING, status: "Failed", method: "Manual", failure: "SelectionChanged" })).toBe(
      "Falhou: a vaga ou o currículo mudou depois que você colou a resposta. Copie o texto de novo.",
    );
  });

  it("fetches the prompt with its fingerprint", async () => {
    const fetchImpl = vi.fn(async () =>
      new Response(JSON.stringify({ prompt: "Reescreva…", fingerprint: "0123456789abcdef" }), { status: 200 }),
    );

    await expect(fetchManualPrompt("backend-dev", fetchImpl as unknown as typeof fetch)).resolves.toEqual({
      kind: "ready",
      prompt: "Reescreva…",
      fingerprint: "0123456789abcdef",
    });
    expect(fetchImpl.mock.calls[0]).toEqual([
      "/api/jobs/backend-dev/tailored-resumes/prompt",
      { cache: "no-store" },
    ]);
  });

  it("refuses a prompt body missing either string", async () => {
    const fetchImpl = vi.fn(async () => new Response(JSON.stringify({ prompt: "x" }), { status: 200 }));

    await expect(fetchManualPrompt("x", fetchImpl as unknown as typeof fetch)).resolves.toEqual({
      kind: "failed",
      reason: "failed",
    });
  });

  it("maps a missing job and a missing résumé", async () => {
    const missing = vi.fn(async () => new Response(null, { status: 404 }));
    const noResume = vi.fn(async () => new Response(null, { status: 409 }));

    await expect(fetchManualPrompt("x", missing as unknown as typeof fetch)).resolves.toEqual({
      kind: "failed",
      reason: "missing",
    });
    await expect(fetchManualPrompt("x", noResume as unknown as typeof fetch)).resolves.toEqual({
      kind: "failed",
      reason: "noResume",
    });
  });

  it("posts the answer and the fingerprint with the antiforgery header", async () => {
    const fetchImpl = fetchWith(PENDING);

    const result = await requestManual("backend-dev", "resposta", "0123456789abcdef", fetchImpl as unknown as typeof fetch);

    expect(result).toEqual({ kind: "queued", row: PENDING });
    const [url, init] = fetchImpl.mock.calls[1];
    expect(url).toBe("/api/jobs/backend-dev/tailored-resumes");
    expect((init?.headers as Record<string, string>)[CSRF_HEADER]).toBe("a-real-token");
    expect(JSON.parse(init?.body as string)).toEqual({
      method: "manual",
      answer: "resposta",
      fingerprint: "0123456789abcdef",
    });
  });

  it("tells a stale copy and an unreadable answer apart", async () => {
    const stale = fetchWith({ title: "The job or the résumé changed since the prompt was copied." }, { status: 409 });
    const shape = fetchWith({ title: "The answer is not in the shape asked for." }, { status: 422 });
    const limit = fetchWith({ title: "You have reached today's limit of tailored résumés." }, { status: 429 });

    expect(await requestManual("x", "a", "0123456789abcdef", stale as unknown as typeof fetch)).toMatchObject({
      reason: "selectionChanged",
    });
    expect(await requestManual("x", "a", "0123456789abcdef", shape as unknown as typeof fetch)).toMatchObject({
      reason: "unreadableAnswer",
    });
    expect(await requestManual("x", "a", "0123456789abcdef", limit as unknown as typeof fetch)).toMatchObject({
      reason: "limit",
    });
  });

  it("tells an answer about other lines from an unreadable one", async () => {
    const lines = fetchWith({ title: "The answer is not about the lines that were sent." }, { status: 422 });

    expect(await requestManual("x", "a", "0123456789abcdef", lines as unknown as typeof fetch)).toMatchObject({
      reason: "answerMismatch",
    });
    expect(requestMessage({ kind: "failed", reason: "answerMismatch", retryAfterSeconds: null })).toBe(
      "A resposta não traz exatamente as linhas do texto copiado. Cole a resposta inteira, da conversa em que você colou este texto.",
    );
    expect(answerAfterRefusal("answerMismatch", "resposta")).toBe("resposta");
  });

  it("tells a paste made while a generation is running, and keeps the answer", async () => {
    const running = fetchWith({ title: "A generation for this job is still running." }, { status: 409 });

    expect(await requestManual("x", "a", "0123456789abcdef", running as unknown as typeof fetch)).toMatchObject({
      reason: "stillGenerating",
    });
    expect(requestMessage({ kind: "failed", reason: "stillGenerating", retryAfterSeconds: null })).toBe(
      "Ainda há uma geração em andamento para esta vaga. Espere ela terminar e tente de novo.",
    );
    expect(answerAfterRefusal("stillGenerating", "resposta")).toBe("resposta");
  });

  it("tells a click for another kind made while a generation is running", async () => {
    const running = fetchWith({ title: "A generation for this job is still running." }, { status: 409 });

    expect(await requestTailored("x", "llm", running as unknown as typeof fetch)).toMatchObject({
      reason: "stillGenerating",
    });
  });

  it("words the two new refusals", () => {
    expect(requestMessage({ kind: "failed", reason: "selectionChanged", retryAfterSeconds: null })).toBe(
      "A vaga ou o currículo mudou depois que você copiou o texto. Copie o texto novo e peça ao assistente outra vez.",
    );
    expect(requestMessage({ kind: "failed", reason: "unreadableAnswer", retryAfterSeconds: null })).toBe(
      "Não encontrei a resposta no formato pedido. Cole a resposta inteira do assistente.",
    );
  });

  it("words why the prompt could not be built", () => {
    expect(promptFailureMessage("noResume")).toBe("Salve o seu currículo antes: o texto é montado a partir dele.");
    expect(promptFailureMessage("missing")).toBe("Esta vaga não está mais no catálogo.");
  });

  it("drops an answer written for a stale copy, so it cannot go back with the new fingerprint", () => {
    expect(answerAfterRefusal("selectionChanged", "resposta antiga")).toBe("");
  });

  it("keeps the answer after any other refusal, so it can be fixed or sent again", () => {
    expect(answerAfterRefusal("unreadableAnswer", "resposta")).toBe("resposta");
    expect(answerAfterRefusal("limit", "resposta")).toBe("resposta");
  });
});
