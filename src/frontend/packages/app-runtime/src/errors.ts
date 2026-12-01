import { errorText, type InterfaceLanguage } from "@enterpriseforms/i18n";
import { OperationError } from "@enterpriseforms/work-queue";

export type ReasonParameters = Readonly<Record<string, string | number | boolean>>;

export interface PresentedError {
  /** The stable code (Problem Details `title`, or a client transport kind). The only thing any code may classify by. */
  code: string;
  status: number;
  /** The code's message in the rendered interface language; a generic message naming the code when the catalog lacks it. */
  title: string;
  /**
   * The explanation: the reason sub-code's sentence (with its parameters) in the interface language when the server sent a
   * catalogued reason; otherwise the untranslated diagnostic (the server's English `detail`, or the browser's or script's error
   * message) as a fallback — then `detailLanguage` is "en" and the text must be marked `lang="en"`; empty when there is none.
   */
  detail: string;
  /** "en" when `detail` is the server's untranslated English diagnostic; undefined when it is in the interface language. */
  detailLanguage: "en" | undefined;
  /** The reason sub-code (Phase C14), when the server sent one. */
  reason: string | undefined;
  reasonParameters: ReasonParameters;
  correlationId: string | undefined;
  /** Record fields named by the server (C-31); empty when the failure is not about specific fields. */
  fieldKeys: string[];
  kind: "access-denied" | "session-expired" | "not-found" | "conflict" | "validation" | "unavailable" | "other";
}

const CODE = /^[A-Z][A-Z0-9_]{0,80}$/;

/** The catalog title of a code, or undefined (version skew: the repository's coverage test forbids a missing entry). */
export function errorTitle(code: string, language?: InterfaceLanguage): string | undefined {
  return CODE.test(code) ? errorText.lookup(`errors.code.${code}`, undefined, language) : undefined;
}

/**
 * The catalog sentence of a reason sub-code with its typed parameters inserted as text, or undefined when the catalog has no such
 * reason. A parameter the server dropped (not of its type's shape) is shown as a dash rather than as a placeholder.
 */
export function errorReasonText(code: string, reason: string, parameters: ReasonParameters = {}, language?: InterfaceLanguage): string | undefined {
  if (!CODE.test(code) || !CODE.test(reason)) {
    return undefined;
  }
  const params: Record<string, string | number> = {};
  for (const [name, value] of Object.entries(parameters)) {
    params[name] = typeof value === "boolean" ? (errorText.lookup(value ? "errors.generic.yes" : "errors.generic.no", undefined, language) ?? String(value)) : value;
  }
  const text = errorText.lookup(`errors.reason.${code}.${reason}`, params, language);
  return text?.replace(/\{[A-Za-z_][A-Za-z0-9_]*\}/g, "—");
}

function reasonParametersOf(value: unknown): ReasonParameters {
  if (typeof value !== "object" || value === null || Array.isArray(value)) {
    return {};
  }
  const out: Record<string, string | number | boolean> = {};
  for (const [name, item] of Object.entries(value as Record<string, unknown>)) {
    if (/^[a-z][A-Za-z0-9]{0,63}$/.test(name) && (typeof item === "string" || typeof item === "boolean" || (typeof item === "number" && Number.isFinite(item)))) {
      out[name] = item;
    }
  }
  return out;
}

/**
 * Maps a coordinator failure into safe, user-facing text from the shared catalogs (Phase C14 §3.3): the code's title, the
 * reason's sentence when present, else the server's English diagnostic as a marked fallback. `kind` derives from the status
 * only and callers classify by `code`, never by any text. Internal details stay behind the correlation id.
 */
export function presentError(error: unknown): PresentedError {
  if (error instanceof OperationError) {
    const code = error.errorCode;
    const status = error.status;
    const kind: PresentedError["kind"] = status === 401 ? "session-expired" : status === 403 ? "access-denied" : status === 404 ? "not-found" : status === 409 || status === 412 || status === 428 ? "conflict" : status === 400 || status === 422 ? "validation" : status === 503 || status === 0 ? "unavailable" : "other";
    const reason = typeof error.problem?.reason === "string" && CODE.test(error.problem.reason) ? error.problem.reason : undefined;
    const reasonParameters = reasonParametersOf(error.problem?.reason_parameters);
    const title = errorTitle(code) ?? (kind === "unavailable" ? errorText.t("errors.generic.unavailable") : errorText.t("errors.generic.unknownCode", { code: CODE.test(code) ? code : "?" }));
    const reasonText = reason ? errorReasonText(code, reason, reasonParameters) : undefined;
    const serverDetail = typeof error.problem?.detail === "string" ? error.problem.detail : "";
    const detail = reasonText ?? serverDetail;
    return {
      code,
      status,
      title,
      detail,
      detailLanguage: reasonText === undefined && detail !== "" ? "en" : undefined,
      reason,
      reasonParameters,
      correlationId: error.correlationId,
      fieldKeys: Array.isArray(error.problem?.field_keys) ? error.problem.field_keys.filter((key): key is string => typeof key === "string") : [],
      kind,
    };
  }
  const message = error instanceof Error ? error.message : typeof error === "string" ? error : "";
  return { code: "UNKNOWN", status: 0, title: errorText.t("errors.code.UNKNOWN"), detail: message, detailLanguage: message ? "en" : undefined, reason: undefined, reasonParameters: {}, correlationId: undefined, fieldKeys: [], kind: "other" };
}

/** `lang` attribute for an element showing `presented.detail` (WCAG 3.1.2): "en" for the server's English fallback. */
export function detailLangProps(presented: Pick<PresentedError, "detailLanguage">): { lang?: "en" } {
  return presented.detailLanguage === "en" ? { lang: "en" } : {};
}
