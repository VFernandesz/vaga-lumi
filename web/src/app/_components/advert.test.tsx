import { renderToStaticMarkup } from "react-dom/server";
import { describe, expect, it } from "vitest";

import { Advert } from "@/app/_components/advert";

function render(markdown: string): string {
  return renderToStaticMarkup(<Advert markdown={markdown} />);
}

describe("Advert", () => {
  it("renders ordinary Markdown", () => {
    const html = render("# Vaga\n\nTexto **forte** e uma lista:\n\n- um\n- dois");

    expect(html).toContain("Vaga");
    expect(html).toContain("<strong");
    expect(html).toContain("<li>um</li>");
  });

  /**
   * The server sanitises the advert before sending it. This is the second
   * layer, and the one that matters if the first ever has a hole: the input
   * here is what a broken server would send.
   */
  it.each([
    "<script>alert(1)</script>",
    "<iframe src='https://evil.test'></iframe>",
    "<img src=x onerror=alert(1)>",
    "<div onclick='alert(1)'>texto</div>",
    "<object data='x'></object>",
  ])("drops raw HTML the server should never have sent: %s", (markdown) => {
    const html = render(markdown);

    expect(html).not.toContain("<script");
    expect(html).not.toContain("<iframe");
    expect(html).not.toContain("onerror");
    expect(html).not.toContain("onclick");
    expect(html).not.toContain("<object");
  });

  it("drops an image rather than showing a box the CSP will not fill", () => {
    const html = render("![logo](https://cdn.test/logo.png)");

    expect(html).not.toContain("<img");
    expect(html).not.toContain("cdn.test");
  });

  it.each(["javascript:alert(1)", "data:text/html,<script>alert(1)</script>"])(
    "refuses to link to %s",
    (href) => {
      const html = render(`[clique](${href})`);

      expect(html).toContain("clique");
      expect(html).not.toContain("javascript:");
      expect(html).not.toContain("data:text/html");
    },
  );

  it("links elsewhere without leaking where the reader came from", () => {
    const html = render("[anúncio](https://example.test/vaga)");

    expect(html).toContain('href="https://example.test/vaga"');
    expect(html).toContain('rel="nofollow noopener noreferrer"');
    expect(html).toContain('target="_blank"');
  });

  it("shows HTML inside a code block as text", () => {
    // Deliberate, and the same answer the server gives: an advert for a
    // front-end job may well contain a tag as an example.
    const html = render("```\n<script>alert(1)</script>\n```");

    expect(html).toContain("&lt;script&gt;");
    expect(html).not.toContain("<script>");
  });

  it("renders nothing dangerous for an empty advert", () => {
    expect(render("")).toBe('<div class="flex flex-col gap-3 text-sm leading-relaxed text-slate-700"></div>');
  });
});
