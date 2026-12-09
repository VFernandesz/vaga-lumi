"use client";

import { useState, useTransition } from "react";

import { CSRF_HEADER, fetchAntiforgeryToken } from "@/lib/antiforgery";
import { explainProblem } from "@/lib/problem";
import {
  BULLET_MAX_LENGTH,
  EMAIL_MAX_LENGTH,
  HEADLINE_MAX_LENGTH,
  LOCATION_MAX_LENGTH,
  MAX_BULLETS,
  MAX_EDUCATION,
  MAX_EXPERIENCE,
  NAME_MAX_LENGTH,
  PHONE_MAX_LENGTH,
  SUMMARY_MAX_LENGTH,
  type Resume,
  readResume,
} from "@/lib/resume";

const ENDPOINT = "/api/me/resume";
const FAILED = "Não foi possível salvar. Tente de novo.";

/**
 * A line being edited. The tags are one text box rather than a list of inputs:
 * typing `C#, PostgreSQL` is faster than clicking "add tag" twice, and the
 * server canonicalises whatever arrives.
 */
export type BulletDraft = { text: string; skills: string };

/** Months are text because `yyyy-MM` has no day; see `resume.ts`. */
export type ExperienceDraft = {
  company: string;
  role: string;
  start: string;
  end: string;
  bullets: BulletDraft[];
};

export type EducationDraft = {
  institution: string;
  course: string;
  start: string;
  end: string;
};

export type Draft = {
  fullName: string;
  headline: string;
  location: string;
  email: string;
  phone: string;
  summary: string;
  experience: ExperienceDraft[];
  education: EducationDraft[];
  skills: string;
};

type Props = { initial: Resume | null };

type Outcome = { kind: "saved"; message: string } | { kind: "error"; message: string };

/**
 * Edits the whole base résumé and saves it in one request.
 *
 * The form holds all of it because the API replaces it whole: a partial save
 * would have to guess whether a missing job was deleted or merely not sent, and
 * guessing wrong destroys what somebody spent an evening typing.
 *
 * What comes back from a save replaces the local state, which is why the
 * endpoint answers with the stored version instead of 204 — type `postgres` and
 * the skill becomes `PostgreSQL`, because that is what the server stored.
 */
export function ResumeForm({ initial }: Props) {
  const [draft, setDraft] = useState<Draft>(() => toDraft(initial));
  const [version, setVersion] = useState<number | null>(initial?.version ?? null);
  const [outcome, setOutcome] = useState<Outcome | null>(null);
  const [pending, startTransition] = useTransition();

  function edit(change: Partial<Draft>) {
    setDraft((current) => ({ ...current, ...change }));
  }

  function editJob(index: number, change: Partial<ExperienceDraft>) {
    edit({
      experience: draft.experience.map((job, position) =>
        position === index ? { ...job, ...change } : job,
      ),
    });
  }

  function editBullet(job: number, index: number, change: Partial<BulletDraft>) {
    editJob(job, {
      bullets: draft.experience[job].bullets.map((bullet, position) =>
        position === index ? { ...bullet, ...change } : bullet,
      ),
    });
  }

  function editCourse(index: number, change: Partial<EducationDraft>) {
    edit({
      education: draft.education.map((course, position) =>
        position === index ? { ...course, ...change } : course,
      ),
    });
  }

  function save(event: React.FormEvent<HTMLFormElement>) {
    event.preventDefault();

    startTransition(async () => {
      setOutcome(null);

      try {
        const csrf = await fetchAntiforgeryToken();

        if (!csrf) {
          setOutcome({ kind: "error", message: "A sessão expirou. Entre de novo." });
          return;
        }

        const response = await fetch(ENDPOINT, {
          method: "PUT",
          headers: { [CSRF_HEADER]: csrf, "Content-Type": "application/json" },
          body: JSON.stringify(toRequest(draft)),
        });

        if (!response.ok) {
          setOutcome({ kind: "error", message: await explainProblem(response, FAILED) });
          return;
        }

        const stored = readResume(await response.json());

        if (!stored) {
          setOutcome({ kind: "error", message: FAILED });
          return;
        }

        // The server's version wins, spelling included.
        setOutcome({ kind: "saved", message: describeSave(version, stored.version) });
        setDraft(toDraft(stored));
        setVersion(stored.version);
      } catch {
        setOutcome({ kind: "error", message: "Não foi possível falar com a API." });
      }
    });
  }

  return (
    <form onSubmit={save} className="mt-4 flex flex-col gap-8">
      <fieldset className="flex flex-col gap-3">
        <legend className="text-sm font-medium text-slate-700">Quem é</legend>

        <Field
          id="resume-full-name"
          label="Nome"
          value={draft.fullName}
          maxLength={NAME_MAX_LENGTH}
          onChange={(fullName) => edit({ fullName })}
          required
        />
        <Field
          id="resume-headline"
          label="Linha de apresentação"
          placeholder="Desenvolvedora backend, .NET e PostgreSQL"
          value={draft.headline}
          maxLength={HEADLINE_MAX_LENGTH}
          onChange={(headline) => edit({ headline })}
        />
        <Field
          id="resume-location"
          label="Onde mora"
          value={draft.location}
          maxLength={LOCATION_MAX_LENGTH}
          onChange={(location) => edit({ location })}
        />
        <Field
          id="resume-email"
          label="E-mail para contato"
          value={draft.email}
          maxLength={EMAIL_MAX_LENGTH}
          onChange={(email) => edit({ email })}
        />
        <Field
          id="resume-phone"
          label="Telefone"
          value={draft.phone}
          maxLength={PHONE_MAX_LENGTH}
          onChange={(phone) => edit({ phone })}
        />
      </fieldset>

      <fieldset className="flex flex-col gap-2">
        <label htmlFor="resume-summary" className="text-sm font-medium text-slate-700">
          Resumo
        </label>
        <textarea
          id="resume-summary"
          value={draft.summary}
          onChange={(event) => edit({ summary: event.target.value })}
          maxLength={SUMMARY_MAX_LENGTH}
          rows={4}
          className="w-full rounded-md border border-slate-300 px-3 py-2 text-sm"
        />
        <p className="text-xs text-slate-500">Duas ou três frases. Mais que isso deixa de ser resumo.</p>
      </fieldset>

      <fieldset className="flex flex-col gap-4">
        <legend className="text-sm font-medium text-slate-700">Experiência</legend>

        {draft.experience.length === 0 ? (
          <p className="text-sm text-slate-500">Nenhuma experiência ainda.</p>
        ) : null}

        {draft.experience.map((job, index) => (
          // The index is the identity: an entry has no id until it is saved, and
          // keying by a field would remount the input on every keystroke.
          <div key={index} className="flex flex-col gap-3 rounded-md border border-slate-200 p-4">
            <Field
              id={`job-company-${index}`}
              label="Empresa"
              value={job.company}
              maxLength={NAME_MAX_LENGTH}
              onChange={(company) => editJob(index, { company })}
            />
            <Field
              id={`job-role-${index}`}
              label="Cargo"
              value={job.role}
              maxLength={NAME_MAX_LENGTH}
              onChange={(role) => editJob(index, { role })}
            />
            <div className="flex flex-wrap gap-3">
              <Field
                id={`job-start-${index}`}
                label="Início (aaaa-mm)"
                placeholder="2024-03"
                value={job.start}
                maxLength={7}
                onChange={(start) => editJob(index, { start })}
                narrow
              />
              <Field
                id={`job-end-${index}`}
                label="Fim (aaaa-mm)"
                placeholder="em branco = atual"
                value={job.end}
                maxLength={7}
                onChange={(end) => editJob(index, { end })}
                narrow
              />
            </div>

            <span className="text-xs font-medium text-slate-600">Linhas</span>

            {job.bullets.map((bullet, line) => (
              <div key={line} className="flex flex-wrap items-end gap-2">
                <Field
                  id={`bullet-text-${index}-${line}`}
                  label="O que fez"
                  value={bullet.text}
                  maxLength={BULLET_MAX_LENGTH}
                  onChange={(text) => editBullet(index, line, { text })}
                />
                <Field
                  id={`bullet-skills-${index}-${line}`}
                  label="Skills da linha"
                  placeholder="C#, PostgreSQL"
                  value={bullet.skills}
                  onChange={(skills) => editBullet(index, line, { skills })}
                />
                <button
                  type="button"
                  onClick={() =>
                    editJob(index, {
                      bullets: job.bullets.filter((_, position) => position !== line),
                    })
                  }
                  className="rounded-md border border-slate-300 px-3 py-2 text-sm text-slate-700 hover:bg-slate-50"
                >
                  Remover linha
                </button>
              </div>
            ))}

            <div className="flex flex-wrap gap-2">
              <button
                type="button"
                disabled={job.bullets.length >= MAX_BULLETS}
                onClick={() =>
                  editJob(index, { bullets: [...job.bullets, { text: "", skills: "" }] })
                }
                className="rounded-md border border-slate-300 px-3 py-1.5 text-sm font-medium text-slate-700 hover:bg-slate-50 disabled:opacity-60"
              >
                Adicionar linha
              </button>
              <button
                type="button"
                onClick={() =>
                  edit({
                    experience: draft.experience.filter((_, position) => position !== index),
                  })
                }
                className="rounded-md border border-slate-300 px-3 py-1.5 text-sm font-medium text-slate-700 hover:bg-slate-50"
              >
                Remover experiência
              </button>
            </div>
          </div>
        ))}

        <button
          type="button"
          disabled={draft.experience.length >= MAX_EXPERIENCE}
          onClick={() => edit({ experience: [...draft.experience, emptyJob()] })}
          className="self-start rounded-md border border-slate-300 px-3 py-1.5 text-sm font-medium text-slate-700 hover:bg-slate-50 disabled:opacity-60"
        >
          Adicionar experiência
        </button>
      </fieldset>

      <fieldset className="flex flex-col gap-4">
        <legend className="text-sm font-medium text-slate-700">Formação</legend>

        {draft.education.length === 0 ? (
          <p className="text-sm text-slate-500">Nenhuma formação ainda.</p>
        ) : null}

        {draft.education.map((course, index) => (
          <div key={index} className="flex flex-col gap-3 rounded-md border border-slate-200 p-4">
            <Field
              id={`course-institution-${index}`}
              label="Instituição"
              value={course.institution}
              maxLength={LOCATION_MAX_LENGTH}
              onChange={(institution) => editCourse(index, { institution })}
            />
            <Field
              id={`course-name-${index}`}
              label="Curso"
              value={course.course}
              maxLength={LOCATION_MAX_LENGTH}
              onChange={(name) => editCourse(index, { course: name })}
            />
            <div className="flex flex-wrap items-end gap-3">
              <Field
                id={`course-start-${index}`}
                label="Início (aaaa-mm)"
                placeholder="2014-02"
                value={course.start}
                maxLength={7}
                onChange={(start) => editCourse(index, { start })}
                narrow
              />
              <Field
                id={`course-end-${index}`}
                label="Fim (aaaa-mm)"
                placeholder="em branco = em curso"
                value={course.end}
                maxLength={7}
                onChange={(end) => editCourse(index, { end })}
                narrow
              />
              <button
                type="button"
                onClick={() =>
                  edit({
                    education: draft.education.filter((_, position) => position !== index),
                  })
                }
                className="rounded-md border border-slate-300 px-3 py-2 text-sm text-slate-700 hover:bg-slate-50"
              >
                Remover
              </button>
            </div>
          </div>
        ))}

        <button
          type="button"
          disabled={draft.education.length >= MAX_EDUCATION}
          onClick={() => edit({ education: [...draft.education, emptyCourse()] })}
          className="self-start rounded-md border border-slate-300 px-3 py-1.5 text-sm font-medium text-slate-700 hover:bg-slate-50 disabled:opacity-60"
        >
          Adicionar formação
        </button>
      </fieldset>

      <fieldset className="flex flex-col gap-2">
        <label htmlFor="resume-skills" className="text-sm font-medium text-slate-700">
          Skills impressas
        </label>
        <textarea
          id="resume-skills"
          value={draft.skills}
          onChange={(event) => edit({ skills: event.target.value })}
          rows={3}
          placeholder="C#, PostgreSQL, Docker"
          className="w-full rounded-md border border-slate-300 px-3 py-2 text-sm"
        />
        <p className="text-xs text-slate-500">
          Separadas por vírgula. Duas grafias da mesma skill são recusadas:{" "}
          <span className="font-medium">postgres</span> e{" "}
          <span className="font-medium">PostgreSQL</span> são a mesma coisa.
        </p>
      </fieldset>

      <div className="flex flex-wrap items-center gap-3">
        <button
          type="submit"
          disabled={pending}
          className="rounded-md bg-slate-900 px-3 py-1.5 text-sm font-medium text-white hover:bg-slate-700 disabled:opacity-60"
        >
          {pending ? "Salvando…" : "Salvar currículo"}
        </button>
        {version === null ? null : (
          <span className="text-xs text-slate-500">Versão atual: {version}</span>
        )}
      </div>

      {outcome ? (
        <p
          role={outcome.kind === "error" ? "alert" : "status"}
          className={
            outcome.kind === "error" ? "text-sm text-rose-600" : "text-sm text-emerald-700"
          }
        >
          {outcome.message}
        </p>
      ) : null}
    </form>
  );
}

type FieldProps = {
  id: string;
  label: string;
  value: string;
  onChange: (value: string) => void;
  placeholder?: string;
  maxLength?: number;
  required?: boolean;
  narrow?: boolean;
};

function Field({
  id,
  label,
  value,
  onChange,
  placeholder,
  maxLength,
  required,
  narrow,
}: FieldProps) {
  return (
    <span className="flex flex-col gap-1">
      <label htmlFor={id} className="text-xs text-slate-500">
        {label}
      </label>
      <input
        id={id}
        value={value}
        onChange={(event) => onChange(event.target.value)}
        placeholder={placeholder}
        maxLength={maxLength}
        required={required}
        autoComplete="off"
        className={`${narrow ? "w-36" : "w-full"} rounded-md border border-slate-300 px-3 py-2 text-sm`}
      />
    </span>
  );
}

/** A stored résumé as the form edits it, or an empty draft when there is none. */
export function toDraft(resume: Resume | null): Draft {
  if (resume === null) {
    return {
      fullName: "",
      headline: "",
      location: "",
      email: "",
      phone: "",
      summary: "",
      experience: [],
      education: [],
      skills: "",
    };
  }

  return {
    fullName: resume.header.fullName,
    headline: resume.header.headline ?? "",
    location: resume.header.location ?? "",
    email: resume.header.email ?? "",
    phone: resume.header.phone ?? "",
    summary: resume.summary ?? "",
    experience: resume.experience.map((job) => ({
      company: job.company,
      role: job.role,
      start: job.start,
      end: job.end ?? "",
      bullets: job.bullets.map((bullet) => ({
        text: bullet.text,
        skills: bullet.skills.join(", "),
      })),
    })),
    education: resume.education.map((course) => ({
      institution: course.institution,
      course: course.course,
      start: course.start,
      end: course.end ?? "",
    })),
    // The display names rather than the keys: it is what the PDF prints, and
    // what somebody typed in the first place.
    skills: resume.skills.map((skill) => skill.displayName).join(", "),
  };
}

/**
 * Builds the body.
 *
 * An entry that is entirely blank is dropped — somebody clicked "add" and
 * changed their mind, and sending it would be a validation error for fields they
 * never filled in. An entry with *something* in it is sent as it stands, so the
 * API can answer 400 naming the field that is missing. Dropping those too would
 * silently discard half-typed work and call the save a success.
 */
export function toRequest(draft: Draft) {
  return {
    header: {
      fullName: draft.fullName.trim(),
      headline: optional(draft.headline),
      location: optional(draft.location),
      email: optional(draft.email),
      phone: optional(draft.phone),
    },
    summary: optional(draft.summary),
    experience: draft.experience.filter(hasSomething).map((job) => ({
      company: job.company.trim(),
      role: job.role.trim(),
      start: job.start.trim(),
      end: optional(job.end),
      bullets: job.bullets
        .filter((bullet) => bullet.text.trim() !== "" || bullet.skills.trim() !== "")
        .map((bullet) => ({
          text: bullet.text.trim(),
          skills: splitSkills(bullet.skills),
        })),
    })),
    education: draft.education
      .filter(
        (course) =>
          [course.institution, course.course, course.start, course.end].some(
            (field) => field.trim() !== "",
          ),
      )
      .map((course) => ({
        institution: course.institution.trim(),
        course: course.course.trim(),
        start: course.start.trim(),
        end: optional(course.end),
      })),
    skills: splitSkills(draft.skills),
  };
}

/** Comma or newline separated, blanks dropped. */
export function splitSkills(text: string): string[] {
  return text
    .split(/[,\n]/)
    .map((name) => name.trim())
    .filter((name) => name !== "");
}

/**
 * What to say after a save.
 *
 * The version in the response is how a no-op is recognised: the API answers 200
 * either way, and the same number back means the document matched the one
 * already stored. Saying "saved" there would be true and misleading — nobody
 * would understand why the history did not grow.
 */
export function describeSave(before: number | null, after: number): string {
  return before === after
    ? `Nada mudou, então nenhuma versão nova foi criada. Segue na versão ${after}.`
    : `Currículo salvo na versão ${after}.`;
}

function hasSomething(job: ExperienceDraft): boolean {
  return (
    [job.company, job.role, job.start, job.end].some((field) => field.trim() !== "") ||
    job.bullets.some(
      (bullet) => bullet.text.trim() !== "" || bullet.skills.trim() !== "",
    )
  );
}

function optional(value: string): string | null {
  const trimmed = value.trim();

  return trimmed === "" ? null : trimmed;
}

function emptyJob(): ExperienceDraft {
  return { company: "", role: "", start: "", end: "", bullets: [] };
}

function emptyCourse(): EducationDraft {
  return { institution: "", course: "", start: "", end: "" };
}
