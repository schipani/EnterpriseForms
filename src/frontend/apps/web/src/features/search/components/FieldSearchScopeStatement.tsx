import type { FieldSearchResponse } from "@enterpriseforms/api-client";
import { getActiveFormatter } from "@enterpriseforms/ui";
import { useText } from "../i18n";

/**
 * The scope statement of an Advanced Search result (Phase C14 §3.3): rendered from `scopeStatementCode` and its typed parameters
 * (`scopeRecordCount`, `pendingCreationCount`; counts formatted by the shared formatter through the plural message). A result
 * without a code this client knows keeps the server sentence as the deprecated fallback, marked English. Never classified by text.
 */
export function FieldSearchScopeStatement({ result }: { result: Pick<FieldSearchResponse, "scopeStatement" | "scopeStatementCode" | "scopeStatementParameters"> }) {
  const text = useText();
  const shown = fieldSearchScopeText(result, text);
  return shown === undefined ? <span lang="en">{result.scopeStatement}</span> : <>{shown}</>;
}

function count(parameters: unknown, name: string): number | undefined {
  const value = parameters && typeof parameters === "object" ? (parameters as Record<string, unknown>)[name] : undefined;
  const number = typeof value === "number" ? value : typeof value === "string" && /^\d+$/.test(value) ? Number(value) : undefined;
  return number !== undefined && Number.isSafeInteger(number) && number >= 0 ? number : undefined;
}

/** The catalog sentence for a scope statement code, or `undefined` (unknown code or missing parameters: show the server fallback). */
export function fieldSearchScopeText(result: Pick<FieldSearchResponse, "scopeStatementCode" | "scopeStatementParameters">, text: ReturnType<typeof useText>): string | undefined {
  const records = count(result.scopeStatementParameters, "scopeRecordCount");
  const pending = count(result.scopeStatementParameters, "pendingCreationCount");
  if (records === undefined || pending === undefined) {
    return undefined;
  }
  const params = { count: records, pending: getActiveFormatter().number(pending) };
  switch (result.scopeStatementCode) {
    case "FIELD_SEARCH_SCOPE_VERIFIED":
      return text("search.scope.FIELD_SEARCH_SCOPE_VERIFIED", params);
    case "FIELD_SEARCH_SCOPE_VERIFIED_INDEX_FALLBACK":
      return `${text("search.scope.FIELD_SEARCH_SCOPE_VERIFIED", params)} ${text("search.scope.indexFallback")}`;
    case "FIELD_SEARCH_SCOPE_INDEXED":
      return text("search.scope.FIELD_SEARCH_SCOPE_INDEXED", params);
    default:
      return undefined;
  }
}
