import { createContext, useContext, useEffect, type ReactNode } from "react";

type Report = (source: string, count: number) => void;

const UnsavedChangesContext = createContext<Report | null>(null);

/** Lets the layout of a multi-section page learn how many unsaved changes the visible section holds (it asks before they are lost). */
export function UnsavedChangesProvider({ report, children }: { report: Report; children: ReactNode }) {
  return <UnsavedChangesContext.Provider value={report}>{children}</UnsavedChangesContext.Provider>;
}

/** Reports the count of unsaved changes of one editor; outside a provider it does nothing, and the count is cleared when the editor goes away. */
export function useReportUnsavedChanges(source: string, count: number): void {
  const report = useContext(UnsavedChangesContext);
  useEffect(() => {
    report?.(source, count);
    return () => report?.(source, 0);
  }, [report, source, count]);
}
