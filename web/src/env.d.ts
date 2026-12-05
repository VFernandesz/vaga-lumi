/**
 * The server-side environment contract of this app.
 *
 * Every variable here is server-only. None may be renamed to `NEXT_PUBLIC_*`:
 * that prefix inlines the value into the browser bundle.
 */
declare namespace NodeJS {
  interface ProcessEnv {
    /** Base URL of the Vaga.Lumi API, e.g. http://api:8080. Defaults to the compose service. */
    readonly API_BASE_URL?: string;
  }
}
