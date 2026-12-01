# C14 handoff — business API error codes and reasons (L-BE-TEXT)

Owner: lane **L-BE-TEXT** (C14 design `docs/architecture/PHASE_C14_WP0_LOCALIZATION_PROPOSAL.md` §3.3, §10; OD-C14-12 B). Consumer:
**L-I18N**, which writes an `en` and a `fr` catalog entry for every code and every reason listed here. Codes emitted only by the
`FormDefinitions` and `FormDesigner` features are listed by L-BE-FORMS in `be-forms-codes.md`.

The coverage source scan `tests/features/EnterpriseForms.Api.ContractTests/C14TextCoverageScanTests.cs` fails when a code or a reason
emitted by the business API (outside FormDefinitions/FormDesigner), a framework Problem Details code, or an Authority code the
business API passes through is missing from this table, or when a reason's parameters differ from the row.

## Wire contract (RFC 9457, additive)

- `title` — the stable **code** (unchanged; the client classifies by it). `status` and `type` unchanged.
- `reason` — optional stable **sub-code** (upper snake case) refining the code; absent until a site carries one (phase 2 adds them
  to every site).
- `reason_parameters` — optional object of typed safe parameters by camelCase name; values are JSON strings, integers or booleans.
  Parameter types: `number` (integer), `boolean`, `key` (designer key or `groupKey[n].fieldKey` path), `code` (structured code,
  language tag, preset key), `id` (uuid). Never free text, user values, exception text or protected values; a string that is not
  of its type's shape is dropped by the server, so the client tolerates a missing parameter.
- `detail` — English diagnostic only (logs, support); never displayed when the catalog has the code; never exception text.
- Existing extensions are unchanged: `correlation_id`, `field_keys`, `retryable`, `unavailable_reason`, `limit_kind`,
  `unavailable_options`, `command_id`, `command_status`.
- Framework-produced problems (binding/JSON 400, antiforgery 400, 401, 403, 404, 405, 413, 415, 429, unhandled 500 and any other
  bodiless status) carry the codes marked "framework" below with a fixed generic `detail`, `correlation_id` and `traceId`.

## Raising a reason (C#)

```csharp
throw new BusinessException("VALIDATION_FAILED", 422, "the label exceeds 200 characters")
{
    FieldKeys = [fieldKey],
    Reason = ErrorReason.Of("LABEL_TOO_LONG").Key("fieldKey", fieldKey).Number("maxLength", 200),
};
```

Adders: `Number(name, long)`, `Boolean(name, bool)`, `Key(name, string)`, `Code(name, string)`, `Identifier(name, Guid)`. Add a row
for every new reason (code, reason, parameters as `name:type`, English meaning, owner lane). Write `ErrorReason.Of("…")` and its
adders as one fluent expression with literal names so the scan can read them.

## Codes and reasons

Rows with reason `—` are code-level entries (the title). "Authority pass-through" codes are produced by the Authorization Authority
and relayed unchanged by the business API (title = the Authority's code); they need catalog entries like business codes. English
meanings are the web app's current English titles where it has one, else the server's diagnostic sentence (to be polished by L-I18N).

| Code | Reason | Parameters | English meaning | Owner lane |
|---|---|---|---|---|
| `ACCESS_REQUEST_ALREADY_OPEN` | — | — | You already have an open request for this record | L-BE-TEXT (Sharing) |
| `ACCESS_REQUEST_APPROVAL_PENDING` | — | — | An approval of this request is still pending | L-BE-TEXT (Sharing) |
| `ACCESS_REQUEST_LIMIT_REACHED` | — | — | You have submitted the maximum number of access requests for the last 30 days | L-BE-TEXT (Sharing) |
| `ACCESS_REQUEST_NOT_FOUND` | — | — | Access request not found | L-BE-TEXT (Sharing) |
| `ACCESS_REQUEST_NOT_NEEDED` | — | — | You own this record | L-BE-TEXT (Sharing) |
| `ACCESS_REQUEST_NOT_OPEN` | — | — | This access request is no longer open | L-BE-TEXT (Sharing) |
| `ACCESS_REQUEST_SHARE_MISMATCH` | — | — | The share to update is not the requester's share on this record | L-BE-TEXT (Sharing) |
| `ACTOR_NOT_BOUND` | — | — | Actor is not bound to the organization | Authority pass-through (AuthorityErrorCodes) |
| `AMBIGUOUS_RELATIONSHIP` | — | — | Ambiguous relationship | L-BE-TEXT (Imports) |
| `APPROVAL_STATEMENT_CHANGED` | — | — | The onboarding request no longer matches its frozen statement | Authority pass-through (AuthorityErrorCodes) |
| `ARCHIVE_UNAVAILABLE` | — | — | Archive unavailable | Authority pass-through (AuthorityErrorCodes) |
| `AUDIT_DELIVERY_FAILED` | — | — | The audit page could not be read; nothing was served | L-BE-TEXT (Audit) |
| `AUDIT_EVIDENCE_BUSY` | — | — | Audit access could not be recorded right now; nothing was served — try again | L-BE-TEXT (Audit); Authority pass-through (AuthorityErrorCodes) |
| `AUDIT_EVIDENCE_UNAVAILABLE` | — | — | Audit access could not be recorded; nothing was served | L-BE-TEXT (Audit); Authority pass-through (AuthorityErrorCodes) |
| `AUDIT_VIEW_FORBIDDEN` | — | — | The audit explorer is available to Security Auditors | L-BE-TEXT (Audit); Authority pass-through (AuthorityErrorCodes) |
| `AUTHORITY_ERROR` | — | — | Authority error | L-BE-TEXT (Common) |
| `AUTHORITY_GATE_CLOSED` | — | — | The authorization authority is not ready for this organization; audit is unavailable | L-BE-TEXT (Audit) |
| `AUTHORITY_NOT_READY` | — | — | Access is being updated | L-BE-TEXT (Exports, Imports); Authority pass-through (AuthorityErrorCodes) |
| `AUTHORITY_RESPONSE_INVALID` | — | — | The Authority's export authorization did not match the request | L-BE-TEXT (Exports, Imports, Search) |
| `AUTHORITY_UNAVAILABLE` | — | — | The authorization authority is unavailable | L-BE-TEXT (Audit, Common, Exports, FormDesigner, FormRecords, Imports, Search) |
| `AUTHORIZATION_STATE_CHANGED` | — | — | Access changed while this was loading | L-BE-TEXT (Common, Exports, FormRecords) |
| `BRANDING_REVISION_CONFLICT` | — | — | Branding changed since you loaded it | L-BE-TEXT (Organizations) |
| `BUILDER_NOT_CONFIGURED` | — | — | No search-index builder credential is configured for this host | L-BE-TEXT (Common) |
| `CANDIDATE_MISMATCH` | — | — | Authority prepared a different operation than the staged candidate | L-BE-TEXT (FormRecords); Authority pass-through (AuthorityErrorCodes) |
| `CHANGE_AFFECTS_OTHER_FIELDS` | — | — | This change would affect fields you cannot change | L-BE-TEXT (FormRecords) |
| `CHANGE_NOT_PERMITTED` | — | — | This change is not permitted with your access | L-BE-TEXT (FormRecords) |
| `CHILD_RECORD_OWNERSHIP_FOLLOWS_PARENT` | — | — | A child record is owned through its parent; transfer the parent record, or unlink the child first | Authority pass-through (AuthorityErrorCodes) |
| `CLEAR_NOT_PERMITTED` | — | — | A shared value can be changed but not cleared | L-BE-TEXT (FormRecords) |
| `CLIENT_ENVELOPE_CAPABILITY_INSUFFICIENT` | — | — | Client envelope capability insufficient | Authority pass-through (AuthorityErrorCodes) |
| `COMMAND_KIND_NOT_IMPLEMENTED` | — | — | Command kind not implemented | Authority pass-through (AuthorityErrorCodes) |
| `COMMAND_PENDING` | — | — | The authority is still applying a security change | L-BE-TEXT (Api) |
| `COMMAND_REJECTED` | — | — | Command rejected | L-BE-TEXT (Common, Teams) |
| `CONFLICT` | — | — | The request conflicts with the current state (409) | L-BE-TEXT (framework) |
| `CONTENT_ACCEPTANCE_FLOOR_NOT_ENFORCED` | — | — | Content writes are refused: the required content acceptance floor is not verified; operator recovery is required | Authority pass-through (AuthorityErrorCodes) |
| `CONTENT_DATA_KEY_LEDGER_NOT_ENFORCED` | — | — | Content writes that use the data-key ledger are refused: the ledger is not verified; operator recovery is required | Authority pass-through (AuthorityErrorCodes) |
| `CONTENT_REVISION_CONFLICT` | — | — | Someone else changed this record | L-BE-TEXT (Documents, FormRecords); Authority pass-through (AuthorityErrorCodes) |
| `CONTENT_TYPE_NOT_ALLOWED` | — | — | This file type is not allowed here | L-BE-TEXT (Documents, Imports) |
| `CONTINUATION_INVALIDATED` | — | — | Continuation token invalidated by an authorization revision change; restart from the first page | Authority pass-through (AuthorityErrorCodes) |
| `CONTRIBUTOR_WRITES_DISABLED` | — | — | Changing shared fields is not enabled | L-BE-TEXT (FormRecords); Authority pass-through (AuthorityErrorCodes) |
| `CSRF_TOKEN_INVALID` | — | — | Your session token is stale; reload the page | L-BE-TEXT (framework); L-BE-TEXT (Api) |
| `CURRENT_SNAPSHOT_MISMATCH` | — | — | ACCEPTED_STATE_INCONSISTENT | Authority pass-through (AuthorityErrorCodes) |
| `CURSOR_INVALID` | — | — | This page of the list has expired | L-BE-TEXT (Audit, Common, FormRecords); Authority pass-through (AuthorityErrorCodes) |
| `CURSOR_SCOPE_MISMATCH` | — | — | This page belongs to different filters | L-BE-TEXT (Common, FormRecords) |
| `DATA_KEY_BINDING_MISMATCH` | — | — | The operation's Envelope v2 data keys disagree with the data-key ledger; the operation was aborted | Authority pass-through (AuthorityErrorCodes) |
| `DATA_KEY_LEDGER_INVARIANT_VIOLATED` | — | — | The data-key ledger refused the write; the operation was not accepted | Authority pass-through (AuthorityErrorCodes) |
| `DELEGATED_ASSERTION_NOT_ACCEPTED` | — | — | This endpoint never acts for a user | Authority pass-through (AuthorityErrorCodes) |
| `DELEGATION_DEPTH_EXCEEDED` | — | — | Delegation would exceed the organization's maximum depth | Authority pass-through (AuthorityErrorCodes) |
| `DEPENDENT_OPTION_INVALID` | — | — | A choice does not fit the selected parent value | L-BE-TEXT (FormRecords, Imports) |
| `DEVELOPMENT_LOGIN_DISABLED` | — | — | Development login is not available in this environment | L-BE-TEXT (Api) |
| `DOCUMENT_CONTENT_MISSING` | — | — | The stored content of this document is missing; nothing was released and the problem was reported | L-BE-TEXT (Documents) |
| `DOCUMENT_DIGEST_MISMATCH` | — | — | Document digest mismatch | L-BE-TEXT (Exports) |
| `DOCUMENT_DUPLICATED` | — | — | Document duplicated | L-BE-TEXT (Exports) |
| `DOCUMENT_NOT_PERMITTED` | — | — | Document not permitted | L-BE-TEXT (Imports) |
| `DOCUMENT_REJECTED` | — | — | The document did not pass scanning | L-BE-TEXT (Documents, Imports) |
| `DOCUMENT_REPLACE_REQUIRES_OWNER_GRANT` | — | — | Only a share granted directly by the record owner may allow replacing a document | Authority pass-through (AuthorityErrorCodes) |
| `DOCUMENT_REPLACE_SHARE_AMBIGUOUS` | — | — | More than one share authorizes this replacement; the share it extends must be unique | Authority pass-through (AuthorityErrorCodes) |
| `DOCUMENT_VERSION_EVIDENCE_UNAVAILABLE` | — | — | The attachment has no verified version evidence yet; it can be shared after the record's next accepted change | Authority pass-through (AuthorityErrorCodes) |
| `DOCUMENT_VERSION_SUPERSEDED` | — | — | Another version of this document was accepted after this upload was processed; upload it again | L-BE-TEXT (Documents) |
| `DUPLICATE_EXCLUDED` | — | — | Duplicate excluded | L-BE-TEXT (Imports) |
| `EDIT_LAYOUT_CHANGED` | — | — | The form layout this record is edited with has changed; reload the record and try again | L-BE-TEXT (FormRecords) |
| `EDIT_LAYOUT_UNAVAILABLE` | — | — | The form version this record is edited with is not available; nothing was changed | L-BE-TEXT (FormRecords) |
| `ENCRYPTION_UNAVAILABLE` | — | — | Encryption keys are unavailable; protected values cannot be written or read right now | L-BE-TEXT (Api, Exports, FormRecords, Imports, Organizations) |
| `EXCLUDED_BY_MAPPING` | — | — | Excluded by mapping | L-BE-TEXT (Imports) |
| `EXPORT_AUTHORIZATION_NOT_AVAILABLE` | — | — | The export authorization is not available | L-BE-TEXT (Exports); Authority pass-through (ExportErrorCodes) |
| `EXPORT_AUTHORIZATION_REVOKED` | — | — | The export's authorization was withdrawn | L-BE-TEXT (Exports); Authority pass-through (ExportErrorCodes) |
| `EXPORT_DOWNLOAD_AUTHORIZATION_INVALID` | — | — | The download link is no longer valid | L-BE-TEXT (Exports); Authority pass-through (ExportErrorCodes) |
| `EXPORT_EXPIRED` | — | — | The export has expired | L-BE-TEXT (Exports); Authority pass-through (ExportErrorCodes) |
| `EXPORT_FIELD_NOT_EXPORTABLE` | — | — | A selected field cannot be exported | L-BE-TEXT (Exports); Authority pass-through (ExportErrorCodes) |
| `EXPORT_FORMAT_NOT_AVAILABLE` | — | — | This format is not available for this selection | L-BE-TEXT (Exports); Authority pass-through (ExportErrorCodes) |
| `EXPORT_INTENT_NOT_AVAILABLE` | — | — | This kind of export is not available | L-BE-TEXT (Exports); Authority pass-through (ExportErrorCodes) |
| `EXPORT_INVALIDATED` | — | — | The export is no longer available | L-BE-TEXT (Exports) |
| `EXPORT_LIMIT_REACHED` | — | — | You already have the maximum number of exports in progress | L-BE-TEXT (Exports) |
| `EXPORT_MANIFEST_REJECTED` | — | — | The export's contents could not be confirmed | L-BE-TEXT (Exports); Authority pass-through (ExportErrorCodes) |
| `EXPORT_MANIFEST_SEAL_UNAVAILABLE` | — | — | The export manifest seal is not available | L-BE-TEXT (Exports); Authority pass-through (ExportErrorCodes) |
| `EXPORT_NOT_CANCELLABLE` | — | — | The export has already ended | L-BE-TEXT (Exports) |
| `EXPORT_NOT_FOUND` | — | — | Export not found | L-BE-TEXT (Exports) |
| `EXPORT_NOT_READY` | — | — | The export is not ready yet | L-BE-TEXT (Exports); Authority pass-through (ExportErrorCodes) |
| `EXPORT_NOT_RETRYABLE` | — | — | This export cannot be retried | L-BE-TEXT (Exports) |
| `EXPORT_PERMISSION_REQUIRED` | — | — | Export permission is required | L-BE-TEXT (Exports); Authority pass-through (ExportErrorCodes) |
| `EXPORT_PUBLICATION_CONFLICT` | — | — | The export could not be published | L-BE-TEXT (Exports); Authority pass-through (ExportErrorCodes) |
| `EXPORT_RECORD_SET_MISMATCH` | — | — | Export record set mismatch | L-BE-TEXT (Exports) |
| `EXPORT_RESUME_REQUIRED` | — | — | This export was started in another session | L-BE-TEXT (Exports); Authority pass-through (ExportErrorCodes) |
| `EXPORT_SCOPE_CHANGED` | — | — | What you can export changed | L-BE-TEXT (Exports); Authority pass-through (ExportErrorCodes) |
| `EXPORT_SCOPE_NOT_AVAILABLE` | — | — | These records cannot be exported | L-BE-TEXT (Exports); Authority pass-through (ExportErrorCodes) |
| `EXPORT_SCOPE_TOO_LARGE` | — | — | This export is too large | L-BE-TEXT (Exports); Authority pass-through (ExportErrorCodes) |
| `EXPORT_SELF_GRANT_REFUSED` | — | — | You cannot grant export permission to yourself | L-BE-TEXT (Exports); Authority pass-through (ExportErrorCodes) |
| `EXPORT_SESSION_INVALID` | — | — | Your session ended or changed | L-BE-TEXT (Exports); Authority pass-through (ExportErrorCodes) |
| `EXPORT_STEP_CONFLICT` | — | — | The export changed while it was processed | L-BE-TEXT (Exports) |
| `EXPORT_STEP_IN_PROGRESS` | — | — | The export is already being processed | L-BE-TEXT (Exports) |
| `FIELD_BOUND_TO_ANOTHER_FORM` | — | — | The field belongs to another form | Authority pass-through (AuthorityErrorCodes) |
| `FIELD_DECRYPTION_FAILED` | — | — | A protected value failed authenticated decryption; nothing was released | L-BE-TEXT (Api) |
| `FIELD_HIDDEN_BY_RULE` | — | — | A hidden field cannot be changed | L-BE-TEXT (FormRecords, Imports) |
| `FIELD_IN_REPEATING_GROUP` | — | — | Field in repeating group | L-BE-TEXT (Sharing) |
| `FIELD_NOT_EXPORTABLE` | — | — | A field cannot be exported with all readable fields | L-BE-TEXT (Exports) |
| `FIELD_NOT_IMPORTABLE` | — | — | Field not importable | L-BE-TEXT (Imports) |
| `FIELD_NOT_IN_TARGET_VERSION` | — | — | Field not in target version | L-BE-TEXT (Imports) |
| `FIELD_PROTECTION_CHANGED` | — | — | FIELD_PROTECTION_CHANGED: the field now requires application encryption; rebuild the change against the current field protection | Authority pass-through (AuthorityErrorCodes) |
| `FIELD_PROTECTION_MIGRATION_PENDING` | — | — | This field's protection is being updated; try again later | L-BE-TEXT (FormRecords) |
| `FIELD_READ_ONLY` | — | — | A read-only field cannot be changed | L-BE-TEXT (FormRecords, Imports) |
| `FIELD_SEARCH_NOT_ELIGIBLE` | — | — | OPERATOR_NOT_APPLICABLE | Authority pass-through (AuthorityErrorCodes) |
| `FILE_COUNT_EXCEEDED` | — | — | This collection already holds the maximum number of files | L-BE-TEXT (Documents, Imports) |
| `FILE_TOO_LARGE` | — | — | The file is larger than this collection allows | L-BE-TEXT (Documents, Imports) |
| `FORBIDDEN` | — | — | You do not have permission for this action | L-BE-TEXT (framework); L-BE-TEXT (Common, Documents, FormDefinitions, FormDesigner, FormRecords, Identity, Imports, Organizations, Search, SecurityOperations); Authority pass-through (AuthorityErrorCodes) |
| `FORM_NOT_IMPORTABLE` | — | — | Form not importable | L-BE-TEXT (Imports) |
| `FORM_NOT_PUBLISHED` | — | — | The form has no published version | L-BE-TEXT (FormRecords, Imports) |
| `FORM_PUBLICATION_ABANDONMENT_UNVERIFIED` | — | — | Form publication abandonment unverified | Authority pass-through (AuthorityErrorCodes) |
| `FORM_PUBLICATION_NOT_PENDING` | — | — | This publication is not the form's pending publication | Authority pass-through (AuthorityErrorCodes) |
| `FORM_PUBLICATION_PENDING` | — | — | Form publication pending | Authority pass-through (AuthorityErrorCodes) |
| `FORM_VERSION_UNTRUSTED` | — | — | A version with this number or a later one is already registered | Authority pass-through (AuthorityErrorCodes) |
| `GENERATION_DEADLINE_PASSED` | — | — | Generation deadline passed | L-BE-TEXT (Exports) |
| `GROUP_ADD_NOT_ALLOWED` | — | — | Group add not allowed | L-BE-TEXT (FormRecords, Imports) |
| `GROUP_OCCURRENCE_COUNT` | — | — | Group occurrence count | L-BE-TEXT (FormRecords, Imports) |
| `GROUP_REMOVE_NOT_ALLOWED` | — | — | Group remove not allowed | L-BE-TEXT (FormRecords) |
| `GROUP_REORDER_NOT_ALLOWED` | — | — | Group reorder not allowed | L-BE-TEXT (FormRecords) |
| `HISTORIC_KEY_UNAVAILABLE` | — | — | A key needed to read this version is not available; nothing was restored | L-BE-TEXT (FormRecords) |
| `HISTORIC_VERSION_UNVERIFIABLE` | — | — | This version can't be verified with the keys that are accepted now | L-BE-TEXT (FormRecords) |
| `IDEMPOTENCY_CONFLICT` | — | — | This request was already submitted with different details | L-BE-TEXT (FormRecords, Imports); Authority pass-through (AuthorityErrorCodes) |
| `IDEMPOTENCY_KEY_REUSED` | — | — | This request was already submitted with different details | L-BE-TEXT (Exports, Imports, Sharing, Teams) |
| `IDENTITY_ALREADY_BOUND` | — | — | This person is already a member | Authority pass-through (AuthorityErrorCodes) |
| `IDENTITY_NOT_ALLOWED` | — | — | This identity cannot be added to the organization | L-BE-TEXT (Identity); Authority pass-through (AuthorityErrorCodes) |
| `IMPORT_APPROVAL_INVALID` | — | — | Owner_subject_kind User (no team) or Team (with owner_team_id) | L-BE-TEXT (Imports); Authority pass-through (ImportErrorCodes) |
| `IMPORT_ARCHIVE_INVALID` | — | — | Import archive invalid | L-BE-TEXT (Imports) |
| `IMPORT_ARCHIVE_ORGANIZATION_MISMATCH` | — | — | The archive was exported from another organization | L-BE-TEXT (Imports) |
| `IMPORT_ARCHIVE_REQUESTER_MISMATCH` | — | — | The archive was exported by another user | L-BE-TEXT (Imports) |
| `IMPORT_ARCHIVE_SIGNATURE_INVALID` | — | — | The export key pins are not available | L-BE-TEXT (Imports) |
| `IMPORT_AUTHORIZATION_CONFLICT` | — | — | The job already has an approval with other inputs; a new dry run and approval need a new job | L-BE-TEXT (Imports); Authority pass-through (ImportErrorCodes) |
| `IMPORT_AUTHORIZATION_NOT_AVAILABLE` | — | — | The import authorization is not available | L-BE-TEXT (Imports); Authority pass-through (ImportErrorCodes) |
| `IMPORT_AUTHORIZATION_REPOINTED` | — | — | Import authorization repointed | L-BE-TEXT (Imports) |
| `IMPORT_AUTHORIZATION_REVOKED` | — | — | The import authorization was revoked | L-BE-TEXT (Imports); Authority pass-through (ImportErrorCodes) |
| `IMPORT_BATCH_INVALID` | — | — | The registration batch was refused | L-BE-TEXT (Imports); Authority pass-through (ImportErrorCodes) |
| `IMPORT_CANCEL_REFUSED` | — | — | Import cancel refused | L-BE-TEXT (Imports) |
| `IMPORT_CATALOG_CHANGED` | — | — | Import catalog changed | L-BE-TEXT (Imports) |
| `IMPORT_CHUNK_INVALID` | — | — | Chunks are numbered from 1 and hold 1 byte to 4 MiB | L-BE-TEXT (Imports) |
| `IMPORT_CONTENT_NOT_AUTHORIZED` | — | — | The record was registered by an import whose authorization is not live for this actor | L-BE-TEXT (Imports); Authority pass-through (ImportErrorCodes) |
| `IMPORT_CREATION_FINGERPRINT_MISMATCH` | — | — | Import creation fingerprint mismatch | L-BE-TEXT (Imports) |
| `IMPORT_CSV_SHAPE_UNSUPPORTED` | — | — | Import csv shape unsupported | L-BE-TEXT (Imports) |
| `IMPORT_DIGEST_MISMATCH` | — | — | Import digest mismatch | L-BE-TEXT (Imports) |
| `IMPORT_DOCUMENT_EVIDENCE_MISMATCH` | — | — | Import document evidence mismatch | L-BE-TEXT (Imports) |
| `IMPORT_DOCUMENT_PROCESSING_FAILED` | — | — | A document of the import could not be processed; the import stopped and reports what was committed | L-BE-TEXT (Imports) |
| `IMPORT_DOCUMENT_TAMPERED` | — | — | Import document tampered | L-BE-TEXT (Imports) |
| `IMPORT_DRY_RUN_STALE` | — | — | Import dry run stale | L-BE-TEXT (Imports) |
| `IMPORT_DUPLICATES_UNRESOLVED` | — | — | Choose how each duplicate collision is handled before approving | L-BE-TEXT (Imports) |
| `IMPORT_DUPLICATE_DETECTED` | — | — | Import duplicate detected | L-BE-TEXT (Imports) |
| `IMPORT_DUPLICATE_HELD_BY_STOPPED_IMPORT` | — | — | Import duplicate held by stopped import | L-BE-TEXT (Imports) |
| `IMPORT_DUPLICATE_IN_ACTIVE_IMPORT` | — | — | Import duplicate in active import | L-BE-TEXT (Imports) |
| `IMPORT_DUPLICATE_MAC_KEY_TAMPERED` | — | — | Import duplicate mac key tampered | L-BE-TEXT (Imports) |
| `IMPORT_EXPIRED` | — | — | The import authorization expired | L-BE-TEXT (Imports); Authority pass-through (ImportErrorCodes) |
| `IMPORT_FORMAT_UNSUPPORTED` | — | — | The source format is not identified | L-BE-TEXT (Imports) |
| `IMPORT_FORM_VERSION_CHANGED` | — | — | The form was published again since the import was approved | L-BE-TEXT (FormRecords, Imports); Authority pass-through (ImportErrorCodes) |
| `IMPORT_FORM_VERSION_NOT_REGISTERED` | — | — | The form's current version has no Authority-registered publication | L-BE-TEXT (Imports); Authority pass-through (ImportErrorCodes) |
| `IMPORT_IDENTIFIER_SPOOFED` | — | — | A relationship key is confusable with a relationship of the form | L-BE-TEXT (Imports) |
| `IMPORT_ITEM_NOT_APPROVED` | — | — | A batch item is not an approved item of this import authorization | L-BE-TEXT (Imports); Authority pass-through (ImportErrorCodes) |
| `IMPORT_ITEM_REFUSED` | — | — | Import item refused | L-BE-TEXT (Imports) |
| `IMPORT_LAYOUT_TAMPERED` | — | — | Import layout tampered | L-BE-TEXT (Imports) |
| `IMPORT_LIMIT_EXCEEDED` | — | — | The source exceeds the maximum import size | L-BE-TEXT (Imports) |
| `IMPORT_LIMIT_REACHED` | — | — | You already have the maximum number of imports in progress | L-BE-TEXT (Imports) |
| `IMPORT_MAPPING_INVALID` | — | — | The stored mapping is not readable | L-BE-TEXT (Imports) |
| `IMPORT_MAPPING_REQUIRED` | — | — | Map the source before the dry run | L-BE-TEXT (Imports) |
| `IMPORT_NOTHING_TO_IMPORT` | — | — | The dry run found no item that can be imported | L-BE-TEXT (Imports) |
| `IMPORT_NOT_CANCELLABLE` | — | — | The import has already ended | L-BE-TEXT (Imports) |
| `IMPORT_NOT_FOUND` | — | — | Import not found | L-BE-TEXT (Imports) |
| `IMPORT_OWNER_CLAIM_IGNORED` | — | — | Import owner claim ignored | L-BE-TEXT (Imports) |
| `IMPORT_OWNER_CLAIM_MAPPING_REFUSED` | — | — | An owner, team, share, role or identifier column can only be marked Do not import | L-BE-TEXT (Imports) |
| `IMPORT_OWNER_NOT_AVAILABLE` | — | — | The owner team is not a team of which the importer is an active member | L-BE-TEXT (Imports); Authority pass-through (ImportErrorCodes) |
| `IMPORT_PARENT_MISSING` | — | — | Import parent missing | L-BE-TEXT (Imports) |
| `IMPORT_PARENT_NOT_REGISTERED` | — | — | A child's parent item is not registered under this import authorization yet | L-BE-TEXT (Imports); Authority pass-through (ImportErrorCodes) |
| `IMPORT_PARTS_TAMPERED` | — | — | Import parts tampered | L-BE-TEXT (Imports) |
| `IMPORT_PART_MISSING` | — | — | Import part missing | L-BE-TEXT (Imports) |
| `IMPORT_PERMISSION_REQUIRED` | — | — | Import_records and create_record are required on every form of the import | L-BE-TEXT (Imports); Authority pass-through (ImportErrorCodes) |
| `IMPORT_RECORD_ID_UNAVAILABLE` | — | — | A derived record id is already registered or reserved by another import | L-BE-TEXT (Imports); Authority pass-through (ImportErrorCodes) |
| `IMPORT_REPORT_INTEGRITY_FAILED` | — | — | The stored report failed integrity verification; nothing was released and the problem was reported | L-BE-TEXT (Imports) |
| `IMPORT_REPORT_NOT_READY` | — | — | This report is not available | L-BE-TEXT (Imports) |
| `IMPORT_RESUME_REQUIRED` | — | — | The import is bound to another session; rebind it here | L-BE-TEXT (Imports); Authority pass-through (ImportErrorCodes) |
| `IMPORT_SCAN_PENDING` | — | — | The malware scanner is unavailable; the dry run is retryable | L-BE-TEXT (Imports) |
| `IMPORT_SELF_GRANT_REFUSED` | — | — | A Security Administrator cannot grant import permission to themselves | L-BE-TEXT (Imports); Authority pass-through (ImportErrorCodes) |
| `IMPORT_SESSION_INVALID` | — | — | The session ended; sign in again | L-BE-TEXT (Imports); Authority pass-through (ImportErrorCodes) |
| `IMPORT_SOURCE_INCOMPLETE` | — | — | The received chunks do not form the declared source | L-BE-TEXT (Imports) |
| `IMPORT_SOURCE_MALFORMED` | — | — | A child record precedes its parent | L-BE-TEXT (Imports) |
| `IMPORT_SOURCE_REJECTED` | — | — | The source did not scan clean | L-BE-TEXT (Imports) |
| `IMPORT_STATE_INVALID` | — | — | The source of this import is already complete | L-BE-TEXT (Imports) |
| `IMPORT_STEP_CONFLICT` | — | — | The import changed while the dry run ran; run it again | L-BE-TEXT (Imports) |
| `IMPORT_STEP_IN_PROGRESS` | — | — | Another step of this import is running; try again shortly | L-BE-TEXT (Imports) |
| `IMPORT_TREE_TOO_DEEP` | — | — | Import tree too deep | L-BE-TEXT (Imports) |
| `INCIDENT_MODIFIED_CONCURRENTLY` | — | — | Someone else changed this incident; reload it and try again | L-BE-TEXT (SecurityOperations) |
| `INCIDENT_SUPERSEDED` | — | — | A newer open incident exists for the same problem ( | L-BE-TEXT (SecurityOperations) |
| `INDEX_DUPLICATED` | — | — | Index duplicated | L-BE-TEXT (Exports) |
| `INDEX_INCOMPLETE` | — | — | Index incomplete | L-BE-TEXT (Exports) |
| `INTEGRITY_QUARANTINE` | — | — | Integrity quarantine | Authority pass-through (AuthorityErrorCodes) |
| `INTEGRITY_VERIFICATION_FAILED` | — | — | Integrity verification failed | L-BE-TEXT (Documents, Exports, FormRecords, Imports); Authority pass-through (AuthorityErrorCodes) |
| `INTERNAL_ERROR` | — | — | The request could not be processed (unhandled server error, 500) | L-BE-TEXT (framework) |
| `INVALID_COMMAND` | — | — | Request body invalid | Authority pass-through (AuthorityErrorCodes) |
| `INVALID_COUNTRY` | — | — | The default country is not in the catalog (Europe is a region: choose a country) | L-BE-TEXT (Organizations) |
| `INVALID_CURSOR` | — | — | Cursor is not valid | L-BE-TEXT (Exports, Imports, Notifications, Sharing) |
| `INVALID_DATE_FORMAT` | — | — | The default date format preset is not in the catalog | L-BE-TEXT (Organizations, UserPreferences) |
| `INVALID_LANGUAGE` | — | — | The default language is not supported | L-BE-TEXT (Organizations, UserPreferences) |
| `INVALID_NUMBER_FORMAT` | — | — | The default number format preset is not in the catalog | L-BE-TEXT (Organizations, UserPreferences) |
| `INVALID_REQUEST` | — | — | The request is not valid | L-BE-TEXT (framework); L-BE-TEXT (Api, Audit, Dashboard, Documents, Exports, FormDefinitions, FormDesigner, FormRecords, Identity, Imports, Organizations, RelatedForms, SecurityOperations, Sharing, Teams, UserPreferences); Authority pass-through (AuthorityErrorCodes) |
| `INVALID_TIME_ZONE` | — | — | The default time zone is not a supported IANA zone | L-BE-TEXT (Organizations, UserPreferences) |
| `ITEM_IDENTITY_CHANGED` | — | — | Item identity changed | Authority pass-through (AuthorityErrorCodes) |
| `ITEM_IDENTITY_REUSED` | — | — | Item identity reused | Authority pass-through (AuthorityErrorCodes) |
| `KEY_UNAVAILABLE` | — | — | Organization integrity key unavailable | Authority pass-through (AuthorityErrorCodes) |
| `KIND_NOT_RECONCILABLE` | — | — | The command kind is not reconcilable | Authority pass-through (AuthorityErrorCodes) |
| `LAST_OWNER` | — | — | The last organization owner cannot be removed or disabled | Authority pass-through (AuthorityErrorCodes) |
| `LAST_SECURITY_ADMINISTRATOR` | — | — | The last Security Administrator cannot be removed or disabled | Authority pass-through (AuthorityErrorCodes) |
| `LAYOUT_VERSION_FOREIGN` | — | — | Layout version foreign | L-BE-TEXT (Exports) |
| `LAYOUT_VERSION_MISSING` | — | — | Layout version missing | L-BE-TEXT (Exports) |
| `LEGACY_ORGANIZATION_BOOTSTRAP_DISABLED` | — | — | The legacy organization bootstrap is restricted to approved development fixtures; create organizations through Platform Console onboarding | Authority pass-through (AuthorityErrorCodes) |
| `LIFECYCLE_STATE_CONFLICT` | — | — | The record's status changed | L-BE-TEXT (FormRecords) |
| `LIFECYCLE_TRANSITION_NOT_ALLOWED` | — | — | That action is not available for this record | L-BE-TEXT (FormRecords) |
| `LIMIT_EXCEEDED` | — | — | The request is larger than the system allows | Authority pass-through (AuthorityErrorCodes) |
| `LIST_CHANGED` | — | — | Access changed while you were browsing | L-BE-TEXT (FormRecords) |
| `LOOKUP_INVALID` | — | — | Enter a record reference such as REC-1A2B3C4D or a full record ID | L-BE-TEXT (FormRecords) |
| `MANAGER_AT_MAXIMUM_DEPTH` | — | — | Manager shares cannot be granted at depth three | Authority pass-through (AuthorityErrorCodes) |
| `MANIFEST_MISSING` | — | — | Manifest missing | L-BE-TEXT (Exports) |
| `MAPPING_INCOMPLETE` | — | — | Every source column must be mapped to a field or marked Do not import | L-BE-TEXT (Imports) |
| `MEMBERSHIP_REQUEST_CHANGED` | — | — | This request changed since you opened it | Authority pass-through (AuthorityErrorCodes) |
| `MEMBERSHIP_REQUEST_EXISTS` | — | — | A request for this person is already waiting for approval | Authority pass-through (AuthorityErrorCodes) |
| `MEMBERSHIP_REQUEST_EXPIRED` | — | — | This request expired; request the membership again | Authority pass-through (AuthorityErrorCodes) |
| `MEMBERSHIP_REQUEST_NOT_PENDING` | — | — | This request is no longer pending | Authority pass-through (AuthorityErrorCodes) |
| `MEMBERSHIP_STATE_CONFLICT` | — | — | The membership is already in that state | Authority pass-through (AuthorityErrorCodes) |
| `MEMBER_NOT_FOUND` | — | — | Member not found | L-BE-TEXT (Sharing) |
| `METHOD_NOT_ALLOWED` | — | — | The method is not allowed for this resource (405) | L-BE-TEXT (framework) |
| `NOTIFICATION_NOT_FOUND` | — | — | Notification not found | L-BE-TEXT (Notifications) |
| `NOT_ACCEPTABLE` | — | — | The requested response format is not available (406) | L-BE-TEXT (framework) |
| `NOT_FOUND` | — | — | Not found | L-BE-TEXT (framework); L-BE-TEXT (Audit, Common, Dashboard, Documents, FormDefinitions, FormDesigner, FormRecords, Identity, Imports, Organizations, RelatedForms, Search, SecurityOperations, Teams); Authority pass-through (AuthorityErrorCodes) |
| `NO_CHANGE` | — | — | There are no changes to save | L-BE-TEXT (FormRecords) |
| `NO_COMMITTED_CONTENT` | — | — | This record has no committed content yet | L-BE-TEXT (FormRecords, Sharing) |
| `NO_PENDING_APPROVAL` | — | — | You have no approval of this request to withdraw | Authority pass-through (AuthorityErrorCodes) |
| `OCCURRENCE_UNKNOWN` | — | — | Occurrence unknown | L-BE-TEXT (FormRecords) |
| `OPERATION_COMPLETED` | — | — | This operation is complete; checking again changes nothing | L-BE-TEXT (Teams) |
| `OPERATION_EXPIRED` | — | — | Prepared operation expired | Authority pass-through (AuthorityErrorCodes) |
| `OPERATION_NOT_COMMITTED` | — | — | The Authority never received this request; it is not sent again — start a new change | L-BE-TEXT (Teams) |
| `OPERATION_NOT_REVIEWABLE` | — | — | Only failed or anomalous operations are marked reviewed | L-BE-TEXT (Teams) |
| `OPERATION_RULES_OUTDATED` | — | — | The prepared operation was prepared under other content acceptance rules; start a fresh operation | Authority pass-through (AuthorityErrorCodes) |
| `OPERATION_STATE_INVALID` | — | — | Operation state invalid | Authority pass-through (AuthorityErrorCodes) |
| `OPERATOR_ALREADY_APPROVED` | — | — | You already approved this request; a different operator must give the other approval | Authority pass-through (AuthorityErrorCodes) |
| `OPERATOR_APPROVALS_NOT_INDEPENDENT` | — | — | The approvals must come from different approvers | Authority pass-through (AuthorityErrorCodes) |
| `OPERATOR_APPROVAL_INVALID` | — | — | Operator approval invalid | Authority pass-through (AuthorityErrorCodes) |
| `OPERATOR_CONFLICT_OF_INTEREST` | — | — | You are one of the proposed owners | Authority pass-through (AuthorityErrorCodes) |
| `OPERATOR_DUAL_CONTROL_UNAVAILABLE` | — | — | Dual-controlled operator approval is not available in this environment (production requires the privileged identity model) | Authority pass-through (AuthorityErrorCodes) |
| `OPERATOR_EVIDENCE_IDENTITY_MISMATCH` | — | — | Operator evidence identity mismatch | Authority pass-through (AuthorityErrorCodes) |
| `OPERATOR_EVIDENCE_INVALID` | — | — | Operator evidence invalid | Authority pass-through (AuthorityErrorCodes) |
| `OPERATOR_EVIDENCE_REPLAYED` | — | — | This evidence was already used once | Authority pass-through (AuthorityErrorCodes) |
| `OPERATOR_EVIDENCE_UNAVAILABLE` | — | — | Operators with Entra transaction-bound step-up evidence cannot be registered until PB-08 exists | Authority pass-through (AuthorityErrorCodes) |
| `OPERATOR_IDENTITY_EXISTS` | — | — | This identity or approval key is already registered (identities and keys are never reused) | Authority pass-through (AuthorityErrorCodes) |
| `OPERATOR_QUORUM_PRESENT` | — | — | Operator quorum present | Authority pass-through (AuthorityErrorCodes) |
| `OPERATOR_QUORUM_UNAVAILABLE` | — | — | Fewer than two operators are active, so no change can be confirmed; use the recovery ceremony | Authority pass-through (AuthorityErrorCodes) |
| `OPERATOR_STATE_CONFLICT` | — | — | The current signing version is not the expected version (nothing changed) | Authority pass-through (AuthorityErrorCodes) |
| `ORGANIZATION_ID_RESERVED` | — | — | This organization id is reserved by an onboarding request | Authority pass-through (AuthorityErrorCodes) |
| `ORGANIZATION_KEY_NOT_PROVISIONED` | — | — | The signing version is not provisioned and usable in the key provider | Authority pass-through (AuthorityErrorCodes) |
| `ORGANIZATION_NAME_CONFLICT` | — | — | Another open onboarding request uses this organization name | Authority pass-through (AuthorityErrorCodes) |
| `ORGANIZATION_ONBOARDING_EXPIRED` | — | — | The request's approval or key custody window has passed; create a new request | Authority pass-through (AuthorityErrorCodes) |
| `ORGANIZATION_ONBOARDING_NOT_PENDING` | — | — | The request does not carry two approvals by different operators | Authority pass-through (AuthorityErrorCodes) |
| `ORGANIZATION_ONBOARDING_UNAVAILABLE` | — | — | Organization onboarding is not available in this environment (no approved owner identity issuers; production needs verified owner identity control) | Authority pass-through (AuthorityErrorCodes) |
| `ORGANIZATION_OPTION_DISABLED` | — | — | A selected option is no longer available | L-BE-TEXT (FormRecords, Imports) |
| `ORGANIZATION_OWNERS_INSUFFICIENT` | — | — | Organization owners insufficient | Authority pass-through (AuthorityErrorCodes) |
| `ORGANIZATION_OWNER_IDENTITY_INVALID` | — | — | Every owner's issuer must be one of the approved organization identity issuers | Authority pass-through (AuthorityErrorCodes) |
| `ORGANIZATION_OWNER_ISSUER_MISMATCH` | — | — | All initial owners must come from the same identity issuer (the organization has one issuer) | Authority pass-through (AuthorityErrorCodes) |
| `ORGANIZATION_OWNER_IS_OPERATOR` | — | — | A Platform Operator identity can never be an initial owner | Authority pass-through (AuthorityErrorCodes) |
| `ORGANIZATION_OWNER_LIMIT` | — | — | The organization already has the maximum of 10 active owners; remove or disable an owner first | Authority pass-through (AuthorityErrorCodes) |
| `OWNER_APPROVAL_REQUIRED` | — | — | A second organization owner must approve this change | Authority pass-through (AuthorityErrorCodes) |
| `OWNER_RECOVERY_APPROVALS_INCOMPLETE` | — | — | Owner recovery approvals incomplete | Authority pass-through (AuthorityErrorCodes) |
| `OWNER_RECOVERY_CASE_EXISTS` | — | — | The organization already has an open recovery case | Authority pass-through (AuthorityErrorCodes) |
| `OWNER_RECOVERY_DECLARED_OWNER_ACTIVE` | — | — | An owner declared unavailable has signed in since the case was opened; the case is invalidated | Authority pass-through (AuthorityErrorCodes) |
| `OWNER_RECOVERY_EVIDENCE_REQUIRED` | — | — | Each owner declared unavailable needs a reason, a documented evidence reference (3 to 100 characters) and an evidence summary (10 to 500 characters); an assertion alone is not accepted | Authority pass-through (AuthorityErrorCodes) |
| `OWNER_RECOVERY_EXPIRED` | — | — | The case expired; open a new case | Authority pass-through (AuthorityErrorCodes) |
| `OWNER_RECOVERY_IDENTITY_CONFLICT` | — | — | A replacement identity is no longer what the case recorded (bound, unbound or disabled since); the case is invalidated | Authority pass-through (AuthorityErrorCodes) |
| `OWNER_RECOVERY_NOT_APPLICABLE` | — | — | The organization has two eligible owners; use the normal two-owner administration | Authority pass-through (AuthorityErrorCodes) |
| `OWNER_RECOVERY_NOT_OPEN` | — | — | Owner recovery not open | Authority pass-through (AuthorityErrorCodes) |
| `OWNER_RECOVERY_OBJECTED` | — | — | The case was objected to by the organization; recovery is blocked and a separately authorized resolution is needed | Authority pass-through (AuthorityErrorCodes) |
| `OWNER_RECOVERY_OWNER_SET_CHANGED` | — | — | The organization's owners changed since the case was opened; the case is invalidated | Authority pass-through (AuthorityErrorCodes) |
| `OWNER_RECOVERY_PROBATION` | — | — | Owners added by the same recovery case cannot do this for each other during the recovery safeguard period; another owner must | Authority pass-through (AuthorityErrorCodes) |
| `OWNER_RECOVERY_UNAVAILABLE` | — | — | Owner recovery is not available in this environment (production needs verified owner identity control, PB-08, and an independent review) | Authority pass-through (AuthorityErrorCodes) |
| `OWNER_RECOVERY_WAITING_PERIOD` | — | — | Owner recovery waiting period | Authority pass-through (AuthorityErrorCodes) |
| `OWNS_RECORDS` | — | — | The person still owns records | Authority pass-through (AuthorityErrorCodes) |
| `PARENT_NOT_IMPORTED` | — | — | Parent not imported | L-BE-TEXT (Imports) |
| `PARTS_NOT_CONTIGUOUS` | — | — | Parts not contiguous | L-BE-TEXT (Exports) |
| `PART_OBJECT_MISSING` | — | — | Part object missing | L-BE-TEXT (Exports) |
| `PB08_STEP_UP_NOT_AVAILABLE` | — | — | Passkey confirmation is not available yet | L-BE-TEXT (Exports) |
| `PLAINTEXT_ACKNOWLEDGEMENT_REQUIRED` | — | — | Some restored values were encrypted in that version and would now be stored without application encryption under the field's current policy; confirm this explicitly | L-BE-TEXT (FormRecords) |
| `PLATFORM_JOURNAL_ARCHIVE_PENDING` | — | — | An earlier platform event is not yet in the independent archive; retry shortly | Authority pass-through (AuthorityErrorCodes) |
| `PLATFORM_JOURNAL_BEHIND_ARCHIVE` | — | — | The platform journal is behind the independent archive (database restore or rollback); platform operations stay closed until the archived events are replayed | Authority pass-through (AuthorityErrorCodes) |
| `PLATFORM_JOURNAL_QUARANTINED` | — | — | The platform journal is quarantined ( | Authority pass-through (AuthorityErrorCodes) |
| `PLATFORM_JOURNAL_UNVERIFIABLE` | — | — | The independent archive cannot confirm that the platform journal is current | Authority pass-through (AuthorityErrorCodes) |
| `PLATFORM_OPERATION_REPLAYED` | — | — | This ceremony operation id was already used | Authority pass-through (AuthorityErrorCodes) |
| `PLATFORM_OPERATORS_UNAVAILABLE` | — | — | Platform operator decisions are not available in this environment (production requires PB-08 identity assurance, PIM and an independent review) | Authority pass-through (AuthorityErrorCodes) |
| `PLATFORM_OPERATOR_NOT_ACTIVE` | — | — | The signed-in identity is not an active Platform Operator | Authority pass-through (AuthorityErrorCodes) |
| `POLICY_REVISION_CONFLICT` | — | — | The policy was changed by someone else; reload | L-BE-TEXT (Organizations) |
| `PRECONDITION_FAILED` | — | — | The record changed since you loaded it | L-BE-TEXT (framework); L-BE-TEXT (Exports, Imports, Organizations, Sharing) |
| `PRECONDITION_REQUIRED` | — | — | The request must be conditional (If-Match required, 428) | L-BE-TEXT (framework); L-BE-TEXT (Exports, Imports, Sharing) |
| `PREDICATE_VALUE_ENCRYPTED` | — | — | A searched field holds an encrypted value on a record in scope | Authority pass-through (IndexedSearchErrorCodes) |
| `PREFERENCE_REVISION_CONFLICT` | — | — | Your preferences were changed elsewhere; reload | L-BE-TEXT (UserPreferences) |
| `PROFILE_REVISION_CONFLICT` | — | — | This profile was changed by someone else; reload it and try again | L-BE-TEXT (Identity) |
| `PROJECTION_DIVERGENCE` | — | — | Security command failed reconciliation; operator intervention required | L-BE-TEXT (Common, Teams); Authority pass-through (AuthorityErrorCodes) |
| `PROPOSAL_EXISTS` | — | — | The same change is already waiting for a second owner | Authority pass-through (AuthorityErrorCodes) |
| `PROPOSAL_EXPIRED` | — | — | This proposal expired; propose the change again | Authority pass-through (AuthorityErrorCodes) |
| `PROPOSAL_MISMATCH` | — | — | This proposal is for a different person or change | Authority pass-through (AuthorityErrorCodes) |
| `PROPOSAL_NOT_PENDING` | — | — | This proposal was already used | Authority pass-through (AuthorityErrorCodes) |
| `PUBLICATION_BINDING_MISMATCH` | — | — | Publication binding mismatch | L-BE-TEXT (Exports) |
| `PUBLICATION_REVERIFICATION_FAILED` | — | — | Publication reverification failed | L-BE-TEXT (Exports) |
| `RATE_LIMITED` | — | — | Too many requests; wait a moment and try again (429) | L-BE-TEXT (framework); L-BE-TEXT (Audit); Authority pass-through (AuthorityErrorCodes) |
| `REASON_NOTE_NOT_ACCEPTED` | — | — | Plaintext Security Auditor reason notes are never accepted (D8-72); notes must be sealed by the business API | Authority pass-through (AuthorityErrorCodes) |
| `REASON_REQUIRED` | — | — | A reason is required | L-BE-TEXT (FormRecords) |
| `RECORD_ENTRY_MISSING` | — | — | Record entry missing | L-BE-TEXT (Exports) |
| `RECORD_IDENTITY_CHANGED` | — | — | Record identity changed | L-BE-TEXT (Exports) |
| `RECORD_LIST_INDEX_INCOMPLETE` | — | — | Not every listed record has a current verified index entry | Authority pass-through (IndexedSearchErrorCodes) |
| `RECORD_LIST_TOO_LARGE` | — | — | Too many records to list completely | L-BE-TEXT (FormRecords) |
| `RECORD_NOT_EDITABLE` | — | — | This record is locked | L-BE-TEXT (FormRecords); Authority pass-through (AuthorityErrorCodes) |
| `RECORD_NOT_FOUND` | — | — | Record not found | L-BE-TEXT (Sharing) |
| `RECORD_QUARANTINED` | — | — | A record on this page is quarantined | Authority pass-through (IndexedSearchErrorCodes) |
| `RECORD_SET_MOVED` | — | — | Record set moved | L-BE-TEXT (Exports) |
| `RECORD_TOO_LARGE` | — | — | Record too large | L-BE-TEXT (FormRecords, Imports) |
| `RECOVERY_NOT_APPLICABLE` | — | — | The organization has no Security Administrator; use a first appointment | Authority pass-through (AuthorityErrorCodes) |
| `RELATIONSHIP_CAPACITY_EXCEEDED` | — | — | This list is full | L-BE-TEXT (FormRecords) |
| `REQUEST_REASON_CODE_INVALID` | — | — | Request_reason_code must be one of the listed reason codes | L-BE-TEXT (Sharing) |
| `REQUEST_REFUSED` | — | — | The request was refused (any other 4xx the framework produces) | L-BE-TEXT (framework) |
| `REQUEST_TIMEOUT` | — | — | The request took too long to arrive (408) | L-BE-TEXT (framework) |
| `REQUEST_TOO_LARGE` | — | — | The request is larger than the service accepts (413) | L-BE-TEXT (framework) |
| `RESOURCE_NOT_REGISTERED` | — | — | Resource not registered | Authority pass-through (AuthorityErrorCodes) |
| `RESTORE_NO_CHANGES` | — | — | This version has the same values as the current record | L-BE-TEXT (FormRecords) |
| `RESTORE_UNSUPPORTED` | — | — | Restore unsupported | L-BE-TEXT (FormRecords) |
| `RESTORE_VALIDATION_FAILED` | — | — | The restored values do not pass the current form's rules ( | L-BE-TEXT (FormRecords) |
| `RETAINED_FIELD_APPROVALS_DISABLED` | — | — | Approvals of fields that are no longer in the form are disabled in this environment | Authority pass-through (AuthorityErrorCodes) |
| `ROLE_ALREADY_HELD` | — | — | The person already has this role | Authority pass-through (AuthorityErrorCodes) |
| `ROLE_NOT_HELD` | — | — | The person does not have this role | Authority pass-through (AuthorityErrorCodes) |
| `SEARCH_CAPACITY_EXCEEDED` | — | — | Stored search results are at capacity; try again shortly | Authority pass-through (IndexedSearchErrorCodes) |
| `SEARCH_FIELD_NOT_ALLOWED` | — | — | Search field not allowed | L-BE-TEXT (Search); Authority pass-through (IndexedSearchErrorCodes) |
| `SEARCH_INDEX_DERIVATION_FAILED` | — | — | Search index derivation failed | Authority pass-through (AuthorityErrorCodes) |
| `SEARCH_INDEX_INCONSISTENT` | — | — | The search index is quarantined | Authority pass-through (IndexedSearchErrorCodes) |
| `SEARCH_INDEX_NOT_PRESENT` | — | — | The organization has no search index | Authority pass-through (AuthorityErrorCodes) |
| `SEARCH_INDEX_NOT_READY` | — | — | The seal of a page record cannot be verified now ( | Authority pass-through (IndexedSearchErrorCodes) |
| `SEARCH_INDEX_QUARANTINED` | — | — | The search index is quarantined; a SearchProjectionRebuild is required | Authority pass-through (AuthorityErrorCodes) |
| `SEARCH_INDEX_VERIFICATION_OVERDUE` | — | — | Search index verification is overdue; indexed search is suspended | Authority pass-through (IndexedSearchErrorCodes) |
| `SEARCH_OPERATOR_NOT_SUPPORTED` | — | — | Search operator not supported | L-BE-TEXT (Search); Authority pass-through (IndexedSearchErrorCodes) |
| `SEARCH_REQUEST_INVALID` | — | — | Search request invalid | L-BE-TEXT (Search) |
| `SEARCH_SEAL_UNAVAILABLE` | — | — | No search seal signer is configured | Authority pass-through (AuthorityErrorCodes) |
| `SEARCH_SESSION_INVALID` | — | — | The session is not valid | Authority pass-through (IndexedSearchErrorCodes) |
| `SEARCH_SNAPSHOT_CHANGED` | — | — | Search snapshot changed | L-BE-TEXT (Search); Authority pass-through (IndexedSearchErrorCodes) |
| `SEARCH_SNAPSHOT_NOT_FOUND` | — | — | No such search result | Authority pass-through (IndexedSearchErrorCodes) |
| `SEARCH_VERIFICATION_LIMIT` | — | — | Search verification limit | L-BE-TEXT (Search); Authority pass-through (IndexedSearchErrorCodes) |
| `SEARCH_VERIFICATION_UNAVAILABLE` | — | — | Search verification unavailable | L-BE-TEXT (Search) |
| `SECURITY_ADMINISTRATION_FORBIDDEN` | — | — | Archive health is available to Security Administrators and Security Auditors | L-BE-TEXT (Audit) |
| `SECURITY_ADMINISTRATOR_EXISTS` | — | — | The target is already a Security Administrator | Authority pass-through (AuthorityErrorCodes) |
| `SELF_CHANGE_FORBIDDEN` | — | — | You cannot change your own roles or membership | Authority pass-through (AuthorityErrorCodes) |
| `SERVICE_UNAVAILABLE` | — | — | The service cannot process this request at the moment (503) | L-BE-TEXT (framework); L-BE-TEXT (Api) |
| `SESSION_STATE_UNAVAILABLE` | — | — | Your session could not be verified | L-BE-TEXT (Api, Identity) |
| `SETTINGS_REVISION_CONFLICT` | — | — | The regional settings were changed by someone else; reload | L-BE-TEXT (Organizations) |
| `SHADOW_NOT_ENABLED` | — | — | Shadow not enabled | L-BE-TEXT (Search) |
| `SHARE_HAS_ACTIVE_DESCENDANTS` | — | — | Share has active descendants | Authority pass-through (AuthorityErrorCodes) |
| `SIGNING_UNAVAILABLE` | — | — | The signing service is unavailable | L-BE-TEXT (FormRecords); Authority pass-through (AuthorityErrorCodes) |
| `STALE_AUTHORIZATION_REVISION` | — | — | Authorization changed while the update was prepared; retry with a new Idempotency-Key | L-BE-TEXT (Imports, Sharing); Authority pass-through (AuthorityErrorCodes) |
| `STALE_SHARE_REVISION` | — | — | Expected_share_revision is stale | Authority pass-through (AuthorityErrorCodes) |
| `STEP_UP_REQUIRED` | — | — | A fresh passkey confirmation is required | L-BE-TEXT (Exports); Authority pass-through (AuthorityErrorCodes) |
| `STORAGE_UNAVAILABLE` | — | — | Document storage cannot be read right now; try again | L-BE-TEXT (Documents, Exports, Imports) |
| `STORE_UNAVAILABLE` | — | — | The service is temporarily unavailable | L-BE-TEXT (Api) |
| `SUBMISSION_INCOMPLETE` | — | — | Submission incomplete | L-BE-TEXT (Exports) |
| `TEAM_JOIN_REQUIRES_ANOTHER_OWNER` | — | — | An owner cannot add themselves to a team; another organization owner must add them | Authority pass-through (AuthorityErrorCodes) |
| `TEAM_MODIFIED_CONCURRENTLY` | — | — | The team was changed by someone else; reload | L-BE-TEXT (Teams) |
| `TESTING_FAULT_INJECTED` | — | — | Testing fault injected | L-BE-TEXT (Api) |
| `THEME_CONTRAST_FAILED` | — | — | The colours do not meet the accessibility floor | L-BE-TEXT (Organizations) |
| `UNAUTHORIZED` | — | — | Your session has ended | L-BE-TEXT (framework); L-BE-TEXT (Api, Search); Authority pass-through (AuthorityErrorCodes) |
| `UNKNOWN_PERSONA` | — | — | That development persona does not exist | L-BE-TEXT (Api) |
| `UNSELECTED_FIELD_RELEASED` | — | — | Unselected field released | L-BE-TEXT (Exports) |
| `UNSUPPORTED_MEDIA_TYPE` | — | — | The request content type is not supported (415) | L-BE-TEXT (framework) |
| `UPLOADS_IN_PROGRESS` | — | — | Documents are still being uploaded | L-BE-TEXT (FormRecords) |
| `UPLOAD_INCOMPLETE` | — | — | Some chunks have not arrived yet | L-BE-TEXT (Documents) |
| `UPLOAD_NOT_PROCESSED` | — | — | Document is still being processed (scan/encryption) or was rejected | L-BE-TEXT (Documents, Imports) |
| `UPLOAD_SESSION_EXPIRED` | — | — | The upload session expired; start a new upload | L-BE-TEXT (Documents, Imports) |
| `UPLOAD_SESSION_NOT_OPEN` | — | — | Upload session not open | L-BE-TEXT (Documents, Imports) |
| `VALIDATION_FAILED` | — | — | Some values are not valid | L-BE-TEXT (FormRecords, Imports) |
| `VERIFIER_NOT_CONFIGURED` | — | — | No field-protection verifier credential is configured for this host | L-BE-TEXT (Common) |
| `VERSION_CHANGED` | — | — | The version you reviewed is not the version the Authority lists; review the restore again | L-BE-TEXT (FormRecords) |
| `VERSION_IS_CURRENT` | — | — | This is the current version; there is nothing to restore | L-BE-TEXT (FormRecords) |
| `VERSION_NOT_FOUND` | — | — | Version not found | L-BE-TEXT (FormDesigner, FormRecords) |

## Record history change kinds

`RecordVersionItemResponse.changeKind` (C14 phase 1, additive): the stable code of a version row's action, rendered by the client;
`restoredFromVersion` (integer) accompanies `Restored`. `actionLabel` remains the English label until the web app has moved to the
codes (phase 2 removes it). `null` means no action is shown (unknown actor, nothing logged, actor mismatch).

| Change kind | Parameters | English meaning | Owner lane |
|---|---|---|---|
| `Created` | — | Created | L-BE-TEXT (FormRecords) |
| `ProtectionUpdated` | — | Protection update (system) | L-BE-TEXT (FormRecords) |
| `Edited` | — | Edited | L-BE-TEXT (FormRecords) |
| `SharedEdited` | — | Shared fields edited | L-BE-TEXT (FormRecords) |
| `Submitted` | — | Submitted | L-BE-TEXT (FormRecords) |
| `Reopened` | — | Reopened | L-BE-TEXT (FormRecords) |
| `Archived` | — | Archived | L-BE-TEXT (FormRecords) |
| `Unarchived` | — | Unarchived | L-BE-TEXT (FormRecords) |
| `DocumentAdded` | — | Document added | L-BE-TEXT (FormRecords) |
| `DocumentRemoved` | — | Document removed | L-BE-TEXT (FormRecords) |
| `Restored` | restoredFromVersion:number | Restored version {restoredFromVersion} (without the parameter: Restored an earlier version) | L-BE-TEXT (FormRecords) |
