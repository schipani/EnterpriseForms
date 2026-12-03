import { OperationError } from "@enterpriseforms/app-runtime";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { render } from "@testing-library/react";
import axe from "axe-core";
import type { ReactNode } from "react";

/** Test support of the Phase C15 record challenge components (vitest only; never imported by application code). */

// jsdom lacks the pointer and scrolling APIs Radix Select and Dialog use.
Element.prototype.hasPointerCapture = () => false;
Element.prototype.setPointerCapture = () => undefined;
Element.prototype.releasePointerCapture = () => undefined;
Element.prototype.scrollIntoView = () => undefined;
// Radix Checkbox measures its hidden form input inside a <form>; jsdom has no ResizeObserver.
if (typeof globalThis.ResizeObserver === "undefined") {
  globalThis.ResizeObserver = class {
    observe(): void {}
    unobserve(): void {}
    disconnect(): void {}
  } as unknown as typeof ResizeObserver;
}

export const RECORD_ID = "0199a2b3-c4d5-7e6f-8123-456789abcdef";

export function renderWithClient(node: ReactNode) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } });
  return { client, ...render(<QueryClientProvider client={client}>{node}</QueryClientProvider>) };
}

export function problem(status: number, errorCode: string, extra: Record<string, unknown> = {}) {
  return new OperationError({ type: "failed", operationId: "op", status, errorCode, retryable: false, problem: { title: errorCode, ...extra } as never, correlationId: "corr-1" });
}

/** axe-core over a rendered container (WCAG 2.x A/AA); contrast and region are left to the browser run (jsdom has no layout). */
export async function axeViolations(container: Element): Promise<string[]> {
  const result = await axe.run(container, {
    runOnly: { type: "tag", values: ["wcag2a", "wcag2aa", "wcag21a", "wcag21aa", "wcag22aa"] },
    rules: { "color-contrast": { enabled: false }, region: { enabled: false } },
  });
  return result.violations.map((v) => `${v.id}: ${v.nodes.map((n) => n.target.join(" ")).join(", ")}`);
}

/** Every value the query and mutation caches hold, serialized (to prove the passphrase is in neither). */
export function cacheText(client: QueryClient): string {
  const queries = client.getQueryCache().getAll().map((query) => ({ key: query.queryKey, data: query.state.data }));
  const mutations = client.getMutationCache().getAll().map((mutation) => ({ variables: mutation.state.variables, data: mutation.state.data }));
  return JSON.stringify({ queries, mutations });
}
