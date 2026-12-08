# 13. Sanitising the advert Markdown

Date: 2026-12-08

## Status

Accepted. Closes phase 2's last item, and with it phase 2.

## Context

A job advert is Markdown written by a company and handed to this application by a third party. It is
the largest piece of untrusted text in the system — up to 200 000 characters of it per job — and the
only one meant to be rendered rather than compared, counted or stored and forgotten.

Markdown is not a safe subset of HTML. CommonMark allows raw HTML inline and in blocks, so
`<script>`, `<iframe>` and an `<img onerror>` are all valid Markdown. It also allows a link to point
anywhere, including `javascript:`, `data:`, and — less obviously — at a relative path, which resolves
against whatever origin renders it.

The threat table in `docs/PLAN.md` calls this out as stored XSS and asks for sanitisation on the
server *and* in the front-end. This ADR is the server half. The front-end half arrives with the job
screens in phase 3 and is already decided in the plan: `react-markdown` with `rehype-sanitize`,
never `dangerouslySetInnerHTML`.

## Decision

### Sanitise on the way out, not on the way in

The advert is stored exactly as the provider sent it, and sanitised when it is served. `Job`
documents this at the field, and it is worth the cost of doing the work repeatedly:

- A stored value is only as trustworthy as the sanitiser that was current the day it was written.
  Sanitising on the way in means a fix to the sanitiser cannot reach the hundreds of rows already
  here, and the only way to apply it is a migration that re-sanitises — which is impossible once the
  original text is gone.
- The sync round's job is to record what the provider said. A round that silently rewrote the
  adverts would have `Job.Differs` compare sanitiser output against provider input, so every round
  would see a difference and every advert would look like it had changed.

The cost is that sanitising happens per request rather than per sync. An advert is a few hundred
kilobytes at the ceiling and the work is a parse and a walk; if that ever shows up in a trace, the
answer is a cache keyed by slug and sanitiser version, not sanitising on the way in.

### Markdown in, Markdown out

Not HTML. The front-end renders Markdown to React elements, and handing it HTML would force
`dangerouslySetInnerHTML` — the one API the project forbids outright. So the sanitiser's output is
Markdown, and `GET /jobs/{slug}` will return it in the field the advert already lives in.

### Rebuild the output from the parse tree

The sanitiser parses the advert with Markdig, walks the tree removing what must not reach a reader,
and renders the surviving tree back out with Markdig's normalising renderer.

The important half of that sentence is the last one. The output is **reconstructed from nodes**, not
edited in the original text, so anything the parser did not recognise as a node cannot appear in the
result. A sanitiser that worked on the source text — a regular expression over `<script`, say — has
to be right about every way a construct can be spelled. This one only has to be right about the
node types, and the parser is the thing that decides what those are.

It is also why `&#106;avascript&#58;` needs no special handling: by the time the walk sees a link,
the parser has decoded the entities, so the URL is spelled the way it would behave.

### What is removed

- **Raw HTML**, block and inline. Removed, not escaped. Escaping would leave `<div>` visible as text
  in the middle of a sentence, which reads as a bug; and `rehype-sanitize` drops disallowed nodes
  rather than showing them, so dropping here keeps the two layers telling the same story.
- **Links and images this application would refuse to follow**: anything that is not an absolute
  `http`, `https` or `mailto` URL. A refused link keeps its text and loses its destination — the
  reader loses a link they could not have been allowed to follow, not the sentence it was written
  into. A refused image goes entirely, its alt text being no use on its own. An autolink is
  flattened to its own text, which is the URL, and is therefore inert.
- **Link reference definitions**, as a group. They render as nothing, so leaving them behind would
  only carry a refused URL into the output for a later reader to resolve by hand.

Relative URLs are refused for a reason worth stating plainly: a relative URL in an advert resolves
against *this* application's origin. `[click](/me/credentials/rebase)` is a third party pointing a
reader at our own endpoints, which is the one destination an advert has no business having.

### Markdig, and no extensions

Markdig ([BSD-2-Clause](https://github.com/xoofx/markdig)) rather than a parser written here. This is
the only component in the repository that is handed untrusted text by design, which is the argument
for a parser with a specification behind it and years of other people's edge cases in its tests.

The pipeline is plain CommonMark with none of Markdig's extensions enabled. An extension is a parser
for syntax the provider does not promise to send and the front-end does not promise to render, and
each one is more surface for an advert to be surprising in.

### An advert can never fail a round or a request

Markdig refuses input nested past its own limit and reports it as an `ArgumentException` rather than
overflowing the stack. That refusal is caught: the advert is logged as refused and reported as having
no description. Nothing a person writes gets near the limit, and an advert that does is third-party
text arriving twice a day on a schedule — it must not be able to end a sync round.

The same reasoning gives the return type. `Sanitize` answers `null` for an advert that was empty, was
entirely removed, or could not be parsed. The three are not the same thing, but they are shown the
same way, and a job with no readable description still has a title, skills and a link to apply.

## Consequences

- The sanitiser has no caller yet. The advert reaches a reader through `GET /jobs/{slug}`, which
  arrives with the job screens in phase 3. A test resolves it from the real container so that a
  registration that never worked cannot wait until then to be noticed.
- Normalising the output means formatting is not preserved exactly: `NormalizeRenderer` writes
  canonical CommonMark, so an advert may come back with different emphasis markers or blank lines
  than it went in with. This is accepted, and it is the same property that makes the output safe.
- The sanitiser is idempotent, which is pinned by a test. It matters because the output is parsed
  again by whatever renders it: a transformation that kept moving would mean the thing shown is not
  the thing that was checked.
- Images over `https` survive, including ones served from hosts nobody here chose. An advert's image
  is a legitimate part of it — a logo, a photo of the team — but it is also a request from the
  reader's browser to a third party, which is a tracking pixel if someone wants it to be. The place
  to control that is the front-end's `img-src`, not this sanitiser, which cannot tell them apart.
- HTML inside a fenced code block survives, deliberately. A front-end advert may show a `<script>`
  tag as an example, and a renderer shows the contents of a code block as text.

## Alternatives considered

**Sanitise during the sync, storing only safe Markdown.** Cheaper per request and a smaller
footprint for the API. Rejected above: it makes a sanitiser fix unable to reach stored rows, and it
makes every sync round think every advert changed.

**Render to HTML on the server with a HTML sanitiser (`HtmlSanitizer`).** A well-trodden path, and it
would let the server decide exactly which tags and attributes survive. Rejected because the output
would then have to be injected as HTML in the browser, and `dangerouslySetInnerHTML` is forbidden for
a good reason: it moves the consequence of any mistake in the sanitiser from "ugly advert" to
"arbitrary script on our origin, with the session cookie".

**Rely on the front-end alone.** `react-markdown` with `rehype-sanitize` would already make raw HTML
inert, and it is the layer closest to the renderer. Rejected as a single point of failure: it is one
dependency and one configuration away from `rehype-raw`, and it cannot refuse a URL before it reaches
a browser. Two layers also mean the API can be consumed by something other than this front-end
without inheriting its configuration.

**Strip Markdown entirely and serve plain text.** Unambiguously safe and much simpler. Rejected
because an advert is a structured document — requirements as a list, headings, a link to apply — and
flattening it would make the product worse at the one thing it exists to show.

**A regular expression over the source text.** Rejected on principle. It would have to be right about
every spelling of every construct, in a format with reference-style links, entity escapes and
indentation rules, and it would be the kind of code that looks fine in review and fails on input
nobody thought of.
