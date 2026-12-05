import { RuntimeProvider, SessionProvider, createRuntime, presentError } from "@enterpriseforms/app-runtime";
import { setLanguageSource } from "@enterpriseforms/i18n";
import { formattingLanguageSource } from "@enterpriseforms/ui";
import UploadDigestWorker from "@enterpriseforms/upload-manager/digest-worker?worker";
import CoordinatorWorker from "@enterpriseforms/work-queue/worker?worker";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { RouterProvider } from "@tanstack/react-router";
import { useState } from "react";
import { ExportRunnerProvider } from "../features/exports/runner";
import { ImportRunnerProvider } from "../features/imports/runner";
import { RecordChallengeErrorInterceptor } from "../features/sharing/challenge";
import { ErrorPanelInterceptorContext } from "../features/support/errorPanel";
import { FormattingSync } from "./FormattingSync";
import { createAppRouter } from "./router";

// C14 §3.1: the rendered interface language is derived from the one formatting store (no second language state).
setLanguageSource(formattingLanguageSource);

/**
 * App shell: one runtime per tab (coordinator worker, typed API client, upload manager), TanStack Query for server
 * state, BFF session provider, router. Features are composed through their public entrypoints only (ADR-ARCH-001).
 */
export function App() {
  const [runtime] = useState(() =>
    createRuntime({
      createWorker: () => new CoordinatorWorker({ name: "request-coordinator" }),
      createDigestWorker: () => new UploadDigestWorker({ name: "upload-digest" }),
    }),
  );
  const [queryClient] = useState(
    () =>
      new QueryClient({
        defaultOptions: {
          // Reads are gated (503) for a moment after a commit until the authority's archive receipt lands; retry only that.
          queries: { retry: (count, error) => count < 6 && presentError(error).kind === "unavailable", retryDelay: 500, refetchOnWindowFocus: false, staleTime: 15_000 },
          mutations: { retry: false },
        },
      }),
  );
  const [router] = useState(() => createAppRouter());

  return (
    <RuntimeProvider runtime={runtime}>
      <QueryClientProvider client={queryClient}>
        <SessionProvider>
          <FormattingSync />
          {/* Phase C12: the tab's export runner lives beside the router, so navigation never stops an export (WP-0 §3.5). Phase C13: so does
              the import runner, so navigation never stops a source transfer or an import (WP-0 §3.2, §3.6). */}
          <ExportRunnerProvider>
            <ImportRunnerProvider>
              {/* Phase C15: a record content failure RECORD_CHALLENGE_REQUIRED, wherever an ErrorPanel shows it, becomes the record's locked state. */}
              <ErrorPanelInterceptorContext.Provider value={RecordChallengeErrorInterceptor}>
                <RouterProvider router={router} />
              </ErrorPanelInterceptorContext.Provider>
            </ImportRunnerProvider>
          </ExportRunnerProvider>
        </SessionProvider>
      </QueryClientProvider>
    </RuntimeProvider>
  );
}
