import { describe, expect, it } from "vitest";

import { toRequest, toRows } from "@/app/_components/profile-form";
import { EMPTY_PROFILE } from "@/lib/profile";

describe("toRequest", () => {
  /**
   * An empty row is somebody who clicked "add" and changed their mind. Sending
   * it would be a validation error for a field they never filled in.
   */
  it("drops a row with no name", () => {
    const body = toRequest("", [], [
      { name: "C#", weight: 5, years: "8" },
      { name: "   ", weight: 3, years: "" },
    ]);

    expect(body.skills).toEqual([{ name: "C#", weight: 5, years: 8 }]);
  });

  /** Null is "not stated". Zero would claim no experience at all. */
  it("sends no years rather than zero when the box is empty", () => {
    const body = toRequest("", [], [{ name: "Go", weight: 2, years: "  " }]);

    expect(body.skills).toEqual([{ name: "Go", weight: 2, years: null }]);
  });

  it("keeps a stated zero", () => {
    const body = toRequest("", [], [{ name: "Go", weight: 2, years: "0" }]);

    expect(body.skills).toEqual([{ name: "Go", weight: 2, years: 0 }]);
  });

  it("sends no seniority when none is selected", () => {
    expect(toRequest("", [], []).targetSeniority).toBeNull();
    expect(toRequest("Mid", [], []).targetSeniority).toBe("Mid");
  });

  it("sends the contracts as they were ticked", () => {
    expect(toRequest("", ["Pj", "Clt"], []).preferredHiringModels).toEqual(["Pj", "Clt"]);
  });
});

describe("toRows", () => {
  it("starts empty for a profile nobody has filled in", () => {
    expect(toRows(EMPTY_PROFILE)).toEqual([]);
  });

  /** A stored null has to become an empty box, not the text "null". */
  it("shows a skill with no years as an empty box", () => {
    const rows = toRows({
      ...EMPTY_PROFILE,
      skills: [
        { key: "csharp", name: "C#", weight: 5, years: 8 },
        { key: "go", name: "Go", weight: 2, years: null },
      ],
    });

    expect(rows).toEqual([
      { name: "C#", weight: 5, years: "8" },
      { name: "Go", weight: 2, years: "" },
    ]);
  });
});
