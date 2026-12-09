import { describe, expect, it, vi } from "vitest";

import { CSRF_HEADER } from "@/lib/antiforgery";
import {
  describeEvent,
  fetchBoard,
  kindLabel,
  outcomeLabel,
  readBoard,
  readEvent,
  readEvents,
  sendEvent,
  stageBody,
  stageLabel,
  type PipelineEvent,
} from "@/lib/pipeline";

function event(changes: Partial<PipelineEvent> = {}): PipelineEvent {
  return {
    kind: "StageChange",
    fromStage: null,
    toStage: "Saved",
    outcome: null,
    note: null,
    occurredAt: "2026-12-09T12:00:00+00:00",
    ...changes,
  };
}

function card(slug: string, stage: string) {
  return {
    slug,
    title: `Job ${slug}`,
    companyName: "Acme",
    jobStatus: "Open",
    stage,
    stageSince: "2026-12-09T12:00:00+00:00",
    outcome: null,
    trackedAt: "2026-12-09T12:00:00+00:00",
    updatedAt: "2026-12-09T12:00:00+00:00",
    score: 73,
    hidden: false,
  };
}

function board(columns: unknown[]) {
  return { columns, total: 1, shown: 1, truncated: false };
}

/** A fetch that answers the antiforgery route first and the write second. */
function fetchWith(body: unknown, init: ResponseInit = { status: 200 }) {
  return vi.fn(async (url: string) =>
    url === "/api/auth/antiforgery"
      ? new Response(JSON.stringify({ token: "a-real-token" }), { status: 200 })
      : new Response(body === undefined ? null : JSON.stringify(body), init),
  );
}

describe("describeEvent", () => {
  it("reads entering the board as an arrival, not as a move from nowhere", () => {
    expect(describeEvent(event({ fromStage: null, toStage: "Saved" }))).toBe("Entrou como Salva");
  });

  it("reads a move as a move, in the screen's own words", () => {
    expect(describeEvent(event({ fromStage: "Applied", toStage: "InProcess" }))).toBe(
      "Aplicada → Em processo",
    );
  });

  it("reads leaving the board as leaving it", () => {
    expect(describeEvent(event({ fromStage: "Offer", toStage: null }))).toBe("Saiu da lista");
  });

  /**
   * An ending corrected without the stage moving. An arrow from a thing to
   * itself would read as a bug rather than as a fix.
   */
  it("reads an outcome correction as the new ending", () => {
    expect(
      describeEvent(
        event({ fromStage: "Closed", toStage: "Closed", outcome: "NotSelected" }),
      ),
    ).toBe("Encerrada · Não passei");
  });

  it("says so when a closed process was given no ending", () => {
    expect(describeEvent(event({ fromStage: "Closed", toStage: "Closed" }))).toBe(
      "Encerrada · sem desfecho",
    );
  });

  it.each([
    ["Note", "Nota"],
    ["Interview", "Entrevista"],
    ["TakeHome", "Take-home"],
    ["FollowUp", "Follow-up"],
    ["Offer", "Oferta"],
  ])("reads a %s as %s", (kind, expected) => {
    expect(describeEvent(event({ kind }))).toBe(expected);
  });

  /** A kind this build does not know is shown as it came, not dropped. */
  it("falls back to the API's own word", () => {
    expect(describeEvent(event({ kind: "Shouting" }))).toBe("Shouting");
  });
});

describe("labels", () => {
  it("translates what it knows and passes on what it does not", () => {
    expect(stageLabel("InProcess")).toBe("Em processo");
    expect(stageLabel("Elsewhere")).toBe("Elsewhere");
    expect(stageLabel(null)).toBeNull();
    expect(outcomeLabel("NoReply")).toBe("Sem resposta");
    expect(kindLabel("TakeHome")).toBe("Take-home");
  });
});

describe("readBoard", () => {
  it("reads a board the API answered with", () => {
    const read = readBoard(board([{ stage: "Applied", count: 1, cards: [card("a", "Applied")] }]));

    expect(read?.total).toBe(1);
    expect(read?.columns[0].stage).toBe("Applied");
    expect(read?.columns[0].cards[0]).toEqual(card("a", "Applied"));
  });

  it("takes the card count from the cards when the API sent none", () => {
    const read = readBoard(board([{ stage: "Saved", cards: [card("a", "Saved")] }]));

    expect(read?.columns[0].count).toBe(1);
  });

  /**
   * A stage this build does not know is a column it cannot draw and a card it
   * would place wrongly. The board is refused whole, and the screen says it
   * could not read it — which is the honest answer about somebody's job search.
   */
  it.each([
    board([{ stage: "Interviewing", count: 0, cards: [] }]),
    board([{ stage: "Saved", count: 1, cards: [card("a", "Interviewing")] }]),
    board([{ stage: "Saved", count: 1, cards: [{ slug: "a" }] }]),
    board([{ stage: "Saved", cards: "none" }]),
    board(["Saved"]),
    { columns: [], total: "many", shown: 0 },
    { columns: "none", total: 0, shown: 0 },
    "a board",
    null,
  ])("refuses a body it cannot read: %j", (body) => {
    expect(readBoard(body)).toBeNull();
  });
});

describe("readEvent", () => {
  it("reads a row the API answered with", () => {
    expect(readEvent(event({ note: "ligaram" }))).toEqual(event({ note: "ligaram" }));
  });

  it.each([null, "a note", {}, { kind: "Note" }, { occurredAt: "x" }])(
    "refuses a row it cannot read: %j",
    (value) => {
      expect(readEvent(value)).toBeNull();
    },
  );

  /**
   * A history is context beside a job: losing one line of it is better than
   * losing the page, which is the opposite of how the decision itself is read.
   */
  it("drops the rows it cannot read and keeps the rest", () => {
    expect(readEvents([event(), "nonsense", event({ kind: "Note" })])).toHaveLength(2);
    expect(readEvents("none")).toEqual([]);
  });
});

describe("stageBody", () => {
  it("sends only what the reader filled in", () => {
    expect(stageBody({ stage: "Closed", outcome: "NoReply" })).toEqual({
      stage: "Closed",
      outcome: "NoReply",
    });
  });

  /**
   * An absent field means "not given" to the API, and `null` would be a
   * different request from the one the form made.
   */
  it("drops the fields left blank", () => {
    expect(stageBody({ stage: "Applied", outcome: null, note: "", occurredAt: null })).toEqual({
      stage: "Applied",
    });
  });
});

describe("sendEvent", () => {
  it("posts the note with the antiforgery token and reads the row back", async () => {
    const fetchImpl = fetchWith(event({ kind: "Interview", note: "conversa" }));

    const result = await sendEvent(
      "backend dev",
      { kind: "Interview", note: "conversa" },
      fetchImpl as unknown as typeof fetch,
    );

    expect(result).toEqual({
      kind: "done",
      value: event({ kind: "Interview", note: "conversa" }),
    });

    const [path, init] = fetchImpl.mock.calls[1] as unknown as [string, RequestInit];

    expect(path).toBe("/api/jobs/backend%20dev/events");
    expect(init.method).toBe("POST");
    expect((init.headers as Record<string, string>)[CSRF_HEADER]).toBe("a-real-token");
    expect(JSON.parse(init.body as string)).toEqual({ kind: "Interview", note: "conversa" });
  });

  /**
   * The job is not on the board yet, and "save it first" is a different
   * sentence from "try again".
   */
  it("reports a 409 as its own failure", async () => {
    const result = await sendEvent(
      "a",
      { note: "oi" },
      fetchWith(undefined, { status: 409 }) as unknown as typeof fetch,
    );

    expect(result).toEqual({ kind: "failed", reason: "notInPipeline" });
  });

  it("reports a 404 as a job that is gone", async () => {
    const result = await sendEvent(
      "a",
      { note: "oi" },
      fetchWith(undefined, { status: 404 }) as unknown as typeof fetch,
    );

    expect(result).toEqual({ kind: "failed", reason: "missing" });
  });

  it.each([400, 401, 500])("reports a %i as a plain failure", async (status) => {
    const result = await sendEvent(
      "a",
      { note: "oi" },
      fetchWith(undefined, { status }) as unknown as typeof fetch,
    );

    expect(result).toEqual({ kind: "failed", reason: "failed" });
  });

  /** Without the token the request would be refused anyway, and silently. */
  it("does not write at all when the antiforgery token cannot be had", async () => {
    const fetchImpl = vi.fn(async () => new Response("no", { status: 500 }));

    const result = await sendEvent("a", { note: "oi" }, fetchImpl as unknown as typeof fetch);

    expect(result).toEqual({ kind: "failed", reason: "failed" });
    expect(fetchImpl).toHaveBeenCalledTimes(1);
  });

  it("reports a failure when the request itself fails", async () => {
    const fetchImpl = vi.fn(async (url: string) => {
      if (url === "/api/auth/antiforgery") {
        return new Response(JSON.stringify({ token: "a-real-token" }), { status: 200 });
      }

      throw new TypeError("offline");
    });

    const result = await sendEvent("a", { note: "oi" }, fetchImpl as unknown as typeof fetch);

    expect(result).toEqual({ kind: "failed", reason: "failed" });
  });
});

describe("fetchBoard", () => {
  it("asks for nothing without a cookie", async () => {
    const fetchImpl = vi.fn();

    expect(await fetchBoard({ fetchImpl: fetchImpl as unknown as typeof fetch })).toBeNull();
    expect(fetchImpl).not.toHaveBeenCalled();
  });

  it("sends the session and nothing else", async () => {
    const fetchImpl = vi.fn(
      async () =>
        new Response(
          JSON.stringify(board([{ stage: "Saved", count: 0, cards: [] }])),
          { status: 200 },
        ),
    );

    await fetchBoard({
      cookieHeader: "session=abc",
      fetchImpl: fetchImpl as unknown as typeof fetch,
      baseUrl: "http://api.test",
    });

    const [url, init] = fetchImpl.mock.calls[0] as unknown as [URL, RequestInit];

    expect(url.toString()).toBe("http://api.test/pipeline");
    expect(init.headers).toEqual({ cookie: "session=abc" });
  });

  /** Null is "could not read it", never "no processes". */
  it.each([401, 403, 500])("reports a failure for %i", async (status) => {
    const result = await fetchBoard({
      cookieHeader: "session=abc",
      fetchImpl: vi.fn(async () => new Response("", { status })) as unknown as typeof fetch,
    });

    expect(result).toBeNull();
  });

  it("reports a failure when the body is not a board", async () => {
    const result = await fetchBoard({
      cookieHeader: "session=abc",
      fetchImpl: vi.fn(async () => new Response("not json")) as unknown as typeof fetch,
    });

    expect(result).toBeNull();
  });
});
