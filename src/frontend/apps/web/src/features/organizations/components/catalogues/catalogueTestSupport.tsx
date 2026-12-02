import { OperationError } from "@enterpriseforms/work-queue";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { render } from "@testing-library/react";
import axe from "axe-core";
import type { ReactNode } from "react";
import type { CatalogOptionPoliciesResponse, CatalogOptionPolicyResponse, CatalogOptionResponse } from "../../api/catalogueApi";

/** Test support of the C14b catalogue screens (vitest only; never imported by application code). */

// jsdom lacks the pointer and scrolling APIs Radix Select uses (as in the Platform Console tests).
Element.prototype.hasPointerCapture = () => false;
Element.prototype.setPointerCapture = () => undefined;
Element.prototype.releasePointerCapture = () => undefined;
Element.prototype.scrollIntoView = () => undefined;

export function renderWithClient(node: ReactNode) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } });
  return { client, ...render(<QueryClientProvider client={client}>{node}</QueryClientProvider>) };
}

/**
 * axe-core over a rendered container (WCAG 2.x A/AA rules). jsdom has no layout, so contrast and other rendering-dependent rules are
 * left to the Playwright run at 320/768/1440 px and 200%/400% zoom (lane L-PW); `region` is off because a card is rendered alone.
 */
export async function axeViolations(container: Element): Promise<string[]> {
  const result = await axe.run(container, {
    runOnly: { type: "tag", values: ["wcag2a", "wcag2aa", "wcag21a", "wcag21aa", "wcag22aa"] },
    rules: { "color-contrast": { enabled: false }, region: { enabled: false } },
  });
  return result.violations.map((v) => `${v.id}: ${v.nodes.map((n) => n.target.join(" ")).join(", ")}`);
}

export function problem(status: number, errorCode: string, reason?: string, reasonParameters?: Record<string, string | number | boolean>) {
  return new OperationError({
    type: "failed",
    operationId: "op",
    status,
    errorCode,
    retryable: false,
    problem: { title: errorCode, detail: "English diagnostic", ...(reason ? { reason } : {}), ...(reasonParameters ? { reason_parameters: reasonParameters } : {}) } as never,
    correlationId: "corr-1",
  });
}

let sequence = 0;

export function policyEntry(overrides: Partial<CatalogOptionPolicyResponse> & { optionKey: string; label: string }): CatalogOptionPolicyResponse {
  sequence += 1;
  return {
    catalogOptionId: `00000000-0000-7000-8000-${String(sequence).padStart(12, "0")}`,
    databaseSortOrder: sequence,
    isGloballyActive: true,
    isOptionEnabled: true,
    isDefault: false,
    availabilityStatus: "Available",
    ...overrides,
  };
}

export function policiesPage(catalogTypeKey: string, policies: CatalogOptionPolicyResponse[], overrides: Partial<CatalogOptionPoliciesResponse> = {}): CatalogOptionPoliciesResponse {
  return {
    catalogTypeKey,
    catalogVersion: "reference-catalog/v1",
    policyRevision: 7,
    policies,
    nextCursor: null,
    enabledCount: policies.filter((p) => p.isOptionEnabled).length,
    disabledCount: policies.filter((p) => !p.isOptionEnabled).length,
    impactCountsAreApproximate: false,
    ...overrides,
  };
}

export function option(overrides: Partial<CatalogOptionResponse> & { key: string; label: string }): CatalogOptionResponse {
  sequence += 1;
  return {
    id: `00000000-0000-7000-9000-${String(sequence).padStart(12, "0")}`,
    databaseSortOrder: sequence,
    contextPriority: 2,
    contextReason: "OTHER",
    effectiveSortOrder: 0,
    isDefault: false,
    availabilityStatus: "Available",
    ...overrides,
  };
}
