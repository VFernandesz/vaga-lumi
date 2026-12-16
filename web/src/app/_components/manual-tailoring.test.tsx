import { renderToStaticMarkup } from "react-dom/server";
import { describe, expect, it } from "vitest";

import { ManualTailoring } from "@/app/_components/manual-tailoring";

describe("ManualTailoring", () => {
  it("shows the prompt to copy, the guidance, the answer box and both buttons", () => {
    const html = renderToStaticMarkup(
      <ManualTailoring slug="backend-dev" initialPrompt={{ prompt: "Reescreva <isto>", fingerprint: "0123456789abcdef" }} onQueued={() => {}} />,
    );

    expect(html).toContain("Cole no seu assistente — Claude, ChatGPT ou outro — e cole a resposta abaixo.");
    expect(html).toMatch(/<textarea[^>]*readonly=""[^>]*>Reescreva &lt;isto&gt;<\/textarea>/i);
    expect(html).toContain("Copiar");
    expect(html).toContain("Gerar PDF");
    expect(html.match(/<textarea/g)).toHaveLength(2);
  });
});
