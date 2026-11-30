/**
 * Second public entrypoint of the `imports` feature, for the app shell only: the tab's import runner host (WP-0 §3.6), kept apart from
 * `index.ts` so the shell can mount the runner without loading the lazily routed Import Center (the `exports/runner` precedent). Other
 * features import the runner hooks from `index.ts`.
 */
export { ImportRunnerProvider, useImportRunner, useImportRunnerEntry } from "./components/ImportRunnerProvider";
