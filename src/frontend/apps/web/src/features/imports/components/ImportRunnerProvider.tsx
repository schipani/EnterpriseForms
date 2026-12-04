import { useRuntime, useSession } from "@enterpriseforms/app-runtime";
import { createContext, useCallback, useContext, useEffect, useRef, useState, useSyncExternalStore, type ReactNode } from "react";
import { createMigrationImportApi } from "../api/migrationImportApi";
import { migrationRunnerApi } from "../api/migrationRunnerAdapter";
import { ImportRunner, type ImportRunnerEntry } from "../model/importRunner";

const RunnerContext = createContext<ImportRunner | null>(null);

/** Phase C17 (ADR-PB-007): a second runner of the same kind for migration imports (package transfer and advance loop), held by the same host. */
const MigrationRunnerContext = createContext<ImportRunner | null>(null);

/**
 * App-shell host of the import runner (WP-0 §3.2, §3.6; OD-C13-1 A), as the C12 export runner host: one runner per tab, created once and
 * never on navigation, so the source transfer and processing continue while the importer moves around the application. It works only for
 * the signed-in person and organization: sign-out, session end, a tenant switch and another person's sign-in reset it (every loop and transfer stops, every job and file is
 * forgotten; PB-08), and the coordinator cancels the queued request at the same moment.
 */
export function ImportRunnerProvider({ children, runner: provided }: { children: ReactNode; runner?: ImportRunner }) {
  const { api, coordinator } = useRuntime();
  const session = useSession();
  const organizationId = session.status === "authenticated" ? (session.session?.organizationId ?? null) : null;
  const sessionGeneration = useRef({ csrfToken: null as string | null, generation: 0 });
  const csrfToken = session.session?.csrfToken ?? null;
  if (sessionGeneration.current.csrfToken !== csrfToken) {
    sessionGeneration.current = { csrfToken, generation: sessionGeneration.current.generation + 1 };
  }
  const contextKey = useRef("");
  contextKey.current = `${session.status}:${organizationId ?? ""}:${session.session?.userId ?? ""}:${sessionGeneration.current.generation}`;
  const [runner] = useState(() => provided ?? new ImportRunner(api.imports, { contextKey: () => contextKey.current }));
  const organizationRef = useRef<string | null>(null);
  organizationRef.current = organizationId;
  const [migrationRunner] = useState(() => new ImportRunner(migrationRunnerApi(createMigrationImportApi(coordinator), () => organizationRef.current), { contextKey: () => contextKey.current }));
  // Another person signing in within the same organization resets the runner as a tenant switch does (second AI review f10).
  const userId = session.status === "authenticated" ? (session.session?.userId ?? null) : null;
  useEffect(() => {
    if (organizationId) {
      void runner.start(organizationId, userId);
      void migrationRunner.start(organizationId, userId);
    } else {
      runner.reset();
      migrationRunner.reset();
    }
  }, [organizationId, userId, runner, migrationRunner]);
  useEffect(() => () => runner.reset(), [runner]);
  useEffect(() => () => migrationRunner.reset(), [migrationRunner]);
  return (
    <RunnerContext.Provider value={runner}>
      <MigrationRunnerContext.Provider value={migrationRunner}>{children}</MigrationRunnerContext.Provider>
    </RunnerContext.Provider>
  );
}

/** The tab's import runner, or null outside the app shell (tests of isolated components). */
export function useImportRunner(): ImportRunner | null {
  return useContext(RunnerContext);
}

/** One job's runner entry; it re-renders only when that job's entry changes. */
export function useImportRunnerEntry(importJobId: string | null | undefined): ImportRunnerEntry | undefined {
  const runner = useImportRunner();
  const subscribe = useCallback((notify: () => void) => (runner ? runner.subscribe(() => notify()) : () => undefined), [runner]);
  const get = useCallback(() => (importJobId ? runner?.entry(importJobId) : undefined), [runner, importJobId]);
  return useSyncExternalStore(subscribe, get, get);
}

/** Phase C17: the tab's migration import runner, or null outside the app shell. */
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
