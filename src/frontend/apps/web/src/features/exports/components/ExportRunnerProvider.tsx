import { useRuntime, useSession } from "@enterpriseforms/app-runtime";
import { createContext, useContext, useEffect, useState, useSyncExternalStore, type ReactNode } from "react";
import { ExportRunner, type RunnerEntry } from "../model/exportRunner";

const RunnerContext = createContext<ExportRunner | null>(null);

/**
 * App-shell host of the export runner (WP-0 §3.5): one runner per tab, created once and never on navigation. It works only for the
 * signed-in organization: sign-out, session end and a tenant switch reset it (every loop stops, every job is forgotten; PB-08), and the
 * coordinator cancels the queued step at the same moment.
 */
export function ExportRunnerProvider({ children, runner: provided }: { children: ReactNode; runner?: ExportRunner }) {
  const { api } = useRuntime();
  const session = useSession();
  const [runner] = useState(() => provided ?? new ExportRunner(api.exports));
  const organizationId = session.status === "authenticated" ? (session.session?.organizationId ?? null) : null;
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

export function useExportRunnerEntry(exportJobId: string): RunnerEntry | undefined {
  return useExportRunnerEntries().get(exportJobId);
}
