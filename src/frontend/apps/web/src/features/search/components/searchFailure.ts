import { OperationError, presentError } from "@enterpriseforms/app-runtime";
import { t, type SearchPlainKey } from "../i18n";

/**
 * How a failed advanced search is explained (ADR-PB-004, CLAUDE-DESIGN.MD §0C). A failure is never presented as "no records
 * found": when completeness was not proven there is no result, and the message says so. Field existence is not hinted at.
 * C14: the texts are selected by the server's code and reason codes and rendered from the catalog in the interface language;
 * the server's English `detail` is never shown.
 */
export interface SearchFailure {
  code: string;
  title: string;
  message: string;
  /** Offer "Run search again" (the search can be restarted as is). */
  canRetry: boolean;
}

type FailureText = { title: SearchPlainKey; message: SearchPlainKey; canRetry: boolean };

/** SEARCH_VERIFICATION_UNAVAILABLE by its `unavailable_reason` code. */
const UNAVAILABLE: Record<string, FailureText> = {
  TRUSTED_SEARCH_NOT_ENABLED: { title: "search.failure.notEnabledTitle", message: "search.failure.notEnabledBody", canRetry: false },
  FORM_PUBLICATION_PENDING: { title: "search.failure.publicationPendingTitle", message: "search.failure.publicationPendingBody", canRetry: false },
  SEARCH_CAPACITY_EXCEEDED: { title: "search.failure.busyTitle", message: "search.failure.busyBody", canRetry: true },
  // IX-4 (indexed search design §17.2): the Authority's search index cannot answer and the search was too large for the
  // record-by-record fallback. Organization-level states only; nothing about records is revealed.
  SEARCH_INDEX_NOT_READY: { title: "search.failure.indexNotReadyTitle", message: "search.failure.indexNotReadyBody", canRetry: true },
  SEARCH_INDEX_INCONSISTENT: { title: "search.failure.indexInconsistentTitle", message: "search.failure.indexInconsistentBody", canRetry: false },
  SEARCH_INDEX_VERIFICATION_OVERDUE: { title: "search.failure.indexOverdueTitle", message: "search.failure.indexOverdueBody", canRetry: false },
  PREDICATE_VALUE_ENCRYPTED: { title: "search.failure.valueEncryptedTitle", message: "search.failure.valueEncryptedBody", canRetry: false },
  RECORD_QUARANTINED: { title: "search.failure.recordUnverifiedTitle", message: "search.failure.recordUnverifiedBody", canRetry: false },
  RECORD_VERIFICATION_FAILED: { title: "search.failure.recordUnverifiedTitle", message: "search.failure.recordUnverifiedBody", canRetry: false },
  RECORD_NOT_VERIFIED: { title: "search.failure.recordUnverifiedTitle", message: "search.failure.recordUnverifiedBody", canRetry: false },
};

const UNVERIFIED: FailureText = { title: "search.failure.unverifiedTitle", message: "search.failure.unverifiedBody", canRetry: true };

const BY_CODE: Record<string, FailureText> = {
  SEARCH_SNAPSHOT_CHANGED: { title: "search.failure.snapshotChangedTitle", message: "search.failure.snapshotChangedBody", canRetry: true },
  SEARCH_FIELD_NOT_ALLOWED: { title: "search.failure.fieldNotAllowedTitle", message: "search.failure.fieldNotAllowedBody", canRetry: false },
  SEARCH_OPERATOR_NOT_SUPPORTED: { title: "search.failure.operatorNotSupportedTitle", message: "search.failure.operatorNotSupportedBody", canRetry: false },
  // The server's validation detail is English diagnostic text and is never shown (C14 §3.3). The shared localized reason sentence
  // (e.g. with the condition number) replaces this catalog sentence when the server sent a catalogued reason.
  SEARCH_REQUEST_INVALID: { title: "search.failure.requestInvalidTitle", message: "search.failure.requestInvalidBody", canRetry: false },
};

function selected(code: string, text: FailureText): SearchFailure {
  return { code, title: t(text.title), message: t(text.message), canRetry: text.canRetry };
}

export function presentSearchFailure(error: unknown): SearchFailure {
  const presented = presentError(error);
  const problem = error instanceof OperationError ? error.problem : undefined;
  switch (presented.code) {
    case "SEARCH_VERIFICATION_UNAVAILABLE":
      return selected(presented.code, UNAVAILABLE[problem?.unavailable_reason ?? ""] ?? UNVERIFIED);
    case "SEARCH_VERIFICATION_LIMIT":
      // IX-4: `results` = more authorized matches than one search result may hold (depends only on the caller's own matches).
      // Phase C16 (search across forms): `forms` = more candidate or searchable forms than one search may cover; `fields` = a form has
      // more candidate fields than one search may combine.
      return problem?.limit_kind === "results"
        ? selected(presented.code, { title: "search.failure.tooManyMatchesTitle", message: "search.failure.tooManyMatchesBody", canRetry: false })
        : problem?.limit_kind === "forms"
          ? selected(presented.code, { title: "search.failure.tooManyFormsTitle", message: "search.failure.tooManyFormsBody", canRetry: false })
          : problem?.limit_kind === "fields"
            ? selected(presented.code, { title: "search.failure.tooManyFieldsTitle", message: "search.failure.tooManyFieldsBody", canRetry: false })
            : selected(presented.code, { title: "search.failure.tooLargeTitle", message: "search.failure.tooLargeBody", canRetry: false });
    default: {
      const known = BY_CODE[presented.code];
      if (known) {
        const failure = selected(presented.code, known);
        return presented.reasonText ? { ...failure, message: presented.reasonText } : failure;
      }
      return { code: presented.code, title: presented.title, message: presented.reasonText ?? t("search.failure.otherBody"), canRetry: presented.kind === "unavailable" };
    }
  }
}
