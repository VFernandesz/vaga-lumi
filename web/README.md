# web

The Next.js front-end of Vaga.Lumi. It is a BFF client: it talks to `Vaga.Lumi.Api`
from the server and the browser talks only to it. See
[../docs/ARCHITECTURE.md](../docs/ARCHITECTURE.md) for the runtime topology.

## Commands

```bash
npm ci            # install from the lockfile
npm run dev       # development server on http://localhost:3000
npm run lint      # eslint
npm run typecheck # next typegen && tsc --noEmit
npm test          # vitest
npm run build     # production build, emits .next/standalone
```

Node 22.13 or newer, as `.nvmrc` and the `engines` field record. ESLint 10's
dependencies refuse to run on older 22.x releases.

Usually you want the whole stack instead: `docker compose up -d` from the repository
root, then <http://127.0.0.1:3000>.

## Layout

| Path | What it holds |
| --- | --- |
| `src/app/` | App Router pages and layouts |
| `src/lib/api.ts` | the only module that calls the API; server-side only |
| `src/proxy.ts` | per-request CSP nonce (`proxy.ts` is what Next 16 calls middleware) |
| `src/env.d.ts` | the server-side environment contract |
| `next.config.ts` | standalone output and the headers that do not vary per request |

## Configuration

| Variable | Default | Notes |
| --- | --- | --- |
| `API_BASE_URL` | `http://api:8080` | server-side only, never `NEXT_PUBLIC_*` |
| `PORT` | `3000` | read by the standalone server |

No variable here may be renamed to `NEXT_PUBLIC_*`: that prefix inlines the value into
the browser bundle.

## Conventions

- TypeScript strict; `npm run typecheck` runs `next typegen` first because the generated
  route types do not exist in a clean checkout.
- Tests live next to the code as `*.test.ts` and run in Vitest's `node` environment.
  There is no DOM environment yet because nothing tested needs one.
- shadcn/ui arrives in phase 3, with the first real screens.
