import { fileURLToPath } from "node:url";

import { defineConfig } from "vitest/config";

export default defineConfig({
  // Mirrors the `@/*` path in tsconfig.json. Without it a module under test can
  // import with the alias, type-check, build, and still fail to resolve here —
  // so the test would not run rather than fail, which is the worse outcome.
  resolve: {
    alias: {
      "@": fileURLToPath(new URL("./src", import.meta.url)),
    },
  },
  test: {
    // Everything under test runs on the server, so there is no need for a DOM
    // environment and the dependencies one would pull in. The component test
    // renders to static markup with `react-dom/server`, which needs no DOM
    // either -- and renders it the way the server does.
    environment: "node",
    include: ["src/**/*.test.{ts,tsx}"],
  },
});
