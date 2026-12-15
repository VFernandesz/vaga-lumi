# 0025 — The tailored résumé, by rules, drawn in the background

Status: accepted · 2026-12-15

## Context

The last item of phase 4 is a PDF per job: the base résumé (`docs/adr/0024`) reorganised to put
first what the job asks for, without inventing anything. The plan splits it in two. A rules mode
works with no model at all (`Llm__Provider=None`), and a model mode rewrites lines under a JSON
schema and a cost cap. This record covers the first half and the machinery both halves share. The
model mode is the next change, and it plugs into the same pipeline as a second
`TailoringMethod`.

The forces:

- Drawing a PDF takes a fraction of a second today, but the model mode will take seconds and can
  fail on a provider's schedule. A request that waits on either holds a connection open for nothing.
- A PDF somebody sent is evidence. "What did I send them in March" must stay answerable after the
  base résumé, the job's skills and this code have all changed.
- The résumé is personal data, and the PDF is a file. A file needs an owner check the database cannot
  give it on its own.

## Decision

### Rules select and order; they never write

`ResumeTailor.ByRules` takes a base document and the job's skill keys and returns a document made only
of lines the person wrote:

- Within each job, lines tagged with a skill the job asks for come first, then untagged lines. Lines
  tagged *only* with skills the job does not ask for are dropped.
- No job is ever removed, and their order is kept. A gap in the employment history is a question at
  interview, and dropping a job is a claim about it.
- Every skill in the skills section is kept, with the matching ones first.
- A job with no skills gets the résumé back unchanged. That is the honest result of "nothing to
  match against".

This is why bullets carry skill tags (`docs/adr/0024`): without them there is nothing to select on.

### One row per generation, with a one-step life

`TailoredResume` is created `Pending` when somebody asks, and ends `Ready` or `Failed`, once. Asking
again creates a new row. A failure is a fact about that attempt, not a state to retry on the same row.

`BaseVersion` is fixed **at request time**, the version current when the button was pressed. That is
the résumé the person was looking at. Versions never change, so the worker loads exactly that one.

A ready row stores the tailored document itself (same `jsonb` mapping as the base, one shared
`ResumeDocumentMapping`) and the matched skills. Recomputing it later would use the job's skills and
the rules as they are then, and could produce a document the PDF does not show.

Two foreign keys use `Restrict`: one to the job, and `(UserId, BaseVersion)` to
`ResumeVersions(UserId, Version)`. The second is the protection ADR 0024 asked for: no pruning of old
versions can remove one a PDF names. It made `(UserId, Version)` an alternate key in place of the
unique index it already was, so there is still exactly one index there. The race test now uses two
contexts, as two requests would; within one context EF Core refuses the duplicate itself, which would
prove nothing about the database.

### The worker draws; the API queues

`POST /jobs/{slug}/tailored-resumes` creates the row and answers **202** with its `Location`. Asked
again while one is pending, it answers **200** with that same row, because a double click is not two
PDFs. The worker polls every 5 seconds (`Tailoring:PollInterval`) the same way the interest outbox
does. Its parts:

- a lock (`SyncLockName.Tailoring`);
- a cross-user read that returns only user ids (`IgnoreQueryFilters`, nothing personal);
- then one scope per person, declared as that person, so the query filter is on for every row the
  dispatcher touches.

The dispatcher fails a row with a reason, and the reasons are deliberately few:

- `BaseResumeMissing` is unreachable while the FK holds. It exists so that a row which somehow lost
  its version ends instead of being retried for ever.
- `RenderFailed` covers anything the drawing library throws for one document, in practice a glyph the
  font does not have.
- `StorageFailed` covers `IOException` and `UnauthorizedAccessException` writing the file.

Anything else (the database, a bug) propagates. The row stays pending and the next poll tries again.

There is no "the job is gone": the FK makes it unreachable, and the catalogue never deletes jobs.

### QuestPDF, in process, with its embedded font

QuestPDF (Community licence, which covers an open-source project with no revenue) lays out the PDF in
C#. There is no headless browser, so nothing in a résumé can make the renderer fetch a URL or run a
script. Nothing is interpreted either: no Markdown, links or images, only text.

It was verified before it was chosen, in the image it ships in. It rendered in
`runtime:10.0-noble-chiseled` as a non-root user with a read-only root filesystem and every capability
dropped. Its native libraries need only libc, libstdc++, libm, libgcc_s and zlib, all present in the
chiseled image, and no fontconfig, because QuestPDF embeds Lato (Latin, Greek, Cyrillic).

QuestPDF throws on a character the font has no glyph for, and that stays on. An emoji or a script
outside those three makes the generation fail with `RenderFailed` and a message on screen. The
alternative is a PDF with an empty box in it, which is a wrong document that looks like a right one.
Adding a fallback font (Noto) is a later improvement. The renderer logs only the exception type,
because the message would quote the résumé.

The layout is one plain page in Portuguese ("Experiência", "Formação", periods as `03/2024 — atual`),
because the jobs are Brazilian adverts.

### The PDFs live in a volume, behind `IFileStorage`

The PDFs live in `LocalFileStorage`, under `FileStorage:Root`, on a `files` volume that both hosts
mount: the worker writes and the API serves. The host refuses to start without the setting, for the
reason it refuses without the key ring: a PDF written somewhere that dies with the container leaves a
ready row pointing at nothing.

The key is derived from the row id alone (`tailored/{id:N}.pdf`) and never comes from a request.
`LocalFileStorage` still refuses any key outside that exact shape, anchored with `\A…\z`, because
`$` in .NET also matches before a final newline. It then checks that the resolved path is inside the
root. Writes go to a temporary file and are moved into place, so a reader never sees half a PDF.

The directory is created in **both** images, owned by the non-root user. Docker seeds a new named
volume from the image of whichever container mounts it first, and either host may start first.

Downloading goes through `GET /tailored-resumes/{id}/pdf`. The row is read under the query filter, so
somebody else's id is a 404 indistinguishable from one that never existed, and the row names the file.
The response is `application/pdf` as an attachment, with `Cache-Control: private, no-store` and
`nosniff`.

### Two limits

The two limits do different jobs:

- **Daily**, counted in the database: 20 requests in a rolling 24 hours per person
  (`Tailoring:DailyLimit`). Failed requests count too, or a document that always fails could be
  retried for ever. The 429 carries `Retry-After`: the moment the oldest request in the window ages
  out. A database count survives restarts and is shared by every API instance.
- **Burst**, in the ASP.NET Core rate limiter: 5 a minute per signed-in user on the `POST`. It stops a
  stuck button before the database is asked.

Writing the burst test is what revealed that `app.UseRateLimiter()` had never been called. The login
limit had been declared since phase 1 and never enforced. That fix shipped first, on its own, with its
own test.

The cost cap the plan pairs with the rate limit belongs to the model mode, because rules cost nothing.

## Consequences

- A job page can produce a PDF with no model and no API key, which is also what the demo will run.
- The next change adds `TailoringMethod.Llm` beside `Rules`. It reuses the row, the queue, the
  renderer, the storage and both limits, and adds a cost cap and a schema check before the document
  reaches the renderer.
- Deleting an account (`DELETE /me`, not built yet) must delete the PDFs, not only the rows. The
  storage port will need a delete, and the files will be listed through the rows before the rows go.
- An emoji in a résumé fails the generation until a fallback font is added. The screen says why.
- `Restrict` on the base version means any future pruning of versions has to decide about the PDFs
  that name them first. That is the intent, not a side effect.
