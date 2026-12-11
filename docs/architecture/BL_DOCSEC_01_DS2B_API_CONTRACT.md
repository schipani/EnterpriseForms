# BL-DOCSEC-01 DS-2b — Business API contract for Protected document security (agreed interface)

Status: agreed between backend (main) and the two UI specialists on 2026-12-10. The generated client (`packages/api-client`) is regenerated from the
compiled OpenAPI; a UI branch may code against these shapes and rebase onto the backend branch for the real generated types. Names below are wire
names (camelCase JSON). Nothing here weakens an Authority decision: the business API passes Authority refusals through as RFC 9457 Problem Details
with the Authority's stable `code`.

## 1. Rules for every PIN-bearing surface
* A PIN (6–12 digits) is accepted only in a request body, never in a URL, header, upload-session row, idempotency digest, log, telemetry, query cache,
  localStorage/sessionStorage or React state beyond the dialog's own controlled input (cleared on close, success or failure).
* Remaining attempts are never disclosed. Failure messages are generic (`DOCUMENT_PIN_FAILED`); lockout shows only `callerLockedOutUntil`.
* A requested Protected document that cannot be protected FAILS the upload; it never becomes Secured silently.

## 2. Endpoints (business API, `/api/v1`)
| Method and path | Body / headers | Result |
|---|---|---|
| `GET /form-records/{formRecordId}/documents/{fileAttachmentId}/pin/state` | | `DocumentPinStateResponse` (ETag = registrationRevision) |
| `POST .../pin/verify` | `{ documentPin, unlockLifetimeMinutes? (5,15,30) }` | `{ unlockExpiresOn }` — session-bound unlock |
| `POST .../pin/protect` | `{ documentPin, changeReason?, useDevelopmentStepUp? }`, `If-Match: registrationRevision` | `DocumentPinStateResponse` — Secured → Protected |
| `POST .../pin/change` | same | `DocumentPinStateResponse` |
| `POST .../pin/remove` | `{ changeReason?, useDevelopmentStepUp? }`, `If-Match` | `DocumentPinStateResponse` — Protected → Secured |
| `POST .../pin/readmit` | `{ userId, changeReason?, useDevelopmentStepUp? }`, `If-Match` | `DocumentPinStateResponse` |
| `POST /uploads` (existing begin) | adds `documentPin?` (only with `requestedDocumentSecurityLevel: "Protected"`) | existing `UploadSessionResponse` + `documentSecurityLevel` |
| `GET /form-records/{id}/documents` and `/{fileAttachmentId}` (existing) | | summaries gain only `documentSecurityLevel`; unlock, expiry, lockout and block state come from `GET .../pin/state` |
| `GET .../download` (existing) | | a locked Protected document answers 403 `DOCUMENT_PIN_REQUIRED` |
| `GET/PUT /organization/document-security-policy`, `POST .../impact-preview` (existing) | | `availableDocumentSecurityLevels` now includes `Protected` when the deployment and the organization's K_pin allow it |

`DocumentPinStateResponse { documentSecurityLevel: "Secured"|"Protected", pinProtectionState: "Active"|"PinResetRequired"|"Removed"|null,
registrationRevision, canManagePin, callerUnlockExpiresOn?, callerLockedOutUntil?, callerBlocked }`.

## 3. Error codes (Problem Details `code`)
`DOCUMENT_PIN_FAILED`, `DOCUMENT_PIN_LOCKED`, `DOCUMENT_PIN_USER_BLOCKED`, `DOCUMENT_PIN_RESET_REQUIRED`, `DOCUMENT_PIN_SERVICE_UNAVAILABLE`,
`DOCUMENT_PIN_SERVICE_BUSY`, `DOCUMENT_PIN_CHANGED`, `DOCUMENT_PIN_CREATION_LIMIT`, `DOCUMENT_PIN_MISSING`, `DOCUMENT_PIN_REQUIRED`, `DOCUMENT_NOT_PROTECTED`,
`DOCUMENT_ALREADY_PROTECTED`, `DOCUMENT_REGISTRATION_REVISION_STALE`, `DOCUMENT_UNLOCK_LIFETIME_INVALID`, `DOCUMENT_PIN_USER_NOT_BLOCKED`, plus PIN rule codes
(`DOCUMENT_PIN_FORMAT_INVALID`, `DOCUMENT_PIN_ALL_SAME_DIGITS`, `DOCUMENT_PIN_SEQUENTIAL`, `DOCUMENT_PIN_REPEATED_PATTERN`, `DOCUMENT_PIN_DATE_SHAPED`,
`DOCUMENT_PIN_TOO_COMMON`) and the existing `DOCUMENT_SECURITY_*` codes. Every code needs an en and fr catalogue entry (Canadian French, glossary rules).

## 4. Surfaces and owners
* Main (backend): everything in §2, the Protected activation safeguard, contracts, generated client, Docker acceptance stack.
* Agent 2 (organization / designer / documents): organization settings card, Designer field settings, upload dialog (level + PIN), PIN dialogs
  (create/protect, unlock, change, remove, readmit), document badges, PIN management panel, download unlock flow.
* Agent 3 (lifecycle): export withheld inventory and counts, partial-import acknowledgement, Platform Console offboarding exclusion inventory and the
  two-approver destruction acknowledgement, browser acceptance (Playwright against the isolated acceptance stack only).
