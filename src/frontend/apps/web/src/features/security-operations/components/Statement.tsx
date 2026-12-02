import { statementText } from "@enterpriseforms/i18n";
import { useFormatter } from "@enterpriseforms/ui";

/**
 * Server statements rendered by their stable code (Phase C14 §3.3) from the SHARED presentation catalog (`statementText`,
 * `presentation.statement.<CODE>`): Security Home list, archive and coverage statements, incident evidence and monitoring
 * coverage. A missing or unknown code (version skew) shows the server's English statement as a fallback marked `lang="en"`;
 * nothing is classified by the English text.
 */
export function Statement({ code, fallback }: { code: string | null | undefined; fallback: string | null | undefined }) {
  useFormatter(); // re-render when the interface language changes
  const known = code ? statementText(code) : undefined;
  if (known !== undefined) {
    return <>{known}</>;
  }
  return fallback ? <span lang="en">{fallback}</span> : null;
}

/** The unresolved-commands list statement, with its limit (from the statement parameters, else the response's `listLimit`). */
export function CommandsListStatement({ code, parameters, listLimit, fallback }: { code: string | null | undefined; parameters: unknown; listLimit: number | string; fallback: string | null | undefined }) {
  const formatter = useFormatter();
  const fromParameters = typeof parameters === "object" && parameters !== null ? (parameters as Record<string, unknown>)["listLimit"] : undefined;
  const limit = typeof fromParameters === "number" || typeof fromParameters === "string" ? fromParameters : listLimit;
  const known = code ? statementText(code, { listLimit: formatter.number(limit) }) : undefined;
  if (known !== undefined) {
    return <>{known}</>;
  }
  return fallback ? <span lang="en">{fallback}</span> : null;
}
