import { createContext, useCallback, useContext, useSyncExternalStore } from "react";
import type { ImportRunner, ImportRunnerEntry } from "../model/importRunner";

/**
 * Phase C17 (ADR-PB-007): the tab's migration import runner (package transfer and advance loop), created by the app-shell
 * `ImportRunnerProvider` next to the import runner. Null outside the app shell (isolated component tests).
 */
export const MigrationRunnerContext = createContext<ImportRunner | null>(null);

export function useMigrationRunner(): ImportRunner | null {
  return useContext(MigrationRunnerContext);
}

/** One migration import's runner entry (its job carries the migration job as `migration`). */
export function useMigrationRunnerEntry(migrationImportJobId: string | null | undefined): ImportRunnerEntry | undefined {
  const runner = useMigrationRunner();
  const subscribe = useCallback((notify: () => void) => (runner ? runner.subscribe(() => notify()) : () => undefined), [runner]);
  const get = useCallback(() => (migrationImportJobId ? runner?.entry(migrationImportJobId) : undefined), [runner, migrationImportJobId]);
  return useSyncExternalStore(subscribe, get, get);
}
