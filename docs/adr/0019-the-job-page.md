# 19. The job page

Date: 2026-12-08

## Status

Accepted. Second part of phase 3's third item, after [adr/0018](0018-the-job-list.md). Following and
hiding a job is what remains of it.

## Context

The list shows a score and two short lists of skill names. The page behind it has to show the whole
reason for that number, and the advert — which is the largest piece of untrusted text in the system
and, until now, had no reader.

[adr/0013](0013-sanitising-the-advert-markdown.md) decided how an advert is made safe and said in as
many words that the sanitiser had no caller yet: "the advert reaches a reader through
`GET /jobs/{slug}`, which arrives with the job screens in phase 3". This is that route, and the
screen that renders what it returns.

## Decision

### A second read port, not a second method on the list's

`IJobDetailStore.FindAsync(slug)` sits beside `IJobListStore.ListAsync`. The two read the same two
tables for the same reader and share nothing else: one is a page of trimmed projections with
filters, an order and a count; the other is a single row carrying up to 200 kB of Markdown.

Keeping them apart is also what keeps the advert out of the list by construction. A single store
with both methods would make `JobListing` and `JobDetail` neighbours, and the first time somebody
needed a description in a card, the list would start carrying megabytes to draw twenty headings.

### Sanitising has exactly one home

The store hands back the provider's Markdown as it was stored. `JobReader` — an application service
whose entire body is one `with` expression — sanitises it, and the endpoint depends on the reader
rather than the store.

That split is deliberate even though it looks like indirection. Sanitising on the way out is what
[adr/0013](0013-sanitising-the-advert-markdown.md) decided, so *something* has to do it per request,
and the choice is between one place and every endpoint that ever serves an advert. The store is the
wrong place: a store that cleaned the text would make the raw value unreachable, which is the
property that lets a fix to the sanitiser reach adverts already in the table.

The field is documented as untrusted where it leaves the store, and the unit tests for `JobReader`
exist for one reason — to prove the sanitiser is *reached*. That is a different failure from the
sanitiser being wrong, and it is one every other assertion about a job page would survive.

### The screen sanitises again, and drops images

`react-markdown` with `rehype-sanitize`, as the plan has said since phase 0, and never
`dangerouslySetInnerHTML`. The renderer builds React elements, so a tag that survived both
sanitisers is still text rather than markup — the failure mode of the whole chain is an ugly advert,
not script on this origin with the session cookie.

Images are dropped here, and only here. The server keeps `https` ones because it cannot tell a
company logo from a tracking pixel; the browser would not load either, because the
Content-Security-Policy in `web/src/proxy.ts` allows `img-src 'self' blob: data:` and nothing more.
Rendering them would produce broken icons and a row of requests the browser refuses out loud. The
front-end is where [adr/0013](0013-sanitising-the-advert-markdown.md) said this call belonged, and
this is it.

No `remark-gfm`. The server parses plain CommonMark with none of Markdig's extensions, and a
renderer that understood more syntax than the sanitiser would be reading a different language from
the one that was checked.

### The two URLs the Markdown sanitiser never sees

`sourceUrl` and `applyUrl` are the provider's, and they are **fields**, not advert text. Nothing in
the Markdown pipeline touches them, and the page puts them straight into an `href`. A
`javascript:` URL there executes on click; a relative one resolves against this application's own
origin, which is the destination [adr/0013](0013-sanitising-the-advert-markdown.md) called out as
the one an advert has no business having.

So `safeUrl` in `web/src/lib/job.ts` is what stands between them and the DOM: an absolute `http` or
`https` address survives, everything else becomes no link at all. It is a pure function with its own
tests, because it is the only thing there.

This is worth stating plainly because the sanitiser's existence is exactly what makes it easy to
miss: a project that has thought carefully about untrusted Markdown can still hand an untrusted URL
to an anchor tag, in a different file, through a field nobody called content.

### One definition of what the job asks for

`JobScorer.RequirementsOf` was private. It is public now, because the page lists the job's skills
beside the score and the alternative was a second implementation of "the skills this job asks for" —
canonicalised, de-duplicated, strongest list first, named from the vocabulary.

Two implementations would eventually disagree, and the result would be a reader looking at a list of
requirements that is not the one the number was computed from. That is worse than a slightly wider
domain surface.

### The arithmetic is shown, including when it does not add up

The page lists the skills coverage, the seniority adjustment and the contract adjustment, and then
the total. When the parts sum to something outside 0–100 the page says the total was clamped,
instead of leaving a reader to find that `70 + 10 + 30` is being shown as `100`.

A score whose formula is hidden is a number people learn to distrust and then ignore, which would
make the whole feature pointless. Showing the parts is the cheapest way to make "explainable"
literally true.

### Three outcomes for one fetch

`fetchJob` answers `found`, `missing` or `unavailable`. A job that does not exist is a 404; a
catalogue that could not be read is "try again". Collapsing the two would tell a reader that their
saved link is dead when the API was merely down — the same mistake, in the other direction, as the
list rendering a failure as an empty catalogue.

## Consequences

- The job title in the list is a link, which it could not be while this route did not exist.
- `react-markdown` (MIT) and `rehype-sanitize` (MIT) are the two new front-end dependencies, both
  named in the plan since phase 0 and both from the unified collective. They bring a large
  transitive tree, which is the cost of a Markdown pipeline with a specification behind it; the
  alternative is rendering untrusted Markdown with something written here.
- The renderer is tested by rendering it to static markup with `react-dom/server`, which needs no
  DOM and no testing-library. The inputs are what a *broken server* would send, so the test says
  something the server's own tests cannot: that the second layer works on its own.
- An advert's formatting is normalised twice — once by the sanitiser's renderer, once by the
  browser's rendering of the elements. Exotic formatting will not survive. That is the same
  property that makes it safe.
- The page is not cached. A score is personal and the advert is reconstructed per request; if that
  ever shows up in a trace, the answer is the cache keyed by slug and sanitiser version that
  [adr/0013](0013-sanitising-the-advert-markdown.md) already describes.
