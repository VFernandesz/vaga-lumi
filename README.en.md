# Vaga.Lumi

**English** · [Português](README.md)

[![CI](https://github.com/VFernandesz/vaga-lumi/actions/workflows/ci.yml/badge.svg)](https://github.com/VFernandesz/vaga-lumi/actions/workflows/ci.yml)
[![CodeQL](https://github.com/VFernandesz/vaga-lumi/actions/workflows/codeql.yml/badge.svg)](https://github.com/VFernandesz/vaga-lumi/actions/workflows/codeql.yml)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)

A self-hosted copilot for a developer's job search.

## The problem

Looking for a job is a manual loop: open the job board, read the same listings again, guess which
ones are worth the effort, rewrite the resume, lose track of what you applied to and when. The
reading is repetitive and the prioritising is guesswork, so the time goes to searching instead of
to applying well.

Vaga.Lumi keeps the catalog in sync, ranks it against your actual skills with a score you can
argue with, and follows each application through to the end.

## What it does

- **Keeps the catalog current.** Syncs remote developer jobs from the
  [Rebase Jobs](https://rebasedev.com.br/jobs/) API twice a day. A job that closes stays in the
  database, so your history survives.
- **Scores every job, hides none.** A 0–100 match against your profile, used only to sort and
  filter. Each score shows its reasoning: *has C#, PostgreSQL · missing Go, Kafka*.
- **Tracks applications.** A board with Rebase's five stages and the history of each process —
  what moved, when, and whatever you wrote down.
- **Tailors the resume per job.** Your base resume reorganised to lead with what the posting asks
  for, exported to PDF. It never invents experience.

**Lumi** is the set of AI-powered actions. They are optional: set `Llm__Provider=None` and the app
falls back to rule-based selection. Bring your own key, or run a local model through Ollama — the
repository ships no key and never uses the author's.

## Status

**Early development — the app does not do anything useful yet.** The foundation is in place and
the features listed above are not. [`docs/PLAN.md`](docs/PLAN.md) tracks the six phases.

| Phase 0 — secure foundation | |
| --- | --- |
| Public repository with secret scanning and a pre-commit hook | done |
| Layered .NET 10 solution, dependency rule enforced by tests | done |
| CI: build, tests, CodeQL, Dependabot, actions pinned by SHA | done |
| Docker Compose: api, worker, PostgreSQL, web | done |
| Next.js app, strict TypeScript, CSP with a nonce | done |

| Phase 1 — authentication and credentials | |
| --- | --- |
| GitHub OAuth login, BFF cookie, antiforgery, e-mail allow-list | done |
| `UserId` query filter and a BOLA test on every personal entity | done |
| Screen and endpoint for the Rebase token, validated before storing, encrypted | done |
| Serilog with masking of sensitive data | done |

| Phase 2 — syncing | |
| --- | --- |
| Typed Rebase client with Polly, a rate limiter and a response ceiling | done |
| Syncing twice a day, one round at a time across every instance | done |
| Integration tests against a stub server: 401, 429, 5xx | done |
| Server-side sanitisation of the advert Markdown | done |

| Phase 3 — matching and the job list | |
| --- | --- |
| Profile with weighted skills and normalised synonyms | done |
| The match score, versioned and tested | done |
| Job list ordered by score, with filters in the URL | done |
| Job page with the sanitised advert and the score's reason | done |
| Following and hiding a job, recorded per user | done |
| An outbox that carries the hiding to Rebase, with retry and backoff | done |

| Phase 4 — pipeline and resume | |
| --- | --- |
| A board by stage, with stage history and notes | done |
| Carrying the stage to Rebase, through the same outbox | done |
| A structured, versioned base resume | done |
| A tailored resume per job, by rules, as a PDF | done |
| Rate limit on generation: a per-user burst limit and a daily limit | done |
| A model-tailored resume, schema-validated, with a cost ceiling | done |

Phases 0, 1 and 2 are complete: you can sign in, store the token, and the job catalogue keeps
itself current twice a day, scoped per user. Phase 3 is under way — the profile with weighted
skills exists, different spellings of one skill count as one (`.NET Core` and `dotnet` are the same
thing), and every job now carries a 0–100 score against your profile, recomputed whenever the
catalogue or the profile changes. The job list now shows it on screen, ordered by score and with
the filters in the URL, so a search can be bookmarked or shared, and each job's own page opens the
advert with the score's arithmetic beside it: skill coverage, the seniority adjustment, the contract
adjustment. You can follow a job and hide the ones you are done with: hiding takes a job out of the
list, not out of the catalogue — its URL keeps working, and that page is where it comes back — and
the decision is yours, invisible to every other account on the instance. Hiding now reaches the
Rebase panel too: a queue in the database carries it in the background, within about half a
minute, with retry and a growing backoff — and when it cannot, the screen says so instead of
pretending it worked. Saved jobs become processes on a board of five stages — Salva, Aplicada, Em processo, Com oferta,
Encerrada — the same five Rebase has, so that nothing is lost in translation. Every move and every
note goes into the job's history, dated when it happened (you can write down Tuesday's call
today). Live columns lead with whatever has been waiting longest, which is usually what needs a
nudge; the closed one leads with the most recent.

The stage and the hiding both reach the Rebase panel: one queue in the database carries them in
the background, within half a minute, with retry and a growing backoff — and when it cannot, the
screen says so instead of pretending it worked. The queue reconciles rather than replays, so a job
that passed through three columns while the worker slept becomes one call carrying the last of
them. Closing a process hides the job on Rebase, which is their rule and not our choice — so if
you did not hide it here, the same pass unhides it again: hiding is your decision to make. The
history is still local only: a note is an event rather than a state, and delivering events needs a
queue of a different shape. Taking a job off the board does **not** delete its history here,
whatever happens there. That is what is still missing there.

The base resume exists now, structured and versioned: header, summary, experience, education and
skills. Each experience's lines are tagged with the skills they are evidence of, and that is what
will let the tailored resume pick which lines to keep — with no LLM at all, if you want. Every edit
becomes a new version and a version never changes: saving without editing anything creates no
version, yesterday's version is still there to read, and later on it is what will say where each
PDF came from. Dates are a month and a year, with no day, because that is how resumes are written —
a blank end means you are still there.

And the tailored resume per job now comes out of it, as a PDF. On the job's page a button asks for
one; the worker draws it in the background and the screen follows along until the file is ready to
download. For now this is the rules mode, with no LLM: lines that are evidence of the job's skills
move up, lines about other skills only are left out, and nothing is rewritten — no job disappears
and no sentence is invented. Every generation is kept with the resume version it came from, so
"what did I send them in March" stays answerable. The PDF is served only to whoever asked for it,
and a daily limit says when you can ask again. An emoji in the resume does not make it into the PDF
yet: the font has no glyph for it, and the generation fails saying so rather than printing an
empty box.

With a model configured, the page gets a second button, **Gerar com IA**. The rules choose the
lines the same way; the model only rewords their text in the job's vocabulary, and the code checks
each one before the PDF. A line that brings a number (in digits or in words) or a technology the
original did not have goes back to the text you wrote, and the screen says how many were reworded. The model receives
only those lines, the job's skills and the advert as delimited text — never your name, contact
details, companies, dates or education. The PDF never says more than the base resume.

With no API at all, there is a third button, **Gerar com meu assistente** ("generate with my
assistant"), always shown. The screen shows the ready-made text with a copy button; you paste it
into the assistant you already use — Claude, ChatGPT or another, on an ordinary chat subscription
— and paste the answer back. The server checks the answer exactly as it checks a model's, and the
PDF comes out the same. No key is needed and it costs the server nothing. If the job or the resume
changes between copying and pasting, the screen asks you to copy again rather than print lines that
are no longer the ones that were sent. An answer pasted from the wrong chat, about other lines, is
refused at once, without spending the day's limit.

## How it is built

```mermaid
flowchart TD
    Entry["Api · Worker<br/>HTTP and scheduled jobs"]
    Infra["Infrastructure<br/>EF Core · Rebase client · LLM · storage"]
    App["Application<br/>use cases and ports"]
    Domain["Domain<br/>entities and rules · zero dependencies"]

    Entry --> Infra
    Entry --> App
    Infra --> App
    App --> Domain

    classDef layer fill:#eef2ff,stroke:#4338ca,stroke-width:1px,color:#1e1b4b
    classDef core fill:#ecfdf5,stroke:#047857,stroke-width:2px,color:#064e3b
    class Entry,Infra,App layer
    class Domain core
```

Dependencies point inward and never outward, so the scoring and pipeline rules are testable
without a database, an HTTP server or the Rebase API. The rule is not a convention anyone has to
remember: architecture tests assert every arrow, and CI fails on a violation naming the offending
type.

.NET 10 · ASP.NET Core · EF Core · PostgreSQL · Next.js · TypeScript · Docker Compose · Markdig · QuestPDF

[`docs/ARCHITECTURE.md`](docs/ARCHITECTURE.md) has the full picture: the runtime topology, where
secrets live, and what each project holds today versus what it will hold.
[`docs/GLOSSARY.md`](docs/GLOSSARY.md) defines every acronym and term these documents use.
*(in Portuguese)*

## Running locally

Requires Docker. To work outside the containers you also need the .NET 10 SDK and Node 22.13+.

```bash
cp .env.example .env     # the stack starts on placeholders; signing in needs a GitHub app
docker compose up -d
```

Then open <http://127.0.0.1:3000>. The page reports whether it can reach the API, and the browser
reaches a single origin: whatever goes to `/api/*` is relayed to the API by the server, and the
API's address never reaches the browser. Once signed in, *Configurações* is where the Rebase token
is pasted.

**To be able to sign in**, create a GitHub OAuth app (*Settings → Developer settings → OAuth Apps*)
with `http://localhost:3000/api/auth/callback` as the callback URL, and fill these in `.env`:

| Variable | What it is |
| --- | --- |
| `GITHUB_CLIENT_ID` | The app's client id |
| `GITHUB_CLIENT_SECRET` | The app's client secret. Never goes in the repository |
| `ALLOWED_EMAIL` | The only e-mail allowed to sign in. Must be **verified** on the GitHub account |

Without all three the API refuses to start, on purpose: there is no default for a credential.

**To generate with AI** (optional), pick a provider in `.env`. Without one the button does not
even show, and the rules mode keeps working.

| Variable | What it is |
| --- | --- |
| `LLM_PROVIDER` | `None` (default), `Ollama`, `OpenAI`, `Anthropic` or `Gemini` |
| `LLM_MODEL` | The model, for example `llama3.1:8b`, `gpt-4o-mini`, `claude-opus-5-5` or `gemini-2.5-flash`. There is no default |
| `LLM_API_KEY` | The provider's key, for OpenAI, Anthropic and Gemini. Never goes into the repository or to the browser |
| `LLM_ENDPOINT` | The address of Ollama, or of a service compatible with the OpenAI API |
| `LLM_TIMEOUT` | How long one call may take, as `hh:mm:ss` (default `00:01:30`, at most 10 minutes) |
| `LLM_DAILY_TOKEN_LIMIT` | Token ceiling per person over 24 hours (default 200,000) |

The calls are billed to whoever owns the key, and the ceiling is there to protect that account:
from a bug that repeats calls, from other people on the instance and from a stolen session. Above
it, the request is refused before it is queued, with the time you can ask again. Ollama runs
locally, with no key and without the resume leaving the machine.

> **Gemini on the free tier:** under the [Gemini API terms](https://ai.google.dev/gemini/terms),
> what is sent without active billing may be used by Google to improve its products, and human
> reviewers may read prompts and answers. The prompt carries lines of your resume. Use the free
> tier with test data only; with a real resume, use a project with billing.

**A local model through Compose.** The `ollama` profile starts Ollama with the rest, free and with
no key. In `.env`:

```
LLM_PROVIDER=Ollama
LLM_MODEL=llama3.1:8b
LLM_ENDPOINT=http://ollama:11434
LLM_TIMEOUT=00:03:00
```

Then `docker compose --profile ollama up -d`. With an NVIDIA card, add the GPU file:
`docker compose -f compose.yaml -f compose.gpu.yaml --profile ollama up -d`.

The longer time limit is for loading the model. On an 8 GB RTX 3060, `llama3.1:8b` answers in 2 to
3 s once it is on the GPU, but loading it took 40 s, and almost 2 minutes the first time after the
computer started. Ollama unloads the model after 5 minutes unused, and with the 90 s default the
first generation of the day would fail. It works without a GPU too, only much slower: pick a smaller
model or a larger `LLM_TIMEOUT` (at most 10 minutes).

On the first start, a one-shot service downloads the model (about 5 GB for `llama3.1:8b`). On later
starts it sees the model is already there and needs no internet. Ollama runs as non-root, publishes
no port and sits on a network with no way out to the internet: what reads the resume has no way to
send it anywhere.

`docker compose down` stops it. Outside containers: `dotnet build`, `dotnet test`,
`dotnet run --project src/Vaga.Lumi.Api`, and `cd web && npm ci && npm run dev`.

## Security

The repository is public and the code is the thing people read, so security could not be a final
phase. These controls exist today, not on a roadmap:

**Secrets.** Nothing but `.env.example` with placeholders. Three independent layers guard it:
gitleaks as a pre-commit hook, gitleaks again in CI (the hook only runs in clones that enabled it),
and GitHub secret scanning with push protection.

**Containers.** Both .NET services run from chiseled images — no shell, no package manager — as a
non-root user, with a read-only root filesystem and every Linux capability dropped; the web app
runs under the same restrictions. PostgreSQL publishes no port and is reachable only from the
compose network; web and the API bind to `127.0.0.1`. CI starts the stack on every pull request
and fails if the database port ever appears on the host.

**In the browser.** A per-request CSP nonce with `strict-dynamic`, so an injected `<script>` does
not execute even if it reaches the HTML. CI asserts the header and the nonce are really sent. No
page uses `dangerouslySetInnerHTML`, and the API's address never reaches the browser bundle.

**Supply chain.** Lockfiles are committed on both sides — `packages.lock.json` for .NET,
`package-lock.json` for the web app — and CI installs in locked mode for both. NuGet restore is
pinned to a single feed with source mapping. A known vulnerability in a direct *or* transitive
package fails the build. GitHub Actions are pinned by commit SHA, because a tag can be moved and a
SHA cannot.

**Sessions.** Login is GitHub, with no password of our own — there is no password here to leak.
Only a **verified** address that is on the allow-list gets in: anyone can add an address to a
GitHub account, but only the person who receives the mail can verify it. The session is an
`HttpOnly` cookie carrying nothing but a key; the ticket lives on the server, so signing out ends
the session even for someone who copied the cookie — which the framework's default cookie does not
do. Every state-changing request needs an antiforgery token, checked by an explicit filter and not
only by the middleware.

**Personal data.** Every personal entity is filtered by `UserId` through an EF Core global query
filter, and writes have a guard of their own: nothing is written without an authenticated user, and
nobody changes or deletes another user's row. Tests against a real PostgreSQL prove both halves. The
case that would leak silently has a test to itself: a filter that captured the user's id instead of
reading it per query would pass the obvious test and then serve the first user's data to everyone
after them.

**The Rebase token.** Validated against a route that requires a token before it is stored, encrypted
with ASP.NET Data Protection, and never returned by the API — no code path reads it back out to a
caller. The screen is told whether a token is stored and when it last worked, and that is all it
gets: not the token, not a prefix of it. The keys live in a volume, not in the image and not in the
database. What that protects, stated without overselling it: a database dump or a leaked backup,
not a host already compromised.

**The resume PDF.** Drawn in C# with QuestPDF, with no browser behind it: nothing in a resume can
make the server fetch a URL or run a script, because nothing in it is interpreted — it is only text,
drawn. The file lives in a volume and leaves only through the API, after the owner is checked
against the row that names it; the path never comes from the request, and someone else's answers
404, the same as one that does not exist.

**An audit trail.** Storing, replacing and removing the token are recorded — with the address the
request came from, stored and never logged. The record is written in the same transaction as the
change, so there is no change without a trace and no trace of a change that was rolled back, and
the table is append-only by construction. It is personal like the others: scoped by `UserId`, with
tests proving nobody can read or write another person's trail.

**Language model.** The advert is a stranger's text and goes into the prompt as data, sanitised as
on the job page, between delimiters the advert itself cannot close. The model has no tools, and the answer only counts if it
matches a strict JSON schema. Even so the code does not trust it: each line is checked against the
original, and new numbers or technologies are discarded. No automatic retry, bounded output per
call and a daily ceiling per person; neither the prompt, the advert, the answer nor the key is
logged. In the own-assistant mode only the answer's envelope is forgiven (the ```json block or a
sentence around it): the JSON goes through the same strict reading and the same check, and the
pasted answer is kept only until the generation ends.

**Logs.** Serilog in both processes, with masking in an `ITextFormatter` that wraps another one:
a formatter is the single point every event crosses before leaving the process, so it covers the
message, the properties **and** the exception text — which is the text nobody wrote deliberately
and nobody reviewed. Two families of rule: patterns for what has a shape (e-mail, `Bearer`, a
Rebase token, a session cookie) and literals read from configuration at start-up for what has none
(a client secret is hex and looks like any other hex). The request log is an inclusion list —
method, path, status, duration — with nowhere to put a header or a query string. Stated without
overselling it: masking is the second line. The first is not logging the value.

**Main is protected.** Pull request required, six checks green, linear history, no force pushes.

Reporting channel in [`SECURITY.md`](SECURITY.md).

## License

[MIT](LICENSE)
