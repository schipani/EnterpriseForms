import { OperationError } from "@enterpriseforms/work-queue";

export interface PresentedError {
  code: string;
  status: number;
  title: string;
  detail: string;
  correlationId: string | undefined;
  /** Record fields named by the server (C-31); empty when the failure is not about specific fields. */
  fieldKeys: string[];
  kind: "access-denied" | "session-expired" | "not-found" | "conflict" | "validation" | "unavailable" | "other";
}

const titles: Record<string, string> = {
  FORBIDDEN: "You do not have permission for this action",
  UNAUTHORIZED: "Your session has ended",
  NOT_FOUND: "Not found",
  CONTENT_REVISION_CONFLICT: "Someone else changed this record",
  DRAFT_REVISION_CONFLICT: "The draft changed since you loaded it",
  BRANDING_REVISION_CONFLICT: "Branding changed since you loaded it",
  VERSION_CONFLICT: "A newer version was published",
  FORM_DEFINITION_MODIFIED_CONCURRENTLY: "Someone else renamed this form",
  SELF_CHANGE_FORBIDDEN: "You cannot change your own roles or membership",
  OWNER_APPROVAL_REQUIRED: "A second organization owner must approve this change",
  ORGANIZATION_OWNER_LIMIT: "The organization already has the maximum of 10 active owners; remove or disable an owner first",
  OWNER_RECOVERY_PROBATION: "Owners added by the same recovery case cannot do this for each other during the recovery safeguard period; another owner must",
  TEAM_JOIN_REQUIRES_ANOTHER_OWNER: "An owner cannot add themselves to a team; another organization owner must add them",
  PROPOSAL_NOT_PENDING: "This proposal was already used",
  PROPOSAL_EXPIRED: "This proposal expired; propose the change again",
  PROPOSAL_MISMATCH: "This proposal is for a different person or change",
  PROPOSAL_EXISTS: "The same change is already waiting for a second owner",
  LAST_OWNER: "The last organization owner cannot be removed or disabled",
  LAST_SECURITY_ADMINISTRATOR: "The last Security Administrator cannot be removed or disabled",
  ROLE_ALREADY_HELD: "The person already has this role",
  ROLE_NOT_HELD: "The person does not have this role",
  MEMBERSHIP_STATE_CONFLICT: "The membership is already in that state",
  OWNS_RECORDS: "The person still owns records",
  IDENTITY_ALREADY_BOUND: "This person is already a member",
  IDENTITY_NOT_ALLOWED: "This identity cannot be added to the organization",
  MEMBERSHIP_REQUEST_EXISTS: "A request for this person is already waiting for approval",
  MEMBERSHIP_REQUEST_CHANGED: "This request changed since you opened it",
  MEMBERSHIP_REQUEST_NOT_PENDING: "This request is no longer pending",
  MEMBERSHIP_REQUEST_EXPIRED: "This request expired; request the membership again",
  STEP_UP_REQUIRED: "A fresh passkey confirmation is required",
  PRECONDITION_FAILED: "The record changed since you loaded it",
  VALIDATION_FAILED: "Some values are not valid",
  INVALID_REQUEST: "The request is not valid",
  LAYOUT_INVALID: "The layout is not valid",
  NO_DRAFT: "There is no draft to publish",
  NO_DRAFT_CHANGES: "The draft is identical to the published version",
  RELATIONSHIP_CAPACITY_EXCEEDED: "This list is full",
  FILE_TOO_LARGE: "The file is larger than this collection allows",
  FILE_COUNT_EXCEEDED: "This collection already holds the maximum number of files",
  CONTENT_TYPE_NOT_ALLOWED: "This file type is not allowed here",
  UPLOAD_INCOMPLETE: "Some chunks have not arrived yet",
  DOCUMENT_REJECTED: "The document did not pass scanning",
  UNKNOWN_PERSONA: "That development persona does not exist",
  INTEGRITY_VERIFICATION_FAILED: "Integrity verification failed",
  NO_COMMITTED_CONTENT: "This record has no committed content yet",
  COMMAND_PENDING: "The authority is still applying a security change",
  STORE_UNAVAILABLE: "The service is temporarily unavailable",
  SIGNING_UNAVAILABLE: "The signing service is unavailable",
  AUTHORITY_UNAVAILABLE: "The authorization authority is unavailable",
  MALWARE_DETECTED: "The file was rejected by the malware scanner",
  SCAN_ERROR: "The file could not be scanned",
  CSRF_TOKEN_INVALID: "Your session token is stale; reload the page",
  IDEMPOTENCY_CONFLICT: "This request was already submitted with different details",
  SESSION_STATE_UNAVAILABLE: "Your session could not be verified",
  ORGANIZATION_OPTION_DISABLED: "A selected option is no longer available",
  THEME_CONTRAST_FAILED: "The colours do not meet the accessibility floor",
  QUEUE_FULL: "Too many pending requests; try again shortly",
  NETWORK_ERROR: "The server could not be reached",
  TENANT_SWITCH: "The organization context changed",
  SESSION_CLEARED: "The session was cleared",
  LIST_CHANGED: "Access changed while you were browsing",
  CURSOR_INVALID: "This page of the list has expired",
  CURSOR_SCOPE_MISMATCH: "This page belongs to different filters",
  RECORD_LIST_TOO_LARGE: "Too many records to list completely",
  AUTHORIZATION_STATE_CHANGED: "Access changed while this was loading",
  AUTHORITY_NOT_READY: "Access is being updated",
  LIMIT_EXCEEDED: "The request is larger than the system allows",
  FIELD_READ_ONLY: "A read-only field cannot be changed",
  FIELD_HIDDEN_BY_RULE: "A hidden field cannot be changed",
  DEPENDENT_OPTION_INVALID: "A choice does not fit the selected parent value",
  FIELD_NOT_EDITABLE: "This field cannot be changed with your access",
  CONTRIBUTOR_WRITES_DISABLED: "Changing shared fields is not enabled",
  CHANGE_NOT_PERMITTED: "This change is not permitted with your access",
  CLEAR_NOT_PERMITTED: "A shared value can be changed but not cleared",
  CHANGE_AFFECTS_OTHER_FIELDS: "This change would affect fields you cannot change",
  FIELD_PROTECTION_MIGRATION_PENDING: "This field's protection is being updated; try again later",
  NO_CHANGE: "There are no changes to save",
  RECORD_NOT_EDITABLE: "This record is locked",
  LIFECYCLE_TRANSITION_NOT_ALLOWED: "That action is not available for this record",
  LIFECYCLE_STATE_CONFLICT: "The record's status changed",
  REASON_REQUIRED: "A reason is required",
  UPLOADS_IN_PROGRESS: "Documents are still being uploaded",
  // Phase C12 (WP-0 §5): exports. The scope refusal is one answer whatever the cause (non-enumerating).
  EXPORT_SCOPE_NOT_AVAILABLE: "These records cannot be exported",
  EXPORT_PERMISSION_REQUIRED: "Export permission is required",
  EXPORT_SCOPE_TOO_LARGE: "This export is too large",
  EXPORT_FORMAT_NOT_AVAILABLE: "This format is not available for this selection",
  EXPORT_INTENT_NOT_AVAILABLE: "This kind of export is not available",
  EXPORT_LIMIT_REACHED: "You already have the maximum number of exports in progress",
  EXPORT_NOT_FOUND: "Export not found",
  EXPORT_NOT_READY: "The export is not ready yet",
  EXPORT_INVALIDATED: "The export is no longer available",
  EXPORT_EXPIRED: "The export has expired",
  EXPORT_DOWNLOAD_AUTHORIZATION_INVALID: "The download link is no longer valid",
  EXPORT_RESUME_REQUIRED: "This export was started in another session",
  EXPORT_STEP_IN_PROGRESS: "The export is already being processed",
  EXPORT_STEP_CONFLICT: "The export changed while it was processed",
  EXPORT_BUSY: "Another export submission is still being set up",
  EXPORT_SESSION_INVALID: "Your session ended or changed",
  EXPORT_SCOPE_CHANGED: "What you can export changed",
  EXPORT_AUTHORIZATION_REVOKED: "The export's authorization was withdrawn",
  EXPORT_PUBLICATION_CONFLICT: "The export could not be published",
  EXPORT_MANIFEST_REJECTED: "The export's contents could not be confirmed",
  EXPORT_FIELD_NOT_EXPORTABLE: "A selected field cannot be exported",
  EXPORT_NOT_CANCELLABLE: "The export has already ended",
  EXPORT_NOT_RETRYABLE: "This export cannot be retried",
  EXPORT_SELF_GRANT_REFUSED: "You cannot grant export permission to yourself",
  FIELD_NOT_EXPORTABLE: "A field cannot be exported with all readable fields",
  PB08_STEP_UP_NOT_AVAILABLE: "Passkey confirmation is not available yet",
  IDEMPOTENCY_KEY_REQUIRED: "The request could not be sent safely",
  IDEMPOTENCY_KEY_REUSED: "This request was already submitted with different details",
};

/** Maps a coordinator failure into safe, user-facing copy. Internal details stay in the correlation id only. */
export function presentError(error: unknown): PresentedError {
  if (error instanceof OperationError) {
    const code = error.errorCode;
    const status = error.status;
    const kind: PresentedError["kind"] = status === 401 ? "session-expired" : status === 403 ? "access-denied" : status === 404 ? "not-found" : status === 409 || status === 412 || status === 428 ? "conflict" : status === 400 || status === 422 ? "validation" : status === 503 || status === 0 ? "unavailable" : "other";
    return { code, status, title: titles[code] ?? (kind === "unavailable" ? "The service is temporarily unavailable" : "The request failed"), detail: error.problem?.detail ?? error.message, correlationId: error.correlationId, fieldKeys: Array.isArray(error.problem?.field_keys) ? error.problem.field_keys.filter((key): key is string => typeof key === "string") : [], kind };
  }
  return { code: "UNKNOWN", status: 0, title: "Something went wrong", detail: error instanceof Error ? error.message : String(error), correlationId: undefined, fieldKeys: [], kind: "other" };
}
