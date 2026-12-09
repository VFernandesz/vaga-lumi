import { describe, expect, it, vi } from "vitest";

import { CSRF_HEADER } from "@/lib/antiforgery";
import {
  NO_INTEREST,
  interestCall,
  readInterest,
  sendInterest,
  sendStage,
  syncNote,
  toggleOf,
  type InterestAction,
  type JobInterest,
} from "@/lib/interest";

const TRACKED: JobInterest = {
  tracked: true,
  stage: "Saved" as const,
  stageSince: "2026-12-08T12:00:00+00:00",
  outcome: null,
  trackedAt: "2026-12-08T12:00:00+00:00",
  hidden: false,
  hiddenAt: null,
  // Following is never forwarded, so it is settled the moment it is recorded.
  sync: "Settled",
  syncFailure: null,
};

const HIDDEN: JobInterest = {
  tracked: false,
  stage: null,
  stageSince: null,
  outcome: null,
  trackedAt: null,
  hidden: true,
  hiddenAt: "2026-12-08T12:00:00+00:00",
  sync: "Pending",
  syncFailure: null,
};

/**
 * A fetch that answers the antiforgery route first and the decision second,
 * which is the order `sendInterest` calls them in.
 */
function fetchWith(body: unknown, init: ResponseInit = { status: 200 }) {
  return vi.fn(async (url: string) =>
    url === "/api/auth/antiforgery"
      ? new Response(JSON.stringify({ token: "a-real-token" }), { status: 200 })
      : new Response(body === undefined ? null : JSON.stringify(body), init),
  );
}

function send(action: InterestAction, body: unknown, init?: ResponseInit) {
  const fetchImpl = fetchWith(body, init);

  return {
    fetchImpl,
    result: sendInterest("backend-dev", action, fetchImpl as unknown as typeof fetch),
  };
}

describe("interestCall", () => {
  /**
   * The mapping that matters most here: a wrong method would turn "seguir" into
   * "deixar de seguir", and the button would look like it had worked.
   */
  it.each([
    ["track", "PUT", "/api/jobs/backend-dev/tracking"],
    ["untrack", "DELETE", "/api/jobs/backend-dev/tracking"],
    ["hide", "PUT", "/api/jobs/backend-dev/hidden"],
    ["unhide", "DELETE", "/api/jobs/backend-dev/hidden"],
  ] as const)("sends %s as %s %s", (action, method, path) => {
    expect(interestCall("backend-dev", action)).toEqual({ method, path });
  });

  /**
   * The slug comes from the API rather than from a reader, and it still reaches
   * a URL: a path that trusted it would be one `../` away from another route.
   */
  it("encodes the slug", () => {
    expect(interestCall("../auth/logout", "hide").path).toBe(
      "/api/jobs/..%2Fauth%2Flogout/hidden",
    );
  });
});

describe("toggleOf", () => {
  it.each([
    [NO_INTEREST, "tracked", "track"],
    [TRACKED, "tracked", "untrack"],
    [NO_INTEREST, "hidden", "hide"],
    [HIDDEN, "hidden", "unhide"],
  ] as const)("undoes what is already true", (interest, what, action) => {
    expect(toggleOf(interest, what)).toBe(action);
  });

  /** The two decisions are independent: following does not decide hiding. */
  it("reads each flag on its own", () => {
    expect(toggleOf(TRACKED, "hidden")).toBe("hide");
    expect(toggleOf(HIDDEN, "tracked")).toBe("track");
  });
});

describe("readInterest", () => {
  it("reads a decision", () => {
    expect(
      readInterest({
        tracked: true,
        stage: "Saved" as const,
        stageSince: "2026-12-08T12:00:00+00:00",
        outcome: null,
        trackedAt: "2026-12-08T12:00:00+00:00",
        hidden: false,
        hiddenAt: null,
        sync: "Settled",
        syncFailure: null,
      }),
    ).toEqual({
      tracked: true,
      stage: "Saved" as const,
      stageSince: "2026-12-08T12:00:00+00:00",
      outcome: null,
      trackedAt: "2026-12-08T12:00:00+00:00",
      hidden: false,
      hiddenAt: null,
      sync: "Settled",
      syncFailure: null,
    });
  });

  it.each([undefined, null])("reads %s as no decision at all", (value) => {
    expect(readInterest(value)).toEqual(NO_INTEREST);
  });

  /**
   * Present but malformed fails rather than becoming "no decision": a button
   * offering to follow a job the reader already follows is a wrong answer.
   */
  it.each([
    ["a string", "tracked"],
    ["a number", 1],
    ["a flag of the wrong type", { tracked: "yes", hidden: false }],
    ["a missing flag", { tracked: true }],

    // As strict as the flags. Defaulting a missing or unknown `sync` to
    // "Settled" would be the screen claiming a delivery nobody made.
    ["a missing sync", { tracked: true, hidden: false }],
    ["an unknown sync", { tracked: true, hidden: false, sync: "Queued" }],
    ["a sync of the wrong type", { tracked: true, hidden: false, sync: 2 }],
  ])("refuses %s", (_name, value) => {
    expect(readInterest(value)).toBe("unreadable");
  });

  /** The reason is free text from the API, so an absent one is just absent. */
  it("reads a failed delivery with its reason", () => {
    expect(
      readInterest({
        tracked: false,
        stage: null,
        stageSince: null,
        outcome: null,
        trackedAt: null,
        hidden: true,
        hiddenAt: null,
        sync: "Failed",
        syncFailure: "JobUnknown",
      }),
    ).toEqual({
      tracked: false,
      stage: null,
      stageSince: null,
      outcome: null,
      trackedAt: null,
      hidden: true,
      hiddenAt: null,
      sync: "Failed",
      syncFailure: "JobUnknown",
    });
  });

  /** A timestamp is shown, never computed with, so an empty one is just absent. */
  it("reads an empty timestamp as none", () => {
    expect(
      readInterest({
        tracked: true,
        stage: "Saved" as const,
        stageSince: "2026-12-08T12:00:00+00:00",
        outcome: null,
        trackedAt: "",
        hidden: false,
        hiddenAt: 7,
        sync: "Settled",
        syncFailure: "",
      }),
    ).toEqual({
      tracked: true,
      stage: "Saved" as const,
      stageSince: "2026-12-08T12:00:00+00:00",
      outcome: null,
      trackedAt: null,
      hidden: false,
      hiddenAt: null,
      sync: "Settled",
      syncFailure: null,
    });
  });
});

describe("sendInterest", () => {
  it("answers with the state the API recorded", async () => {
    const { result } = send("hide", HIDDEN);

    expect(await result).toEqual({ kind: "done", interest: HIDDEN });
  });

  it("sends the method, the path and the antiforgery header", async () => {
    const { fetchImpl, result } = send("untrack", NO_INTEREST);

    await result;

    const [url, init] = fetchImpl.mock.calls[1] as unknown as [string, RequestInit];

    expect(url).toBe("/api/jobs/backend-dev/tracking");
    expect(init.method).toBe("DELETE");
    expect((init.headers as Record<string, string>)[CSRF_HEADER]).toBe("a-real-token");
    expect(init.cache).toBe("no-store");
  });

  /** No body at all: the state is the method and the URL. */
  it("sends nothing to send wrongly", async () => {
    const { fetchImpl, result } = send("hide", HIDDEN);

    await result;

    const [, init] = fetchImpl.mock.calls[1] as unknown as [string, RequestInit];

    expect(init.body).toBeUndefined();
  });

  /**
   * Its own answer, because trying again cannot work: a sync round can drop a
   * job between the page being drawn and the button being pressed.
   */
  it("reports a job the catalogue no longer has", async () => {
    const { result } = send("hide", { error: "gone" }, { status: 404 });

    expect(await result).toEqual({ kind: "failed", reason: "missing" });
  });

  it.each([400, 401, 500, 503])("reports %i as a failure to retry", async (status) => {
    const { result } = send("hide", {}, { status });

    expect(await result).toEqual({ kind: "failed", reason: "failed" });
  });

  it("fails without sending anything when no antiforgery token is issued", async () => {
    const fetchImpl = vi.fn(async () => new Response("{}", { status: 500 }));

    expect(await sendInterest("backend-dev", "hide", fetchImpl as unknown as typeof fetch))
      .toEqual({ kind: "failed", reason: "failed" });

    // One call, to the token route. The decision was never sent.
    expect(fetchImpl).toHaveBeenCalledTimes(1);
  });

  it("fails when the network does", async () => {
    const fetchImpl = vi.fn(async (url: string) => {
      if (url === "/api/auth/antiforgery") {
        return new Response(JSON.stringify({ token: "a-real-token" }), { status: 200 });
      }

      throw new TypeError("offline");
    });

    expect(await sendInterest("backend-dev", "hide", fetchImpl as unknown as typeof fetch))
      .toEqual({ kind: "failed", reason: "failed" });
  });

  it("fails on a body that is not the state it asked for", async () => {
    const { result } = send("hide", { tracked: "yes" });

    expect(await result).toEqual({ kind: "failed", reason: "failed" });
  });

  it("fails on a body that is not JSON", async () => {
    const fetchImpl = vi.fn(async (url: string) =>
      url === "/api/auth/antiforgery"
        ? new Response(JSON.stringify({ token: "a-real-token" }), { status: 200 })
        : new Response("not json", { status: 200 }),
    );

    expect(await sendInterest("backend-dev", "hide", fetchImpl as unknown as typeof fetch))
      .toEqual({ kind: "failed", reason: "failed" });
  });
});

describe("readInterest, about the pipeline", () => {
  it("reads the stage and what it carries", () => {
    expect(readInterest({ ...TRACKED, stage: "Closed", outcome: "NoReply" })).toEqual({
      ...TRACKED,
      stage: "Closed",
      outcome: "NoReply",
    });
  });

  /**
   * As strict as the two booleans beside it. A stage this build does not know
   * would be drawn as "not in the pipeline", which is a wrong answer about
   * where somebody's process stands rather than a missing one.
   */
  it.each(["Interviewing", "saved", 3, {}])("refuses a stage it does not know: %j", (stage) => {
    expect(readInterest({ ...TRACKED, stage })).toBe("unreadable");
  });

  /** An absent stage is a job nobody has saved, which is the commonest row. */
  it("reads a missing stage as not in the pipeline", () => {
    const withoutStage: Record<string, unknown> = { ...TRACKED, tracked: false };
    delete withoutStage.stage;

    expect(readInterest(withoutStage)).toEqual({
      ...TRACKED,
      tracked: false,
      stage: null,
    });
  });
});

describe("sendStage", () => {
  it("sends the move and reads the decision back", async () => {
    const answered = { ...TRACKED, stage: "InProcess" as const };
    const fetchImpl = fetchWith(answered);

    const result = await sendStage(
      "backend dev",
      { stage: "InProcess", note: "técnica marcada" },
      fetchImpl as unknown as typeof fetch,
    );

    expect(result).toEqual({ kind: "done", value: answered });

    const [path, init] = fetchImpl.mock.calls[1] as unknown as [string, RequestInit];

    expect(path).toBe("/api/jobs/backend%20dev/stage");
    expect(init.method).toBe("PUT");
    expect((init.headers as Record<string, string>)[CSRF_HEADER]).toBe("a-real-token");
    expect(JSON.parse(init.body as string)).toEqual({
      stage: "InProcess",
      note: "técnica marcada",
    });
  });

  it("fails on an answer it cannot read", async () => {
    const result = await sendStage(
      "a",
      { stage: "Saved" },
      fetchWith({ tracked: true, stage: "Elsewhere" }) as unknown as typeof fetch,
    );

    expect(result).toEqual({ kind: "failed", reason: "failed" });
  });

  it("reports a 404 as a job that is gone", async () => {
    const result = await sendStage(
      "a",
      { stage: "Saved" },
      fetchWith(undefined, { status: 404 }) as unknown as typeof fetch,
    );

    expect(result).toEqual({ kind: "failed", reason: "missing" });
  });
});

describe("syncNote", () => {
  it("says nothing about a delivery that is simply on its way", () => {
    expect(syncNote({ ...TRACKED, sync: "Pending" })).toBeNull();
  });

  it("says nothing about a settled one", () => {
    expect(syncNote({ ...TRACKED, sync: "Settled" })).toBeNull();
  });

  // Not "oculta só aqui": the delivery that failed may have been the stage.
  it("says the decision did not reach Rebase when it was given up on", () => {
    const note = syncNote({ ...TRACKED, sync: "Failed", syncFailure: "JobUnknown" });

    expect(note).toBe("Registrado só aqui: não foi possível avisar a Rebase.");
  });

  /**
   * The case the whole function exists for. A full list is reported as pending
   * and never becomes `Failed`, because waiting is the right response — so a
   * note keyed on `sync` alone would stay silent while nothing ever arrived.
   */
  it("names a full list while it is still pending", () => {
    const note = syncNote({ ...TRACKED, sync: "Pending", syncFailure: "ListFull" });

    expect(note).toBe("Sua lista na Rebase está cheia: tire uma vaga de lá para esta subir.");
  });

  // A reason left over from an attempt that is being retried is not worth a
  // badge: it resolves itself inside the poll interval.
  it("says nothing about a reason it is still retrying", () => {
    expect(syncNote({ ...TRACKED, sync: "Pending", syncFailure: "Unavailable" })).toBeNull();
  });
});
