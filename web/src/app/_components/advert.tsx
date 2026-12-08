import Markdown from "react-markdown";
import rehypeSanitize, { defaultSchema } from "rehype-sanitize";

/**
 * The second half of the advert's defence.
 *
 * The server sanitises the Markdown (docs/adr/0013) and this renders it. Two
 * layers, not one by accident: the server's output is the thing stored nowhere
 * and rebuilt on every request, and this one is what decides that no string
 * from the API ever becomes HTML on this origin. `dangerouslySetInnerHTML` is
 * never reached for — `react-markdown` builds React elements, so a tag that
 * survived both sanitisers would still be text rather than markup.
 *
 * Images are dropped here, and only here. The server keeps `https` ones
 * because it cannot tell a company logo from a tracking pixel; the browser
 * would not load either, since the Content-Security-Policy in `src/proxy.ts`
 * allows `img-src 'self' blob: data:` and nothing else. Rendering them would
 * produce broken icons and a row of requests the CSP refuses. Dropping them
 * says the same thing without the noise.
 */
const SCHEMA = {
  ...defaultSchema,
  tagNames: (defaultSchema.tagNames ?? []).filter((tag) => tag !== "img"),
};

/**
 * Prose written by somebody else, styled conservatively.
 *
 * No `prose` plugin: the classes are listed per element so that what an advert
 * can do to this page's layout is a short, readable list.
 */
export function Advert({ markdown }: { markdown: string }) {
  return (
    <div className="flex flex-col gap-3 text-sm leading-relaxed text-slate-700">
      <Markdown
        rehypePlugins={[[rehypeSanitize, SCHEMA]]}
        components={{
          h1: ({ children }) => (
            <h3 className="mt-2 text-base font-semibold text-slate-900">{children}</h3>
          ),
          h2: ({ children }) => (
            <h3 className="mt-2 text-base font-semibold text-slate-900">{children}</h3>
          ),
          h3: ({ children }) => (
            <h4 className="mt-2 text-sm font-semibold text-slate-900">{children}</h4>
          ),
          h4: ({ children }) => (
            <h4 className="mt-2 text-sm font-semibold text-slate-900">{children}</h4>
          ),
          p: ({ children }) => <p className="whitespace-pre-line">{children}</p>,
          ul: ({ children }) => <ul className="ml-5 list-disc space-y-1">{children}</ul>,
          ol: ({ children }) => <ol className="ml-5 list-decimal space-y-1">{children}</ol>,
          strong: ({ children }) => <strong className="font-semibold">{children}</strong>,
          code: ({ children }) => (
            <code className="rounded bg-slate-100 px-1 py-0.5 text-xs">{children}</code>
          ),
          pre: ({ children }) => (
            <pre className="overflow-x-auto rounded-md bg-slate-100 p-3 text-xs">{children}</pre>
          ),
          blockquote: ({ children }) => (
            <blockquote className="border-l-2 border-slate-300 pl-3 text-slate-600">
              {children}
            </blockquote>
          ),
          // Somebody else's link: no referrer, no opener, and no vote of
          // confidence from this site to wherever it points.
          a: ({ href, children }) => (
            <a
              href={href}
              target="_blank"
              rel="nofollow noopener noreferrer"
              className="underline decoration-slate-400 underline-offset-2 hover:decoration-slate-900"
            >
              {children}
            </a>
          ),
        }}
      >
        {markdown}
      </Markdown>
    </div>
  );
}
