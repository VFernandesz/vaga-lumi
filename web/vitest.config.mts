import { defineConfig } from "vitest/config";

export default defineConfig({
  test: {
    // The only tests so far exercise server-side modules, so there is no need for
    // a DOM environment and the dependencies one would pull in.
    environment: "node",
    include: ["src/**/*.test.ts"],
  },
});
