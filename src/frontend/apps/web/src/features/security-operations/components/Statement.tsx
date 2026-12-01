import { getActiveFormatter } from "@enterpriseforms/ui";
import { useText } from "../i18n";

/**
 * Server statements rendered by their stable code (Phase C14 §3.3; codes listed in `be-text-codes.md`, "Audit and history
 * presentation codes"). A known code renders the catalog sentence in the interface language. A missing or unknown code (version
 * skew) shows the server's English statement as a fallback marked `lang="en"`; nothing is classified by the English text.
 */
const STATEMENT_KEYS = {
  SECURITY_ARCHIVE_LOCAL_RECEIPTS_ONLY: "securityOperations.archive.statement",
  SECURITY_COVERAGE_CURRENT_DECISIONS: "securityOperations.coverage.coverageStatement",
  SECURITY_COVERAGE_STALENESS_ORGANIZATION_WIDE: "securityOperations.coverage.stalenessStatement",
  SECURITY_COVERAGE_FORM_NAMES_FROM_DIRECTORY: "securityOperations.coverage.formNameStatement",
  SECURITY_INCIDENTS_NOT_A_SCAN: "securityOperations.monitoring.coverageStatement",
  SECURITY_INCIDENT_TECHNICAL_EVIDENCE_ONLY: "securityOperations.incident.evidenceStatement",
} as const;

/** The code of the commands list statement; its sentence carries the list limit. */
export const COMMANDS_LIST_STATEMENT_CODE = "SECURITY_COMMANDS_UNRESOLVED_LIST";

export function Statement({ code, fallback }: { code: string | null | undefined; fallback: string | null | undefined }) {
  const t = useText();
  const key = code && Object.prototype.hasOwnProperty.call(STATEMENT_KEYS, code) ? STATEMENT_KEYS[code as keyof typeof STATEMENT_KEYS] : undefined;
  if (key) {
    return <>{t(key)}</>;
  }
  return fallback ? <span lang="en">{fallback}</span> : null;
}

/** The unresolved-commands list statement, with its limit (from the statement parameters, else the response's `listLimit`). */
export function CommandsListStatement({ code, parameters, listLimit, fallback }: { code: string | null | undefined; parameters: unknown; listLimit: number | string; fallback: string | null | undefined }) {
  const t = useText();
  if (code === COMMANDS_LIST_STATEMENT_CODE) {
    const fromParameters = typeof parameters === "object" && parameters !== null ? (parameters as Record<string, unknown>)["listLimit"] : undefined;
    const limit = typeof fromParameters === "number" || typeof fromParameters === "string" ? fromParameters : listLimit;
    return <>{t("securityOperations.commands.listStatement", { limit: getActiveFormatter().number(limit) })}</>;
  }
  return fallback ? <span lang="en">{fallback}</span> : null;
}
