/**
 * Second public entrypoint of the `sharing` feature, for the app shell only (the `exports/runner` precedent): the Phase C15 record
 * challenge interceptor the shell installs in front of every `ErrorPanel`. Kept apart from `index.ts` so the shell does not load the
 * lazily routed sharing pages. Other features import the challenge components from `index.ts`.
 */
export { RecordChallengeErrorInterceptor } from "./components/RecordChallengeGate";
