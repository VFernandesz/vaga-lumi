/**
 * Turns a refused response into something worth showing.
 *
 * Prefers what the API said over a message invented here. The API draws
 * distinctions on purpose — "this token is wrong" against "this account cannot
 * read the catalogue", "two entries are the same skill" against "that is not a
 * seniority" — and flattening them into one friendly sentence sends people round
 * loops that cannot end.
 *
 * Shared by both forms, so neither has to re-derive how `ProblemDetails` and a
 * validation problem differ.
 */
export async function explainProblem(response: Response, fallback: string): Promise<string> {
  try {
    const body: unknown = await response.json();

    if (typeof body === "object" && body !== null) {
      const detail = "detail" in body && typeof body.detail === "string" ? body.detail : null;
      const title = "title" in body && typeof body.title === "string" ? body.title : null;

      // A validation problem carries both a generic title and the field errors.
      // The errors are the useful half, so they are read first.
      if ("errors" in body && typeof body.errors === "object" && body.errors !== null) {
        const messages = Object.values(body.errors)
          .flat()
          .filter((message): message is string => typeof message === "string");

        if (messages.length > 0) {
          return messages.join(" ");
        }
      }

      if (detail ?? title) {
        return [title, detail].filter(Boolean).join(" ");
      }
    }
  } catch {
    // Falls through to the caller's message.
  }

  return fallback;
}
