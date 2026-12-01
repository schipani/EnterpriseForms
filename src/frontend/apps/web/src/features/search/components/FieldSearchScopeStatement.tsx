import type { FieldSearchResponse } from "@enterpriseforms/api-client";
import { searchScopeText, useRenderedLanguage } from "@enterpriseforms/i18n";

/**
 * The scope statement of an Advanced Search result (Phase C14 §3.3): rendered from `scopeStatementCode` and its typed parameters
 * (`scopeRecordCount`, `pendingCreationCount`) through the shared presentation catalog (`searchScopeText`). A result without a code
 * this client knows keeps the server sentence as the deprecated fallback, marked English. Never classified by text.
 */
export function FieldSearchScopeStatement({ result }: { result: Pick<FieldSearchResponse, "scopeStatement" | "scopeStatementCode" | "scopeStatementParameters"> }) {
  const shown = fieldSearchScopeText(result, useRenderedLanguage());
  return shown === undefined ? <span lang="en">{result.scopeStatement}</span> : <>{shown}</>;
}

/** The catalog sentence for a scope statement code, or `undefined` (unknown code or missing parameters: show the server fallback). */
export function fieldSearchScopeText(result: Pick<FieldSearchResponse, "scopeStatementCode" | "scopeStatementParameters">, language?: Parameters<typeof searchScopeText>[2]): string | undefined {
  return searchScopeText(result.scopeStatementCode, result.scopeStatementParameters, language);
}
