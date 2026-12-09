import { describe, expect, it } from "vitest";

import {
  type Draft,
  describeSave,
  splitSkills,
  toDraft,
  toRequest,
} from "@/app/_components/resume-form";
import type { Resume } from "@/lib/resume";

const STORED: Resume = {
  version: 3,
  isCurrent: true,
  createdAt: "2026-12-09T12:00:00+00:00",
  header: {
    fullName: "Ana Souza",
    headline: "Backend developer",
    location: "Rio de Janeiro",
    email: "ana@example.com",
    phone: null,
  },
  summary: "Backend em .NET",
  experience: [
    {
      company: "Acme",
      role: "Desenvolvedora",
      start: "2024-03",
      end: null,
      bullets: [{ text: "Migrei o monólito", skills: ["csharp", "postgresql"] }],
    },
  ],
  education: [
    { institution: "UFRJ", course: "Ciência da Computação", start: "2014-02", end: "2018-12" },
  ],
  skills: [
    { key: "csharp", displayName: "C#" },
    { key: "postgresql", displayName: "PostgreSQL" },
  ],
};

const EMPTY = toDraft(null);

function draft(change: Partial<Draft> = {}): Draft {
  return { ...EMPTY, fullName: "Ana Souza", ...change };
}

describe("toDraft", () => {
  it("starts empty when there is no résumé", () => {
    expect(EMPTY.fullName).toBe("");
    expect(EMPTY.experience).toEqual([]);
    expect(EMPTY.skills).toBe("");
  });

  /** A missing optional field is an empty box, not the text "null". */
  it("turns what is not stated into an empty box", () => {
    const edited = toDraft(STORED);

    expect(edited.phone).toBe("");
    expect(edited.experience[0].end).toBe("");
  });

  it("joins the tags and the skills into one box each", () => {
    const edited = toDraft(STORED);

    expect(edited.experience[0].bullets[0].skills).toBe("csharp, postgresql");
    expect(edited.skills).toBe("C#, PostgreSQL");
  });

  it("keeps the months as they are stored, so a save does not rewrite them", () => {
    expect(toDraft(STORED).education[0]).toEqual({
      institution: "UFRJ",
      course: "Ciência da Computação",
      start: "2014-02",
      end: "2018-12",
    });
  });
});

describe("toRequest", () => {
  it("sends the whole résumé", () => {
    expect(toRequest(toDraft(STORED))).toEqual({
      header: {
        fullName: "Ana Souza",
        headline: "Backend developer",
        location: "Rio de Janeiro",
        email: "ana@example.com",
        phone: null,
      },
      summary: "Backend em .NET",
      experience: [
        {
          company: "Acme",
          role: "Desenvolvedora",
          start: "2024-03",
          end: null,
          bullets: [{ text: "Migrei o monólito", skills: ["csharp", "postgresql"] }],
        },
      ],
      education: [
        {
          institution: "UFRJ",
          course: "Ciência da Computação",
          start: "2014-02",
          end: "2018-12",
        },
      ],
      skills: ["C#", "PostgreSQL"],
    });
  });

  it("turns an empty box into not-stated rather than an empty string", () => {
    const body = toRequest(draft());

    expect(body.header.headline).toBeNull();
    expect(body.summary).toBeNull();
  });

  /**
   * An entry nobody typed in is somebody who clicked "add" and changed their
   * mind. Sending it would be a 400 about fields they never filled in.
   */
  it("drops an entry that is entirely blank", () => {
    const body = toRequest(
      draft({
        experience: [{ company: "", role: "", start: "", end: "", bullets: [] }],
        education: [{ institution: "", course: "", start: "", end: "" }],
      }),
    );

    expect(body.experience).toEqual([]);
    expect(body.education).toEqual([]);
  });

  /**
   * A half-filled entry is sent as it stands, so the API answers 400 naming the
   * field. Dropping it would discard typed work and call the save a success.
   */
  it("sends a half-filled entry so the API can name what is missing", () => {
    const body = toRequest(
      draft({
        experience: [{ company: "Acme", role: "", start: "", end: "", bullets: [] }],
      }),
    );

    expect(body.experience).toEqual([
      { company: "Acme", role: "", start: "", end: null, bullets: [] },
    ]);
  });

  /** A job with nothing but a line in it still counts as typed in. */
  it("keeps a job whose only content is a bullet", () => {
    const body = toRequest(
      draft({
        experience: [
          {
            company: "",
            role: "",
            start: "",
            end: "",
            bullets: [{ text: "Liderei a migração", skills: "" }],
          },
        ],
      }),
    );

    expect(body.experience[0].bullets).toEqual([
      { text: "Liderei a migração", skills: [] },
    ]);
  });

  it("drops a line nobody typed in", () => {
    const body = toRequest(
      draft({
        experience: [
          {
            company: "Acme",
            role: "Dev",
            start: "2024-03",
            end: "",
            bullets: [
              { text: "Migrei o monólito", skills: "C#" },
              { text: "   ", skills: "  " },
            ],
          },
        ],
      }),
    );

    expect(body.experience[0].bullets).toEqual([
      { text: "Migrei o monólito", skills: ["C#"] },
    ]);
  });

  it("trims every field", () => {
    const body = toRequest(
      draft({
        fullName: "  Ana Souza  ",
        experience: [
          { company: " Acme ", role: " Dev ", start: " 2024-03 ", end: "", bullets: [] },
        ],
      }),
    );

    expect(body.header.fullName).toBe("Ana Souza");
    expect(body.experience[0]).toMatchObject({
      company: "Acme",
      role: "Dev",
      start: "2024-03",
    });
  });

  /**
   * Sent as typed rather than fixed up here. A month the server cannot read is a
   * 400 naming the field, which is a better answer than a date this form
   * invented.
   */
  it("sends a month it cannot read as it was typed", () => {
    const body = toRequest(
      draft({
        experience: [
          { company: "Acme", role: "Dev", start: "março", end: "", bullets: [] },
        ],
      }),
    );

    expect(body.experience[0].start).toBe("março");
  });
});

describe("splitSkills", () => {
  it("splits on commas and newlines", () => {
    expect(splitSkills("C#, PostgreSQL\nDocker")).toEqual(["C#", "PostgreSQL", "Docker"]);
  });

  it("drops the blanks a trailing comma leaves", () => {
    expect(splitSkills("C#, , PostgreSQL,")).toEqual(["C#", "PostgreSQL"]);
  });

  it("reads an empty box as no skills", () => {
    expect(splitSkills("   ")).toEqual([]);
  });
});

describe("describeSave", () => {
  it("names the new version", () => {
    expect(describeSave(2, 3)).toContain("versão 3");
    expect(describeSave(null, 1)).toContain("versão 1");
  });

  /**
   * The same number back means the document matched the one already stored.
   * Saying "saved" there would be true and misleading — nobody would understand
   * why the history did not grow.
   */
  it("says so when nothing changed", () => {
    expect(describeSave(3, 3)).toContain("Nada mudou");
  });
});
