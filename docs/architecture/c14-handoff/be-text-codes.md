# C14 handoff — business API error codes and reasons (L-BE-TEXT)

Owner: lane **L-BE-TEXT** (C14 design `docs/architecture/PHASE_C14_WP0_LOCALIZATION_PROPOSAL.md` §3.3, §10; OD-C14-12 B). Consumer:
**L-I18N**, which writes an `en` and a `fr` catalog entry for every code and every reason listed here. Codes emitted only by the
`FormDefinitions` and `FormDesigner` features are listed by L-BE-FORMS in `be-forms-codes.md`.

The coverage source scan `tests/features/EnterpriseForms.Api.ContractTests/C14TextCoverageScanTests.cs` fails when a code or a reason
emitted by the business API (outside FormDefinitions/FormDesigner), a framework Problem Details code, or an Authority code the
business API passes through is missing from this table, or when a reason's parameters differ from the row.
`C14TextAuditCoverageTests.cs` fails when an audit action, an audit metadata key or an audit/history presentation code is missing
from the sections below (phase 2).

## Wire contract (RFC 9457, additive)

- `title` — the stable **code** (unchanged; the client classifies by it). `status` and `type` unchanged.
- `reason` — optional stable **sub-code** (upper snake case) refining the code. Phase 2: every user-correctable site whose code has
  more than one cause carries one (`INVALID_REQUEST`, `VALIDATION_FAILED`, `GROUP_OCCURRENCE_COUNT`, `REASON_REQUIRED`,
  `RECORD_NOT_EDITABLE`, every search failure); a code with a single meaning, an authorization refusal (`FORBIDDEN`, `NOT_FOUND`:
  never refined, non-disclosure) and a system failure keep the code alone. The client renders the reason when present, else the
  code's title. The same sub-code can refine several codes (rows are per code and reason).
- `reason_parameters` — optional object of typed safe parameters by camelCase name; values are JSON strings, integers or booleans.
  Parameter types: `number` (integer), `boolean`, `key` (designer key or `groupKey[n].fieldKey` path), `code` (structured code,
  language tag, preset key), `id` (uuid), `decimal` (phase 3: an invariant-culture JSON string `-?digits[.digits]`, no exponent,
  no trailing fraction zeros; the client parses it and formats it in the rendered language; an unset bound is absent). Never free text, user values, exception text or protected values; a string that is not
  of its type's shape is dropped by the server, so the client tolerates a missing parameter.
- `detail` — English diagnostic only (logs, support); never displayed when the catalog has the code; never exception text.
- Existing extensions are unchanged: `correlation_id`, `field_keys`, `retryable`, `unavailable_reason`, `limit_kind`,
  `unavailable_options` (Phase C14b: each entry keeps `reason` = `ORGANIZATION_OPTION_DISABLED` and gains `cause` =
  `DISABLED_BY_ORGANIZATION` | `DESIGNER_DEACTIVATED` | `INCOMPATIBLE_WITH_PARENT`), `command_id`, `command_status`. Search failures carry `unavailable_reason` and `limit_kind` also as their
  `reason` (`SEARCH_VERIFICATION_UNAVAILABLE` + the unavailable reason; `SEARCH_VERIFICATION_LIMIT` + `VERIFICATION_LIMIT_REACHED`
  with `limitKind`).
- Responses that report a refusal without failing carry the same shape as `ErrorReasonResponse` (`reason`, `parameters`):
  `RestorePreviewResponse.blockedSubReason` (with `blockedReasonCode`) and `RestoreValidationResponse.reason`.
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

Adders: `Number(name, long)`, `Boolean(name, bool)`, `Key(name, string)`, `Code(name, string)`, `Identifier(name, Guid)`,
`DecimalNumber(name, decimal?)`. Add a row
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
| `AUTHORITY_NOT_READY` | `AWAITING_ARCHIVE` | — | Recent changes are still being archived; try again shortly (C-235: from the Authority's structured `not_ready_reason`) | L-BE-TEXT (Common/Authority, AuthorityRefusalReasons) |
| `AUTHORITY_NOT_READY` | `AWAITING_PROJECTION` | — | Recent access changes are still being applied; try again shortly (C-235: from the Authority's structured `not_ready_reason`) | L-BE-TEXT (Common/Authority, AuthorityRefusalReasons) |
| `AUTHORITY_RESPONSE_INVALID` | — | — | The Authority's export authorization did not match the request | L-BE-TEXT (Exports, Imports, Search) |
| `AUTHORITY_UNAVAILABLE` | — | — | The authorization authority is unavailable | L-BE-TEXT (Audit, Common, Exports, FormDesigner, FormRecords, Imports, Search) |
| `AUTHORIZATION_STATE_CHANGED` | — | — | Access changed while this was loading | L-BE-TEXT (Common, Exports, FormRecords) |
| `BRANDING_REVISION_CONFLICT` | — | — | Branding changed since you loaded it | L-BE-TEXT (Organizations) |
| `BUILDER_NOT_CONFIGURED` | — | — | No search-index builder credential is configured for this host | L-BE-TEXT (Common) |
| `CANDIDATE_MISMATCH` | — | — | Authority prepared a different operation than the staged candidate | L-BE-TEXT (FormRecords); Authority pass-through (AuthorityErrorCodes) |
| `CATALOG_FEATURE_NOT_IMPLEMENTED` | — | — | This catalogue feature is not available yet | WP-A1 (C14b Organizations) |
| `CATALOG_INTEGRITY_UNVERIFIED` | — | — | This catalogue could not be verified; nothing that depends on it was served or changed | WP-A1 (C14b Organizations) |
| `CATALOG_POLICY_CHANGED` | — | — | The organization changed its available options while this was being saved; review and try again | WP-A1 (C14b Organizations) |
| `CATALOG_POLICY_PENDING` | — | — | Another change to these available options is still being applied; try again shortly | WP-A1 (C14b Organizations) |
| `CATALOG_WOULD_BE_EMPTY` | — | — | At least one option of this catalogue must stay available | WP-A1 (C14b Organizations) |
| `CATALOG_WOULD_BE_EMPTY` | `ENGLISH_MUST_STAY_ENABLED` | — | English must stay available: it is the language every form falls back to | WP-A1 (C14b Organizations) |
| `CATALOG_ALREADY_BOOTSTRAPPED` | — | — | The organization's catalogues are already set up | L-BE-CAT (C14b Organizations); Authority pass-through (OrganizationCatalogErrorCodes) |
| `CATALOG_BODY_INVALID` | — | — | The catalogue change was not well formed | L-BE-CAT (C14b Organizations); Authority pass-through (OrganizationCatalogErrorCodes) |
| `CATALOG_BOOTSTRAP_NOT_PERMITTED` | — | — | The organization's catalogues cannot be set up automatically in this environment | L-BE-CAT (C14b Organizations); Authority pass-through (OrganizationCatalogErrorCodes) |
| `CATALOG_COMMAND_EXPIRED` | — | — | The catalogue change took too long and was cancelled; try again | L-BE-CAT (C14b Organizations); Authority pass-through (OrganizationCatalogErrorCodes) |
| `CATALOG_COMMAND_PENDING` | — | — | Another change to these available options is still being applied; try again shortly | L-BE-CAT (C14b Organizations); Authority pass-through (OrganizationCatalogErrorCodes) |
| `CATALOG_COMMAND_STATE_INVALID` | — | — | This catalogue change can no longer be completed | L-BE-CAT (C14b Organizations); Authority pass-through (OrganizationCatalogErrorCodes) |
| `CATALOG_ENTRY_UNAVAILABLE` | — | — | An option in this change is not available to you | L-BE-CAT (C14b Organizations); Authority pass-through (OrganizationCatalogErrorCodes) |
| `CATALOG_FALLBACK_LANGUAGE_REQUIRED` | — | — | English must stay available: it is the language every form falls back to | L-BE-CAT (C14b Organizations); Authority pass-through (OrganizationCatalogErrorCodes) |
| `CATALOG_HEAD_MISSING` | — | — | The organization's catalogues are not set up yet; nothing that depends on them was changed | L-BE-CAT (C14b Organizations); Authority pass-through (OrganizationCatalogErrorCodes) |
| `CATALOG_HEAD_NOT_BLOCKED` | — | — | This catalogue does not need recovery | L-BE-CAT (C14b Organizations); Authority pass-through (OrganizationCatalogErrorCodes) |
| `CATALOG_HEAD_REVISION_STALE` | — | — | These options were changed by someone else; reload | L-BE-CAT (C14b Organizations); Authority pass-through (OrganizationCatalogErrorCodes) |
| `CATALOG_INITIAL_DEFAULTS_REQUIRED` | — | — | The organization's initial defaults are required | L-BE-CAT (C14b Organizations); Authority pass-through (OrganizationCatalogErrorCodes) |
| `CATALOG_JOURNAL_BODY_MISMATCH` | — | — | This catalogue could not be verified; nothing that depends on it was changed | L-BE-CAT (C14b Organizations); Authority pass-through (OrganizationCatalogErrorCodes) |
| `CATALOG_NO_CHANGE` | — | — | This change does not change anything | L-BE-CAT (C14b Organizations); Authority pass-through (OrganizationCatalogErrorCodes) |
| `CATALOG_PERMISSION_REQUIRED` | — | — | You are not allowed to change these options | L-BE-CAT (C14b Organizations); Authority pass-through (OrganizationCatalogErrorCodes) |
| `CATALOG_RECOVERY_BLOCKED` | — | — | This catalogue is held for recovery; nothing that depends on it can change until it is reconciled | L-BE-CAT (C14b Organizations); Authority pass-through (OrganizationCatalogErrorCodes) |
| `CATALOG_SWITCH_UNVERIFIED` | — | — | The catalogue change could not be verified after it was applied | L-BE-CAT (C14b Organizations); Authority pass-through (OrganizationCatalogErrorCodes) |
| `CONTENT_DISPOSED_BY_RETENTION` | — | — | This earlier document version was deleted under the organization's retention policy | L-RET (C16 Retention) |
| `DATA_GOVERNANCE_GRANT_CONFLICT` | — | — | The data-governance grant cannot change in its current state | L-MIGX (Exports, C17); Authority pass-through (DataGovernanceErrorCodes) |
| `DATA_GOVERNANCE_GRANT_NOT_AVAILABLE` | — | — | The data-governance grant is not available | L-MIGX (Exports, C17); Authority pass-through (DataGovernanceErrorCodes) |
| `DATA_GOVERNANCE_GRANT_REQUIRED` | — | — | This export needs an approved data-governance grant | L-MIGX (Exports, C17); Authority pass-through (DataGovernanceErrorCodes) |
| `DATA_GOVERNANCE_GRANT_SELF_APPROVAL` | — | — | You cannot decide your own data-governance request | L-MIGX (Exports, C17); Authority pass-through (DataGovernanceErrorCodes) |
| `DEFAULT_REGION_MISMATCH` | — | — | The default region must contain the default country | L-BE-CAT (C14b Organizations) |
| `DOCUMENT_IMPORT_BINDING_UNVERIFIED` | — | — | An imported document could not be verified against the approved import; it was not added | Authority pass-through (BL-DOCSEC-01 DS-1) |
| `DOCUMENT_INTENT_ALREADY_BOUND` | — | — | This upload was already confirmed; start a new upload for another file | Authority pass-through (BL-DOCSEC-01 DS-1) |
| `DOCUMENT_INTENT_CONTENT_UNBOUND` | — | — | The content of this upload was never confirmed; upload the file again | Authority pass-through (BL-DOCSEC-01 DS-1) |
| `DOCUMENT_INTENT_HELD_BY_ANOTHER_USER` | — | — | Another person is uploading a version of this document; try again when their upload is finished | Authority pass-through (BL-DOCSEC-01 DS-1) |
| `DOCUMENT_INTENT_INVALID` | — | — | This upload has no valid document intent; start the upload again | L-BE-TEXT (Documents, BL-DOCSEC-01 DS-1) |
| `DOCUMENT_INTENT_MISMATCH` | — | — | The processed file does not match what this upload was started for; it was not added | Authority pass-through (BL-DOCSEC-01 DS-1) |
| `DOCUMENT_INTENT_REQUIRED` | — | — | No upload was registered for this document change; upload the file again | Authority pass-through (BL-DOCSEC-01 DS-1) |
| `DOCUMENT_INTENT_TOKEN_INVALID` | — | — | The upload's content could not be confirmed; start the upload again | Authority pass-through (BL-DOCSEC-01 DS-1) |
| `DOCUMENT_PIN_REQUIRED` | — | — | This document is Protected; its content is not released without its PIN | Authority pass-through (BL-DOCSEC-01 DS-1) |
| `DOCUMENT_RELEASE_SESSION_REQUIRED` | — | — | Your session could not be confirmed; sign in again to open this document | Authority pass-through (BL-DOCSEC-01 DS-1) |
| `DOCUMENT_RESTORE_SOURCE_UNVERIFIED` | — | — | The document version to restore could not be verified; nothing was restored | Authority pass-through (BL-DOCSEC-01 DS-1) |
| `DOCUMENT_SCAN_VERDICT_REJECTED` | — | — | The document did not pass scanning; it was not added to the record | Authority pass-through (BL-DOCSEC-01 DS-1) |
| `DOCUMENT_SECURITY_DECISION_UNAVAILABLE` | — | — | Whether this document may be released could not be confirmed; nothing was released | L-BE-TEXT (Documents, BL-DOCSEC-01 DS-1) |
| `DOCUMENT_SECURITY_LEVEL_NOT_PERMITTED` | — | — | This document security level is not permitted for this field | Authority pass-through (BL-DOCSEC-01 DS-1) |
| `DOCUMENT_SECURITY_LEVEL_UNAVAILABLE` | — | — | This document security level is not available | L-BE-TEXT (Documents, BL-DOCSEC-01 DS-1) |
| `DOCUMENT_SECURITY_MINIMUM` | — | — | This document security level is below the field's minimum | Authority pass-through (BL-DOCSEC-01 DS-1) |
| `DOCUMENT_SECURITY_POLICY_INVALID` | — | — | The document security policy is not valid | Authority pass-through (BL-DOCSEC-01 DS-1) |
| `DOCUMENT_SECURITY_POLICY_REVISION_STALE` | — | — | The document security policy changed since it was read; reload it and try again | Authority pass-through (BL-DOCSEC-01 DS-1) |
| `DOCUMENT_SECURITY_REGISTRATION_MISSING` | — | — | This document has no document security registration; its content is not released | Authority pass-through (BL-DOCSEC-01 DS-1) |
| `DOCUMENT_SECURITY_WITHHELD` | — | — | This document's security level does not allow it to be exported | Authority pass-through (BL-DOCSEC-01 DS-1) |
| `EXPORT_DOCUMENT_SECURITY_CHANGED` | — | — | The security of a document in this export changed after it was prepared; the export was invalidated | Authority pass-through (BL-DOCSEC-01 DS-1) |
| `EXPORT_DOCUMENT_REPLACED` | — | — | A document in this export was replaced while the export was being prepared; the export was invalidated | L-BE-TEXT (Exports, BL-DOCSEC-01 DS-1, C-253 N-5) |
| `FALLBACK_LANGUAGE_REQUIRED` | — | — | English must stay available: it is the language every form falls back to | L-BE-CAT (C14b Organizations) |
| `FORM_DEFINITION_MISSING` | — | — | Form definition missing | L-MIGX (Exports, C17) |
| `GOVERNANCE_GRANT_NOT_EXECUTED` | — | — | The data-governance grant is not executed by this export | L-MIGX (Exports, C17) |
| `GOVERNANCE_PROJECTION_PARTIAL` | — | — | A governance export record was not a complete projection | L-MIGX (Exports, C17) |
| `IMPORT_IDENTITY_OWNER_APPROVAL_REQUIRED` | — | — | Owner mappings of a migration import must be approved by an Organization Owner | Authority pass-through (C17 ImportIdentityMappingService) |
| `IMPORT_IDENTITY_OWNER_MAPPING_NOT_APPROVED` | — | — | This ownership transfer is not covered by the approved identity mapping of the migration import | Authority pass-through (C17 review C17-M7, CommandPlanner TransferOwnership) |
| `IMPORT_IDENTITY_PACKAGE_NOT_RECOGNIZED` | — | — | The identity mapping does not belong to a package published for this organization | Authority pass-through (C17 review C17-M7, ImportIdentityMappingService) |
| `IMPORT_IDENTITY_TARGET_UNAVAILABLE` | — | — | A mapped person or team is not an active user or team of this organization | L-MIGI (C17 Imports); Authority pass-through (C17 ImportIdentityMappingService) |
| `IMPORT_MAC_KEY_VERSION_CHANGED` | — | — | The duplicate-detection key changed since the rotation was requested. Request a new rotation. | L-IMPREC (C16 Imports) |
| `IMPORT_OPERATOR_APPROVAL_CONFLICT` | — | — | The operator approval is no longer open, or another one is already open. Reload and try again. | Authority pass-through (C16) |
| `IMPORT_OPERATOR_APPROVAL_INVALID` | — | — | Give a reason of 10 to 500 characters | Authority pass-through (C16) |
| `IMPORT_OPERATOR_APPROVAL_NOT_ALLOWED` | — | — | Only a Security Administrator or an Organization Owner can do this, and a different person must decide the request | Authority pass-through (C16) |
| `IMPORT_OPERATOR_APPROVAL_NOT_FOUND` | — | — | The operator approval was not found | Authority pass-through (C16) |
| `IMPORT_RELEASE_EVIDENCE_UNAVAILABLE` | — | — | The Authorization Authority has not yet confirmed that the import ended, or its evidence is incomplete. Try again later. | L-IMPREC (C16 Imports) |
| `IMPORT_RELEASE_TENANT_MISMATCH` | — | — | The import's rows belong to another organization. Its source keys stay held. | L-IMPREC (C16 Imports) |
| `INVALID_REQUEST` | `GRANT_REASON_INVALID` | minLength:number, maxLength:number | The reason must be {minLength} to {maxLength} characters | L-MIGX (Exports, C17) |
| `INVALID_REQUEST` | `UPLOAD_CONTENT_BINDING_INVALID` | — | The upload's content digest or confirmation token is not valid | L-BE-TEXT (Documents, BL-DOCSEC-01 DS-1) |
| `LEGAL_HOLD_SCOPE_INVALID` | — | — | Choose a valid scope: the organization, an existing form or an existing record | L-RET (C16 Retention) |
| `MIGRATION_IMPORT_DESIGN_PERMISSION_REQUIRED` | — | — | A migration import creates forms: the designer role is required | L-MIGI (C17 Imports) |
| `MIGRATION_IMPORT_DOCUMENT_BYTES_MISSING` | — | — | A document version of the package has no file content in the package and was not imported | L-MIGI (C17 Imports) |
| `MIGRATION_IMPORT_DOCUMENT_REMOVED_FROM_HEAD` | — | — | This document was removed from the source record before the export; its versions are kept in the package and were not added to the imported record | L-MIGI (C17 Imports, BL-DOCSEC-01 DS-2a WP-D review M1) |
| `MIGRATION_IMPORT_DOCUMENT_REFUSED` | — | — | A document version of the package was refused by the upload steps and was not imported | L-MIGI (C17 Imports) |
| `MIGRATION_IMPORT_DOCUMENT_REJECTED` | — | — | A document version of the package was rejected by the malware scan or the content check and was not imported | L-MIGI (C17 Imports) |
| `MIGRATION_IMPORT_DOCUMENTS_WITHHELD` | — | — | The package withheld Protected document versions of this record; the record was imported without them | L-MIGI (C17 Imports, BL-DOCSEC-01 DS-2a) |
| `MIGRATION_IMPORT_FORM_REFUSED` | — | — | A form of the migration package could not be created | L-MIGI (C17 Imports) |
| `MIGRATION_IMPORT_LIFECYCLE_REFUSED` | — | — | The record was imported, but its status from the package could not be applied | L-MIGI (C17 Imports) |
| `MIGRATION_IMPORT_MAPPING_INCOMPLETE` | — | — | Map or ignore every person and team of the package, then approve the mapping | L-MIGI (C17 Imports) |
| `MIGRATION_IMPORT_MAPPING_INVALID` | — | — | The identity mapping does not match the package's people and teams | L-MIGI (C17 Imports) |
| `MIGRATION_IMPORT_NOT_FOUND` | — | — | Migration import not found | L-MIGI (C17 Imports) |
| `MIGRATION_IMPORT_OWNER_TRANSFER_REFUSED` | — | — | The owner from the identity mapping could not be applied; the importer remains the owner | L-MIGI (C17 Imports) |
| `MIGRATION_IMPORT_PACKAGE_CHANGED` | — | — | The staged package or the stored mapping no longer matches what was verified and approved | L-MIGI (C17 Imports) |
| `MIGRATION_IMPORT_PARENT_NOT_IMPORTED` | — | — | The record was not imported because its parent record was not imported | L-MIGI (C17 Imports) |
| `MIGRATION_IMPORT_RELATIONSHIP_NOT_IMPORTED` | — | — | The record was not imported because the related list it belongs to was not imported | L-MIGI (C17 Imports, review C17-m12) |
| `MIGRATION_IMPORT_RECORD_REFUSED` | — | — | A record of the migration package was refused | L-MIGI (C17 Imports) |
| `MIGRATION_IMPORT_STATE_INVALID` | — | — | The migration import is not in the state this action needs | L-MIGI (C17 Imports) |
| `MIGRATION_PACKAGE_CROSS_ORGANIZATION_NOT_APPROVED` | — | — | The cross-organization migration was not approved by this organization | L-MIGI (C17 Imports) |
| `MIGRATION_PACKAGE_INTENT_NOT_SUPPORTED` | — | — | The file is not a migration package or a full organization archive | L-MIGI (C17 Imports) |
| `MIGRATION_PACKAGE_TARGET_MISMATCH` | — | — | The package was exported from another organization and is not destined for this one | L-MIGI (C17 Imports) |
| `OFFBOARDING_ACKNOWLEDGED_INVENTORY_MISMATCH` | — | — | The acknowledged digest is not the digest of the case's exclusion inventory; review the inventory and acknowledge its digest | Authority pass-through (BL-DOCSEC-01 DS-2a, C-255 review) |
| `OFFBOARDING_CASE_EXISTS` | — | — | The organization already has an offboarding case | Authority pass-through (C17 offboarding) |
| `OFFBOARDING_DESTRUCTION_ACKNOWLEDGEMENT_REQUIRED` | — | — | Content that was not transferred will be destroyed; acknowledge its destruction explicitly with the exclusion inventory digest | Authority pass-through (BL-DOCSEC-01 DS-2a, C-255) |
| `OFFBOARDING_DISPOSITION_REPORT_INVALID` | — | — | The disposition report is not valid | Authority pass-through (C17 offboarding) |
| `OFFBOARDING_EXCLUSION_EVIDENCE_UNAVAILABLE` | — | — | The Authority cannot confirm what the export left out; nothing can be destroyed until it can | Authority pass-through (BL-DOCSEC-01 DS-2a, C-255) |
| `OFFBOARDING_EXCLUSION_INVENTORY_CHANGED` | — | — | The exclusion inventory or the export it was derived from changed; review the case again | Authority pass-through (BL-DOCSEC-01 DS-2a, C-255) |
| `OFFBOARDING_EXPORT_NOT_VERIFIED` | — | — | The export could not be confirmed for the offboarding | Authority pass-through (C17 offboarding) |
| `OFFBOARDING_INVENTORY_LIMIT_EXCEEDED` | — | — | The organization has more records than the offboarding inventory can enumerate; escalate to platform engineering | Authority pass-through (BL-DOCSEC-01 DS-2a, C-255 review) |
| `OFFBOARDING_IRREVERSIBLE` | — | — | The offboarding can no longer be withdrawn or cancelled | Authority pass-through (C17 offboarding) |
| `OFFBOARDING_LEGAL_HOLDS_MISMATCH` | — | — | The legal-hold determination does not match the organization's active legal holds | Authority pass-through (C17 offboarding fix: hold snapshot) |
| `OFFBOARDING_RETAINED_VERSION_EVIDENCE_UNVERIFIED` | — | — | The Authority has not verified the export's retained document versions; nothing can be bound or destroyed until it does | Authority pass-through (BL-DOCSEC-01 DS-2a, C-255 review) |
| `OFFBOARDING_STAGE_NOT_AVAILABLE` | — | — | The offboarding case does not await this step now; reload it | Authority pass-through (C17 offboarding) |
| `ORGANIZATION_OFFBOARDED` | — | — | The organization was offboarded; access has been revoked | Authority pass-through (C17 offboarding review) |
| `ORGANIZATION_WRITE_FROZEN` | — | — | The organization is being offboarded; no changes are accepted | L-BIZ (C17 BusinessProblemHandler); Authority pass-through (C17 offboarding) |
| `POLICY_REFERENCE_INVALID` | — | — | An option in this change does not belong to its catalogue | L-BE-CAT (C14b Organizations) |
| `RECORD_PURGED` | — | — | This record's content was deleted under the organization's retention policy | L-RET (C16 Retention); Authority pass-through (C16) |
| `RECORD_REGISTRATION_ABANDONED` | — | — | This record never received accepted content and its creation was abandoned. Create a new record. | Authority pass-through (C16) |
| `RETAINED_VERSION_EVIDENCE_MISSING` | — | — | A record has a document accepted before document versions were recorded, so the package cannot prove that it includes every earlier version; the export failed | L-BE-TEXT (Exports, BL-DOCSEC-01 DS-2a WP-D); Authority pass-through (ExportErrorCodes) |
| `RETAINED_VERSION_INVENTORY_BOUND_EXCEEDED` | — | — | A record's accepted history is longer than the earlier-version limit, so the package cannot be completed; the export failed | L-BE-TEXT (Exports, BL-DOCSEC-01 DS-2a WP-D); Authority pass-through (ExportErrorCodes) |
| `RETAINED_VERSION_INVENTORY_BUDGET_EXCEEDED` | — | — | The export's earlier document versions exceed the configured inventory limit and the export failed; export fewer records, or ask an administrator to raise the limit | L-BE-TEXT (Exports, BL-DOCSEC-01 DS-2a WP-D review M3); Authority pass-through (ExportErrorCodes) |
| `RETENTION_CATEGORY_UNKNOWN` | — | — | Choose one or more retention categories | L-RET (C16 Retention) |
| `RETENTION_PERIOD_INVALID` | — | — | Enter a retention period of 1 to 36,500 days | L-RET (C16 Retention) |
| `RETENTION_POLICY_REQUIRED` | — | — | No retention period applies to these categories, so nothing is eligible | L-RET (C16 Retention) |
| `RETENTION_PURGE_AUTHORIZATION_CONFLICT` | — | — | This purge authorization is no longer open; reload and try again | L-RET (C16 Retention); Authority pass-through (C16) |
| `RETENTION_PURGE_PERMISSION_REQUIRED` | — | — | You do not have permission to propose or decide retention purges | L-RET (C16 Retention); Authority pass-through (C16) |
| `RETENTION_PURGE_PROPOSAL_CONFLICT` | — | — | This purge proposal is no longer awaiting a decision | L-RET (C16 Retention) |
| `RETENTION_PURGE_SELF_APPROVAL_REFUSED` | — | — | A different administrator must decide this purge | L-RET (C16 Retention); Authority pass-through (C16) |
| `RETENTION_REASON_INVALID` | — | — | Enter a reason of 10 to 500 characters | L-RET (C16 Retention) |
| `RETENTION_RECORD_QUARANTINED` | — | — | This record is quarantined and cannot be purged until it is reconciled | L-RET (C16 Retention); Authority pass-through (C16) |
| `RETENTION_WORKER_NOT_CONFIGURED` | — | — | Retention purges are not available: the retention worker credential is not configured | L-RET (C16-AIR-01) |
| `RETENTION_SCOPE_MISMATCH` | — | — | The scope the Authority holds is not the scope of this proposal; nothing was approved | L-RET (C16-AIR-R04); Authority pass-through (C16) |
| `RETENTION_LEGAL_HOLD_ACTIVE` | — | — | A legal hold applies to this item, so it is retained | L-RET (C16-AIR-01); Authority pass-through (C16) |
| `RETENTION_OUT_OF_SCOPE` | — | — | This item is outside the approved purge scope | L-RET (C16-AIR-01); Authority pass-through (C16) |
| `RETENTION_NOT_ELIGIBLE` | — | — | This item is not eligible for disposal under the approved purge | L-RET (C16-AIR-01); Authority pass-through (C16) |
| `RETENTION_HEAD_CHANGED` | — | — | This record changed while it was being purged; it will be tried again | L-RET (C16-AIR-01); Authority pass-through (C16) |
| `RETENTION_REVISION_CONFLICT` | — | — | This was changed by someone else; reload and try again | L-RET (C16 Retention) |
| `RECORD_CHALLENGE_RECOVERY_CONFLICT` | — | — | The record already has an open passphrase recovery request, or this request is no longer open | Authority pass-through (C15 outstanding) |
| `RECORD_CHALLENGE_RECOVERY_NOT_ALLOWED` | — | — | You cannot do this with this passphrase recovery request (for example, approve your own request) | Authority pass-through (C15 outstanding) |
| `RECORD_CHALLENGE_SETUP_REQUIRED` | — | — | This record must be protected by a passphrase that its owner has not set up yet | L-BIZ (C15 outstanding Sharing); Authority pass-through (C15 outstanding) |
| `RECORD_CHALLENGE_UNLOCK_REQUIRED` | — | — | Unlock the record with its current passphrase before changing or removing it | Authority pass-through (C15 outstanding) |
| `RECORD_SECURITY_POLICY_VERSION_CONFLICT` | — | — | The record security policy changed meanwhile; reload and try again | Authority pass-through (C15 outstanding) |
| `TIME_ZONE_DISABLED_BY_ORGANIZATION` | — | — | Your organization has disabled this time zone; choose another one | L-BE-CAT (C14b Organizations) |
| `INVALID_REQUEST` | `CATALOG_COMMAND_REFUSED` | — | The catalogue change was refused | L-BE-CAT (C14b Organizations) |
| `INVALID_REQUEST` | `IDEMPOTENCY_KEY_INVALID` | — | The request key is missing or too long | L-BE-CAT (C14b Organizations) |
| `INVALID_REQUEST` | `CATALOG_STATUS_FILTER_INVALID` | — | The status filter must be Enabled or Disabled | L-BE-CAT (C14b Organizations) |
| `INVALID_REQUEST` | `CATALOG_CHANGES_INVALID` | `maxCount:number` | Choose between 1 and {maxCount} distinct options of known catalogues | L-BE-CAT (C14b Organizations) |
| `INVALID_REQUEST` | `CATALOG_TYPE_HAS_NO_DEFAULT` | — | This catalogue has no organization default | L-BE-CAT (C14b Organizations) |
| `INVALID_REQUEST` | `CATALOG_REASON_INVALID` | `maxLength:number` | Enter a reason in plain text of at most {maxLength} characters | L-BE-CAT (C14b Organizations) |
| `INVALID_REQUEST` | `LIST_CONFIGURATION_INVALID` | — | Choose a list (and, if you set one, a default option) | L-BE-CAT (C14b Organizations) |
| `INVALID_REQUEST` | `DEPENDENCY_MAP_REQUIRES_BOTH_LISTS` | — | Choose both the parent list and the dependent list | L-BE-CAT (C14b Organizations) |
| `INVALID_REQUEST` | `DEPENDENCIES_INVALID` | `maxCount:number` | Enter at most {maxCount} distinct dependencies with valid positions | L-BE-CAT (C14b Organizations) |
| `INVALID_REQUEST` | `AFFINITIES_INVALID` | `maxCount:number` | Enter at most {maxCount} distinct affinities, each with exactly one country or region | L-BE-CAT (C14b Organizations) |
| `INVALID_REQUEST` | `COUNTRY_CODE_REQUIRED` | — | Choose a country | L-BE-CAT (C14b Organizations) |
| `INVALID_REQUEST` | `PAGE_SIZE_INVALID` | `minimum:number`, `maximum:number` | The page size must be between {minimum} and {maximum} | L-BE-CAT (C14b Organizations) |
| `INVALID_REQUEST` | `CURSOR_INVALID` | — | This list changed; reload it from the beginning | L-BE-CAT (C14b Organizations) |
| `INVALID_REQUEST` | `ORGANIZATION_DEFAULTS_REQUIRED` | — | Every organization default is required | L-BE-CAT (C14b Organizations) |
| `INVALID_REQUEST` | `EXPLICIT_VALUE_REQUIRED` | preference:code | Choose a value for {preference} when an explicit choice is selected | L-BE-CAT (C14b Organizations) |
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
| `DEPENDENCY_CYCLE` | — | — | These dependencies would form a cycle | WP-A1 (C14b Organizations) |
| `DEPENDENCY_SCOPE_INVALID` | — | — | This dependency links options that cannot depend on each other | WP-A1 (C14b Organizations) |
| `DEPENDENCY_SCOPE_INVALID` | `GLOBAL_DEPENDENCY_READ_ONLY` | — | Built-in dependencies cannot be changed; only your organization's own dependencies can | WP-A1 (C14b Organizations) |
| `DEPENDENCY_SCOPE_INVALID` | `PARENT_AND_CHILD_SAME_LIST` | — | A parent option and its dependent option must belong to different lists | WP-A1 (C14b Organizations) |
| `DEPENDENT_OPTION_INVALID` | — | — | A choice does not fit the selected parent value | L-BE-TEXT (FormRecords, Imports) |
| `DEVELOPMENT_LOGIN_DISABLED` | — | — | Development login is not available in this environment | L-BE-TEXT (Api) |
| `DOCUMENT_CONTENT_MISSING` | — | — | The stored content of this document is missing; nothing was released and the problem was reported | L-BE-TEXT (Documents) |
| `DOCUMENT_DIGEST_MISMATCH` | — | — | Document digest mismatch | L-BE-TEXT (Exports) |
| `DOCUMENT_DUPLICATED` | — | — | Document duplicated | L-BE-TEXT (Exports) |
| `DOCUMENT_NOT_PERMITTED` | — | — | Document not permitted | L-BE-TEXT (Imports) |
| `DOCUMENT_REJECTED` | — | — | The document did not pass scanning | L-BE-TEXT (Documents, Imports) |
| `DOCUMENT_REPLACE_REQUIRES_OWNER_GRANT` | — | — | Only a share granted directly by the record owner may allow replacing a document | Authority pass-through (AuthorityErrorCodes) |
| `DOCUMENT_REPLACE_SHARE_AMBIGUOUS` | — | — | More than one share authorizes this replacement; the share it extends must be unique | Authority pass-through (AuthorityErrorCodes) |
| `DOCUMENT_UNLOCK_LIFETIME_INVALID` | — | — | This unlock duration is not allowed. Choose 5, 15 or 30 minutes | Authority pass-through (BL-DOCSEC-01 DS-2b) |
| `DOCUMENT_VERSION_DISPOSED_BY_RETENTION` | — | — | This earlier document version was deleted under the organization's retention policy (normally never shown: mapped to `CONTENT_DISPOSED_BY_RETENTION` before it reaches the browser; catalogued with the same text as a fallback) | Authority pass-through, mapped (BL-DOCSEC-01 DS-1) |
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
| `EXPORT_HISTORY_INVENTORY_MISMATCH` | — | — | The record history in the export does not match the authorized history | L-BE-TEXT (Exports, BL-DOCSEC-01 DS-2a WP-D) |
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
| `FORM_ARCHIVED` | — | — | The form is archived; no new records can be created from it until it is unarchived | L-BE-TEXT (Phase C16 Common/Authority, FormRecords, Imports); Authority pass-through (C16) |
| `FORM_LIFECYCLE_UNCHANGED` | — | — | The form is already archived, or already in use | Authority pass-through (C16) |
| `FORM_PUBLICATION_ABANDONMENT_UNVERIFIED` | — | — | Form publication abandonment unverified | Authority pass-through (AuthorityErrorCodes) |
| `FORM_PUBLICATION_NOT_PENDING` | — | — | This publication is not the form's pending publication | Authority pass-through (AuthorityErrorCodes) |
| `FORM_PUBLICATION_PENDING` | — | — | Form publication pending | Authority pass-through (AuthorityErrorCodes) |
| `FORM_VERSION_UNTRUSTED` | — | — | A version with this number or a later one is already registered | Authority pass-through (AuthorityErrorCodes) |
| `GENERATION_DEADLINE_PASSED` | — | — | Generation deadline passed | L-BE-TEXT (Exports) |
| `GROUP_ADD_NOT_ALLOWED` | — | — | Group add not allowed | L-BE-TEXT (FormRecords, Imports) |
| `GROUP_OCCURRENCE_COUNT` | — | — | Group occurrence count | L-BE-TEXT (FormRecords, Imports) |
| `GROUP_OCCURRENCE_COUNT` | `ENTRY_COUNT_OUT_OF_RANGE` | groupKey:key, minEntries:number, maxEntries:number, givenEntries:number | The repeating section {groupKey} needs between {minEntries} and {maxEntries} entries; {givenEntries} were given | L-BE-TEXT (FormRecords) |
| `GROUP_OCCURRENCE_COUNT` | `FIXED_ENTRY_COUNT` | groupKey:key, entries:number | The repeating section {groupKey} has exactly {entries} entries | L-BE-TEXT (FormRecords) |
| `GROUP_OCCURRENCE_COUNT` | `TOO_MANY_ENTRIES` | groupKey:key, maxEntries:number | The repeating section {groupKey} allows at most {maxEntries} entries | L-BE-TEXT (FormRecords) |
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
| `IMPORT_DOCUMENTS_WITHHELD` | — | — | The archive withheld Protected document versions of this record; they cannot be imported | L-BE-TEXT (Imports, BL-DOCSEC-01 DS-2a) |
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
| `IMPORT_NESTED_SECTION_UNSUPPORTED` | — | — | Entries of repeating sections nested in other entries cannot be imported | L-BE-TEXT (Imports) |
| `IMPORT_NOT_FOUND` | — | — | Import not found | L-BE-TEXT (Imports) |
| `IMPORT_OWNER_CLAIM_IGNORED` | — | — | Import owner claim ignored | L-BE-TEXT (Imports) |
| `IMPORT_OWNER_CLAIM_MAPPING_REFUSED` | — | — | An owner, team, share, role or identifier column can only be marked Do not import | L-BE-TEXT (Imports) |
| `IMPORT_OWNER_NOT_AVAILABLE` | — | — | The owner team is not a team of which the importer is an active member | L-BE-TEXT (Imports); Authority pass-through (ImportErrorCodes) |
| `IMPORT_PARENT_MISSING` | — | — | Import parent missing | L-BE-TEXT (Imports) |
| `IMPORT_PARENT_NOT_REGISTERED` | — | — | A child's parent item is not registered under this import authorization yet | L-BE-TEXT (Imports); Authority pass-through (ImportErrorCodes) |
| `IMPORT_PARTIAL_SOURCE_NOT_ACKNOWLEDGED` | — | — | The package is partial: confirm that you accept the withheld documents and the excluded records before approving | L-BE-TEXT (Imports, BL-DOCSEC-01 DS-2a); Authority pass-through (ImportErrorCodes) |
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
| `INVALID_REQUEST` | `AFTER_REVISION_INVALID` | — | The version to continue after must be zero or a positive version number | L-BE-TEXT (FormRecords) |
| `INVALID_REQUEST` | `ASSIGNEE_NOT_SECURITY_ADMINISTRATOR` | — | Incidents can be assigned only to a Security Administrator | L-BE-TEXT (SecurityOperations) |
| `INVALID_REQUEST` | `ASSIGNMENT_CONFLICTING` | — | Choose an investigator or clear the assignment, not both | L-BE-TEXT (SecurityOperations) |
| `INVALID_REQUEST` | `CATALOG_TYPE_UNKNOWN` | — | This catalogue type is not recognized | WP-A1 (C14b Organizations) |
| `INVALID_REQUEST` | `CHUNK_INDEX_OUT_OF_RANGE` | — | The upload chunk number is out of range | L-BE-TEXT (Documents) |
| `INVALID_REQUEST` | `CHUNK_LENGTH_MISMATCH` | chunkIndex:number, expectedLength:number | Upload chunk {chunkIndex} must be exactly {expectedLength} bytes | L-BE-TEXT (Documents) |
| `INVALID_REQUEST` | `CHUNK_TOO_LONG` | — | The upload chunk is longer than declared | L-BE-TEXT (Documents) |
| `INVALID_REQUEST` | `COLLISION_CHOICE_REQUIRED` | — | Choose Exclude or Import as new for every group of possible duplicates | L-BE-TEXT (Imports) |
| `INVALID_REQUEST` | `COLOUR_FORMAT_INVALID` | — | Colours must be written as #RRGGBB | L-BE-TEXT (Organizations) |
| `INVALID_REQUEST` | `DISPLAY_NAME_IS_EMAIL` | — | A display name cannot be an email address | L-BE-TEXT (Identity) |
| `INVALID_REQUEST` | `ENTRY_LISTED_TWICE` | groupKey:key | An entry of the repeating section {groupKey} is listed more than once | L-BE-TEXT (FormRecords) |
| `INVALID_REQUEST` | `ENTRY_VALUES_MISSING` | groupKey:key | Every entry of the repeating section {groupKey} needs its values | L-BE-TEXT (FormRecords) |
| `INVALID_REQUEST` | `EXPIRY_NOT_STATED` | — | Choose an expiry date or no expiry | L-BE-TEXT (Sharing) |
| `INVALID_REQUEST` | `EXPIRY_OUT_OF_RANGE` | — | The requested expiry must be between one hour and five years from now | L-BE-TEXT (Sharing) |
| `INVALID_REQUEST` | `EXPLANATION_LENGTH_INVALID` | minLength:number, maxLength:number | Write an explanation of {minLength} to {maxLength} characters | L-BE-TEXT (Organizations) |
| `INVALID_REQUEST` | `EXPORT_INTENT_INVALID` | — | This kind of export is not supported | L-BE-TEXT (Exports) |
| `INVALID_REQUEST` | `FIELD_ACCEPTS_NO_VALUES` | fieldKey:key, dataType:code | The field {fieldKey} (type {dataType}) does not accept values here | L-BE-TEXT (FormRecords) |
| `INVALID_REQUEST` | `FIELD_HAS_NO_VALUE` | fieldKey:key | The field {fieldKey} has no saved value to share | L-BE-TEXT (Sharing) |
| `INVALID_REQUEST` | `FIELD_IN_REPEATING_SECTION` | fieldKey:key | The field {fieldKey} belongs to a repeating section; enter it in an entry | L-BE-TEXT (FormRecords) |
| `INVALID_REQUEST` | `FIELD_NOT_DOCUMENT_COLLECTION` | — | This field does not hold documents in this form version | L-BE-TEXT (Documents) |
| `INVALID_REQUEST` | `FILE_NAME_INVALID` | maxLength:number | A plain file name of 1 to {maxLength} characters is required | L-BE-TEXT (Documents) |
| `INVALID_REQUEST` | `FILTERS_NOT_SUPPORTED` | — | These filters cannot be used on the security-command timeline | L-BE-TEXT (Audit) |
| `INVALID_REQUEST` | `FILTER_VALUE_INVALID` | filter:code | The value of the filter {filter} is not valid (filter codes: action, category, outcome, entityType (audit explorer); kind, state (security-command timeline); uploadStatus, formAccess, formStatus (dashboard); recordStatus (My Records); status (approvals, incidents); role, signInStatus, membershipState (member directory); incidentType, severity (incidents)) | L-BE-TEXT (Audit) |
| `INVALID_REQUEST` | `FORM_SCOPE_INVALID` | — | A whole-form export names one form and no individual records | L-BE-TEXT (Exports) |
| `INVALID_REQUEST` | `IDEMPOTENCY_KEY_TOO_LONG` | — | The request key is too long; reload and try again | L-BE-TEXT (Teams) |
| `INVALID_REQUEST` | `IDENTIFIER_FILTER_EMPTY` | — | An identifier filter cannot be empty | L-BE-TEXT (Audit) |
| `INVALID_REQUEST` | `INCIDENT_ALREADY_CLOSED` | — | The incident is already closed; add a note instead | L-BE-TEXT (SecurityOperations) |
| `INVALID_REQUEST` | `INCIDENT_SEARCH_FORMAT_INVALID` | — | Search by incident reference (INC-…), record reference (REC-…) or a full identifier | L-BE-TEXT (SecurityOperations) |
| `INVALID_REQUEST` | `INCIDENT_STATUS_INVALID` | — | The incident status is not valid | L-BE-TEXT (SecurityOperations) |
| `INVALID_REQUEST` | `INITIAL_ROLE_NOT_ALLOWED` | — | A new member can start with no role or the Designer role | L-BE-TEXT (Identity) |
| `INVALID_REQUEST` | `INTERACTION_AGE_OUT_OF_RANGE` | minimum:number, maximum:number | The activity age must be between {minimum} and {maximum} seconds | L-BE-TEXT (Identity) |
| `INVALID_REQUEST` | `LIFECYCLE_TRANSITION_UNKNOWN` | — | This record action is not known | L-BE-TEXT (FormRecords) |
| `INVALID_REQUEST` | `LOGO_INVALID` | maxMebibytes:number | The logo must be a PNG of at most {maxMebibytes} MiB | L-BE-TEXT (Organizations) |
| `INVALID_REQUEST` | `NEW_OWNER_AND_REASON_REQUIRED` | — | Choose exactly one new owner and give a reason | L-BE-TEXT (FormRecords) |
| `INVALID_REQUEST` | `NOTE_LENGTH_INVALID` | minLength:number, maxLength:number | Write a note of {minLength} to {maxLength} characters | L-BE-TEXT (SecurityOperations) |
| `INVALID_REQUEST` | `NOTHING_TO_CHANGE` | — | There is nothing to change | L-BE-TEXT (SecurityOperations) |
| `INVALID_REQUEST` | `NOT_A_FIELD_OF_SECTION` | fieldKey:key, groupKey:key | The field {fieldKey} is not part of the repeating section {groupKey} | L-BE-TEXT (FormRecords) |
| `INVALID_REQUEST` | `NOT_A_REPEATING_SECTION` | groupKey:key | {groupKey} is not a repeating section of this form version | L-BE-TEXT (FormRecords) |
| `INVALID_REQUEST` | `NESTED_SECTION_OUTSIDE_ENTRY` | groupKey:key | The repeating section {groupKey} repeats inside the entries of another section; send its entries inside each parent entry | L-BE-TEXT (FormRecords) |
| `INVALID_REQUEST` | `NOT_A_NESTED_SECTION` | groupKey:key, parentGroupKey:key | {groupKey} is not a section that repeats inside {parentGroupKey} | L-BE-TEXT (FormRecords) |
| `INVALID_REQUEST` | `NO_CHANGES_SUBMITTED` | — | Change at least one value or repeating section | L-BE-TEXT (FormRecords) |
| `INVALID_REQUEST` | `ORGANIZATION_NAME_INVALID` | maxLength:number | An organization name of at most {maxLength} characters is required | L-BE-TEXT (Organizations) |
| `INVALID_REQUEST` | `OWNER_CHANGE_KIND_INVALID` | — | This owner change is not supported | L-BE-TEXT (Identity) |
| `INVALID_REQUEST` | `PAGE_SIZE_OUT_OF_RANGE` | minimum:number, maximum:number | The page size must be between {minimum} and {maximum} | L-BE-TEXT (Audit) |
| `INVALID_REQUEST` | `PERIOD_END_BEFORE_START` | — | The end of the period must be after its start | L-BE-TEXT (Audit) |
| `INVALID_REQUEST` | `PERSON_AND_REASON_REQUIRED` | — | Choose a person and give a reason | L-BE-TEXT (Organizations) |
| `INVALID_REQUEST` | `POLICY_STATEMENT_LENGTH_INVALID` | minLength:number, maxLength:number | Write a policy statement of {minLength} to {maxLength} characters | L-BE-TEXT (Organizations) |
| `INVALID_REQUEST` | `PREFERENCE_MODE_INVALID` | preference:code | Choose organization default, browser settings or an explicit value for {preference} (time_zone, date_format, number_format, language) | L-BE-TEXT (UserPreferences) |
| `INVALID_REQUEST` | `PRESENCE_QUERY_SIZE_INVALID` | maximum:number | Ask for 1 to {maximum} people at a time | L-BE-TEXT (Identity) |
| `INVALID_REQUEST` | `PROPOSAL_KIND_UNKNOWN` | — | This kind of proposal is not known | L-BE-TEXT (Identity) |
| `INVALID_REQUEST` | `REASON_LENGTH_INVALID` | minLength:number, maxLength:number | Give a reason of {minLength} to {maxLength} characters | L-BE-TEXT (Identity) |
| `INVALID_REQUEST` | `REASON_TOO_LONG` | maxLength:number | The reason can have at most {maxLength} characters | L-BE-TEXT (FormRecords) |
| `INVALID_REQUEST` | `RECORD_LIST_SCOPE_INVALID` | maxRecords:number | A record-list export names 1 to {maxRecords} different records and no form | L-BE-TEXT (Exports) |
| `INVALID_REQUEST` | `RELATIONSHIP_NOT_FOR_CHILD_FORM` | — | This related list does not hold records of this form | L-BE-TEXT (FormRecords) |
| `INVALID_REQUEST` | `RELATIONSHIP_NOT_FOR_PARENT_RECORD` | — | This related list does not belong to this record | L-BE-TEXT (FormRecords) |
| `INVALID_REQUEST` | `REMOVAL_REASON_REQUIRED` | — | A reason for the removal is required | L-BE-TEXT (RelatedForms) |
| `INVALID_REQUEST` | `REPEATING_SECTION_LISTED_TWICE` | groupKey:key | The repeating section {groupKey} is listed more than once | L-BE-TEXT (FormRecords) |
| `INVALID_REQUEST` | `REQUESTED_ROLE_INVALID` | — | Request Reader, Contributor or Manager access | L-BE-TEXT (Sharing) |
| `INVALID_REQUEST` | `RESOLUTION_REQUIRED` | — | Explain the resolution before closing the incident | L-BE-TEXT (SecurityOperations) |
| `INVALID_REQUEST` | `RESOLUTION_TOO_LONG` | maxLength:number | The resolution can have at most {maxLength} characters | L-BE-TEXT (SecurityOperations) |
| `INVALID_REQUEST` | `ROLE_CHANGE_NEEDS_PROPOSAL` | — | The Organization Owner role changes only through a proposal approved by another owner | L-BE-TEXT (Identity) |
| `INVALID_REQUEST` | `SCOPE_KIND_INVALID` | — | Export a whole form or a list of records | L-BE-TEXT (Exports) |
| `INVALID_REQUEST` | `SEARCH_TEXT_TOO_LONG` | maxLength:number | The search text can have at most {maxLength} characters | L-BE-TEXT (Dashboard) |
| `INVALID_REQUEST` | `SECTION_REQUEST_INVALID` | — | This section cannot be loaded | L-BE-TEXT (Audit) |
| `INVALID_REQUEST` | `SELECTED_FIELDS_INVALID` | maxFields:number | Select 1 to {maxFields} different fields, or all readable fields | L-BE-TEXT (Exports) |
| `INVALID_REQUEST` | `SHARE_REQUEST_INCOMPLETE` | — | Choose one recipient, a role and at least one field or document | L-BE-TEXT (Sharing) |
| `INVALID_REQUEST` | `SORT_DIRECTION_INVALID` | — | Sort ascending or descending | L-BE-TEXT (FormRecords) |
| `INVALID_REQUEST` | `SORT_FIELD_INVALID` | — | The list cannot be sorted by this column | L-BE-TEXT (FormRecords) |
| `INVALID_REQUEST` | `TARGET_FORM_REQUIRED` | — | Choose a target form | L-BE-TEXT (Imports) |
| `INVALID_REQUEST` | `TEAM_NAME_INVALID` | maxLength:number | A team name of at most {maxLength} characters is required | L-BE-TEXT (Teams) |
| `INVALID_REQUEST` | `TEXT_HAS_CONTROL_CHARACTERS` | field:code | The {field} contains characters that are not allowed (preferred_name, job_title, display_name) | L-BE-TEXT (Identity) |
| `INVALID_REQUEST` | `TEXT_SCALE_MODE_INVALID` | — | Choose organization default, browser settings or an allowed text size | L-BE-TEXT (Organizations) |
| `INVALID_REQUEST` | `TEXT_TOO_LONG` | field:code, maxLength:number | The {field} can have at most {maxLength} characters (preferred_name, job_title, display_name) | L-BE-TEXT (Identity) |
| `INVALID_REQUEST` | `TIME_ZONE_REQUIRED` | — | A time zone is required | L-BE-TEXT (Exports) |
| `INVALID_REQUEST` | `UI_PREFERENCE_INVALID` | — | Choose an allowed text size and colour mode | L-BE-TEXT (Organizations) |
| `INVALID_REQUEST` | `UNKNOWN_FIELD` | fieldKey:key | The field {fieldKey} is not part of this form | L-BE-TEXT (FormRecords) |
| `INVALID_REQUEST` | `UPLOAD_SIZE_OR_TYPE_INVALID` | maxMebibytes:number | The file must be 1 byte to {maxMebibytes} MiB and have a content type | L-BE-TEXT (Documents) |
| `INVALID_REQUEST` | `USER_IDS_INVALID` | — | The list of people is not valid | L-BE-TEXT (Identity) |
| `INVALID_REQUEST` | `VALUES_TOO_LONG` | maxLength:number | A value can have at most {maxLength} characters | L-BE-TEXT (FormRecords) |
| `INVALID_REQUEST` | `VALUE_ONLY_IN_EXPLICIT_MODE` | preference:code | A value for {preference} is allowed only when an explicit choice is selected | L-BE-TEXT (UserPreferences) |
| `INVALID_REQUEST` | `VALUE_TOO_LONG` | fieldKey:key, maxLength:number | The value of {fieldKey} can have at most {maxLength} characters | L-BE-TEXT (FormRecords) |
| `INVALID_TIME_ZONE` | — | — | The default time zone is not a supported IANA zone | L-BE-TEXT (Organizations, UserPreferences) |
| `ITEM_IDENTITY_CHANGED` | — | — | Item identity changed | Authority pass-through (AuthorityErrorCodes) |
| `GROUP_STRUCTURE_INVALID` | — | — | Group entries do not form a valid nesting | Authority pass-through (AuthorityErrorCodes) |
| `HEAD_CHANGED` | — | — | The record's accepted content changed | L-BE-TEXT (Exports, BL-DOCSEC-01 DS-2a WP-D) |
| `HISTORY_INVENTORY_MISMATCH` | — | — | A record's history does not match the authorized history | L-BE-TEXT (Exports, BL-DOCSEC-01 DS-2a WP-D) |
| `ITEM_IDENTITY_REUSED` | — | — | Item identity reused | Authority pass-through (AuthorityErrorCodes) |
| `KEY_UNAVAILABLE` | — | — | Organization integrity key unavailable | Authority pass-through (AuthorityErrorCodes) |
| `KIND_NOT_RECONCILABLE` | — | — | The command kind is not reconcilable | Authority pass-through (AuthorityErrorCodes) |
| `LANGUAGE_DISABLED_BY_ORGANIZATION` | — | — | Your organization has disabled this language | WP-A1 (C14b Organizations) |
| `LANGUAGE_ENTITLEMENT_REVISION_STALE` | — | — | The languages permitted for your organization were changed; reload | BL-LANG-01 (C-245; Authority pass-through, shown as the stale-revision refusal) |
| `LANGUAGE_NOT_PERMITTED_FOR_ORGANIZATION` | — | — | This language is not permitted for your organization | BL-LANG-01 (C-245; Organizations, Authority pass-through) |
| `LAST_OWNER` | — | — | The last organization owner cannot be removed or disabled | Authority pass-through (AuthorityErrorCodes) |
| `LAST_SECURITY_ADMINISTRATOR` | — | — | The last Security Administrator cannot be removed or disabled | Authority pass-through (AuthorityErrorCodes) |
| `LAYOUT_VERSION_FOREIGN` | — | — | Layout version foreign | L-BE-TEXT (Exports) |
| `LAYOUT_VERSION_MISSING` | — | — | Layout version missing | L-BE-TEXT (Exports) |
| `LEGACY_ORGANIZATION_BOOTSTRAP_DISABLED` | — | — | The legacy organization bootstrap is restricted to approved development fixtures; create organizations through Platform Console onboarding | Authority pass-through (AuthorityErrorCodes) |
| `LIFECYCLE_STATE_CONFLICT` | — | — | The record's status changed | L-BE-TEXT (FormRecords) |
| `LIFECYCLE_TRANSITION_NOT_ALLOWED` | — | — | That action is not available for this record | L-BE-TEXT (FormRecords) |
| `LIMIT_EXCEEDED` | — | — | The request is larger than the system allows | Authority pass-through (AuthorityErrorCodes) |
| `LIST_CHANGED` | — | — | Access changed while you were browsing | L-BE-TEXT (FormRecords) |
| `LIST_DISABLED_BY_ORGANIZATION` | — | — | Your organization has disabled this list; it cannot be newly used in a form | WP-A1 (C14b Organizations) |
| `LOOKUP_INVALID` | — | — | Enter a record reference such as REC-1A2B3C4D or a full record ID | L-BE-TEXT (FormRecords) |
| `MANAGER_AT_MAXIMUM_DEPTH` | — | — | Manager shares cannot be granted at depth three | Authority pass-through (AuthorityErrorCodes) |
| `MANIFEST_MISSING` | — | — | Manifest missing | L-BE-TEXT (Exports) |
| `MANIFEST_WITHHELD_HINT_MISMATCH` | — | — | Manifest withheld hint mismatch | L-BE-TEXT (Exports, BL-DOCSEC-01 DS-2a) |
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
| `ORGANIZATION_DEFAULT_DISABLED` | — | — | An organization default cannot be disabled unless another default replaces it in the same change | WP-A1 (C14b Organizations) |
| `ORGANIZATION_ID_RESERVED` | — | — | This organization id is reserved by an onboarding request | Authority pass-through (AuthorityErrorCodes) |
| `ORGANIZATION_KEY_NOT_PROVISIONED` | — | — | The signing version is not provisioned and usable in the key provider | Authority pass-through (AuthorityErrorCodes) |
| `ORGANIZATION_NAME_CONFLICT` | — | — | Another open onboarding request uses this organization name | Authority pass-through (AuthorityErrorCodes) |
| `ORGANIZATION_ONBOARDING_EXPIRED` | — | — | The request's approval or key custody window has passed; create a new request | Authority pass-through (AuthorityErrorCodes) |
| `ORGANIZATION_ONBOARDING_NOT_PENDING` | — | — | The request does not carry two approvals by different operators | Authority pass-through (AuthorityErrorCodes) |
| `ORGANIZATION_ONBOARDING_UNAVAILABLE` | — | — | Organization onboarding is not available in this environment (no approved owner identity issuers; production needs verified owner identity control) | Authority pass-through (AuthorityErrorCodes) |
| `ORGANIZATION_OPTION_DISABLED` | — | — | A selected option is no longer available | L-BE-TEXT (FormRecords, Imports) |
| `ORGANIZATION_OPTION_DISABLED` | `DESIGNER_DEACTIVATED` | — | A selected option is no longer offered by this form; choose another option | WP-A1 (C14b Organizations) |
| `ORGANIZATION_OPTION_DISABLED` | `DISABLED_BY_ORGANIZATION` | — | A selected option has been disabled by your organization; choose another option | WP-A1 (C14b Organizations) |
| `ORGANIZATION_OPTION_DISABLED` | `INCOMPATIBLE_WITH_PARENT` | — | A selected option does not fit the selected parent value; choose another option | WP-A1 (C14b Organizations) |
| `ORGANIZATION_OPTION_DISABLED` | `PREFERENCE_VALUE_DISABLED` | — | A saved setting has been disabled by your organization; choose an available value (the settings are named in field_keys) | WP-A1 (C14b Organizations) |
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
| `OWNS_RECORDS` | `OWNS_ACTIVE_RECORDS` | count:number | The person directly owns {count} active record(s); transfer their ownership before disabling the membership (C-235: from the Authority's structured `owned_record_count`, shown only to an owner allowed to administer the member) | L-BE-TEXT (Common/Authority, AuthorityRefusalReasons; Identity endpoints) |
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
| `PUBLICATION_WITHHELD_MISMATCH` | — | — | Publication withheld mismatch | L-BE-TEXT (Exports, BL-DOCSEC-01 DS-2a) |
| `RATE_LIMITED` | — | — | Too many requests; wait a moment and try again (429) | L-BE-TEXT (framework); L-BE-TEXT (Audit); Authority pass-through (AuthorityErrorCodes) |
| `REASON_NOTE_NOT_ACCEPTED` | — | — | Plaintext Security Auditor reason notes are never accepted (D8-72); notes must be sealed by the business API | Authority pass-through (AuthorityErrorCodes) |
| `REASON_REQUIRED` | — | — | A reason is required | L-BE-TEXT (FormRecords) |
| `REASON_REQUIRED` | `REASON_LENGTH_INVALID` | minLength:number, maxLength:number | Give a reason of {minLength} to {maxLength} characters | L-BE-TEXT (FormRecords) |
| `REASON_REQUIRED` | `REOPEN_REASON_REQUIRED` | — | A reason is required to reopen a submitted record | L-BE-TEXT (FormRecords) |
| `RECORD_CHALLENGE_FAILED` | — | — | The record could not be unlocked | L-BIZ (C15 Sharing); Authority pass-through (C15) |
| `RECORD_CHALLENGE_LOCKED` | — | — | Too many unlock attempts; try again later | Authority pass-through (C15) |
| `RECORD_CHALLENGE_LOCKED` | `RECORD_CHALLENGE_LOCKED_UNTIL` | lockedOutUntil:instant | Too many unlock attempts; try again after {lockedOutUntil} (an ISO 8601 UTC instant, shown in the viewer's time zone) | L-BIZ (C15 Common/Authority, AuthorityRefusalReasons) |
| `RECORD_CHALLENGE_MANDATORY` | — | — | The passphrase challenge is mandatory for this record and cannot be turned off | Authority pass-through (C15) |
| `RECORD_CHALLENGE_REQUIRED` | — | — | This record is protected by a passphrase; unlock it to continue | L-BIZ (C15 Sharing); Authority pass-through (C15) |
| `RECORD_CHALLENGE_SECRET_INVALID` | — | — | The passphrase must be 12 to 256 characters | Authority pass-through (C15) |
| `RECORD_CHALLENGE_VERSION_CONFLICT` | — | — | The record's challenge changed meanwhile; reload and try again | Authority pass-through (C15) |
| `RECORD_ENTRY_MISSING` | — | — | Record entry missing | L-BE-TEXT (Exports) |
| `RECORD_IDENTITY_CHANGED` | — | — | Record identity changed | L-BE-TEXT (Exports) |
| `RECORD_LIST_INDEX_INCOMPLETE` | — | — | Not every listed record has a current verified index entry | Authority pass-through (IndexedSearchErrorCodes) |
| `RECORD_LIST_TOO_LARGE` | — | — | Too many records to list completely | L-BE-TEXT (FormRecords) |
| `RECORD_NOT_EDITABLE` | — | — | This record is locked | L-BE-TEXT (FormRecords); Authority pass-through (AuthorityErrorCodes) |
| `RECORD_NOT_EDITABLE` | `RECORD_STATUS_LOCKED` | recordStatus:code | This record is {recordStatus} and cannot be changed; reopen or unarchive it first | L-BE-TEXT (FormRecords) |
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
| `REQUIRED_FIELD_WOULD_HAVE_NO_OPTION` | — | — | A required field would be left without any available option | WP-A1 (C14b Organizations) |
| `REQUIRED_FIELD_WOULD_HAVE_NO_OPTION` | `FORM_NOT_READABLE` | — | A required field of a form you cannot read would be left without any available option | WP-A1 (C14b Organizations) |
| `REQUIRED_FIELD_WOULD_HAVE_NO_OPTION` | `REQUIRED_FIELD_NAMED` | formDefinitionId:id, fieldKey:key | The required field {fieldKey} would be left without any available option | WP-A1 (C14b Organizations) |
| `RESOURCE_NOT_REGISTERED` | — | — | Resource not registered | Authority pass-through (AuthorityErrorCodes) |
| `RESTORE_DOCUMENT_NOT_RESTORABLE` | — | — | A selected document of this version cannot be restored (not scanned clean, no longer accepted by the form, or too many documents) | C16 L-REC (FormRecords) |
| `RESTORE_NO_CHANGES` | — | — | This version has the same values as the current record | L-BE-TEXT (FormRecords) |
| `RESTORE_SELECTION_INVALID` | — | — | The selection names fields, sections, entries or documents that are not part of this form and version | C16 L-REC (FormRecords) |
| `RESTORE_UNSUPPORTED` | — | — | This version cannot be restored exactly | L-BE-TEXT (FormRecords) |
| `RESTORE_UNSUPPORTED` | `SECTION_REMOVED_AND_CHANGED` | groupKey:key | The repeating section {groupKey} is no longer in the form and differs from this version, so the version cannot be restored exactly | L-BE-TEXT (FormRecords) |
| `RESTORE_UNSUPPORTED` | `NESTED_SECTION_RESTORE_UNSUPPORTED` | groupKey:key | The repeating section {groupKey} has entries nested in other entries; such versions cannot be restored yet | L-BE-TEXT (FormRecords) |
| `RESTORE_VALIDATION_FAILED` | — | — | The restored values would not pass the current form's rules (the rule's own reason is carried along) | L-BE-TEXT (FormRecords) |
| `RETAINED_FIELD_APPROVALS_DISABLED` | — | — | Approvals of fields that are no longer in the form are disabled in this environment | Authority pass-through (AuthorityErrorCodes) |
| `ROLE_ALREADY_HELD` | — | — | The person already has this role | Authority pass-through (AuthorityErrorCodes) |
| `ROLE_NOT_HELD` | — | — | The person does not have this role | Authority pass-through (AuthorityErrorCodes) |
| `SEARCH_CAPACITY_EXCEEDED` | — | — | Stored search results are at capacity; try again shortly | Authority pass-through (IndexedSearchErrorCodes) |
| `SEARCH_FIELD_NOT_ALLOWED` | — | — | Search field not allowed | L-BE-TEXT (Search); Authority pass-through (IndexedSearchErrorCodes) |
| `SEARCH_FIELD_NOT_ALLOWED` | `CONDITION_FIELD_NOT_ALLOWED` | conditionNumber:number | Condition {conditionNumber}: this field cannot be searched | L-BE-TEXT (Search) |
| `SEARCH_INDEX_DERIVATION_FAILED` | — | — | Search index derivation failed | Authority pass-through (AuthorityErrorCodes) |
| `SEARCH_INDEX_INCONSISTENT` | — | — | The search index is quarantined | Authority pass-through (IndexedSearchErrorCodes) |
| `SEARCH_INDEX_NOT_PRESENT` | — | — | The organization has no search index | Authority pass-through (AuthorityErrorCodes) |
| `SEARCH_INDEX_NOT_READY` | — | — | The seal of a page record cannot be verified now ( | Authority pass-through (IndexedSearchErrorCodes) |
| `SEARCH_INDEX_QUARANTINED` | — | — | The search index is quarantined; a SearchProjectionRebuild is required | Authority pass-through (AuthorityErrorCodes) |
| `SEARCH_INDEX_VERIFICATION_OVERDUE` | — | — | Search index verification is overdue; indexed search is suspended | Authority pass-through (IndexedSearchErrorCodes) |
| `SEARCH_OPERATOR_NOT_SUPPORTED` | — | — | Search operator not supported | L-BE-TEXT (Search); Authority pass-through (IndexedSearchErrorCodes) |
| `SEARCH_OPERATOR_NOT_SUPPORTED` | `CONDITION_OPERATOR_NOT_SUPPORTED` | conditionNumber:number | Condition {conditionNumber}: this comparison is not supported for this kind of value | L-BE-TEXT (Search) |
| `SEARCH_REQUEST_INVALID` | — | — | Search request invalid | L-BE-TEXT (Search) |
| `SEARCH_REQUEST_INVALID` | `CONDITION_BOUNDS_REQUIRED` | conditionNumber:number | Condition {conditionNumber}: enter both the lower and the upper bound | L-BE-TEXT (Search) |
| `SEARCH_REQUEST_INVALID` | `CONDITION_BOUNDS_REVERSED` | conditionNumber:number | Condition {conditionNumber}: the lower bound is after the upper bound | L-BE-TEXT (Search) |
| `SEARCH_REQUEST_INVALID` | `CONDITION_EMPTY` | conditionNumber:number | Condition {conditionNumber} is empty | L-BE-TEXT (Search) |
| `SEARCH_REQUEST_INVALID` | `CONDITION_FIELD_REQUIRED` | conditionNumber:number | Condition {conditionNumber}: choose a field | L-BE-TEXT (Search) |
| `SEARCH_REQUEST_INVALID` | `CONDITION_REQUIRED` | — | Add at least one condition | L-BE-TEXT (Search) |
| `SEARCH_REQUEST_INVALID` | `CONDITION_TAKES_NO_VALUE` | conditionNumber:number | Condition {conditionNumber}: this condition takes no value | L-BE-TEXT (Search) |
| `SEARCH_REQUEST_INVALID` | `CONDITION_TEXT_LENGTH_INVALID` | conditionNumber:number, maxLength:number | Condition {conditionNumber}: enter 1 to {maxLength} characters | L-BE-TEXT (Search) |
| `SEARCH_REQUEST_INVALID` | `CONDITION_TEXT_TOO_SHORT` | conditionNumber:number, minLength:number | Condition {conditionNumber}: enter at least {minLength} characters | L-BE-TEXT (Search) |
| `SEARCH_REQUEST_INVALID` | `CONDITION_VALUE_INVALID` | conditionNumber:number, valueType:code | Condition {conditionNumber}: the value is not a valid {valueType} (String, Integer, Decimal, Date, DateTime, Boolean, Option) | L-BE-TEXT (Search) |
| `SEARCH_REQUEST_INVALID` | `CONDITION_VALUE_REQUIRED` | conditionNumber:number | Condition {conditionNumber}: enter a value | L-BE-TEXT (Search) |
| `SEARCH_REQUEST_INVALID` | `CONDITION_VALUE_TYPE_UNKNOWN` | conditionNumber:number | Condition {conditionNumber}: the kind of value is not known | L-BE-TEXT (Search) |
| `SEARCH_REQUEST_INVALID` | `CURSOR_REQUIRED` | — | The next page cannot be loaded; run the search again | L-BE-TEXT (Search) |
| `SEARCH_REQUEST_INVALID` | `FILTER_VALUE_INVALID` | filter:code | The value of the filter {filter} is not valid (filter code: recordStatus) | L-BE-TEXT (Search) |
| `SEARCH_REQUEST_INVALID` | `FIELD_CONCEPT_NOT_AVAILABLE` | — | This concept is not available for search (it may have been retired) | L-BE-TEXT (Search) |
| `SEARCH_REQUEST_INVALID` | `FIELD_CONCEPT_REQUIRED` | — | Choose a concept | L-BE-TEXT (Search) |
| `SEARCH_REQUEST_INVALID` | `FORM_REQUIRED` | — | Select a form: advanced search runs over one form | L-BE-TEXT (Search) |
| `SEARCH_REQUEST_INVALID` | `PAGE_SIZE_NOT_OFFERED` | — | Show 10, 25, 50 or 100 results per page | L-BE-TEXT (Search) |
| `SEARCH_REQUEST_INVALID` | `REQUEST_BODY_REQUIRED` | — | The search request is empty | L-BE-TEXT (Search) |
| `SEARCH_REQUEST_INVALID` | `RESULT_PAGE_INVALID` | — | This page of results is no longer valid; run the search again | L-BE-TEXT (Search) |
| `SEARCH_REQUEST_INVALID` | `SEARCH_MODE_INVALID` | — | Choose how to search across forms: all text fields or a concept | L-BE-TEXT (Search) |
| `SEARCH_REQUEST_INVALID` | `SORT_DIRECTION_INVALID` | — | Sort ascending or descending | L-BE-TEXT (Search) |
| `SEARCH_REQUEST_INVALID` | `SORT_FIELD_INVALID` | — | The list cannot be sorted by this column | L-BE-TEXT (Search) |
| `SEARCH_REQUEST_INVALID` | `TOO_MANY_CONDITIONS` | maxConditions:number | At most {maxConditions} conditions are allowed | L-BE-TEXT (Search) |
| `SEARCH_SEAL_UNAVAILABLE` | — | — | No search seal signer is configured | Authority pass-through (AuthorityErrorCodes) |
| `SEARCH_SESSION_INVALID` | — | — | The session is not valid | Authority pass-through (IndexedSearchErrorCodes) |
| `SEARCH_SNAPSHOT_CHANGED` | — | — | Search snapshot changed | L-BE-TEXT (Search); Authority pass-through (IndexedSearchErrorCodes) |
| `SEARCH_SNAPSHOT_NOT_FOUND` | — | — | No such search result | Authority pass-through (IndexedSearchErrorCodes) |
| `SEARCH_VERIFICATION_LIMIT` | — | — | Search verification limit | L-BE-TEXT (Search); Authority pass-through (IndexedSearchErrorCodes) |
| `SEARCH_VERIFICATION_LIMIT` | `VERIFICATION_LIMIT_REACHED` | limitKind:code | The search covers too many records to verify completely ({limitKind}: records, bytes, time, discoverable, items, results, forms or fields); narrow it | L-BE-TEXT (Search) |
| `SEARCH_VERIFICATION_UNAVAILABLE` | — | — | Search verification unavailable | L-BE-TEXT (Search) |
| `SEARCH_VERIFICATION_UNAVAILABLE` | `AUTHORITY_GATE_CLOSED` | — | Access is being updated; search again shortly | L-BE-TEXT (Search) |
| `SEARCH_VERIFICATION_UNAVAILABLE` | `AUTHORITY_UNAVAILABLE` | — | The authorization authority is unavailable; search again shortly | L-BE-TEXT (Search) |
| `SEARCH_VERIFICATION_UNAVAILABLE` | `AWAITING_ARCHIVE` | — | Some records are still being archived; search again shortly | L-BE-TEXT (Search) |
| `SEARCH_VERIFICATION_UNAVAILABLE` | `EXECUTION_EVIDENCE_UNAVAILABLE` | — | The search could not be recorded; search again shortly | L-BE-TEXT (Search) |
| `SEARCH_VERIFICATION_UNAVAILABLE` | `FORM_PUBLICATION_PENDING` | — | Search on this form is unavailable until its latest published version is registered | L-BE-TEXT (Search) |
| `SEARCH_VERIFICATION_UNAVAILABLE` | `PREDICATE_VALUE_ENCRYPTED` | — | An encrypted value cannot be searched | L-BE-TEXT (Search) |
| `SEARCH_VERIFICATION_UNAVAILABLE` | `RECORD_NOT_VERIFIED` | — | A record in scope could not be verified; no results are shown | L-BE-TEXT (Search) |
| `SEARCH_VERIFICATION_UNAVAILABLE` | `RECORD_QUARANTINED` | — | A record in scope is quarantined; no results are shown | L-BE-TEXT (Search) |
| `SEARCH_VERIFICATION_UNAVAILABLE` | `RECORD_VERIFICATION_FAILED` | — | A record in scope failed verification; no results are shown | L-BE-TEXT (Search) |
| `SEARCH_VERIFICATION_UNAVAILABLE` | `SEARCH_CAPACITY_EXCEEDED` | — | Too many searches are running; search again shortly | L-BE-TEXT (Search) |
| `SEARCH_VERIFICATION_UNAVAILABLE` | `SEARCH_INDEX_INCONSISTENT` | — | The search index is being repaired; search again later | L-BE-TEXT (Search) |
| `SEARCH_VERIFICATION_UNAVAILABLE` | `SEARCH_INDEX_NOT_READY` | — | The search index is not ready yet; search again later | L-BE-TEXT (Search) |
| `SEARCH_VERIFICATION_UNAVAILABLE` | `SEARCH_INDEX_VERIFICATION_OVERDUE` | — | The search index is overdue for verification; search is suspended | L-BE-TEXT (Search) |
| `SEARCH_VERIFICATION_UNAVAILABLE` | `TRUSTED_SEARCH_NOT_ENABLED` | — | Advanced field search is not available in this organization | L-BE-TEXT (Search) |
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
| `THEME_CONTRAST_FAILED` | `CONTRAST_PAIR_BELOW_MINIMUM` | pairKey:code, ratio:decimal, required:decimal, failedPairCount:number | The {pairKey} contrast is {ratio}:1; at least {required}:1 is required ({failedPairCount} pairs fail). pairKey: primaryButtonText, primaryButtonBoundarySurface, primaryButtonBoundaryPage, secondaryButtonText, secondaryButtonBorderSurface, secondaryButtonBorderBackground | L-BE-TEXT (Organizations) |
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
| `VALIDATION_FAILED` | `BOOLEAN_REQUIRED` | fieldKey:key | The field {fieldKey} must be yes or no | L-BE-TEXT (FormRecords) |
| `VALIDATION_FAILED` | `DATE_FORMAT_INVALID` | fieldKey:key | The field {fieldKey} must be a date | L-BE-TEXT (FormRecords) |
| `VALIDATION_FAILED` | `DATE_OUT_OF_RANGE` | fieldKey:key | The date in {fieldKey} is outside the allowed range | L-BE-TEXT (FormRecords) |
| `VALIDATION_FAILED` | `DATE_TIME_FORMAT_INVALID` | fieldKey:key | The field {fieldKey} must be a date and time | L-BE-TEXT (FormRecords) |
| `VALIDATION_FAILED` | `DECIMAL_FORMAT_INVALID` | fieldKey:key, maxFractionDigits:number | The field {fieldKey} must be a number with at most {maxFractionDigits} decimal places | L-BE-TEXT (FormRecords) |
| `VALIDATION_FAILED` | `INTEGER_REQUIRED` | fieldKey:key | The field {fieldKey} must be a whole number | L-BE-TEXT (FormRecords) |
| `VALIDATION_FAILED` | `LENGTH_OUT_OF_RANGE` | fieldKey:key, minLength:number, maxLength:number | The field {fieldKey} must have {minLength} to {maxLength} characters | L-BE-TEXT (FormRecords) |
| `VALIDATION_FAILED` | `NUMBER_OUT_OF_RANGE` | fieldKey:key, minimum:decimal, maximum:decimal | The number in {fieldKey} must be between {minimum} and {maximum} (a bound that is not configured is absent) | L-BE-TEXT (FormRecords) |
| `VALIDATION_FAILED` | `OPTION_UNKNOWN` | fieldKey:key | The choice in {fieldKey} is not one of its options | L-BE-TEXT (FormRecords) |
| `VALIDATION_FAILED` | `PATTERN_MISMATCH` | fieldKey:key | The field {fieldKey} is not in the required format | L-BE-TEXT (FormRecords) |
| `VALIDATION_FAILED` | `REQUIRED_VALUE_MISSING` | — | Some required fields are empty (the fields are named in field_keys) | L-BE-TEXT (FormRecords) |
| `VALIDATION_FAILED` | `UUID_FORMAT_INVALID` | fieldKey:key | The field {fieldKey} must be an identifier | L-BE-TEXT (FormRecords) |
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

## Audit actions

Audit explorer (PG-054/055) and record activity: the server returns the action code (`action`); the client renders its label and
description from these rows. `actionLabel` and the catalog `description` in responses are deprecated English fallbacks. An action not
in the catalog is shown as `Recognized = false` (envelope only). `FORM_TRANSLATIONS_PUBLISHED` and `FORM_DEFINITION_TRANSLATIONS_UPDATED`
are the C14 actions requested by L-BE-FORMS (codes and counts only).

| Action | English label | English description | Owner lane |
|---|---|---|---|
| `ACCESS_DENIED` | Access denied | An operation was refused. | L-BE-TEXT (Audit) |
| `ACCESS_REQUEST_CANCELLED` | Access request cancelled | The requester cancelled their access request. | L-BE-TEXT (Audit) |
| `ACCESS_REQUEST_DECLINED` | Access request declined | An owner or access manager declined an access request. | L-BE-TEXT (Audit) |
| `ACCESS_REQUEST_FULFILLED` | Access request fulfilled | An access request was fulfilled by a share committed by the Authority. | L-BE-TEXT (Audit) |
| `ACCESS_REQUEST_SUBMITTED` | Access requested | A member asked for more access to a record they can discover. | L-BE-TEXT (Audit) |
| `AUDIT_EVENTS_VIEWED` | Audit explorer page viewed | A page of the audit explorer was served after the Authority authorized and recorded the access. | L-BE-TEXT (Audit) |
| `AUDIT_EVENT_VIEWED` | Audit event viewed | An audit event's detail was served after the Authority authorized and recorded the access. | L-BE-TEXT (Audit) |
| `CHILD_RECORD_LINKED` | Child record linked | A child record was created and linked to a parent record. | L-BE-TEXT (Audit) |
| `CHILD_RECORD_UNLINKED` | Child record unlinked | A child record was unlinked from its parent; its data is retained. | L-BE-TEXT (Audit) |
| `DATA_GOVERNANCE_GRANT_APPROVED` | Data-governance grant approved | A second owner or security administrator approved a data-governance grant; it gives no record access to the approver. | L-MIGX (Audit, C17) |
| `DATA_GOVERNANCE_GRANT_REJECTED` | Data-governance grant rejected | A data-governance grant was rejected. | L-MIGX (Audit, C17) |
| `DATA_GOVERNANCE_GRANT_REQUESTED` | Data-governance grant requested | An organization owner asked for an independent data-governance approval of a full-organization or migration export. | L-MIGX (Audit, C17) |
| `DATA_GOVERNANCE_GRANT_REVOKED` | Data-governance grant revoked | A data-governance grant was revoked; an export it authorized can no longer be published or retrieved. | L-MIGX (Audit, C17) |
| `DATA_GOVERNANCE_GRANT_TARGET_APPROVED` | Data-governance grant approved by the target organization | An owner of the target organization approved a cross-organization migration package. | L-MIGX (Audit, C17) |
| `DATA_GOVERNANCE_GRANT_WITHDRAWN` | Data-governance grant withdrawn | The requester withdrew a data-governance grant. | L-MIGX (Audit, C17) |
| `DECRYPTION_FAILED` | Decryption failed | A protected value or document could not be decrypted; nothing was released. | L-BE-TEXT (Audit) |
| `DOCUMENT_DOWNLOADED` | Document downloaded | An authorized document download was released. | L-BE-TEXT (Audit) |
| `DOCUMENT_DOWNLOAD_COMPLETED` | Document download sent | The server finished sending the document to the client. This does not show that the client saved or opened it. | L-BE-TEXT (Audit) |
| `DOCUMENT_DOWNLOAD_FAILED` | Document download stopped | A streaming download was stopped because the Authority re-check no longer released the document (CONS-23). | L-BE-TEXT (Audit) |
| `DOCUMENT_PROCESSED` | Document processed | A document was scanned clean and encrypted and awaits its manifest commit. | L-BE-TEXT (Audit) |
| `DOCUMENT_READY` | Document added | A document version was committed into the record manifest. | L-BE-TEXT (Audit) |
| `DOCUMENT_REJECTED` | Document rejected | A document was rejected (malware scanner verdict or expired upload session). | L-BE-TEXT (Audit) |
| `DOCUMENT_REMOVED` | Document removed | A document was removed from the accepted content; its bytes are retained. | L-BE-TEXT (Audit) |
| `DOCUMENT_UPLOAD_STARTED` | Upload started | An upload session was opened. | L-BE-TEXT (Audit) |
| `EXPORT_CANCELLED` | Export cancelled | The requester cancelled an export; the Authority revoked its authorization. | L-BE-TEXT (Audit) |
| `EXPORT_DOWNLOADED` | Export download completed | The server finished streaming an export download (not proof that the client saved it). | L-BE-TEXT (Audit) |
| `EXPORT_DOWNLOAD_FAILED` | Export download stopped | An export download was refused or stopped by a re-check or a verification failure. | L-BE-TEXT (Audit) |
| `EXPORT_DOWNLOAD_STARTED` | Export download started | An authorized export download passed every verification and started streaming. | L-BE-TEXT (Audit) |
| `EXPORT_EXPIRED` | Export expired | An export reached its expiry or generation deadline; its authorization was revoked and its parts are purged. | L-BE-TEXT (Audit) |
| `EXPORT_FAILED` | Export failed | An export failed. | L-BE-TEXT (Audit) |
| `EXPORT_GENERATED` | Export generated | An export was published: the Authority bound and signed its manifest. | L-BE-TEXT (Audit) |
| `EXPORT_INVALIDATED` | Export invalidated | An export was invalidated (access, scope or content changed, or the artifact failed verification). | L-BE-TEXT (Audit) |
| `EXPORT_RECORD_INCLUDED` | Record included in export | A verified record was written into an export artifact. | L-BE-TEXT (Audit) |
| `EXPORT_REFUSED` | Export refused | An export request was refused (one non-enumerating answer to the requester). | L-BE-TEXT (Audit) |
| `EXPORT_REQUESTED` | Export requested | An export of the caller's authorized projection was authorized by the Authority and queued. | L-BE-TEXT (Audit) |
| `FIELD_CONFIGURATION_CHANGED` | Field settings changed | A field's catalog settings changed; its identity, key and type are unchanged. | L-BE-TEXT (Audit) |
| `FIELD_DECLASSIFIED` | Field declassified | A field was declassified by an organization administrator; it stays encrypted until a distinct administrator releases it. | L-BE-TEXT (Audit) |
| `FIELD_DEPRECATED` | Field deprecated | A field was marked deprecated: it can still be placed but designers are warned; stored values are unchanged. | L-LIFE (C16 Audit) |
| `FIELD_OPTIONS_CHANGED` | Field options changed | A field's dropdown options changed or were synchronized from a shared list; ids, keys and stored selections are unchanged. | L-BE-TEXT (Audit) |
| `FIELD_PROTECTION_DOWNGRADED` | Field encryption released | A field was released from application encryption; a decryption migration was queued. | L-BE-TEXT (Audit) |
| `FIELD_PROTECTION_DOWNGRADE_CANCELLED` | Encryption release cancelled | An encryption release was cancelled; values already decrypted are re-encrypted by a rollback migration. | L-BE-TEXT (Audit) |
| `FIELD_PROTECTION_MIGRATION_COMPLETED` | Protection migration completed | The protection migration of a field completed. | L-BE-TEXT (Audit) |
| `FIELD_PROTECTION_MIGRATION_FAILED` | Protection migration failed | The protection migration of a field did not complete; the field is not claimed converted. | L-BE-TEXT (Audit) |
| `FIELD_PROTECTION_MIGRATION_RECORD_FAILED` | Protection migration record failed | A record could not be converted after bounded attempts; the field is not fully converted. | L-BE-TEXT (Audit) |
| `FIELD_PROTECTION_MIGRATION_RETRIED` | Protection migration retried | Failed records of a protection migration were queued again. | L-BE-TEXT (Audit) |
| `FIELD_PROTECTION_MIGRATION_STARTED` | Protection migration started | A background migration of the field's existing values was queued. | L-BE-TEXT (Audit) |
| `FIELD_PROTECTION_RECONCILIATION_ATTESTED` | Protection reconciliation finished | The Authority's reconciliation of a field finished; see the state for whether completion was attested (current versions only). | L-BE-TEXT (Audit) |
| `FIELD_PROTECTION_RECONCILIATION_REQUESTED` | Protection reconciliation requested | A reconciliation of the field against the Authority's complete record population was queued. | L-BE-TEXT (Audit) |
| `FIELD_PROTECTION_STRENGTHENED` | Field protection strengthened | A field's classification or protection was strengthened (audited migration). | L-BE-TEXT (Audit) |
| `FIELD_REINSTATED` | Field reinstated | A deprecated or retired field was made available again. | L-LIFE (C16 Audit) |
| `FIELD_RETIRED` | Field retired | A field was retired: new versions cannot place it; stored values, attachments and history are kept and its key is never reused. | L-LIFE (C16 Audit) |
| `FIELD_SEARCHERS_CHANGED` | Field search access changed | Who may search the form's fields changed. | L-BE-TEXT (Audit) |
| `FIELD_SEARCH_APPROVED` | Field search approved | Plaintext value search was approved for a field. | L-BE-TEXT (Audit) |
| `FIELD_SEARCH_WITHDRAWN` | Field search withdrawn | A plaintext value search approval was withdrawn for a field. | L-BE-TEXT (Audit) |
| `FIELD_VALUES_DEPROTECTED` | Field values decrypted | Encrypted values of a field were re-written as typed plaintext in a new accepted content revision. | L-BE-TEXT (Audit) |
| `FIELD_VALUES_REPROTECTED` | Field values encrypted | Plaintext values of a field were re-sealed as ciphertext in a new accepted content revision. | L-BE-TEXT (Audit) |
| `FORM_ACCESS_GRANTED` | Form access granted | A user or team may now create records with the form (committed by the Authority). | L-BE-TEXT (Audit) |
| `FORM_ACCESS_REVOKED` | Form access revoked | A user or team may no longer create records with the form (committed by the Authority). | L-BE-TEXT (Audit) |
| `FORM_ARCHIVED` | Form archived | The form was archived through the Authorization Authority: it takes no new records; existing records, versions and permissions are unchanged. | L-LIFE (C16 Audit) |
| `FORM_CREATED` | Form created | A form definition was registered with the Authorization Authority. | L-BE-TEXT (Audit) |
| `FORM_DEFINITION_TRANSLATIONS_UPDATED` | Form name translations changed | The translations of the form's name and description changed; no translated text is recorded. | L-BE-TEXT (Audit) |
| `FORM_DRAFT_UPDATED` | Form draft changed | The form's draft changed (layout saved, restored from a version, a field, repeating group or related list defined). | L-BE-TEXT (Audit) |
| `FORM_RENAMED` | Form renamed | The form's display name changed; identity, versions, records and permissions are unchanged. | L-BE-TEXT (Audit) |
| `FORM_TRANSLATIONS_PUBLISHED` | Form translations published | A published form version's translations or source language changed; no translated text is recorded. | L-BE-TEXT (Audit) |
| `FORM_UNARCHIVED` | Form unarchived | The form was returned to use through the Authorization Authority; records can be created again. | L-LIFE (C16 Audit) |
| `FORM_VERSION_AUTHORITY_PUBLICATION_ABANDONED` | Unpublished version withdrawn from the Authority | A version staged with the Authorization Authority was never published, so it was withdrawn; nothing was registered. | L-BE-TEXT (Audit) |
| `FORM_VERSION_AUTHORITY_REGISTERED` | Form version registered | A published form version was registered with the Authorization Authority. | L-BE-TEXT (Audit) |
| `FORM_VERSION_AUTHORITY_REGISTRATION_FAILED` | Form version registration failed | A published form version could not be registered with the Authorization Authority; field search on the form stays unavailable until it is. | L-BE-TEXT (Audit) |
| `FORM_VERSION_BEHAVIOR_CHANGED` | Form version behaviour changed | Which published layout the form's records are viewed and edited with changed; no record, value or version changed. | L-BE-TEXT (Audit) |
| `FORM_VERSION_PUBLISHED` | Form version published | An immutable form version was published. | L-BE-TEXT (Audit) |
| `IMPORT_APPROVED` | Import approved | The importer approved the dry run with step-up; the Authority bound the approved item set. | L-BE-TEXT (Audit) |
| `IMPORT_ARTIFACTS_ERASED` | Import artifacts erased | Source parts, reports and the sealed job seed were deleted and their keys erased. | L-BE-TEXT (Audit) |
| `IMPORT_CANCELLED` | Import cancelled | The importer cancelled the import; the Authority revoked its authorization. | L-BE-TEXT (Audit) |
| `IMPORT_COMPLETED` | Import completed | Every approved item of the import was committed (Authority evidence). | L-BE-TEXT (Audit) |
| `IMPORT_DOCUMENT_REJECTED` | Import document rejected | A document version of an import was rejected by the document pipeline and is never visible. | L-BE-TEXT (Audit) |
| `IMPORT_DRY_RUN_COMPLETED` | Import dry run completed | A no-write dry run validated the import source against the target form. | L-BE-TEXT (Audit) |
| `IMPORT_DUPLICATES_RESOLVED` | Import duplicates resolved | The importer chose explicitly how each duplicate collision group is handled. | L-BE-TEXT (Audit) |
| `IMPORT_EXPIRED` | Import expired | The sweeper revoked an expired or abandoned import authorization. | L-BE-TEXT (Audit) |
| `IMPORT_FAILED` | Import failed | The import stopped on a security, integrity, permission or Authority failure. | L-BE-TEXT (Audit) |
| `IMPORT_MAC_KEY_ROTATED` | Import MAC key rotated | An approved rotation created the organization's next duplicate-ledger MAC key version and made it current; earlier versions are kept while ledger entries use them. | L-IMPREC (C16 Imports) |
| `IMPORT_OPERATOR_APPROVAL_APPROVED` | Import operator approval approved | A second Security Administrator or Organization Owner approved an import operator action. | L-IMPREC (C16 Imports) |
| `IMPORT_OPERATOR_APPROVAL_REJECTED` | Import operator approval rejected | A second Security Administrator or Organization Owner rejected an import operator action. | L-IMPREC (C16 Imports) |
| `IMPORT_OPERATOR_APPROVAL_REQUESTED` | Import operator approval requested | A Security Administrator or Organization Owner requested a two-person approval to release an ended import's source keys or to rotate the duplicate-ledger MAC key. | L-IMPREC (C16 Imports) |
| `IMPORT_OPERATOR_APPROVAL_WITHDRAWN` | Import operator approval withdrawn | The requester withdrew an import operator approval. | L-IMPREC (C16 Imports) |
| `IMPORT_OUTCOMES_RECONCILED` | Import outcomes reconciled | An import that ended without readable Authority evidence had its row outcomes and counts derived from the Authority's evidence afterwards. | L-BE-TEXT (Audit) |
| `IMPORT_PARTIALLY_COMPLETED` | Import partially completed | The import ended with per-item data errors or rejected documents (Authority evidence). | L-BE-TEXT (Audit) |
| `IMPORT_PAUSED` | Import paused | Processing of an import paused (retryable). | L-BE-TEXT (Audit) |
| `IMPORT_QUARANTINED` | Import quarantined | The import stopped on an integrity incident. | L-BE-TEXT (Audit) |
| `IMPORT_RECONCILIATION_UNRESOLVED` | Import reconciliation unresolved | An ended import's outcomes or duplicate ledger could not be reconciled from the Authority's evidence; its source record keys stay held for other imports until it is reconciled or an operator resolves it (Phase C16). | L-BE-TEXT (Audit) |
| `IMPORT_REPORT_DOWNLOADED` | Import report downloaded | The importer downloaded an import report. | L-BE-TEXT (Audit) |
| `IMPORT_RESUMED` | Import resumed | Processing of an import resumed from its last committed item. | L-BE-TEXT (Audit) |
| `IMPORT_RETRIED` | Import retried | A refused registration batch was retried under the next attempt number. | L-BE-TEXT (Audit) |
| `IMPORT_SESSION_REBOUND` | Import session rebound | The import authorization was rebound to the importer's new session with step-up. | L-BE-TEXT (Audit) |
| `IMPORT_SOURCE_KEYS_RELEASED` | Import source keys released | An approved operator release of an ended import was executed from the Authority's evidence only: ledger entries were written for the records the Authority shows imported, and the import no longer holds its source keys. | L-IMPREC (C16 Imports) |
| `IMPORT_SOURCE_REJECTED` | Import source rejected | The import source was refused (scan, format or limit). | L-BE-TEXT (Audit) |
| `IMPORT_SOURCE_UPLOADED` | Import source uploaded | The import source was uploaded, encrypted at rest and identified. | L-BE-TEXT (Audit) |
| `IMPORT_STALE` | Import stale | The target form version or layout changed; the import needs a new dry run and approval. | L-BE-TEXT (Audit) |
| `IMPORT_SUBMITTED` | Import submitted | An import job was created for a target form. | L-BE-TEXT (Audit) |
| `MEMBERSHIP_DISABLED` | Membership disabled | A membership was disabled; sessions were revoked and roles and shares kept. | L-BE-TEXT (Audit) |
| `MEMBERSHIP_ENABLED` | Membership re-enabled | A membership was re-enabled. | L-BE-TEXT (Audit) |
| `MEMBERSHIP_REQUESTED` | Membership requested | A membership was requested and awaits two operator approvals. | L-BE-TEXT (Audit) |
| `MEMBERSHIP_REQUEST_CANCELLED` | Membership request cancelled | A pending membership request was cancelled. | L-BE-TEXT (Audit) |
| `MEMBERSHIP_REQUEST_REPLACED` | Membership request edited | A pending membership request was replaced by a new request awaiting two operator approvals. | L-BE-TEXT (Audit) |
| `MEMBER_OWNED_RECORDS_VIEWED` | Member's owned records listed | The records a member owns were listed for reassignment. | L-BE-TEXT (Audit) |
| `MIGRATION_IMPORT_CANCELLED` | Migration import cancelled | The migration import was cancelled; nothing committed was rolled back. | L-MIGI (C17 Audit) |
| `MIGRATION_IMPORT_COMPLETED` | Migration import completed | Every form, version, record and approved owner of the package was imported through the normal paths. | L-MIGI (C17 Audit) |
| `MIGRATION_IMPORT_FAILED` | Migration import failed | The migration package was refused. | L-MIGI (C17 Audit) |
| `MIGRATION_IMPORT_MAPPING_APPROVED` | Migration identity mapping approved | The Authority approved the identity mapping of a migration import (step-up); owner mappings are applied later as ordinary ownership transfers. | L-MIGI (C17 Audit) |
| `MIGRATION_IMPORT_PARTIALLY_COMPLETED` | Migration import partially completed | The migration import ended; some records or owners were refused by the normal paths and are reported. | L-MIGI (C17 Audit) |
| `MIGRATION_IMPORT_SUBMITTED` | Migration import created | A migration import of a signed package was created. | L-MIGI (C17 Audit) |
| `MIGRATION_IMPORT_VERIFIED` | Migration package verified | The package's signature, manifest, entries and organization binding were verified; the signature confers no permission. | L-MIGI (C17 Audit) |
| `OPTION_LIST_CHANGED` | Shared option list changed | A shared option list was created or changed; fields keep their own copies until they sync. | L-BE-TEXT (Audit) |
| `FIELD_CONCEPT_CHANGED` | Field concept changed | An organization field concept was created or changed, or a field was mapped to or unmapped from a concept; concepts confer no search or read permission. | L-BE-TEXT (Audit) |
| `ORGANIZATION_CATALOG_OPTION_DISABLED` | Catalogue option disabled | The organization disabled a catalogue option for new selections; stored values and published versions are unchanged. | L-BE-TEXT (Audit) |
| `ORGANIZATION_CATALOG_OPTION_ENABLED` | Catalogue option enabled | The organization enabled a catalogue option again for new selections. | L-BE-TEXT (Audit) |
| `ORGANIZATION_LIST_DEFAULT_CHANGED` | List default changed | The organization's default option of a list changed; stored values are unchanged. | L-BE-TEXT (Audit) |
| `ORGANIZATION_LIST_DEPENDENCY_UPDATED` | List dependencies changed | The organization's own dependent-list associations changed; global associations and stored values are unchanged. | L-BE-TEXT (Audit) |
| `ORGANIZATION_LOGO_REPLACED` | Organization logo replaced | The organization logo was replaced. | L-BE-TEXT (Audit) |
| `ORGANIZATION_LOGO_UPLOADED` | Organization logo uploaded | The organization logo was uploaded. | L-BE-TEXT (Audit) |
| `ORGANIZATION_OPTION_AFFINITY_UPDATED` | Option affinities changed | The organization's geographic affinity overrides changed; only the order of choices is affected. | L-BE-TEXT (Audit) |
| `ORGANIZATION_OPTION_POLICY_UPDATED` | Catalogue availability changed | The organization changed which catalogue options are available for new selections; stored values and published versions are unchanged. | L-BE-TEXT (Audit) |
| `ORGANIZATION_OWNER_CHANGE_PROPOSED` | Owner change proposed | An organization owner change was proposed and needs a second owner. | L-BE-TEXT (Audit) |
| `ORGANIZATION_RECORD_SECURITY_POLICY_UPDATED` | Organization record security minimum changed | An organization owner changed the organization's record security minimum at the Authority. | L-BIZ (C15 outstanding Audit) |
| `ORGANIZATION_ROLE_GRANTED` | Organization role granted | An organization role was granted (committed by the Authority). | L-BE-TEXT (Audit) |
| `ORGANIZATION_ROLE_REVOKED` | Organization role revoked | An organization role was revoked (committed by the Authority). | L-BE-TEXT (Audit) |
| `ORGANIZATION_SECURITY_POLICY_UPDATED` | Data-protection policy changed | The organization's data-protection policy was changed by an organization owner. | L-BE-TEXT (Audit) |
| `ORGANIZATION_SETTINGS_UPDATED` | Organization settings changed | The organization's regional defaults or branding changed. | L-BE-TEXT (Audit) |
| `RECORD_ACCESS_GRANTED` | Record shared | A field-scoped share was committed by the Authority. | L-BE-TEXT (Audit) |
| `RECORD_ACCESS_REVOKED` | Record share revoked | A share was revoked at the Authority barrier. | L-BE-TEXT (Audit) |
| `RECORD_ARCHIVED` | Record archived | The record's status changed. | L-BE-TEXT (Audit) |
| `RECORD_CHALLENGE_DISABLED` | Record challenge disabled | The record's owner disabled the passphrase challenge at the Authority; every unlock was revoked. | L-BIZ (C15 Audit) |
| `RECORD_CHALLENGE_ENABLED` | Record challenge enabled | The record's owner enabled a passphrase challenge at the Authority; every unlock was revoked. | L-BIZ (C15 Audit) |
| `RECORD_CHALLENGE_RECOVERY_APPROVED` | Passphrase recovery approved | An organization owner or security administrator approved the passphrase recovery; the requester may set a new passphrase once within 30 minutes. | L-BIZ (C15 outstanding Audit) |
| `RECORD_CHALLENGE_RECOVERY_COMPLETED` | Passphrase recovery completed | The requester set a new passphrase through the approved recovery; every unlock was revoked. | L-BIZ (C15 outstanding Audit) |
| `RECORD_CHALLENGE_RECOVERY_REJECTED` | Passphrase recovery rejected | An organization owner or security administrator rejected the passphrase recovery. | L-BIZ (C15 outstanding Audit) |
| `RECORD_CHALLENGE_RECOVERY_REQUESTED` | Passphrase recovery requested | The record's owner asked for a dual-control recovery of a lost passphrase. | L-BIZ (C15 outstanding Audit) |
| `RECORD_CHALLENGE_RECOVERY_WITHDRAWN` | Passphrase recovery withdrawn | The requester withdrew the passphrase recovery request. | L-BIZ (C15 outstanding Audit) |
| `RECORD_CHALLENGE_ROTATED` | Record challenge passphrase changed | The record's owner changed the challenge passphrase at the Authority; every unlock was revoked. | L-BIZ (C15 Audit) |
| `RECORD_CREATED` | Record created | A record was registered with the Authorization Authority. | L-BE-TEXT (Audit) |
| `RECORD_EXPORTERS_CHANGED` | Record export permission changed | Who may export the form's records changed (users only; committed by the Authority). | L-BE-TEXT (Audit) |
| `RECORD_IMPORTERS_CHANGED` | Record import permission changed | Who may import records into the form changed (users only; committed by the Authority). | L-BE-TEXT (Audit) |
| `RECORD_LIFECYCLE_DENIED` | Record status change refused | A record status change was refused. | L-BE-TEXT (Audit) |
| `RECORD_OWNERSHIP_HISTORY_VIEWED` | Ownership history viewed | A record's ownership history was viewed. | L-BE-TEXT (Audit) |
| `RECORD_OWNERSHIP_TRANSFERRED` | Record ownership transferred | The record's owner changed. | L-BE-TEXT (Audit) |
| `RECORD_REGISTRATION_ABANDONED` | Record registration abandoned | The Authority abandoned a record registration that never received accepted content; its list slot was freed and a later resumption is refused. | L-IMPREC (C16 Imports) |
| `RECORD_REOPENED` | Record reopened | The record's status changed. | L-BE-TEXT (Audit) |
| `RECORD_SECURITY_POLICY_UPDATED` | Form record security policy changed | A designer changed the form's record security policy at the Authority (passphrase requirement and discovery mode). | L-BIZ (C15 outstanding Audit) |
| `RECORD_REVISION_IMPORTED` | Record revisions imported | Content revisions were committed by the importer from a migration package; the original actor and time are kept as provenance only. | L-MIGI (C17 Audit) |
| `RECORD_SUBMITTED` | Record submitted | The record's status changed. | L-BE-TEXT (Audit) |
| `RECORD_UNARCHIVED` | Record unarchived | The record's status changed. | L-BE-TEXT (Audit) |
| `RECORD_UNLOCKS_REVOKED` | Record unlocks revoked | The record's owner revoked every current unlock of the record at the Authority. | L-BIZ (C15 Audit) |
| `RECORD_UNLOCK_FAILED` | Record unlock refused | The Authority refused an attempt to unlock the record (wrong passphrase or attempts locked out). | L-BIZ (C15 Audit) |
| `RECORD_UNLOCK_SUCCEEDED` | Record unlocked | The Authority verified the record's passphrase and unlocked the record for this user's session. | L-BIZ (C15 Audit) |
| `RECORD_UPDATED` | Record edited | A new accepted content revision of the record was committed. | L-BE-TEXT (Audit) |
| `RECORD_VERSION_RESTORED` | Earlier record version restored | An earlier version of the record was restored as a new revision. | L-BE-TEXT (Audit) |
| `RECORD_VERSION_VIEWED` | Earlier record version viewed | An earlier verified version of the record was opened read-only. | L-BE-TEXT (Audit) |
| `RECORD_VIEWED` | Record viewed | A verified record was read. | L-BE-TEXT (Audit) |
| `SECURITY_ADMINISTRATOR_APPOINTED` | Security Administrator appointed | A member was appointed Security Administrator. | L-BE-TEXT (Audit) |
| `SECURITY_ADMINISTRATOR_REMOVED` | Security Administrator removed | A member's Security Administrator role was removed. | L-BE-TEXT (Audit) |
| `SECURITY_AUDITOR_APPOINTED` | Security Auditor appointed | A member was appointed Security Auditor. | L-BE-TEXT (Audit) |
| `SECURITY_AUDITOR_REMOVED` | Security Auditor removed | A member's Security Auditor role was removed. | L-BE-TEXT (Audit) |
| `SECURITY_INCIDENT_ASSIGNED` | Security incident assigned | A security incident's investigator changed. | L-BE-TEXT (Audit) |
| `SECURITY_INCIDENT_DETECTED` | Security incident detected | A verification problem was observed while serving a request. | L-BE-TEXT (Audit) |
| `SECURITY_INCIDENT_NOTE_ADDED` | Investigation note added | An investigation note was added; its text is not in the audit. | L-BE-TEXT (Audit) |
| `SECURITY_INCIDENT_STATUS_CHANGED` | Security incident status changed | A security incident's status changed. | L-BE-TEXT (Audit) |
| `SECURITY_INCIDENT_VIEWED` | Security incident viewed | A security incident was viewed. | L-BE-TEXT (Audit) |
| `TEAM_MEMBERSHIP_OPERATION_RECHECKED` | Team membership operation rechecked | A team membership operation was checked again; no command was submitted. | L-BE-TEXT (Audit) |
| `TEAM_MEMBERSHIP_OPERATION_REVIEWED` | Team membership failure reviewed | A team membership operation failure was reviewed by an administrator. | L-BE-TEXT (Audit) |
| `TEAM_MEMBERSHIP_PROJECTION_DRIFT` | Team roster corrected | The team roster differed from the Authority at the same membership revision and was corrected to the Authority state. | L-BE-TEXT (Audit) |
| `TEAM_MEMBERSHIP_RECONCILIATION_FAILED` | Team membership reconciliation failed | A team membership command could not be reconciled with the Authority. | L-BE-TEXT (Audit) |
| `TEAM_RENAMED` | Team renamed | A team's display label changed; Authority membership is unchanged. | L-BE-TEXT (Audit) |
| `USER_PREFERENCES_UPDATED` | Personal preferences changed | A member changed their regional preferences (modes only). | L-BE-TEXT (Audit) |
| `USER_PROFILE_UPDATED` | Profile updated | A member's profile was updated. | L-BE-TEXT (Audit) |
| `LEGAL_HOLD_PLACED` | Legal hold placed | A legal hold was placed; nothing in its scope can be purged while it is active. | L-RET (Audit) |
| `LEGAL_HOLD_RELEASED` | Legal hold released | A legal hold was released. | L-RET (Audit) |
| `RETENTION_POLICY_UPDATED` | Retention policy changed | An organization owner changed a retention period; nothing is deleted until a purge is proposed and approved. | L-RET (Audit) |
| `RETENTION_PURGE_APPROVED` | Purge approved | A second administrator approved the retention purge with step-up; the worker disposes the eligible items. | L-RET (Audit) |
| `RETENTION_PURGE_COMPLETED` | Purge completed | The retention worker finished a purge run; the disposition report lists each outcome. | L-RET (Audit) |
| `RETENTION_PURGE_PROPOSED` | Purge proposed | An administrator proposed a retention purge; a different administrator must approve it. | L-RET (Audit) |
| `RETENTION_PURGE_REJECTED` | Purge rejected | A second administrator rejected the retention purge; nothing was deleted. | L-RET (Audit) |
| `RETENTION_PURGE_WITHDRAWN` | Purge withdrawn | The proposer withdrew the retention purge; nothing was deleted. | L-RET (Audit) |

## Audit metadata keys

Metadata items carry their catalog `key`; the client labels them from these rows (`label` in responses is a deprecated fallback).
Withheld items now also carry `key` and `policyCode`. Phase 3: a boolean item carries `booleanValue` (true/false), its authoritative
value for the client; its `value` "Yes"/"No" is a deprecated English fallback. Kinds: Identifier, Count, Status, Code (a comma-separated list of codes is shown
as a list), DirectoryName, or Withheld with its policy code. A key whose English label differs by action is also listed per action
(column Action); the client prefers the per-action row.

| Key | Action | Kind | English label | Owner lane |
|---|---|---|---|---|
| `accessKind` | — | Code | Access kind | L-BE-TEXT (Audit) |
| `added` | — | Count | Options added | L-BE-TEXT (Audit) |
| `addedAffinityCount` | — | Count | Affinities added | L-BE-TEXT (Audit) |
| `addedDependencyCount` | — | Count | Associations added | L-BE-TEXT (Audit) |
| `addedElements` | — | Count | Elements added | L-BE-TEXT (Audit) |
| `approvalReference` | — | Withheld FREE_TEXT | Approval reference | L-BE-TEXT (Audit) |
| `approvalScope` | — | Code | Approval scope | L-BE-TEXT (Audit) |
| `approvedItemCount` | — | Count | Approved items | L-BE-TEXT (Audit) |
| `approverUserId` | — | Identifier | Approver | L-BE-TEXT (Audit) |
| `assigneeUserId` | — | Identifier | Investigator | L-BE-TEXT (Audit) |
| `attachmentVersionIds` | — | Count | Document versions | L-BE-TEXT (Audit) |
| `attemptCount` | — | Count | Attempts | L-BE-TEXT (Audit) |
| `attemptNumber` | — | Count | Attempt | L-BE-TEXT (Audit) |
| `attempts` | — | Count | Attempts | L-BE-TEXT (Audit) |
| `attestationId` | — | Identifier | Attestation | L-BE-TEXT (Audit) |
| `authorityCommandId` | — | Identifier | Authority command | L-BE-TEXT (Audit) |
| `authorityCommandOperationId` | — | Identifier | Operation | L-BE-TEXT (Audit) |
| `authorityJournalRevision` | — | Count | Authority audit-stream revision | L-BE-TEXT (Audit) |
| `authorizationRevision` | — | Count | Authorization revision | L-BE-TEXT (Audit) |
| `behaviourChanges` | — | Count | Behaviour changes | L-BE-TEXT (Audit) |
| `businessMissingRecordCount` | — | Count | Records missing in the application | L-BE-TEXT (Audit) |
| `businessOnlyRecordCount` | — | Count | Records only in the application | L-BE-TEXT (Audit) |
| `cancelledMigrationId` | — | Identifier | Cancelled migration | L-BE-TEXT (Audit) |
| `catalogHeadRevision` | — | Count | Catalogue head revision | L-BE-TEXT (Audit) |
| `catalogOptionId` | — | Identifier | Catalogue option | L-BE-TEXT (Audit) |
| `catalogOptionKey` | — | Code | Option key | L-BE-TEXT (Audit) |
| `catalogTypeKey` | — | Code | Catalogue type | L-BE-TEXT (Audit) |
| `challengePolicyVersion` | — | Count | Challenge policy version | L-BIZ (C15 Audit) |
| `challengeRequirement` | — | Status | Passphrase requirement | L-BIZ (C15 outstanding Audit) |
| `change` | — | Code | Change | L-BE-TEXT (Audit) |
| `changeReason` | — | Withheld FREE_TEXT | Change reason | L-BE-TEXT (Audit) |
| `changedAffinityCount` | — | Count | Affinities changed | L-BE-TEXT (Audit) |
| `changedFieldKeys` | — | Withheld DESIGN_LABEL | Changed fields | L-BE-TEXT (Audit) |
| `changedFields` | — | Code | Changed profile fields | L-BE-TEXT (Audit) |
| `changedOptionCount` | — | Count | Options changed | L-BE-TEXT (Audit) |
| `changedTranslationCount` | — | Count | Changed translations | L-BE-TEXT (Audit) |
| `changes` | — | Count | Changes | L-BE-TEXT (Audit) |
| `childFormDefinitionId` | — | Identifier | Child form | L-BE-TEXT (Audit) |
| `childLinkRemoved` | — | Status | Child list slot freed | L-IMPREC (C16 Imports) |
| `childOptionListId` | — | Identifier | Child list | L-BE-TEXT (Audit) |
| `chunkCount` | — | Count | Chunks | L-BE-TEXT (Audit) |
| `classification` | — | Code | Classification | L-BE-TEXT (Audit) |
| `clearedFieldKeys` | — | Withheld DESIGN_LABEL | Cleared fields | L-BE-TEXT (Audit) |
| `code` | — | Code | Refusal code | L-BE-TEXT (Audit) |
| `commandId` | — | Identifier | Authority command | L-BE-TEXT (Audit) |
| `commandKind` | — | Code | Command kind | L-BE-TEXT (Audit) |
| `committedItemCount` | — | Count | Committed items | L-BE-TEXT (Audit) |
| `committedWithoutStoredKeyCount` | — | Count | Committed items without a stored key | L-IMPREC (C16 Imports) |
| `complete` | — | Status | Complete projection | L-BE-TEXT (Audit) |
| `completedRecordCount` | — | Count | Records completed | L-BE-TEXT (Audit) |
| `compliantRecordCount` | — | Count | Compliant records | L-BE-TEXT (Audit) |
| `conceptChange` | — | Code | Change | L-BE-TEXT (Audit) |
| `conceptDataType` | — | Code | Concept data type | L-BE-TEXT (Audit) |
| `conditionCode` | — | Code | Condition | L-BE-TEXT (Audit) |
| `contentRevision` | — | Count | Content revision | L-BE-TEXT (Audit) |
| `convertedValueCount` | — | Count | Values converted | L-BE-TEXT (Audit) |
| `correctedRowCount` | — | Count | Rows corrected | L-BE-TEXT (Audit) |
| `crossOrganization` | — | Status | Cross-organization | L-MIGI (C17 Audit) |
| `current.defaultCountryCode` | — | Code | Country | L-BE-TEXT (Audit) |
| `current.defaultDateFormatPresetKey` | — | Code | Date format | L-BE-TEXT (Audit) |
| `current.defaultIanaTimeZoneId` | — | Code | Time zone | L-BE-TEXT (Audit) |
| `current.defaultLanguageCode` | — | Code | Language | L-BE-TEXT (Audit) |
| `current.defaultNumberFormatPresetKey` | — | Code | Number format | L-BE-TEXT (Audit) |
| `current.defaultRegionCode` | — | Code | Region | L-BE-TEXT (Audit) |
| `currentContentRevision` | — | Count | Current revision | L-BE-TEXT (Audit) |
| `currentFormVersionId` | — | Identifier | Current version | L-BE-TEXT (Audit) |
| `dataErrorItemCount` | — | Count | Items with data errors | L-BE-TEXT (Audit) |
| `dataGovernanceGrantId` | — | Identifier | Data-governance grant | L-MIGX (Audit, C17) |
| `dataType` | — | Code | Data type | L-BE-TEXT (Audit) |
| `dateFormat` | — | Status | Date format mode | L-BE-TEXT (Audit) |
| `deactivated` | — | Count | Options deactivated | L-BE-TEXT (Audit) |
| `decryptFailedValueCount` | — | Count | Values that failed to decrypt | L-BE-TEXT (Audit) |
| `decryptedRecordsToReencrypt` | — | Count | Records to re-encrypt | L-BE-TEXT (Audit) |
| `defaultOptionListItemId` | — | Identifier | Default option | L-BE-TEXT (Audit) |
| `defaultReplaced` | — | Status | Default replaced | L-BE-TEXT (Audit) |
| `deliveryOutcome` | — | Status | Delivery (business-reported) | L-BE-TEXT (Audit) |
| `descriptionChanged` | — | Status | Description changed | L-BE-TEXT (Audit) |
| `detail` | — | Withheld DESIGN_DIFF | Change detail | L-BE-TEXT (Audit) |
| `detectedContentType` | — | Code | Detected content type | L-BE-TEXT (Audit) |
| `detectionSource` | — | Code | Detection source | L-BE-TEXT (Audit) |
| `direction` | — | Status | Direction | L-BE-TEXT (Audit) |
| `disabledOptionCount` | — | Count | Options disabled | L-BE-TEXT (Audit) |
| `discoveryMode` | — | Status | Discovery mode | L-BIZ (C15 outstanding Audit) |
| `documentCount` | — | Count | Documents | L-BE-TEXT (Audit) |
| `documentEntryCount` | — | Count | Documents | L-BE-TEXT (Audit) |
| `downloadAuthorizationId` | — | Identifier | Download authorization | L-BE-TEXT (Audit) |
| `draftRevision` | — | Count | Draft revision | L-BE-TEXT (Audit) |
| `dryRunDigest` | — | Identifier | Dry-run digest | L-BE-TEXT (Audit) |
| `editBasis` | — | Status | Edit basis | L-BE-TEXT (Audit) |
| `effectiveMember` | — | Status | Member at that revision | L-BE-TEXT (Audit) |
| `effectiveMembershipRevision` | — | Count | Membership revision | L-BE-TEXT (Audit) |
| `elements` | — | Count | Layout elements | L-BE-TEXT (Audit) |
| `enabledOptionCount` | — | Count | Options enabled | L-BE-TEXT (Audit) |
| `errorCode` | — | Code | Error code | L-BE-TEXT (Audit) |
| `errorItemCount` | — | Count | Items with errors | L-BE-TEXT (Audit) |
| `excludedGroupCount` | — | Count | Groups excluded | L-BE-TEXT (Audit) |
| `excludedItemCount` | — | Count | Excluded items | L-BE-TEXT (Audit) |
| `expectedMacKeyVersion` | — | Count | Current MAC key version | L-IMPREC (C16 Imports) |
| `expectedRecordCount` | — | Count | Expected records | L-BE-TEXT (Audit) |
| `explanationProvided` | — | Status | Explanation provided | L-BE-TEXT (Audit) |
| `exportFormat` | — | Code | Format | L-BE-TEXT (Audit) |
| `exportIntent` | — | Code | Export intent | L-MIGX (Audit, C17) |
| `exportJobId` | — | Identifier | Export job | L-BE-TEXT (Audit) |
| `exposureWindowEnd` | — | Code | Exposure window end | L-BE-TEXT (Audit) |
| `exposureWindowStart` | — | Code | Exposure window start | L-BE-TEXT (Audit) |
| `failedCount` | — | Count | Not imported | L-MIGI (C17 Audit) |
| `failedRecordCount` | — | Count | Records failed | L-BE-TEXT (Audit) |
| `failureCode` | — | Code | Failure code | L-BE-TEXT (Audit) |
| `fieldConceptId` | — | Identifier | Concept | L-BE-TEXT (Audit) |
| `fieldConceptRevision` | — | Count | Concept revision | L-BE-TEXT (Audit) |
| `fieldDefinitionRevision` | — | Count | Field revision | L-BE-TEXT (Audit) |
| `fieldKey` | — | Withheld DESIGN_LABEL | Field key | L-BE-TEXT (Audit) |
| `fieldKeys` | — | Withheld RECORD_SCOPE | Shared fields | L-BE-TEXT (Audit) |
| `fieldValueItemId` | — | Identifier | Field value item | L-BE-TEXT (Audit) |
| `fields` | — | Count | Fields | L-BE-TEXT (Audit) |
| `excludedFieldKeys` | — | Withheld DESIGN_LABEL | Fields left out | C16 L-REC (Audit) |
| `fileAttachmentId` | — | Identifier | Document | L-BE-TEXT (Audit) |
| `filterDigest` | — | Identifier | Filter digest | L-BE-TEXT (Audit) |
| `formDefinitionId` | — | Identifier | Form | L-BIZ (C15 outstanding Audit); L-MIGX (Audit, C17) |
| `formCount` | — | Count | Forms | L-MIGI (C17 Audit) |
| `formDefinitionName` | — | DirectoryName | New name | L-BE-TEXT (Audit) |
| `formDefinitionRevision` | — | Count | Form revision | L-BE-TEXT (Audit) |
| `formRecordId` | — | Identifier | Record | L-BE-TEXT (Audit) |
| `fromStatus` | — | Status | From | L-BE-TEXT (Audit) |
| `fromVersionNumber` | — | Count | Restored from version | L-BE-TEXT (Audit) |
| `grantScopeKind` | — | Code | Grant scope | L-MIGX (Audit, C17) |
| `grantStatus` | — | Status | Grant status | L-MIGX (Audit, C17) |
| `grantTeams` | — | Count | Teams granted | L-BE-TEXT (Audit) |
| `grantUsers` | — | Count | Users granted | L-BE-TEXT (Audit) |
| `groupChanges` | — | Withheld DESIGN_DIFF | Repeating group changes | L-BE-TEXT (Audit) |
| `groupDefinitionId` | — | Identifier | Repeating group | L-BE-TEXT (Audit) |
| `groupKey` | — | Withheld DESIGN_LABEL | Group key | L-BE-TEXT (Audit) |
| `idempotencyKeyDigest` | — | Identifier | Idempotency key digest | L-BE-TEXT (Audit) |
| `ignoredClaimCount` | — | Count | Ignored claims | L-MIGI (C17 Audit) |
| `importAuthorizationId` | — | Identifier | Import authorization | L-BE-TEXT (Audit) |
| `importJobId` | — | Identifier | Import job | L-BE-TEXT (Audit) |
| `importOperatorApprovalId` | — | Identifier | Operator approval | L-IMPREC (C16 Imports) |
| `importedGroupCount` | — | Count | Groups imported as new | L-BE-TEXT (Audit) |
| `incidentStatus` | — | Status | Status | L-BE-TEXT (Audit) |
| `incidentType` | — | Code | Incident type | L-BE-TEXT (Audit) |
| `independentlyReconciled` | — | Status | Independently reconciled | L-BE-TEXT (Audit) |
| `initialRole` | — | Code | Initial role | L-BE-TEXT (Audit) |
| `initiatedByUserId` | — | Identifier | Initiated by | L-BE-TEXT (Audit) |
| `isListEnabled` | — | Status | List enabled | L-BE-TEXT (Audit) |
| `itemCount` | — | Count | Items | L-BE-TEXT (Audit) |
| `items` | — | Count | Options | L-BE-TEXT (Audit) |
| `key` | — | Withheld DESIGN_LABEL | Related list key | L-BE-TEXT (Audit) |
| `language` | — | Status | Language mode | L-BE-TEXT (Audit) |
| `languagesAdded` | — | Code | Languages added | L-BE-TEXT (Audit) |
| `languagesChanged` | — | Code | Languages changed | L-BE-TEXT (Audit) |
| `languagesRemoved` | — | Code | Languages removed | L-BE-TEXT (Audit) |
| `lastErrorCode` | — | Code | Last error code | L-BE-TEXT (Audit) |
| `lateCommitDetected` | — | Status | Late commit detected | L-BE-TEXT (Audit) |
| `ledgerEntryCount` | — | Count | Ledger entries | L-IMPREC (C16 Imports) |
| `lifecycleStatus` | — | Code | New lifecycle | L-LIFE (C16 Audit) |
| `logoSha256` | — | Identifier | Logo SHA-256 | L-BE-TEXT (Audit) |
| `logoSizeBytes` | — | Count | Size (bytes) | L-BE-TEXT (Audit) |
| `loosened` | — | Status | Loosened | L-BE-TEXT (Audit) |
| `manifestSha256` | — | Identifier | Manifest SHA-256 | L-BE-TEXT (Audit) |
| `mappedTargetCount` | — | Count | Mapped principals | L-MIGI (C17 Audit) |
| `mappingDigest` | — | Identifier | Mapping digest | L-MIGI (C17 Audit) |
| `memberUserId` | — | Identifier | Member | L-BE-TEXT (Audit) |
| `migrationImportJobId` | — | Identifier | Migration import | L-MIGI (C17 Audit) |
| `minimumFieldClassification` | — | Code | Minimum classification | L-BE-TEXT (Audit) |
| `mode` | — | Status | Mode | L-BE-TEXT (Audit) |
| `nameSourceLanguage` | — | Code | Name source language | L-BE-TEXT (Audit) |
| `nameTranslationsRevision` | — | Count | Name translations revision | L-BE-TEXT (Audit) |
| `newDisplayName` | — | Withheld DESIGN_LABEL | New field label | L-BE-TEXT (Audit) |
| `newMacKeyVersion` | — | Count | New key version | L-IMPREC (C16 Imports) |
| `notStartedItemCount` | — | Count | Not started | L-BE-TEXT (Audit) |
| `noteLength` | — | Withheld FREE_TEXT | Note length | L-BE-TEXT (Audit) |
| `numberFormat` | — | Status | Number format mode | L-BE-TEXT (Audit) |
| `oldFormRemainingRecordCount` | — | Count | Records in the old form | L-BE-TEXT (Audit) |
| `operationId` | — | Identifier | Content operation | L-BE-TEXT (Audit) |
| `operationState` | — | Status | State | L-BE-TEXT (Audit) |
| `operatorAction` | — | Code | Operator action | L-IMPREC (C16 Imports) |
| `operators` | — | Code | Operators | L-BE-TEXT (Audit) |
| `optionListId` | — | Identifier | Option list | L-BE-TEXT (Audit) |
| `optionListRevision` | — | Count | Option list revision | L-BE-TEXT (Audit) |
| `optionSelectionMode` | — | Code | Option selection | L-BE-TEXT (Audit) |
| `organizationDefaultsHeadRevision` | — | Count | Organization defaults head revision | L-BE-TEXT (Audit) |
| `originalRequestId` | — | Identifier | Original request | L-BE-TEXT (Audit) |
| `ownerCount` | — | Count | Owners applied | L-MIGI (C17 Audit) |
| `ownerMappingCount` | — | Count | Owner mappings | L-MIGI (C17 Audit) |
| `packageIntent` | — | Code | Package intent | L-MIGI (C17 Audit) |
| `parentGroupDefinitionId` | — | Identifier | Parent repeating group | L-BE-TEXT (Audit) |
| `parentOptionListId` | — | Identifier | Parent list | L-BE-TEXT (Audit) |
| `partCount` | — | Count | Parts | L-BE-TEXT (Audit) |
| `partsDigest` | — | Identifier | Parts digest | L-BE-TEXT (Audit) |
| `pendingCreationRecordCount` | — | Count | Records pending creation | L-BE-TEXT (Audit) |
| `partialRestore` | — | Status | Part of the version restored | C16 L-REC (Audit) |
| `plaintextAcknowledged` | — | Status | Plaintext acknowledged | L-BE-TEXT (Audit) |
| `plaintextDowngradePermitted` | — | Status | Encryption release | L-BE-TEXT (Audit) |
| `plaintextInternalFieldsPermitted` | — | Status | Plaintext Internal fields | L-BE-TEXT (Audit) |
| `plaintextSearchPermitted` | — | Status | Plaintext search | L-BE-TEXT (Audit) |
| `plaintextSizeBytes` | — | Count | Size (bytes) | L-BE-TEXT (Audit) |
| `policyRevision` | — | Count | Policy revision | L-BIZ (C15 outstanding Audit); L-RET (Audit) |
| `presentationChanges` | — | Count | Presentation changes | L-BE-TEXT (Audit) |
| `previous.defaultCountryCode` | — | Code | Previous country | L-BE-TEXT (Audit) |
| `previous.defaultDateFormatPresetKey` | — | Code | Previous date format | L-BE-TEXT (Audit) |
| `previous.defaultIanaTimeZoneId` | — | Code | Previous time zone | L-BE-TEXT (Audit) |
| `previous.defaultLanguageCode` | — | Code | Previous language | L-BE-TEXT (Audit) |
| `previous.defaultNumberFormatPresetKey` | — | Code | Previous number format | L-BE-TEXT (Audit) |
| `previous.defaultRegionCode` | — | Code | Previous region | L-BE-TEXT (Audit) |
| `previous.fieldClassification` | — | Code | Previous classification | L-BE-TEXT (Audit) |
| `previous.fieldProtectionMode` | — | Code | Previous protection | L-BE-TEXT (Audit) |
| `previous.minimumFieldClassification` | — | Code | Previous minimum classification | L-BE-TEXT (Audit) |
| `previous.plaintextDowngradePermitted` | — | Status | Previously: encryption release | L-BE-TEXT (Audit) |
| `previous.plaintextInternalFieldsPermitted` | — | Status | Previously: plaintext Internal fields | L-BE-TEXT (Audit) |
| `previous.plaintextSearchPermitted` | — | Status | Previously: plaintext search | L-BE-TEXT (Audit) |
| `previous.protectionPolicyRevision` | — | Count | Previous policy revision | L-BE-TEXT (Audit) |
| `previousAssigneeUserId` | — | Identifier | Previous investigator | L-BE-TEXT (Audit) |
| `previousClassification` | — | Code | Previous classification | L-BE-TEXT (Audit) |
| `previousDefaultOptionListItemId` | — | Identifier | Previous default option | L-BE-TEXT (Audit) |
| `previousDisplayName` | — | Withheld DESIGN_LABEL | Previous field label | L-BE-TEXT (Audit) |
| `previousErrorCode` | — | Code | Previous error code | L-BE-TEXT (Audit) |
| `previousFieldConceptId` | — | Identifier | Previous concept | L-BE-TEXT (Audit) |
| `previousFormDefinitionName` | — | DirectoryName | Previous name | L-BE-TEXT (Audit) |
| `previousGroupDefinitionId` | — | Identifier | Previous repeating group | L-BE-TEXT (Audit) |
| `previousLifecycleStatus` | — | Code | Previous lifecycle | L-LIFE (C16 Audit) |
| `previousMacKeyVersion` | — | Count | Previous key version | L-IMPREC (C16 Imports) |
| `previousNameSourceLanguage` | — | Code | Previous name source language | L-BE-TEXT (Audit) |
| `previousOperationState` | — | Status | Previous state | L-BE-TEXT (Audit) |
| `previousSourceLanguage` | — | Code | Previous source language | L-BE-TEXT (Audit) |
| `previousStatus` | — | Status | Previous status | L-BE-TEXT (Audit) |
| `previousTeamName` | — | DirectoryName | Previous name | L-BE-TEXT (Audit) |
| `previousVersionBehavior` | — | Code | Previous behaviour | L-BE-TEXT (Audit) |
| `proposalId` | — | Identifier | Proposal | L-BE-TEXT (Audit) |
| `protectedItemKind` | — | Code | Item kind | L-BE-TEXT (Audit) |
| `protectionMode` | — | Code | Protection | L-BE-TEXT (Audit) |
| `protectionPolicyRevision` | — | Count | Policy revision | L-BE-TEXT (Audit) |
| `quarantinedRecordCount` | — | Count | Quarantined records | L-BE-TEXT (Audit) |
| `reactivated` | — | Count | Options reactivated | L-BE-TEXT (Audit) |
| `reason` | — | Withheld FREE_TEXT | Reason | L-BE-TEXT (Audit) |
| `restoredDocumentCount` | — | Count | Documents restored | C16 L-REC (Audit) |
| `reasonCode` | — | Code | Reason code | L-BE-TEXT (Audit) |
| `receivedBytes` | — | Count | Bytes received | L-BE-TEXT (Audit) |
| `recipientTeamId` | — | Identifier | Recipient team | L-BE-TEXT (Audit) |
| `recipientUserId` | — | Identifier | Recipient user | L-BE-TEXT (Audit) |
| `reconciliationId` | — | Identifier | Reconciliation | L-BE-TEXT (Audit) |
| `reconciliationStopped` | — | Status | Reconciliation had stopped | L-IMPREC (C16 Imports) |
| `recordCount` | — | Count | Records | L-BE-TEXT (Audit) |
| `recordSetDigest` | — | Identifier | Record-set digest | L-BE-TEXT (Audit) |
| `recordShareId` | — | Identifier | Share | L-BE-TEXT (Audit) |
| `recoveryRequestId` | — | Identifier | Recovery request | L-BIZ (C15 outstanding Audit) |
| `recoveryStatus` | — | Status | Recovery status | L-BIZ (C15 outstanding Audit) |
| `registeredOnlyItemCount` | — | Count | Registered only | L-BE-TEXT (Audit) |
| `registrationSource` | — | Code | Registered by / Withdrawn by | L-BE-TEXT (Audit) |
| `registrationSource` | `FORM_VERSION_AUTHORITY_PUBLICATION_ABANDONED` | Code | Withdrawn by | L-BE-TEXT (Audit) |
| `registrationSource` | `FORM_VERSION_AUTHORITY_REGISTERED` | Code | Registered by | L-BE-TEXT (Audit) |
| `registrationSource` | `FORM_VERSION_AUTHORITY_REGISTRATION_FAILED` | Code | Registered by | L-BE-TEXT (Audit) |
| `rejectedDocumentCount` | — | Count | Rejected documents | L-BE-TEXT (Audit) |
| `relabeled` | — | Count | Options relabeled | L-BE-TEXT (Audit) |
| `relationship` | — | Withheld DESIGN_LABEL | Related list key | L-BE-TEXT (Audit) |
| `remaining` | — | Count | Remaining | L-BE-TEXT (Audit) |
| `removedAffinityCount` | — | Count | Affinities removed | L-BE-TEXT (Audit) |
| `removedDependencyCount` | — | Count | Associations removed | L-BE-TEXT (Audit) |
| `removedElements` | — | Count | Elements removed | L-BE-TEXT (Audit) |
| `reorderedDependencyCount` | — | Count | Associations reordered | L-BE-TEXT (Audit) |
| `replacementRequestId` | — | Identifier | Replacement request | L-BE-TEXT (Audit) |
| `reportKind` | — | Code | Report kind | L-BE-TEXT (Audit) |
| `reportRegenerated` | — | Status | Report regenerated | L-BE-TEXT (Audit) |
| `requestDigest` | — | Identifier | Request digest | L-BE-TEXT (Audit) |
| `requestId` | — | Identifier | Request | L-BE-TEXT (Audit) |
| `requestReason` | — | Withheld FREE_TEXT | Request reason | L-BE-TEXT (Audit) |
| `requestedFormRecordIds` | — | Count | Requested records | L-BE-TEXT (Audit) |
| `requestedRole` | — | Code | Requested role | L-BE-TEXT (Audit) |
| `requeued` | — | Count | Records requeued | L-BE-TEXT (Audit) |
| `retainedHistoryRevisionCount` | — | Count | Retained history revisions | L-BE-TEXT (Audit) |
| `retryReason` | — | Withheld FREE_TEXT | Retry reason | L-BE-TEXT (Audit) |
| `returnedCount` | — | Count | Changes shown / Records listed | L-BE-TEXT (Audit) |
| `returnedCount` | `MEMBER_OWNED_RECORDS_VIEWED` | Count | Records listed | L-BE-TEXT (Audit) |
| `returnedCount` | `RECORD_OWNERSHIP_HISTORY_VIEWED` | Count | Changes shown | L-BE-TEXT (Audit) |
| `reviewRequired` | — | Status | Review required | L-BE-TEXT (Audit) |
| `revision` | — | Count | List revision / Policy revision / Profile revision / Branding revision / Settings revision / Preference revision | L-BE-TEXT (Audit) |
| `revision` | `OPTION_LIST_CHANGED` | Count | List revision | L-BE-TEXT (Audit) |
| `revision` | `ORGANIZATION_LOGO_REPLACED` | Count | Branding revision | L-BE-TEXT (Audit) |
| `revision` | `ORGANIZATION_LOGO_UPLOADED` | Count | Branding revision | L-BE-TEXT (Audit) |
| `revision` | `ORGANIZATION_SECURITY_POLICY_UPDATED` | Count | Policy revision | L-BE-TEXT (Audit) |
| `revision` | `ORGANIZATION_SETTINGS_UPDATED` | Count | Settings revision | L-BE-TEXT (Audit) |
| `revision` | `USER_PREFERENCES_UPDATED` | Count | Preference revision | L-BE-TEXT (Audit) |
| `revision` | `USER_PROFILE_UPDATED` | Count | Profile revision | L-BE-TEXT (Audit) |
| `revisionCount` | — | Count | Revisions | L-MIGI (C17 Audit) |
| `revokeTeams` | — | Count | Teams revoked | L-BE-TEXT (Audit) |
| `revokeUsers` | — | Count | Users revoked | L-BE-TEXT (Audit) |
| `role` | — | Code | Access role | L-BE-TEXT (Audit) |
| `roleName` | — | Code | Role | L-BE-TEXT (Audit) |
| `rollbackOfMigrationId` | — | Identifier | Rolls back migration | L-BE-TEXT (Audit) |
| `scanner` | — | Code | Scanner | L-BE-TEXT (Audit) |
| `scopeDigest` | — | Identifier | Scope digest | L-BE-TEXT (Audit) |
| `scopeKind` | — | Code | Scope kind | L-BE-TEXT (Audit) |
| `securityCommandId` | — | Identifier | Authority command | L-BE-TEXT (Audit) |
| `securityIncidentNoteId` | — | Identifier | Note | L-BE-TEXT (Audit) |
| `self` | — | Status | Own profile | L-BE-TEXT (Audit) |
| `sharedEdit` | — | Status | Shared edit | L-BE-TEXT (Audit) |
| `signature` | — | Code | Detection | L-BE-TEXT (Audit) |
| `sizeBytes` | — | Count | Size (bytes) | L-BE-TEXT (Audit) |
| `skippedDocumentCount` | — | Count | Documents not imported | L-MIGI (C17 Audit) |
| `sourceBytes` | — | Count | Bytes | L-BE-TEXT (Audit) |
| `sourceContentRevision` | — | Count | Restored from revision | L-BE-TEXT (Audit) |
| `sourceFormat` | — | Code | Format | L-BE-TEXT (Audit) |
| `sourceLanguage` | — | Code | Source language | L-BE-TEXT (Audit) |
| `sourceOperationId` | — | Identifier | Restored from operation | L-BE-TEXT (Audit) |
| `sourceOrganizationId` | — | Identifier | Source organization | L-MIGI (C17 Audit) |
| `state` | — | Status | State | L-BE-TEXT (Audit) |
| `subjectId` | — | Identifier | Principal | L-BE-TEXT (Audit) |
| `subjectIdentifier` | — | Code | Identity subject | L-BE-TEXT (Audit) |
| `subjectKind` | — | Code | Principal kind | L-BE-TEXT (Audit) |
| `targetClassification` | — | Code | New classification | L-BE-TEXT (Audit) |
| `targetOrganizationId` | — | Identifier | Target organization | L-MIGX (Audit, C17) |
| `teamName` | — | DirectoryName | New name | L-BE-TEXT (Audit) |
| `timeZone` | — | Status | Time zone mode | L-BE-TEXT (Audit) |
| `toStatus` | — | Status | To | L-BE-TEXT (Audit) |
| `totalRecordCount` | — | Count | Records | L-BE-TEXT (Audit) |
| `totalValueCount` | — | Count | Values | L-BE-TEXT (Audit) |
| `transition` | — | Status | Transition | L-BE-TEXT (Audit) |
| `translatableTextCount` | — | Count | Translatable texts | L-BE-TEXT (Audit) |
| `translatedTextCount` | — | Count | Translated texts | L-BE-TEXT (Audit) |
| `translationLanguageCount` | — | Count | Translation languages (count) | L-BE-TEXT (Audit) |
| `translationLanguages` | — | Code | Translation languages | L-BE-TEXT (Audit) |
| `unlockExpiresOn` | — | Code | Unlock expires | L-BIZ (C15 Audit) |
| `unlockLifetimeMinutes` | — | Count | Unlock lifetime (minutes) | L-BIZ (C15 Audit) |
| `unverified` | — | Count | Unverified | L-BE-TEXT (Audit) |
| `unverifiedRecordCount` | — | Count | Unverified records | L-BE-TEXT (Audit) |
| `validItemCount` | — | Count | Valid items | L-BE-TEXT (Audit) |
| `verdict` | — | Code | Verdict | L-BE-TEXT (Audit) |
| `verificationErrorCode` | — | Code | Verification error | L-BE-TEXT (Audit) |
| `verifiedRecords` | — | Count | Records verified | L-BE-TEXT (Audit) |
| `verifiedRemaining` | — | Count | Verified remaining | L-BE-TEXT (Audit) |
| `versionBehavior` | — | Code | New behaviour | L-BE-TEXT (Audit) |
| `versionCount` | — | Count | Versions | L-MIGI (C17 Audit) |
| `versionNumber` | — | Count | Version | L-BE-TEXT (Audit) |
| `viewedContentRevision` | — | Count | Viewed revision | L-BE-TEXT (Audit) |
| `withheldDocumentCount` | — | Count | Documents withheld | L-BE-TEXT (Audit) |
| `categoryCount` | — | Count | Categories | L-RET (Audit) |
| `deletedCount` | — | Count | Deleted | L-RET (Audit) |
| `estimatedItemCount` | — | Count | Eligible items | L-RET (Audit) |
| `holdScopeName` | — | Code | Hold scope | L-RET (Audit) |
| `isPolicyEnabled` | — | Status | Policy enabled | L-RET (Audit) |
| `legalHoldId` | — | Identifier | Legal hold | L-RET (Audit) |
| `manualReviewCount` | — | Count | Needs manual review | L-RET (Audit) |
| `proposalScopeName` | — | Code | Purge scope | L-RET (Audit) |
| `retainedByLegalHoldCount` | — | Count | Retained by legal hold | L-RET (Audit) |
| `retentionCategoryName` | — | Code | Retention category | L-RET (Audit) |
| `retentionPeriodDays` | — | Count | Retention period (days) | L-RET (Audit) |
| `retentionPurgeProposalId` | — | Identifier | Purge proposal | L-RET (Audit) |
| `retentionPurgeRunId` | — | Identifier | Purge run | L-RET (Audit) |

## Audit and history presentation codes

Codes the audit explorer, the security-command timeline and record history return for the client to render instead of English
sentences: withheld policy codes (`policyCode`), description sources (`descriptionSource`: `Catalog` or `StoredEvidence`, the original
stored text shown unaltered as a labelled fallback marked `lang="en"`), statement codes (`orderingStatementCode`,
`evidenceStatementCode`, `accessEvidence.statementCode`) and history actor name kinds (`actorNameKind`). Phase 3 adds the Security Home statements (`listStatementCode` with
`listStatementParameters.listLimit`, `archiveStatementCode`, `coverageStatementCode`, `stalenessStatementCode`, `formNameStatementCode`),
the security incident statements (`coverageStatementCode`, `evidenceStatementCode`) and the member directory codes (`sourceCode`,
`coverageStatementCode`, `rolesUnavailableReasonCode`). The English statements,
labels and actor names in responses remain as deprecated fallbacks until the web app has moved.

| Code | Kind | English meaning | Owner lane |
|---|---|---|---|
| `FREE_TEXT` | withheldPolicy | Free text — withheld by policy (D8-67) | L-BE-TEXT |
| `DESIGN_LABEL` | withheldPolicy | Field or group key, label or option text — withheld by policy (D8-67a) | L-BE-TEXT |
| `DESIGN_DIFF` | withheldPolicy | Design or content change detail — withheld by policy (D8-67a) | L-BE-TEXT |
| `RECORD_SCOPE` | withheldPolicy | Record content scope — withheld by policy (D8-67) | L-BE-TEXT |
| `UNEXPECTED_SHAPE` | withheldPolicy | Value not in the expected form — withheld | L-BE-TEXT |
| `Catalog` | descriptionSource | The description is the action's catalog sentence | L-BE-TEXT |
| `StoredEvidence` | descriptionSource | Original stored description (evidence, shown unaltered, in its source language) | L-BE-TEXT |
| `AUDIT_EVENT_TIME_ORDER` | statement | Newest first by event time, with the sequence number as tie-break. This is event-time order, not commit order. Times are the application server's clock when the event was recorded, in UTC. | L-BE-TEXT |
| `AUDIT_BUSINESS_PROJECTION_UNVERIFIED` | statement | Business projection — not independently verified (AUD-C7-01/G24 open). These rows are held in the application database, where a database administrator could add, change or delete them; they have no archive receipt. | L-BE-TEXT |
| `AUDIT_ACCESS_AUTHORITY_RECORDED` | statement | Access authorized and recorded by the Authorization Authority; delivery is business-reported. | L-BE-TEXT |
| `COMMAND_TIMELINE_EVENT_TIME_ORDER` | statement | Newest first by event time; at an equal time, command rows come before audit-stream entries. Times are the Authorization Authority's, in UTC. | L-BE-TEXT |
| `COMMAND_TIMELINE_AUTHORITY_ROWS_UNVERIFIED` | statement | Read from the Authorization Authority's own database. A command item's kind, state, revision and details are read from the Authority's command row, which is not cryptographically verified. "Journal-backed" means a journal entry naming the command was found (its stream, revision, digest and archive state are shown; local meaning): the command row's fields are not checked against that entry, and this page does not re-verify the journal's hash chain. "Command row only" items, such as most rejected commands, have no such entry: this is expected and is not a sign of tampering. | L-BE-TEXT |
| `COMMAND_TIMELINE_ACCESS_AUTHORITY_RECORDED` | statement | Read and served by the Authorization Authority after it recorded this access; receipt by your browser is not attested. | L-BE-TEXT |
| `Directory` | historyActorName | The user's directory display name (user content, shown as given) | L-BE-TEXT |
| `UnknownUser` | historyActorName | Unknown user | L-BE-TEXT |
| `ProtectionMigrationSystem` | historyActorName | System (field protection update) | L-BE-TEXT |
| `SECURITY_COMMANDS_UNRESOLVED_LIST` | statement | Unresolved commands only, oldest first, at most {listLimit}; kind, state, revision and times only (rejected and effective commands are in the security-command timeline) | L-BE-TEXT |
| `SECURITY_ARCHIVE_LOCAL_RECEIPTS_ONLY` | statement | Delivery state of the Authority journal streams to the configured archive; outside production the archive is not immutable and Anchored means only that a local archive receipt was recorded | L-BE-TEXT |
| `SECURITY_COVERAGE_CURRENT_DECISIONS` | statement | Every current field protection decision with its latest Authority attestation (point in time; current versions only) | L-BE-TEXT |
| `SECURITY_COVERAGE_STALENESS_ORGANIZATION_WIDE` | statement | Staleness is an organization-wide comparison, not a sign that this form changed or a new verification | L-BE-TEXT |
| `SECURITY_COVERAGE_FORM_NAMES_FROM_DIRECTORY` | statement | Form names are the business directory's current names; fields are identified by id only. | L-BE-TEXT |
| `SECURITY_INCIDENTS_NOT_A_SCAN` | statement | Incidents are recorded when the application observes a verification problem while serving a request. They are not a scan: no incidents does not mean every record was verified or that the system is secure. The independent evidence of a confirmed mismatch is the Authorization Authority's journal and record quarantine; this list is a triage copy held in the application database. | L-BE-TEXT |
| `SECURITY_INCIDENT_TECHNICAL_EVIDENCE_ONLY` | statement | Technical evidence only: codes, identifiers, revisions and times. Record content that failed verification is never shown. Resolving an incident does not lift the Authority's quarantine or restore access to the record. | L-BE-TEXT |
| `MEMBER_DIRECTORY_AUTHORITY_ROSTER` | memberDirectory | Authorization Authority roster of identity bindings and organization roles, with names, sign-in times and teams from the business directory | L-BE-TEXT |
| `MEMBER_DIRECTORY_BUSINESS_DIRECTORY_ONLY` | memberDirectory | business directory only (the Authorization Authority roster is unavailable) | L-BE-TEXT |
| `MEMBER_DIRECTORY_COMPLETE` | memberDirectory | Lists every identity the Authorization Authority has bound to this organization, enabled or disabled, with its organization roles. | L-BE-TEXT |
| `MEMBER_DIRECTORY_ROSTER_UNAVAILABLE` | memberDirectory | The Authorization Authority roster is unavailable: only people known to this application are listed, without roles or membership state, and no change can be made. | L-BE-TEXT |
| `MEMBER_DIRECTORY_ROLES_UNAVAILABLE` | memberDirectory | The Authorization Authority roster is unavailable; no role or membership state is shown and no change can be made | L-BE-TEXT |
| `Directory` | auditActorName | The actor's directory display name (user content, shown as given) | L-BE-TEXT |
| `FormerMember` | auditActorName | Former member | L-BE-TEXT |
| `DASHBOARD_RECORD_SCOPE` | statement | Counts cover every top-level record you can discover (business listing metadata; opening a record verifies it) | L-BE-TEXT |
| `TEAM_DIRECTORY_BUSINESS_PROJECTION` | teamDirectory | Business projection of the Authority's team commands | L-BE-TEXT |
| `MEMBER_COUNT_SIGNED_IN_PROJECTION` | organizationOverview | Business projection: identities that have signed in to this organization | L-BE-TEXT |
| `BUSINESS_PROJECTION_UNREADABLE` | organizationOverview | The business projection could not be read | L-BE-TEXT |
| `AUTHORITY_ROSTER_UNAVAILABLE` | organizationOverview | The Authorization Authority roster is unavailable | L-BE-TEXT |
| `BUSINESS_PROJECTION_AND_AUTHORITY_ROSTER_UNAVAILABLE` | organizationOverview | The business projection could not be read; the Authorization Authority roster is unavailable | L-BE-TEXT |
| `PASSWORDLESS_FEDERATED_FIDO2_NOT_ENFORCED` | organizationOverview | Sign-in is delegated to the organization's identity provider; no application password exists. FIDO2-only enforcement is not configured and cannot be enabled until PB-08 is delivered. | L-BE-TEXT |
| `FIELD_SEARCH_SCOPE_VERIFIED` | searchScope | Complete: all {scopeRecordCount} records of this form that you can find were verified at one Authority snapshot ({pendingCreationCount} pending creations without accepted content cannot match). Conditions are evaluated only on values you can read; repeating sections, related records, documents and encrypted fields are not searched. | L-BE-TEXT |
| `FIELD_SEARCH_SCOPE_VERIFIED_INDEX_FALLBACK` | searchScope | As FIELD_SEARCH_SCOPE_VERIFIED; the search index could not answer this search, so every record in scope was verified instead. | L-BE-TEXT |
| `FIELD_SEARCH_SCOPE_INDEXED` | searchScope | Complete: all {scopeRecordCount} records of this form that you can find were searched at one Authority snapshot ({pendingCreationCount} pending creations cannot match); results reflect the content the Authority last accepted for each record. | L-BE-TEXT |
| `FIELD_SEARCH_SCOPE_CROSS_FORM_VERIFIED` | searchScope | Complete: all {scopeRecordCount} records that you can find in the {searchedFormCount} forms you can search this way were verified at one Authority snapshot ({pendingCreationCount} pending creations without accepted content cannot match). Only approved fields you can read are searched; repeating sections, related records, documents and encrypted fields are not searched. | L-BE-TEXT |
| `FORM_ACCESS_AUTHORITY_STATE` | formAccess | Authorization Authority (independent desired state, projection applied) | L-BE-TEXT |

Phase C14b (lane WP-A1): availability statuses (`availabilityStatus`, `OptionAvailabilityStatuses`), catalogue type names
(`catalogTypeKey`), context reasons (`contextReason`) and the catalogue impact statements (`impactStatementCode`; the unreadable-form
restriction guidance shown with `unreadableFormRestrictionCount`). The `cause` of each `unavailable_options` entry is rendered from the
`ORGANIZATION_OPTION_DISABLED` reason rows of the same value.

| Code | Kind | English meaning | Owner lane |
|---|---|---|---|
| `Available` | availability | Available | WP-A1 (C14b Organizations) |
| `DisabledByOrganization` | availability | Disabled by organization | WP-A1 (C14b Organizations) |
| `DeactivatedByDesigner` | availability | No longer available | WP-A1 (C14b Organizations) |
| `IncompatibleWithParent` | availability | Does not fit the selected parent value | WP-A1 (C14b Organizations) |
| `REGION` | catalogType | Regions | WP-A1 (C14b Organizations) |
| `COUNTRY` | catalogType | Countries | WP-A1 (C14b Organizations) |
| `ADMINISTRATIVE_DIVISION` | catalogType | Provinces, territories and states | WP-A1 (C14b Organizations) |
| `TIME_ZONE` | catalogType | Time zones | WP-A1 (C14b Organizations) |
| `LANGUAGE` | catalogType | Languages | WP-A1 (C14b Organizations) |
| `DATE_FORMAT` | catalogType | Date formats | WP-A1 (C14b Organizations) |
| `NUMBER_FORMAT` | catalogType | Number formats | WP-A1 (C14b Organizations) |
| `LIST_OPTION` | catalogType | Organization lists | WP-A1 (C14b Organizations) |
| `FIELD_OPTION` | catalogType | Form dropdown options | WP-A1 (C14b Organizations) |
| `ORGANIZATION_COUNTRY` | contextReason | Related to your organization's country | WP-A1 (C14b Organizations) |
| `ORGANIZATION_REGION` | contextReason | Related to your organization's region | WP-A1 (C14b Organizations) |
| `OTHER` | contextReason | Other | WP-A1 (C14b Organizations) |
| `CATALOG_IMPACT_DISCOVERABLE_RECORDS_APPROXIMATE` | statement | Counts cover only records you can discover and are approximate; values of Confidential and Restricted fields are never counted. | WP-A1 (C14b Organizations) |
| `FIELD_OPTION_RESTRICTIONS_ON_UNREADABLE_FORMS` | statement | Your organization also restricts options of forms you cannot read. They stay restricted; to review them, obtain access to those forms through your organization's usual process. | WP-A1 (C14b Organizations) |

## Server-side English kept as justified exceptions (phase 3 sweep)

A sweep of the non-forms features (string literals that read as English sentences in response construction) found the items below.
Each is either already accompanied by a code the client renders (the English is a deprecated fallback) or is not interface text.
Exception `detail` diagnostics, stored audit evidence text (`EventDescription`, shown only as marked evidence) and user-entered text are
out of scope by design (§3.3).

| Where | English text | Why it stays | Client renders |
|---|---|---|---|
| Dashboard widget titles (`DashboardHandler`) | "My Records", "Upload Activity", … | Deprecated fallback | the widget key (`my-records`, …) |
| Security Auditor appointment/removal reason labels (`SecurityAuditorsHandlers`) | "Assigned to audit coverage", … | Deprecated fallback | the reason code (`AuditCoverageAssignment`, …) |
| Time zone display names (`RegionalCatalog`) | "Eastern Time (Toronto)", … | Deprecated fallback (design §3.3: regional names come from the client) | the IANA id, through `Intl` |
| Field search administration form title fallback (`FieldSearchPolicyHandlers`) | "Untitled form (publish again to register its title)" | Deprecated fallback | the `formTitleRegistered` flag |
| Security policy development default (`SecurityPolicyHandlers.DevelopmentDefaultStatement`) | "Development default, not yet reviewed: …" | Stored organization policy text (data an owner replaces), Development/Testing seed only | shown as stored content |
| Audit explorer actor "Former member" | "Former member" | Deprecated fallback | `actor.displayNameKind` (`FormerMember`) |
| Audit explorer link labels | "Open the record (authorized separately)", … | Deprecated fallback | the link `relation` |
| Record history labels, restore preview `blockedReason`, `RestoreValidationResponse.message` | "Edited", "This version has the same values …" | Deprecated fallbacks | `changeKind`, `actorNameKind`, `blockedReasonCode` + `blockedSubReason`, `reason` |
| Audit catalog labels and descriptions, metadata labels, statements | (catalog sentences) | Deprecated fallbacks | action codes, metadata keys, statement codes |
| Testing-only stack identity endpoint (`TestStackIdentityEndpoints`) | "Stack not identified", "Authority not identified" | Mapped only in the isolated Testing stack; never reaches users | — |
| Team membership outcome validator reasons (`TeamMembershipOutcomeValidator`) | "correlation id differs from the request", … | Internal reconciliation diagnostics (logs), not returned to the client | — |

## Form-name translations on read surfaces (R-BF-4, AC-C14-19)

Each response below that names a form now also carries `formNameSourceLanguage` and `formNameTranslations` (language → `{formDefinitionName,
formDefinitionDescription}`), filled through `FormNameLocalization` (FormRecords port over the FormDefinitions `FormNameTranslationProjection`)
only for the forms whose name the same response already shows to the caller; a collapsed or unauthorized item carries neither.

| Surface | Response | Visible forms |
|---|---|---|
| My Records (both engines) | `RecordListItemResponse`, `RecordListFormOption` | forms of the records and filter options the Authority listed |
| Field search results (both engines) | `RecordListItemResponse` | the searched form |
| Record workspace / projection | `RecordProjectionResponse`; its `relationships[].childFormName*` | the record's form; child forms of the related lists returned |
| Earlier record version | `RecordVersionViewResponse.projection` | the record's form |
| Child record list | `ChildRecordListResponse.relationship.childFormName*` | the list's child form |
| Notifications | `NotificationResponse` | forms of reachable targets only (collapsed rows: none) |
| Access requests | `AccessRequestResponse` | forms of reachable requests (requester) or of the approver's requests |
| My access | `MyAccessEntryResponse` | forms of the records the Authority lists |
| Audit explorer | `AuditExplorerEventResponse` | forms named on the authorized page or detail |
| Security Home coverage | `SecurityCoverageDecisionResponse` | forms of the decisions returned |
| Dashboard forms | `FormDefinitionSummaryResponse` | (L-BE-FORMS) |
| Imports, exports | — | their responses carry form ids, not names; export files keep invariant source labels (OD-C14-8 A) |

## Authority and Platform Console text codes (phase 4, R-CONSOLE-2)

Producers: the Authorization Authority (`src/authority`, codes in `AuthorizationAuthority.Contracts.V1.AuthorityTextCodes` and
`AssuranceModes`) and the Platform Console BFF (`src/platform-console`). Each item travels as `CodedText` (`code` + `parameters`: strings,
integers or ISO 8601 instants) beside the deprecated English: `consequenceItems` beside `consequences` (membership request detail,
membership approval and Security Administrator provisioning responses), `warningItems` beside `warnings` (onboarding and owner recovery
create/dry-run responses), `keyCustody.detailCode` beside `keyCustody.detail`, `coverageStatementCode` beside an attestation's
`coverageStatement`, and `approvalAssuranceMode` / `evidenceAssuranceMode` beside every `approvalAssurance` / `evidenceAssurance` (the mode is stated by
its producer — `OperatorApprovalVerifier`, `PlatformOperatorPolicy`, `DPlusRecoveryApprovalVerifier` — and is never derived from the
English). Parameters named `subjectIdentifier`, `issuerUri`, `organizationDisplayName` and `incidentReference` are free text: identity
or directory values and operator-entered references already shown to the operator (user content, display-only, shown as given,
never translated or read as a code, always rendered as plain text and never as markup); `role` is `None` or `Designer`;
`assuranceMode` is an assurance mode code.

| Code | Kind | Parameters | English meaning | Producer |
|---|---|---|---|---|
| `MEMBERSHIP_GRANTED` | consequence | subjectIdentifier, issuerUri, organizationDisplayName, role | {subjectIdentifier} ({issuerUri}) becomes a member of "{organizationDisplayName}" with {role: no organization role / the designer role} | Authority |
| `MEMBERSHIP_IS_NOT_SIGN_IN` | consequence | — | Membership is not sign-in: the person can sign in only through the organization's identity provider | Authority |
| `NO_OTHER_ACCESS_GRANTED` | consequence | — | No organization owner, Security Administrator, record, share or team access is granted | Authority |
| `REQUESTED_BY_OWNER` | consequence | ownerUserId, expiresOn | Requested by owner {ownerUserId}; expires {expiresOn} | Authority |
| `APPROVALS_REQUIRED_REGISTERED_APPROVERS` | consequence | count, assuranceMode | Requires {count} approvals from distinct registered approvers ({assuranceMode}) | Authority |
| `APPROVALS_REQUIRED_PLATFORM_OPERATORS` | consequence | count, assuranceMode | Requires {count} approvals from different Platform Operators, each with their own evidence ({assuranceMode}) | Authority |
| `SECURITY_ADMINISTRATOR_GRANTED` | consequence | subjectIdentifier, issuerUri, organizationDisplayName | {subjectIdentifier} ({issuerUri}) becomes a Security Administrator in "{organizationDisplayName}" | Authority |
| `SECURITY_ADMINISTRATOR_POWERS` | consequence | — | Security Administrators approve plaintext field search, grant search access and appoint or remove Security Administrators (with step-up) | Authority |
| `SECURITY_ADMINISTRATOR_NO_OTHER_ACCESS` | consequence | — | No Form Designer rights, record ownership, record content, encryption-policy change or access to another organization is granted | Authority |
| `RECOVERY_REMOVES_ADMINISTRATORS` | consequence | incidentReference, removedCount | Recovery under incident {incidentReference}: {removedCount} named administrators lose the role; a critical security alert is raised | Authority |
| `ALLOWED_ONLY_WITHOUT_SECURITY_ADMINISTRATOR` | consequence | — | Allowed only while the organization has no Security Administrator with an enabled identity | Authority |
| `FEWER_THAN_RECOMMENDED_OWNERS` | warning | count, recommended | Only {count} initial owners: {recommended} are recommended, because with two owners neither can later be removed or disabled | Authority |
| `OWNER_MEMBER_ELSEWHERE` | warning | subjectIdentifier, organizationCount | {subjectIdentifier} is already a member of {organizationCount} other organizations; memberships stay independent | Authority |
| `RECOVERY_LEAVES_FEW_OWNERS` | warning | count, recommended | The case leaves {count} eligible owners: {recommended} are recommended | Authority |
| `KEY_NOT_FOUND` | keyCustody | — | No key exists under this name | Authority |
| `KEY_NOT_HMAC` | keyCustody | — | The key is not an HMAC key | Authority |
| `KEY_EXPORTABLE` | keyCustody | — | The key is exportable or allows plaintext backup | Authority |
| `KEY_HAS_NO_VERSION` | keyCustody | — | The key has no version | Authority |
| `KEY_USABLE` | keyCustody | — | Non-exportable HMAC key | Authority |
| `LOCAL_TEST_KEY` | keyCustody | — | Local test key | Authority |
| `SIGNING_PROVIDER_UNREACHABLE` | keyCustody | — | The signing provider cannot be reached | Authority |
| `PROTECTION_ATTESTATION_COVERAGE` | statement | — (counts are the attestation's fields) | Current accepted revision of every record the Authority registers for this form; retained earlier revisions and retired records are not covered; pending creations hold no accepted content | Authority |
| `SyntheticDevelopment` | assuranceMode | — | Synthetic development evidence: development-only keys; not two-human approval evidence | Authority / BFF |
| `None` | assuranceMode | — | Not available in this environment | Authority / BFF |
| `DEVELOPMENT_OPERATORS_SYNTHETIC` | environmentNotice | — | Development operators: approvals made here are synthetic and are not two-person evidence | BFF |
| `RECORDS_QUARANTINED` | attestationIncompleteReason | — | Records are quarantined | Authority |
| `RECORDS_UNVERIFIED` | attestationIncompleteReason | — | Records could not be verified | Authority |
| `RECORDS_NOT_CENSUSED` | attestationIncompleteReason | — | Records have not been counted yet | Authority |
| `OLD_FORM_REMAINING` | attestationIncompleteReason | — | Records still hold values in the old form | Authority |
| `ENVELOPE_ISSUES` | attestationIncompleteReason | — | Records have encryption envelope issues | Authority |
| `SEARCH_APPROVAL_ACTIVE` | attestationIncompleteReason | — | A search approval is active | Authority |
| `LEGAL_HOLDS_REEVALUATED` | offboardingEvidenceInvalidation | — | The legal holds were re-evaluated after the disposition was authorized; two operators authorize it again (BL-DOCSEC-01 DS-2a, C-255) | Authority |
| `DISPOSITION_EVIDENCE_MISSING` | offboardingEvidenceInvalidation | — | The disposition was authorized before destruction acknowledgements existed; two operators authorize it again with the acknowledgement | Authority |
| `DISPOSITION_EVIDENCE_MISMATCH` | offboardingEvidenceInvalidation | — | The export, exclusion inventory, revocation, legal holds or approvals no longer match what the operators authorized; the case failed for review | Authority |
| `NotBound` | offboardingEvidenceState | — | No disposition evidence is bound yet | Authority |
| `Current` | offboardingEvidenceState | — | The disposition evidence two operators bound still holds | Authority |
| `Invalidated` | offboardingEvidenceState | — | The bound disposition evidence was invalidated; two operators authorize the disposition again | Authority |
| `RequiresReauthorization` | offboardingEvidenceState | — | The disposition was authorized before destruction acknowledgements existed, without evidence; two operators authorize it again | Authority |
| `VerificationPreview` | offboardingInventoryKind | — | Preview computed before the freeze; the Verify and Freeze approvers review it and their approvals bind it, but it authorizes no destruction | Authority |
| `Binding` | offboardingInventoryKind | — | Binding inventory derived from the bound export's Authority publication evidence | Authority |
| `Full` | offboardingExportFidelity | — | No Protected document or record was withheld or excluded from the export, and the Authority verified the export's retained document versions; it is a full-fidelity preservation only if nothing is destroyed without transfer | Authority |
| `Partial` | offboardingExportFidelity | — | Content was withheld or excluded; the export is not a full-fidelity preservation | Authority |
| `Unverified` | offboardingExportFidelity | — | The Authority has not verified the export's retained document versions; its fidelity is unknown and nothing can be destroyed | Authority |
| `FullFidelity` | offboardingPreservation | — | Full-fidelity preservation: nothing was withheld or excluded from the export, and nothing is destroyed without transfer (`fullFidelityPreservation` true; BL-DOCSEC-01 DS-2a re-review N2) | Authority |
| `NotFullFidelity` | offboardingPreservation | — | Not a full-fidelity preservation: content was withheld or excluded from the export, or is destroyed without transfer (such as value history or records the organization deleted) (`fullFidelityPreservation` false) | Authority |
| `AuthorityVerified` | offboardingRetainedVersionEvidence | — | Retained-version counts were verified by the Authority | Authority |
| `NotVerified` | offboardingRetainedVersionEvidence | — | The Authority has not verified the retained-version counts; the disposition is refused until it does | Authority |
| `NotEvaluatedInPreview` | offboardingRetainedVersionEvidence | — | Retained versions are not evaluated in a preview; the binding inventory at Export evaluates them | Authority |
| `AcknowledgedByTwoOperators` | offboardingReceiptAcknowledgement | — | Two operators explicitly acknowledged destroying what was not transferred | Authority |
| `NotRecordedBeforeC255` | offboardingReceiptAcknowledgement | — | The case was authorized before destruction acknowledgements existed; none was recorded | Authority |
| `NotRequired` | offboardingReceiptAcknowledgement | — | Nothing was destroyed without transfer, so no acknowledgement was required | Authority |

`authenticationModeCode` (BFF) uses the assurance mode code `SyntheticDevelopment`. The owner-recovery eligibility texts
(`approveRefusalText`, `executeRefusalText`) accompany their Authority error codes (`approveRefusalCode`, `executeRefusalCode`) and are
deprecated fallbacks of those codes.

## Security-command timeline and record activity codes (phase 5)

R-L-WEB-2-1..3. The security-command timeline (`SecurityCommandTimelineItemResponse`) returns codes only: detail `key` (labelled by the
client; values are identifiers, codes, counts, flags, timestamps or digests), `withheldFields` names, `source`, `evidenceBasis`,
`reportedBy`, `evidence.archiveState`, `commandState` and `kind`; the audit event detail's `receipt.state` is `None`. Detail-key English
meanings below are seeds from the key names (L-I18N may polish them). Record activity (`RecordActivityResponse`) adds `trustNoteCode`, and
each `AuditEventResponse` (record activity, dashboard activity, security incident trail) adds `sharedEdit` (true/false for
`RECORD_UPDATED`, null otherwise) from the event's `sharedEdit` metadata flag or, for older events, the server's fixed description.

| Value | Kind | English meaning | Owner lane |
|---|---|---|---|
| `ArchiveFormDefinition` | timelineKind | Archive Form Definition | L-BE-TEXT |
| `ChangeDocumentPin` | timelineKind | Change Document Pin | L-BE-TEXT (BL-DOCSEC-01 DS-2a) |
| `DocumentPinKeyProven` | timelineKind | Document Pin Key Proven | L-BE-TEXT |
| `DocumentPinKeyProvisioned` | timelineKind | Document Pin Key Provisioned | L-BE-TEXT |
| `DocumentPinProtectionPurged` | timelineKind | Document Pin Protection Purged | L-BE-TEXT |
| `DocumentPinUserBlocked` | timelineKind | Document Pin User Blocked | L-BE-TEXT |
| `DocumentUnlocksRevokedByRunbook` | timelineKind | Document Unlocks Revoked By Runbook | L-BE-TEXT |
| `ImportOperatorApprovalApproved` | timelineKind | Import operator approval approved | L-IMPREC (C16 Imports) |
| `ImportOperatorApprovalCompleted` | timelineKind | Import operator approval executed | L-IMPREC (C16 Imports) |
| `ImportOperatorApprovalRejected` | timelineKind | Import operator approval rejected | L-IMPREC (C16 Imports) |
| `ImportOperatorApprovalRequested` | timelineKind | Import operator approval requested | L-IMPREC (C16 Imports) |
| `ImportOperatorApprovalWithdrawn` | timelineKind | Import operator approval withdrawn | L-IMPREC (C16 Imports) |
| `ProtectDocument` | timelineKind | Protect Document | L-BE-TEXT (BL-DOCSEC-01 DS-2a) |
| `ReadmitDocumentPinUser` | timelineKind | Readmit Document Pin User | L-BE-TEXT (BL-DOCSEC-01 DS-2a) |
| `RecordRegistrationAbandoned` | timelineKind | Record registration abandoned | L-IMPREC (C16 Imports) |
| `RetentionLegalHoldPlaced` | timelineKind | Retention legal hold placed | L-RET (C16-AIR-01) |
| `RetentionLegalHoldReleased` | timelineKind | Retention legal hold released | L-RET (C16-AIR-01) |
| `UnarchiveFormDefinition` | timelineKind | Unarchive Form Definition | L-BE-TEXT |
| `UnprotectDocument` | timelineKind | Unprotect Document | L-BE-TEXT (BL-DOCSEC-01 DS-2a) |
| `UpdateDocumentSecurityPolicy` | timelineKind | Organization document security policy updated | L-BE-TEXT (BL-DOCSEC-01 DS-1) |
| `abandonment_reason` | timelineDetailKey | Abandonment reason | L-IMPREC (C16 Imports) |
| `access_kind` | timelineDetailKey | Access kind | L-BE-TEXT |
| `actor_authority_user_id` | timelineDetailKey | Actor authority user id | L-BE-TEXT |
| `added_exporters` | timelineDetailKey | Added exporters | L-BE-TEXT |
| `added_importers` | timelineDetailKey | Added importers | L-BE-TEXT |
| `added_principals` | timelineDetailKey | Added principals | L-BE-TEXT |
| `added_searchers` | timelineDetailKey | Added searchers | L-BE-TEXT |
| `alert_kind` | timelineDetailKey | Alert kind | L-BE-TEXT |
| `alert_raised` | timelineDetailKey | Alert raised | L-BE-TEXT |
| `approval_assurance` | timelineDetailKey | Approval assurance | L-BE-TEXT |
| `approval_status` | timelineDetailKey | Approval status | L-IMPREC (C16 Imports) |
| `approved_by_platform_operator_ids` | timelineDetailKey | Approved by platform operator ids | L-BE-TEXT |
| `approved_item_count` | timelineDetailKey | Approved item count | L-BE-TEXT |
| `approved_item_set_digest` | timelineDetailKey | Approved item set digest | L-BE-TEXT |
| `artifact_expires_on` | timelineDetailKey | Artifact expires on | L-BE-TEXT |
| `artifact_parts_digest` | timelineDetailKey | Artifact parts digest | L-BE-TEXT |
| `attestation_complete` | timelineDetailKey | Attestation complete | L-BE-TEXT |
| `attestation_incomplete_reason` | timelineDetailKey | Attestation incomplete reason | L-BE-TEXT |
| `attested_on` | timelineDetailKey | Attested on | L-BE-TEXT |
| `audit_event_id` | timelineDetailKey | Audit event id | L-BE-TEXT |
| `authority_user_id` | timelineDetailKey | Authority user id | L-BE-TEXT |
| `authorization_revision` | timelineDetailKey | Authorization revision | L-BE-TEXT |
| `challenge_policy_version` | timelineDetailKey | Challenge policy version | L-BE-TEXT |
| `challenge_requirement_name` | timelineDetailKey | Challenge requirement | L-BE-TEXT |
| `client_capability_level` | timelineDetailKey | Client capability level | L-BE-TEXT |
| `closure` | timelineDetailKey | Closure | L-BE-TEXT |
| `command_kind` | timelineDetailKey | Command kind | L-BE-TEXT |
| `command_state_at_commit` | timelineDetailKey | Command state at commit | L-BE-TEXT |
| `committed_content_revision` | timelineDetailKey | Committed content revision | L-BE-TEXT |
| `completed_mac_key_version` | timelineDetailKey | New MAC key version | L-IMPREC (C16 Imports) |
| `condition_count` | timelineDetailKey | Condition count | L-BE-TEXT |
| `content_change_operation_id` | timelineDetailKey | Content change operation id | L-BE-TEXT |
| `content_integrity_revision` | timelineDetailKey | Content integrity revision | L-BE-TEXT |
| `content_sha256` | timelineDetailKey | Content sha256 | L-BE-TEXT |
| `correlation_id` | timelineDetailKey | Correlation id | L-BE-TEXT |
| `current_signing_key_version` | timelineDetailKey | Current signing key version | L-BE-TEXT |
| `decided_by_authority_user_id` | timelineDetailKey | Decided by authority user ID | L-IMPREC (C16 Imports) |
| `declared_unavailable_user_ids` | timelineDetailKey | Declared unavailable user ids | L-BE-TEXT |
| `delivery` | timelineDetailKey | Delivery | L-BE-TEXT |
| `disclosed` | timelineDetailKey | Disclosed | L-BE-TEXT |
| `discovery_mode_name` | timelineDetailKey | Discovery mode | L-BE-TEXT |
| `document_count` | timelineDetailKey | Document count | L-BE-TEXT |
| `document_entry_count` | timelineDetailKey | Document entry count | L-BE-TEXT |
| `document_security_level` | timelineDetailKey | Document security level | L-BE-TEXT (BL-DOCSEC-01 DS-2a) |
| `document_security_policy_revision` | timelineDetailKey | Document security policy revision | L-BE-TEXT (BL-DOCSEC-01 DS-1) |
| `documents_included` | timelineDetailKey | Documents included | L-BE-TEXT |
| `download_authorization_expires_on` | timelineDetailKey | Download authorization expires on | L-BE-TEXT |
| `dry_run_digest` | timelineDetailKey | Dry run digest | L-BE-TEXT |
| `entry_point` | timelineDetailKey | Entry point | L-BE-TEXT |
| `evaluated_on` | timelineDetailKey | Evaluated on | L-BE-TEXT |
| `evidence_database_time_utc` | timelineDetailKey | Evidence database time utc | L-BE-TEXT |
| `excluded_challenged_record_count` | timelineDetailKey | Excluded challenged record count | L-BE-TEXT |
| `executed_by_platform_operator_id` | timelineDetailKey | Executed by platform operator id | L-BE-TEXT |
| `expected_mac_key_version` | timelineDetailKey | Current MAC key version | L-IMPREC (C16 Imports) |
| `expires_on` | timelineDetailKey | Expires on | L-BE-TEXT |
| `expiry_changed` | timelineDetailKey | Expiry changed | L-BE-TEXT |
| `expiry_extended` | timelineDetailKey | Expiry extended | L-BE-TEXT |
| `expiry_source_security_command_id` | timelineDetailKey | Expiry source security command id | L-BE-TEXT |
| `export_authorization_id` | timelineDetailKey | Export authorization id | L-BE-TEXT |
| `export_download_authorization_id` | timelineDetailKey | Export download authorization id | L-BE-TEXT |
| `export_format` | timelineDetailKey | Export format | L-BE-TEXT |
| `export_intent` | timelineDetailKey | Export intent | L-BE-TEXT |
| `export_job_id` | timelineDetailKey | Export job id | L-BE-TEXT |
| `export_operation` | timelineDetailKey | Export operation | L-BE-TEXT |
| `failure_code` | timelineDetailKey | Failure code | L-BE-TEXT |
| `field_classification` | timelineDetailKey | Field classification | L-BE-TEXT |
| `field_definition_id` | timelineDetailKey | Field definition id | L-BE-TEXT |
| `field_definition_ids` | timelineDetailKey | Field definition ids | L-BE-TEXT |
| `field_item_count` | timelineDetailKey | Field item count | L-BE-TEXT |
| `field_items_added` | timelineDetailKey | Field items added | L-BE-TEXT |
| `field_items_removed` | timelineDetailKey | Field items removed | L-BE-TEXT |
| `file_attachment_id` | timelineDetailKey | File attachment id | L-BE-TEXT (BL-DOCSEC-01 DS-2a) |
| `filter_digest` | timelineDetailKey | Filter digest | L-BE-TEXT |
| `first_content_committed_item_count` | timelineDetailKey | First content committed item count | L-BE-TEXT |
| `form_count` | timelineDetailKey | Form count | L-BE-TEXT |
| `form_definition_id` | timelineDetailKey | Form definition id | L-BE-TEXT |
| `form_definition_ids` | timelineDetailKey | Form definition ids | L-BE-TEXT |
| `form_record_id` | timelineDetailKey | Form record id | L-BE-TEXT |
| `generation_deadline_on` | timelineDetailKey | Generation deadline on | L-BE-TEXT |
| `has_expiry` | timelineDetailKey | Has expiry | L-BE-TEXT |
| `hold_scope_name` | timelineDetailKey | Hold scope | L-RET (C16-AIR-01) |
| `hold_status_name` | timelineDetailKey | Hold status | L-RET (C16-AIR-01) |
| `import_authorization_id` | timelineDetailKey | Import authorization id | L-BE-TEXT |
| `import_job_id` | timelineDetailKey | Import job id | L-BE-TEXT |
| `import_operation` | timelineDetailKey | Import operation | L-BE-TEXT |
| `import_operator_approval_id` | timelineDetailKey | Import operator approval ID | L-IMPREC (C16 Imports) |
| `initial_owner_user_ids` | timelineDetailKey | Initial owner user ids | L-BE-TEXT |
| `initial_role_name` | timelineDetailKey | Initial role name | L-BE-TEXT |
| `initialized_by_platform_operator_id` | timelineDetailKey | Initialized by platform operator id | L-BE-TEXT |
| `invalidated_descendant_share_ids` | timelineDetailKey | Invalidated descendant share ids | L-BE-TEXT |
| `invalidation_reason` | timelineDetailKey | Invalidation reason | L-BE-TEXT |
| `is_challenge_enabled` | timelineDetailKey | Is challenge enabled | L-BE-TEXT |
| `item_count` | timelineDetailKey | Item count | L-BE-TEXT |
| `job_seed_digest` | timelineDetailKey | Job seed digest | L-BE-TEXT |
| `key_check_key_version` | timelineDetailKey | Key check key version | L-BE-TEXT |
| `key_purpose_name` | timelineDetailKey | Key purpose name | L-BE-TEXT |
| `locked_out_until` | timelineDetailKey | Locked out until | L-BE-TEXT |
| `lockout_in_effect` | timelineDetailKey | Lockout in effect | L-BE-TEXT |
| `lockout_scope` | timelineDetailKey | Lockout scope | L-BE-TEXT |
| `manifest_sha256` | timelineDetailKey | Manifest sha256 | L-BE-TEXT |
| `mapped_target_count` | timelineDetailKey | Mapped target count | L-MIGI (C17) |
| `mapping_digest` | timelineDetailKey | Mapping digest | L-MIGI (C17) |
| `member_user_id` | timelineDetailKey | Member user id | L-BE-TEXT |
| `membership_request_id` | timelineDetailKey | Membership request id | L-BE-TEXT |
| `migration_import_job_id` | timelineDetailKey | Migration import job id | L-MIGI (C17) |
| `minimum_document_security_level` | timelineDetailKey | Minimum document security level | L-BE-TEXT (BL-DOCSEC-01 DS-1) |
| `minimum_verification_key_version` | timelineDetailKey | Minimum verification key version | L-BE-TEXT |
| `organization_id` | timelineDetailKey | Organization id | L-BE-TEXT |
| `permitted_document_security_levels` | timelineDetailKey | Permitted document security levels | L-BE-TEXT (BL-DOCSEC-01 DS-1) |
| `pin_credential_revision` | timelineDetailKey | Pin credential revision | L-BE-TEXT (BL-DOCSEC-01 DS-2a) |
| `pin_protection_lineage_id` | timelineDetailKey | Pin protection lineage id | L-BE-TEXT |
| `pin_protection_state_name` | timelineDetailKey | Pin protection state name | L-BE-TEXT (BL-DOCSEC-01 DS-2a) |
| `previous_document_security_level` | timelineDetailKey | Previous document security level | L-BE-TEXT (BL-DOCSEC-01 DS-2a) |
| `previous_minimum_document_security_level` | timelineDetailKey | Previous minimum document security level | L-BE-TEXT (BL-DOCSEC-01 DS-1) |
| `previous_permitted_document_security_levels` | timelineDetailKey | Previous permitted document security levels | L-BE-TEXT (BL-DOCSEC-01 DS-1) |
| `readmitted_user_id` | timelineDetailKey | Readmitted user id | L-BE-TEXT (BL-DOCSEC-01 DS-2a) |
| `registration_revision` | timelineDetailKey | Registration revision | L-BE-TEXT (BL-DOCSEC-01 DS-2a) |
| `source_principal_id` | timelineDetailKey | Source principal id | L-MIGI (C17 review C17-M7) |
| `source_principal_kind` | timelineDetailKey | Source principal kind | L-MIGI (C17 review C17-M7) |
| `minimum_field_classification` | timelineDetailKey | Minimum field classification | L-BE-TEXT |
| `new_authority_user_id` | timelineDetailKey | New authority user id | L-BE-TEXT |
| `new_binding_user_ids` | timelineDetailKey | New binding user ids | L-BE-TEXT |
| `new_owner` | timelineDetailKey | New owner | L-BE-TEXT |
| `objected_by_authority_user_id` | timelineDetailKey | Objected by authority user id | L-BE-TEXT |
| `operation_id` | timelineDetailKey | Operation id | L-BE-TEXT |
| `operation_kind` | timelineDetailKey | Operation kind | L-BE-TEXT |
| `operator_action` | timelineDetailKey | Operator action | L-IMPREC (C16 Imports) |
| `operator_workload` | timelineDetailKey | Operator workload | L-BE-TEXT |
| `operators` | timelineDetailKey | Operators | L-BE-TEXT |
| `organization_onboarding_request_id` | timelineDetailKey | Organization onboarding request id | L-BE-TEXT |
| `organization_owner_recovery_case_id` | timelineDetailKey | Organization owner recovery case id | L-BE-TEXT |
| `outcome` | timelineDetailKey | Outcome | L-BE-TEXT |
| `owner_mapping_count` | timelineDetailKey | Owner mapping count | L-MIGI (C17) |
| `owner_subject_kind` | timelineDetailKey | Owner subject kind | L-BE-TEXT |
| `owner_team_id` | timelineDetailKey | Owner team id | L-BE-TEXT |
| `page_size` | timelineDetailKey | Page size | L-BE-TEXT |
| `part_count` | timelineDetailKey | Part count | L-BE-TEXT |
| `parts_digest` | timelineDetailKey | Parts digest | L-BE-TEXT |
| `plaintext_downgrade_permitted` | timelineDetailKey | Plaintext downgrade permitted | L-BE-TEXT |
| `plaintext_internal_fields_permitted` | timelineDetailKey | Plaintext internal fields permitted | L-BE-TEXT |
| `plaintext_search_permitted` | timelineDetailKey | Plaintext search permitted | L-BE-TEXT |
| `platform_operator_approval_id` | timelineDetailKey | Platform operator approval id | L-BE-TEXT |
| `platform_operator_id` | timelineDetailKey | Platform operator id | L-BE-TEXT |
| `policy_revision` | timelineDetailKey | Policy revision | L-BE-TEXT |
| `policy_scope_name` | timelineDetailKey | Policy scope | L-BE-TEXT |
| `previous_share_revision` | timelineDetailKey | Previous share revision | L-BE-TEXT |
| `previous_shared_through_version` | timelineDetailKey | Previous shared through version | L-BE-TEXT |
| `probation_ends_on` | timelineDetailKey | Probation ends on | L-BE-TEXT |
| `projection_revision` | timelineDetailKey | Projection revision | L-BE-TEXT |
| `proposal_id` | timelineDetailKey | Proposal id | L-BE-TEXT |
| `proposed_change` | timelineDetailKey | Proposed change | L-BE-TEXT |
| `protection_direction` | timelineDetailKey | Protection direction | L-BE-TEXT |
| `protection_policy_revision` | timelineDetailKey | Protection policy revision | L-BE-TEXT |
| `protection_reconciliation_attestation_id` | timelineDetailKey | Protection reconciliation attestation id | L-BE-TEXT |
| `published_on` | timelineDetailKey | Published on | L-BE-TEXT |
| `reason_code` | timelineDetailKey | Reason code | L-BE-TEXT |
| `recipient` | timelineDetailKey | Recipient | L-BE-TEXT |
| `recipient_role` | timelineDetailKey | Recipient role | L-BE-TEXT |
| `record_access_unlock_id` | timelineDetailKey | Record access unlock id | L-BE-TEXT |
| `record_challenge_recovery_request_id` | timelineDetailKey | Record challenge recovery request id | L-BE-TEXT |
| `record_count` | timelineDetailKey | Record count | L-BE-TEXT |
| `record_set_digest` | timelineDetailKey | Record set digest | L-BE-TEXT |
| `record_share_id` | timelineDetailKey | Record share id | L-BE-TEXT |
| `recovery_status_name` | timelineDetailKey | Recovery status | L-BE-TEXT |
| `refusal_code` | timelineDetailKey | Refusal code | L-BE-TEXT |
| `refusal_reason` | timelineDetailKey | Refusal reason | L-BE-TEXT |
| `registered_item_count` | timelineDetailKey | Registered item count | L-BE-TEXT |
| `registered_on` | timelineDetailKey | Registered on | L-IMPREC (C16 Imports) |
| `rejection_reason` | timelineDetailKey | Rejection reason | L-BE-TEXT |
| `related_records_included` | timelineDetailKey | Related records included | L-BE-TEXT |
| `released_ledger_entry_count` | timelineDetailKey | Ledger entries written | L-IMPREC (C16 Imports) |
| `removed_exporters` | timelineDetailKey | Removed exporters | L-BE-TEXT |
| `removed_importers` | timelineDetailKey | Removed importers | L-BE-TEXT |
| `removed_principals` | timelineDetailKey | Removed principals | L-BE-TEXT |
| `removed_searchers` | timelineDetailKey | Removed searchers | L-BE-TEXT |
| `replaced_membership_request_id` | timelineDetailKey | Replaced membership request id | L-BE-TEXT |
| `replacement_user_ids` | timelineDetailKey | Replacement user ids | L-BE-TEXT |
| `requested_by_authority_user_id` | timelineDetailKey | Requested by authority user id | L-BE-TEXT |
| `requested_initial_role` | timelineDetailKey | Requested initial role | L-BE-TEXT |
| `requested_record_count` | timelineDetailKey | Requested record count | L-BE-TEXT |
| `required_protection_mode` | timelineDetailKey | Required protection mode | L-BE-TEXT |
| `retention_legal_hold_id` | timelineDetailKey | Legal hold id | L-RET (C16-AIR-01) |
| `returned_count` | timelineDetailKey | Returned count | L-BE-TEXT |
| `revocation_reason` | timelineDetailKey | Revocation reason | L-BE-TEXT |
| `revoked_by` | timelineDetailKey | Revoked by | L-BE-TEXT |
| `revoked_unlock_count` | timelineDetailKey | Revoked unlock count | L-BE-TEXT |
| `role_changed` | timelineDetailKey | Role changed | L-BE-TEXT |
| `role_name` | timelineDetailKey | Role name | L-BE-TEXT |
| `root_item_count` | timelineDetailKey | Root item count | L-BE-TEXT |
| `scope_digest` | timelineDetailKey | Scope digest | L-BE-TEXT |
| `scope_expires_on` | timelineDetailKey | Scope expires on | L-BE-TEXT |
| `scope_kind` | timelineDetailKey | Scope kind | L-BE-TEXT |
| `search_catalogue_snapshot_id` | timelineDetailKey | Search catalogue snapshot id | L-BE-TEXT |
| `search_result_snapshot_id` | timelineDetailKey | Search result snapshot id | L-BE-TEXT |
| `security_command_id` | timelineDetailKey | Security command id | L-BE-TEXT |
| `served_by` | timelineDetailKey | Served by | L-BE-TEXT |
| `session_rebind_count` | timelineDetailKey | Session rebind count | L-BE-TEXT |
| `severity` | timelineDetailKey | Severity | L-BE-TEXT |
| `share_document_binding_id` | timelineDetailKey | Share document binding id | L-BE-TEXT |
| `share_revision` | timelineDetailKey | Share revision | L-BE-TEXT |
| `shared_through_version` | timelineDetailKey | Shared through version | L-BE-TEXT |
| `signing_key_name` | timelineDetailKey | Signing key name | L-BE-TEXT |
| `signing_key_version` | timelineDetailKey | Signing key version | L-BE-TEXT |
| `target_authority_user_id` | timelineDetailKey | Target authority user id | L-BE-TEXT |
| `target_classification` | timelineDetailKey | Target classification | L-BE-TEXT |
| `target_user_id` | timelineDetailKey | Target user id | L-BE-TEXT |
| `team_id` | timelineDetailKey | Team id | L-BE-TEXT |
| `unlock_expires_on` | timelineDetailKey | Unlock expires on | L-BE-TEXT |
| `unlock_lifetime_minutes` | timelineDetailKey | Unlock lifetime minutes | L-BE-TEXT |
| `unlock_revocation_reason` | timelineDetailKey | Unlock revocation reason | L-BE-TEXT |
| `upstream_record_share_id` | timelineDetailKey | Upstream record share id | L-BE-TEXT |
| `user_document_blocked_on` | timelineDetailKey | User document blocked on | L-BE-TEXT |
| `waiting_period_ends_on` | timelineDetailKey | Waiting period ends on | L-BE-TEXT |
| `withheld_document_count` | timelineDetailKey | Withheld document count | L-BE-TEXT |
| `workload_name` | timelineDetailKey | Workload name | L-BE-TEXT |
| `approval_reference` | timelineWithheldField | Approval reference (withheld by policy) | L-BE-TEXT |
| `change_reason` | timelineWithheldField | Change reason (withheld by policy) | L-BE-TEXT |
| `coverage_statement` | timelineWithheldField | Coverage statement (withheld by policy) | L-BE-TEXT |
| `display_name_hint` | timelineWithheldField | Display name hint (withheld by policy) | L-BE-TEXT |
| `evaluated_record_count` | timelineWithheldField | Evaluated record count (withheld by policy) | L-BE-TEXT |
| `identity_identifiers` | timelineWithheldField | Identity identifiers (withheld by policy) | L-BE-TEXT |
| `incident_reference` | timelineWithheldField | Incident reference (withheld by policy) | L-BE-TEXT |
| `justification` | timelineWithheldField | Justification (withheld by policy) | L-BE-TEXT |
| `matched_record_count` | timelineWithheldField | Matched record count (withheld by policy) | L-BE-TEXT |
| `notification` | timelineWithheldField | Notification (withheld by policy) | L-BE-TEXT |
| `reason` | timelineWithheldField | Reason (withheld by policy) | L-BE-TEXT |
| `reason_note` | timelineWithheldField | Reason note (withheld by policy) | L-BE-TEXT |
| `refusal_observed_on_utc` | timelineWithheldField | Refusal observed on utc (withheld by policy) | L-BE-TEXT |
| `rejection_detail` | timelineWithheldField | Rejection detail (withheld by policy) | L-BE-TEXT |
| `share_expiry` | timelineWithheldField | Share expiry (withheld by policy) | L-BE-TEXT |
| `share_scope` | timelineWithheldField | Share scope (withheld by policy) | L-BE-TEXT |
| `step_up_evidence` | timelineWithheldField | Step up evidence (withheld by policy) | L-BE-TEXT |
| `withdrawal_reason` | timelineWithheldField | Withdrawal reason (withheld by policy) | L-BE-TEXT |
| `Command` | timelineSource | Security command | L-BE-TEXT |
| `AuditStream` | timelineSource | Audit-stream entry | L-BE-TEXT |
| `JournalBacked` | timelineEvidenceBasis | Journal-backed: a journal entry naming the item was found | L-BE-TEXT |
| `CommandRowOnly` | timelineEvidenceBasis | Command row only (expected for most rejected commands; not a sign of tampering) | L-BE-TEXT |
| `Authority` | timelineReportedBy | Reported by the Authorization Authority | L-BE-TEXT |
| `BusinessRuntime` | timelineReportedBy | Reported by the business runtime | L-BE-TEXT |
| `Pending` | timelineArchiveState | Archive delivery pending | L-BE-TEXT |
| `Anchored` | timelineArchiveState | A local archive receipt was recorded | L-BE-TEXT |
| `VerificationFailed` | timelineArchiveState | Archive verification failed | L-BE-TEXT |
| `CommittedAwaitingProjection` | timelineCommandState | Committed awaiting projection | L-BE-TEXT |
| `Effective` | timelineCommandState | Effective | L-BE-TEXT |
| `FailedReconciliation` | timelineCommandState | Failed reconciliation | L-BE-TEXT |
| `Pending` | timelineCommandState | Pending | L-BE-TEXT |
| `Rejected` | timelineCommandState | Rejected | L-BE-TEXT |
| `AddTeamMember` | timelineKind | Add Team Member | L-BE-TEXT |
| `ApproveFieldSearch` | timelineKind | Approve Field Search | L-BE-TEXT |
| `AuditAccessAuthorized` | timelineKind | Audit Access Authorized | L-BE-TEXT |
| `CancelOrganizationMembershipRequest` | timelineKind | Cancel Organization Membership Request | L-BE-TEXT |
| `CreateShare` | timelineKind | Create Share | L-BE-TEXT |
| `DisableIdentityBinding` | timelineKind | Disable Identity Binding | L-BE-TEXT |
| `EnableIdentityBinding` | timelineKind | Enable Identity Binding | L-BE-TEXT |
| `EnvelopeCapabilityRefused` | timelineKind | Envelope Capability Refused | L-BE-TEXT |
| `ExportAuthorizationRebound` | timelineKind | Export Authorization Rebound | L-BE-TEXT |
| `ExportAuthorizationRevoked` | timelineKind | Export Authorization Revoked | L-BE-TEXT |
| `ExportAuthorized` | timelineKind | Export Authorized | L-BE-TEXT |
| `ExportDownloadAuthorized` | timelineKind | Export Download Authorized | L-BE-TEXT |
| `ExportDownloadStarted` | timelineKind | Export Download Started | L-BE-TEXT |
| `ExportPublished` | timelineKind | Export Published | L-BE-TEXT |
| `ExportRefused` | timelineKind | Export Refused | L-BE-TEXT |
| `FieldSearchExecuted` | timelineKind | Field Search Executed | L-BE-TEXT |
| `GrantOrganizationRole` | timelineKind | Grant Organization Role | L-BE-TEXT |
| `GrantSystemRole` | timelineKind | Grant System Role | L-BE-TEXT |
| `ImportAuthorizationRebound` | timelineKind | Import Authorization Rebound | L-BE-TEXT |
| `ImportAuthorizationRevoked` | timelineKind | Import Authorization Revoked | L-BE-TEXT |
| `ImportAuthorized` | timelineKind | Import Authorized | L-BE-TEXT |
| `ImportIdentityMappingApproved` | timelineKind | Import identity mapping approved | L-MIGI (C17) |
| `ImportRefused` | timelineKind | Import Refused | L-BE-TEXT |
| `OrganizationInitialized` | timelineKind | Organization Initialized | L-BE-TEXT |
| `OrganizationMembershipApprovalRejected` | timelineKind | Organization Membership Approval Rejected | L-BE-TEXT |
| `OrganizationMembershipApproved` | timelineKind | Organization Membership Approved | L-BE-TEXT |
| `OrganizationMembershipRejected` | timelineKind | Organization Membership Rejected | L-BE-TEXT |
| `OwnerRecoveryExecuted` | timelineKind | Owner Recovery Executed | L-BE-TEXT |
| `OwnerRecoveryInvalidated` | timelineKind | Owner Recovery Invalidated | L-BE-TEXT |
| `OwnerRecoveryObjected` | timelineKind | Owner Recovery Objected | L-BE-TEXT |
| `OwnerRecoveryOpened` | timelineKind | Owner Recovery Opened | L-BE-TEXT |
| `PlatformMembershipRequestViewed` | timelineKind | Platform Membership Request Viewed | L-BE-TEXT |
| `PlatformOperatorApprovalRecorded` | timelineKind | Platform Operator Approval Recorded | L-BE-TEXT |
| `PlatformOperatorApprovalWithdrawn` | timelineKind | Platform Operator Approval Withdrawn | L-BE-TEXT |
| `PlatformOperatorApprovalsInvalidated` | timelineKind | Platform Operator Approvals Invalidated | L-BE-TEXT |
| `PlatformOperatorDecisionRefused` | timelineKind | Platform Operator Decision Refused | L-BE-TEXT |
| `PlatformOrganizationDirectoryViewed` | timelineKind | Platform Organization Directory Viewed | L-BE-TEXT |
| `PlatformOwnerRecoveryCaseViewed` | timelineKind | Platform Owner Recovery Case Viewed | L-BE-TEXT |
| `PlatformOwnerRecoveryMembersViewed` | timelineKind | Platform Owner Recovery Members Viewed | L-BE-TEXT |
| `ProposeOrganizationOwnerChange` | timelineKind | Propose Organization Owner Change | L-BE-TEXT |
| `ProtectionReconciliationAttested` | timelineKind | Protection Reconciliation Attested | L-BE-TEXT |
| `PublishFormSecurityRevision` | timelineKind | Publish Form Security Revision | L-BE-TEXT |
| `ReclassifyField` | timelineKind | Reclassify Field | L-BE-TEXT |
| `RecordChallengeDisabled` | timelineKind | Record Challenge Disabled | L-BE-TEXT |
| `RecordChallengeEnabled` | timelineKind | Record Challenge Enabled | L-BE-TEXT |
| `RecordChallengeLockedOut` | timelineKind | Record Challenge Locked Out | L-BE-TEXT |
| `RecordChallengeRecoveryApproved` | timelineKind | Record Challenge Recovery Approved | L-BE-TEXT |
| `RecordChallengeRecoveryCompleted` | timelineKind | Record Challenge Recovery Completed | L-BE-TEXT |
| `RecordChallengeRecoveryRejected` | timelineKind | Record Challenge Recovery Rejected | L-BE-TEXT |
| `RecordChallengeRecoveryRequested` | timelineKind | Record Challenge Recovery Requested | L-BE-TEXT |
| `RecordChallengeRecoveryWithdrawn` | timelineKind | Record Challenge Recovery Withdrawn | L-BE-TEXT |
| `RecordChallengeRotated` | timelineKind | Record Challenge Rotated | L-BE-TEXT |
| `RecordSecurityPolicyChanged` | timelineKind | Record Security Policy Changed | L-BE-TEXT |
| `RecordUnlockFailed` | timelineKind | Record Unlock Failed | L-BE-TEXT |
| `RecordUnlockSucceeded` | timelineKind | Record Unlock Succeeded | L-BE-TEXT |
| `RecordUnlocksRevoked` | timelineKind | Record Unlocks Revoked | L-BE-TEXT |
| `RegisterTeam` | timelineKind | Register Team | L-BE-TEXT |
| `RemoveTeamMember` | timelineKind | Remove Team Member | L-BE-TEXT |
| `ReplaceOrganizationMembershipRequest` | timelineKind | Replace Organization Membership Request | L-BE-TEXT |
| `RequestOrganizationMembership` | timelineKind | Request Organization Membership | L-BE-TEXT |
| `RevokeOrganizationRole` | timelineKind | Revoke Organization Role | L-BE-TEXT |
| `RevokeShare` | timelineKind | Revoke Share | L-BE-TEXT |
| `RevokeSystemRole` | timelineKind | Revoke System Role | L-BE-TEXT |
| `SecurityAdministratorFirstAppointed` | timelineKind | Security Administrator First Appointed | L-BE-TEXT |
| `SecurityAdministratorProvisioningRejected` | timelineKind | Security Administrator Provisioning Rejected | L-BE-TEXT |
| `SecurityAdministratorRecovered` | timelineKind | Security Administrator Recovered | L-BE-TEXT |
| `SecurityAlertRaised` | timelineKind | Security Alert Raised | L-BE-TEXT |
| `ShareDocumentBoundaryExtended` | timelineKind | Share Document Boundary Extended | L-BE-TEXT |
| `ShareExpired` | timelineKind | Share Expired | L-BE-TEXT |
| `ShareInvalidated` | timelineKind | Share Invalidated | L-BE-TEXT |
| `ShareScopeUpdated` | timelineKind | Share Scope Updated | L-BE-TEXT |
| `TransferOwnership` | timelineKind | Transfer Ownership | L-BE-TEXT |
| `UpdateFieldSearchers` | timelineKind | Update Field Searchers | L-BE-TEXT |
| `UpdateFormUsers` | timelineKind | Update Form Users | L-BE-TEXT |
| `UpdateMandatoryPolicy` | timelineKind | Update Mandatory Policy | L-BE-TEXT |
| `UpdateRecordExporters` | timelineKind | Update Record Exporters | L-BE-TEXT |
| `UpdateRecordImporters` | timelineKind | Update Record Importers | L-BE-TEXT |
| `UpdateShareScope` | timelineKind | Update Share Scope | L-BE-TEXT |
| `WithdrawFieldSearch` | timelineKind | Withdraw Field Search | L-BE-TEXT |
| `None` | auditReceiptState | No archive receipt (business projection; AUD-C7-01/G24 open) | L-BE-TEXT |
| `RECORD_ACTIVITY_LOCAL_PROJECTION` | statement | Local audit projection (ADR-SEC-2026-10-16-01). The independent Authorization Authority journal is the trusted security evidence; command ids in event metadata reference it. | L-BE-TEXT |

The audit event detail (`AuditEventDetailResponse.event`) already carries `formNameSourceLanguage` and `formNameTranslations` (phase 3,
the same rule: only the form the detail names). **Justified exception:** the field search approvals list (`FieldSearchAdministrationFormResponse.formTitle`)
is the Authority-registered title snapshot of the form version the approvals bind to (§3.9), not a directory form name; it stays
untranslated and is shown as stored (with `formTitleRegistered` for the "untitled" case).

## Export label language (phase 6, R-SB-1, OD-C14-8 A, AC-C14-13)

Exports keep the invariant **source** labels of each exported form version (field labels, CSV headers, `layouts/*.json`) whatever the
requester's interface or form display language. `manifest.json` is now written with `schemaVersion` **2**, which records the language of
those labels: `formVersions[]` (`formDefinitionId`, `formVersionId`, `labelLanguage` = the version layout's `sourceLanguage`, `en` before
layout schema 3) and `fields[].labelLanguage` (the language of that field's label). Schema 1 (C12) manifests keep their exact bytes and
still verify; the reader refuses any mixture. Format and verification rules: `docs/dynamic-forms/export-manifest-seal-format.md`
("Schema versions"). The client shows a label language as data (`lang` on the label), not as a catalog text.

## Phase 7 notes

- `TeamDetailResponse.sourceCode` uses `TEAM_DIRECTORY_BUSINESS_PROJECTION` (the team directory's code).
- Theme contrast pairs: the server's `THEME_CONTRAST_FAILED` carries reason `CONTRAST_PAIR_BELOW_MINIMUM` (first failing pair, see the row
  above). The client-side check (`packages/design-tokens` `validateThemePairs`) now reports `pairKey` (`CONTRAST_PAIR_KEYS`:
  primaryButtonLabel, secondaryButtonLabel, secondaryButtonBorder, bodyTextOnPage, bodyTextOnSurface, mutedTextOnSurface, mutedTextOnPage,
  inputBorderSurface, inputBorderPage, focusRingSurface, focusRingPage), equal to the branding catalog suffixes
  `organizations.branding.pair.<pairKey>`; the English `pair` stays as a deprecated fallback.
- `FieldSearchResponse.scopeStatementCode` with `scopeStatementParameters` (`scopeRecordCount`, `pendingCreationCount`); a cursor issued
  before C14 pages without them (the English `scopeStatement` remains).
- Confirmed already present (R-WEB1-2): `VersionBehaviorImpactResponse` / publish impact `scopeStatementCode`
  (`COUNTS_DISCOVERABLE_RECORDS_APPROXIMATE`), `dataStatementCode` (`PUBLISH_PRESERVES_STORED_VALUES`), field protection `basisCode`
  (verification and reconciliation), attestation `coverageStatementCode` (phase 4), comparison `valueKind` with `beforeValues/afterValues`.
- `tryParseLayout` errors are produced client-side by `packages/form-renderer`, not by the server: no server code applies (owner L-PG036).
