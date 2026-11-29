import { useRuntime, useSession } from "@enterpriseforms/app-runtime";
import { createContext, useCallback, useContext, useEffect, useRef, useState, useSyncExternalStore, type ReactNode } from "react";
import { ExportRunner, type RunnerEntry } from "../model/exportRunner";

const RunnerContext = createContext<ExportRunner | null>(null);

/**
 * App-shell host of the export runner (WP-0 §3.5): one runner per tab, created once and never on navigation. It works only for the
 * signed-in organization: sign-out, session end and a tenant switch reset it (every loop stops, every job is forgotten; PB-08), and the
 * coordinator cancels the queued step at the same moment.
 *
 * The runner reads the coordinator context through `contextKey` (session status, organization, user and a session generation that moves
 * whenever the session's CSRF token changes), so a step cancelled by the transport's own timeout is retried while the context is the same,
 * and is not mistaken for the end of the session (review finding 2).
 */
export function ExportRunnerProvider({ children, runner: provided }: { children: ReactNode; runner?: ExportRunner }) {
  const { api } = useRuntime();
  const session = useSession();
  const organizationId = session.status === "authenticated" ? (session.session?.organizationId ?? null) : null;
  const sessionGeneration = useRef({ csrfToken: null as string | null, generation: 0 });
  const csrfToken = session.session?.csrfToken ?? null;
  if (sessionGeneration.current.csrfToken !== csrfToken) {
    sessionGeneration.current = { csrfToken, generation: sessionGeneration.current.generation + 1 };
  }
  const contextKey = useRef("");
  contextKey.current = `${session.status}:${organizationId ?? ""}:${session.session?.userId ?? ""}:${sessionGeneration.current.generation}`;
  const [runner] = useState(() => provided ?? new ExportRunner(api.exports, { contextKey: () => contextKey.current }));
  useEffect(() => {
    if (organizationId) {
      void runner.start(organizationId);
    } else {
      runner.reset();
    }
  }, [organizationId, runner]);
  useEffect(() => () => runner.reset(), [runner]);
  return <RunnerContext.Provider value={runner}>{children}</RunnerContext.Provider>;
}

/** The tab's export runner, or null outside the app shell (tests of isolated components). */
export function useExportRunner(): ExportRunner | null {
  return useContext(RunnerContext);
}

const EMPTY: ReadonlyMap<string, RunnerEntry> = new Map();

/** Every job the runner knows, re-rendering on each change. */
export function useExportRunnerEntries(): ReadonlyMap<string, RunnerEntry> {
  const runner = useExportRunner();
  const [store] = useState(() => {
    let snapshot: ReadonlyMap<string, RunnerEntry> = runner?.snapshot() ?? EMPTY;
    return {
      subscribe: (notify: () => void) =>
        runner
          ? runner.subscribe((next) => {
              snapshot = next;
              notify();
            })
          : () => undefined,
      get: () => snapshot,
    };
  });
  return useSyncExternalStore(store.subscribe, store.get, store.get);
}

/**
 * One job's runner entry. It re-renders only when that job's entry changes (each change replaces only the changed job's entry), so a
 * step of one export does not re-render every card on PG-026 (review finding 11d).
 */
export function useExportRunnerEntry(exportJobId: string): RunnerEntry | undefined {
  const runner = useExportRunner();
  const subscribe = useCallback((notify: () => void) => (runner ? runner.subscribe(() => notify()) : () => undefined), [runner]);
  const get = useCallback(() => runner?.entry(exportJobId), [runner, exportJobId]);
  return useSyncExternalStore(subscribe, get, get);
}
