import { presentError } from "@enterpriseforms/app-runtime";
import { getActiveFormatter } from "@enterpriseforms/ui";
import { lookup, t } from "../i18n";
import { MAXIMUM_EXPORT_RECORD_IDS } from "./exportScope";

/**
 * Phase C12 copy (WP-0 §3.2, §3.6, §5), from the feature catalog (Phase C14 §3.1, §3.3). Every refusal is shown as text (never colour
 * alone) and never names a record, field or value the person cannot see: the server's codes are mapped to fixed catalog sentences, in the
 * interface language rendered at call time. The server's English `detail` is never shown.
 */

/** The export bounds the sentences name (WP-0 §3.3): records, documents, artifact size and active exports per person. */
const MAXIMUM_EXPORT_DOCUMENTS = 1000;
const MAXIMUM_EXPORT_BYTES = 2 * 1024 * 1024 * 1024;
const MAXIMUM_ACTIVE_EXPORTS = 3;

/** Parameters every code sentence may use (formatted numbers and sizes; a sentence ignores the ones it does not name). */
function boundParameters(): Record<string, string> {
  const formatter = getActiveFormatter();
  return {
    maxRecords: formatter.number(MAXIMUM_EXPORT_RECORD_IDS),
    maxDocuments: formatter.number(MAXIMUM_EXPORT_DOCUMENTS),
    maxSize: formatBytes(MAXIMUM_EXPORT_BYTES),
    activeLimit: formatter.number(MAXIMUM_ACTIVE_EXPORTS),
  };
}

/** The sentence of a server code in one area (`failure`, `invalidation`, `error`), or undefined when the catalog has none. */
function codeText(area: "failure" | "invalidation" | "error", code: string | null | undefined): string | undefined {
  return code && /^[A-Z][A-Z0-9_]*$/.test(code) ? lookup(`exports.${area}.${code}`, boundParameters()) : undefined;
}

export function exportStateLabel(state: string): string {
  return lookup(`exports.state.${state}`) ?? state;
}

export function exportStateTone(state: string): "info" | "success" | "warning" | "danger" | "neutral" {
  switch (state) {
    case "Ready":
      return "success";
    case "Failed":
    case "Invalidated":
      return "danger";
    case "Cancelled":
    case "Expired":
      return "neutral";
    default:
      return "info";
  }
}

export function exportFormatLabel(format: string): string {
  return lookup(`exports.format.${format}`) ?? format;
}

/** Failure codes of a Failed job (`lastErrorCode`). */
export function exportFailureText(code: string | null | undefined): string {
  return codeText("failure", code) ?? t("exports.failure.default");
}

/** Reasons of an Invalidated job (`invalidationReasonCode`). */
export function exportInvalidationText(code: string | null | undefined): string {
  return codeText("invalidation", code) ?? t("exports.invalidation.default");
}

/**
 * Why the runner stopped preparing a still-open export in this tab (`stopped` phase): the export itself goes on existing and can be
 * continued here with "Continue here". Codes without a sentence of their own get a general one (never the server's detail).
 */
export function exportRunnerStopText(code: string | null | undefined): string {
  return codeText("error", code) ?? t("exports.runner.stoppedDefault");
}

/**
 * Title and sentence for an export refusal (refusals of preview, submission, download, cancel and retry, WP-0 §5). The title is the shared
 * presentation's (by code); the sentence is the shared localized reason sentence when the server sent a catalogued reason, else the
 * export catalog's for the code, else the shared title again — never the server's detail.
 */
export function exportErrorMessage(error: unknown): { code: string; title: string; detail: string } {
  const presented = presentError(error);
  return { code: presented.code, title: presented.title, detail: presented.reasonText ?? codeText("error", presented.code) ?? presented.title };
}

/** The label of a classification code (`Public`, `Internal`, `Confidential`, `Restricted`); an unknown code is shown as is. */
export function classificationLabel(classification: string): string {
  return lookup(`exports.classification.${classification}`) ?? classification;
}

/** The label of a field storage type code (`String`, `Integer`, …); an unknown code is shown as is. */
export function dataTypeLabel(dataType: string): string {
  return lookup(`exports.dataType.${dataType}`) ?? dataType;
}

export function classificationTone(classification: string): "neutral" | "info" | "warning" | "danger" {
  switch (classification) {
    case "Restricted":
      return "danger";
    case "Confidential":
      return "warning";
    case "Internal":
      return "info";
    default:
      return "neutral";
  }
}

/** A byte size with binary units; the number is formatted by the shared formatter, the unit symbol comes from the catalog. */
export function formatBytes(bytes: number): string {
  const formatter = getActiveFormatter();
  if (bytes < 1024) {
    return t("exports.size.bytes", { value: formatter.number(bytes) });
  }
  const units = ["exports.size.kibibytes", "exports.size.mebibytes", "exports.size.gibibytes"] as const;
  let value = bytes / 1024;
  let unit = 0;
  while (value >= 1024 && unit < units.length - 1) {
    value /= 1024;
    unit += 1;
  }
  const digits = value >= 10 ? 0 : 1;
  return t(units[unit]!, { value: formatter.number(value, { minimumFractionDigits: digits, maximumFractionDigits: digits }) });
}
