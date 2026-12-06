# C17 MigrationPackage format and data-governance export grant

- **Status:** Phase C17 (lane L-MIGX), Development/Testing implementation (revision 2: `parentLink` replaces `childLinks`; subject claim added). AI-authored; not independently reviewed; not a production
  approval. Decisions: PLAN OD-AI-15 (data-governance approval), OD-AI-16 (identity mapping on import). Sources: ADR-PB-013,
  `PB13_IMPORT_EXPORT_OFFBOARDING_STANDARD.md`, C12 WP-0 §3.1/§3.8/§3.8.1 and OD-C12-2, PB13-12/14/15/16/17/18.
- **Extends, does not replace,** the C12 `JsonArchive` artifact: the same ZIP of stored entries, the same AEAD part cipher and framed
  entries, the same `manifest.json` contract (`EnterpriseForms.Integrity.Exports.ExportManifestV1`) and the same ES256 statement
  `EnterpriseForms/ExportManifestSeal/v1` (`docs/dynamic-forms/export-manifest-seal-format.md`). Every new entry is listed in
  `manifest.entries` with its SHA-256 and length, so the signed `manifestSha256` covers it: one changed byte of any entry is a tamper.

## 1. Intents

| Intent | Who may export | Content basis | Format | Extra content |
|---|---|---|---|---|
| `AuthorizedProjection` (C12) | caller with `export_records` | the caller's own readable projection | `JsonArchive`, `Csv` | — |
| `FullTenantAuthorized` | requesting OrganizationOwner holding an **executed data-governance grant** | every record of the grant scope, complete projection, through the grant (never owner-as-reader) | `JsonArchive` only | form definitions and published versions (`definitions/`), identity claims (`identities/`) |
| `MigrationPackage` | as `FullTenantAuthorized` | as `FullTenantAuthorized` | `JsonArchive` only | as `FullTenantAuthorized` **plus** record history (`history/`) and optional cross-organization target |

The statement's `intent` names the intent, so a recipient can tell the three apart from the signed bytes alone. Offboarding (lane L-OFF)
references a `FullTenantAuthorized` export by its business `exportJobId` and verifies its signed statement.

**Excluded records (governance intents):** a record protected by an enabled record access challenge (own or ancestor, C15) is never
released through a grant (the challenge is not bypassed by governance approval). Such records are left out of the record set and counted in
`manifest.governance.excludedChallengedRecordCount` (a count only, never ids). Quarantined records are refused as in C12 (the export fails).

## 2. Data-governance grant (Authority, OD-AI-15)

AuthorityDb table `data_governance_grants` (evidence, not a security command: it never advances the authorization revision):

| Column | Meaning |
|---|---|
| `data_governance_grant_id` | UUID v7 PK |
| `organization_id` | source organization |
| `export_intent_name` | `FullTenantAuthorized` or `MigrationPackage` |
| `grant_scope_kind_name` | `Organization` (every form) or `Form` |
| `scope_form_definition_id` | the form for `Form` scope (null otherwise) |
| `target_organization_id` | `MigrationPackage` only: a different organization the package is destined for (null = same organization) |
| `grant_request_reason` | 10–500 characters |
| `requested_by_user_id`, `grant_requested_on`, `grant_expires_on` | requester (OrganizationOwner, `manage_configuration`, step-up); expiry = requested + 24 h unless executed |
| `grant_status_name` | `Requested` → `Approved` (→ `Executed`) or `Rejected`, `Withdrawn`, `Revoked`, `Expired` (expiry computed lazily) |
| `approved_by_user_id`, `grant_decided_on` | a **different** user holding `manage_configuration` or `administer_security`, with step-up |
| `target_approved_by_user_id`, `target_approved_on` | cross-organization only: an OrganizationOwner of the target organization, with step-up |
| `executed_export_authorization_id`, `executed_export_job_id`, `grant_executed_on` | single use: the one export the grant authorized |
| `grant_revoked_on`, `grant_revoked_by_user_id`, `grant_revocation_reason_code` | revocation (requester, approver or any OrganizationOwner/Security Administrator of the organization) |
| `grant_revision` | optimistic concurrency |

Rules:

- **Self-approval refused** (`DATA_GOVERNANCE_GRANT_SELF_APPROVAL`, 403). The target-organization approval must come from the target
  organization (a user bound there), never from the source organization.
- A governance export submission must present `data_governance_grant_id`; the grant must be `Approved` (and target-approved when it names a
  target), unexpired, unexecuted, requested by the caller, and match the export's intent and scope; submission marks it `Executed`
  (single use; a replay of the same job returns the same authorization).
- **Revocation** of an executed grant revokes its export authorization: every later Check/Bind/Download refuses
  (`EXPORT_AUTHORIZATION_REVOKED`), so a job mid-generation never publishes and a published package can no longer be retrieved (PB13-15).
- Approval does **not** give the requester or approvers record access anywhere else: the grant only feeds the export authorization it
  executed, and the Authority releases record content through it only to that export's generation, publication and download checks.
- Journal kinds (non-gating audit stream): `DataGovernanceGrantRequested|Approved|TargetApproved|Rejected|Withdrawn|Revoked|Executed`.
  Business audit actions: `DATA_GOVERNANCE_GRANT_REQUESTED|APPROVED|REJECTED|WITHDRAWN|REVOKED`.
- Errors: `DATA_GOVERNANCE_GRANT_REQUIRED` (403: governance intent without a usable grant — PB13-12), `DATA_GOVERNANCE_GRANT_NOT_AVAILABLE`
  (404), `DATA_GOVERNANCE_GRANT_SELF_APPROVAL` (403), `DATA_GOVERNANCE_GRANT_CONFLICT` (409: wrong state, expired, already executed,
  intent/scope mismatch), `STEP_UP_REQUIRED` (existing).

## 3. Archive layout (`JsonArchive`, governance intents)

All names are built from ids (never from user text except the sanitized document file name segment, as in C12).

```
manifest.json                                    schema 3 (section 4)
manifest.signature.json                          C12 signed statement and signature (unchanged)
records/{formRecordId}.json                      ExportRecordEntryV1, schemaVersion 2 (section 5)
layouts/{formVersionId}.json                     C12 layout entry (the record's layout version)
documents/{fileAttachmentId}/{versionNumber}/{sanitizedFileName}   current and retained document versions (plaintext)
definitions/forms/{formDefinitionId}.json        form definition (section 6)
definitions/versions/{formVersionId}.json        one published version: the immutable layout JSON (section 6)
identities/principals.json                       identity claims (section 7)
history/{formRecordId}/{contentRevision}.json    MigrationPackage only: an earlier accepted revision (section 8)
```

## 4. `manifest.json` schema 3

Schema 3 = schema 2 plus the following members (all three present only in schema 3, required there; schema 1/2 manifests are unchanged):

```json
{
  "schemaVersion": 3,
  "...": "every schema 2 member (intent FullTenantAuthorized | MigrationPackage, format JsonArchive)",
  "governance": {
    "dataGovernanceGrantId": "uuid",
    "grantScopeKind": "Organization | Form",
    "scopeFormDefinitionId": "uuid | null",
    "approvedByUserId": "uuid",
    "targetOrganizationId": "uuid | null",
    "targetApprovedByUserId": "uuid | null",
    "recordHistoryIncluded": true,
    "excludedChallengedRecordCount": 0
  },
  "definitions": [
    { "formDefinitionId": "uuid", "entryName": "definitions/forms/{id}.json",
      "versions": [ { "formVersionId": "uuid", "versionNumber": 3, "entryName": "definitions/versions/{id}.json", "layoutDigest": "hex64" } ] }
  ],
  "histories": [
    { "formRecordId": "uuid",
      "revisions": [ { "contentRevision": 1, "committedOperationId": "uuid", "entryName": "history/{id}/1.json", "leafCount": 4,
                       "items": [ { "itemKind": "FieldValue", "itemId": "uuid", "fieldDefinitionId": "uuid", "formRecordGroupId": null } ] } ] }
  ],
  "identitiesEntryName": "identities/principals.json"
}
```

- `records[].merkleRoot`/`leafCount` are present for every record (governance exports are complete projections).
- `definitions` lists every form of the authorization (Organization scope: every active form of the organization, with or without records;
  Form scope: the form and the forms of its exported children) with **every published version** (ascending `versionNumber`); each
  record's `formVersionId` appears in its form's `versions`, and every version number the Authority registered for the form is listed.
- `histories` (MigrationPackage with history only, otherwise `[]`): per record its earlier accepted revisions, ascending, each strictly below
  the record's exported `contentRevision`; at most `Exports:MaximumHistoryRevisionsPerRecord` (default 50, newest kept) per record.
- `definitions[].versions[].layoutDigest` (review C17-m6): SHA-256, lower-case hex, of the version's canonical layout (the C-188 digest the
  Authority registered for that version number). The importer recomputes it from the version entry and refuses a mismatch.
- `histories[].revisions[].leafCount` and `items` (review C17-m5): the accepted commit's leaf count and its field value and selection items
  (identity and binding). The importer refuses a history entry whose values are not exactly those items.
- Every `entryName` above appears exactly once in `entries`.
- BL-DOCSEC-01 DS-2a (C-254, OD-DS-11c): governance and migration packages withhold the content of every Protected document with the same
  mechanism as ordinary exports (the `GovernancePackage` purpose of the Authority's release decision). Each withheld document is listed in
  `withheldDocuments[]` with its `documentSecurityLevel` (the level is kept in the manifest; the content is not in the archive) and
  registration revision, and the manifest carries `fidelity: PartialDocumentsWithheld`; the Authority re-verifies every entry before
  signing (`docs/dynamic-forms/export-manifest-seal-format.md` §3). A package that withholds anything is never full fidelity. The
  organization offboarding receipt then lists the withheld documents in its `export` block (`document_fidelity`,
  `withheld_document_count`, `withheld_documents`) and adds the class `GovernanceExportWithheldProtectedDocuments`
  (`ExceptionRequiresManualReview`, note `PROTECTED_DOCUMENTS_WITHHELD_FROM_EXPORT`).
- BL-DOCSEC-01 DS-2a (C-255, proposal §10.5): a governance export that withholds Protected document versions or excludes challenged records
  is partial, and its content is destroyed without transfer when the organization is disposed. The Authority binds an exclusion inventory
  (counts, classifications and identifiers only) from the export's publication evidence at the Export stage; both AuthorizeDisposition
  operators must acknowledge its digest, and the disposition evidence they bind (export, inventory, hold snapshot, revocation,
  generation) is revalidated before every disposition; any change fails the case closed. C17-D-05 is never an authorization to destroy.
  The receipt's `export` block then says `export_fidelity: "Partial"`, `full_fidelity_preservation: false` and how the destruction was
  acknowledged. Design, codes and operator recovery: `docs/architecture/BL_DOCSEC_01_DS2A_OFFBOARDING_DESTRUCTION_AUTHORIZATION.md`.
- The Authority checks before signing: the grant is the executed grant of this authorization and still `Executed` (not revoked); the
  governance block equals the grant; `records` equal the bound record set (complete projections, the accepted root/leaf count at the
  exported operation); every history revision is an accepted, earlier operation of that record in the Authority's history, with that commit's leaf count and
  exactly its field value and selection leaves as `items`; every version the Authority registered carries its registered `layoutDigest`; every
  `definitions[].formDefinitionId` is a form of the record set registered in the organization; every record's version is listed.

## 5. `records/{formRecordId}.json` schemaVersion 2

The C12 entry (header, form version, content revision, committed operation, typed invariant values keyed by `fieldDefinitionId` and
`formRecordGroupId`, option ids with published labels, child ids, documents) plus, in schema 2 only:

| Member | Meaning |
|---|---|
| `projection` | always `Complete` (the field projection) |
| `withheldDocumentCount` | BL-DOCSEC-01 DS-2a: present only when versions of this record's documents are listed in `withheldDocuments[]` (their number); the record's documents are then not complete |
| `ownerClaim` | `{ "principalKind": "User" \| "Team", "sourcePrincipalId": "uuid" }` or null — a **claim** |
| `createdByClaim` | `{ "principalKind": "User", "sourcePrincipalId": "uuid" }` or null — a claim |
| `parentLink` | on an exported **child**: `{ "parentFormRecordId", "formRelationshipDefinitionId", "listSortOrder" }` from the child's own signed header (null for a top-level record); the parent's `childFormRecordIds` lists the exported children as in C12 |

Claims are taken from the source organization's business projection; **they confer nothing**. An importer maps them to principals of the
target organization only through its reviewed identity mapping (OD-AI-16) and turns approved mappings into normal Authority commands
under the importer's own authority. Unmapped claims are ignored and reported.

Owner mappings (review C17-M7). The Authority persists the approved per-claim mapping (insert-only `import_identity_mapping_approvals`),
bound to the package it published (the export authorization and its published manifest SHA-256, of the importing organization or a
governance package targeting it with the target approval recorded). It classifies a claim as owner-type itself: a claim that owns an
exported record in the source organization's relationship graph, or that the importer marks as an owner claim. Owner-type entries need an
approver who holds `organization_owner`. A migration import's ownership transfer names the job and the source claim. The Authority accepts
it only for an owner-type entry of the job's latest live approval (default lifetime 168 hours) with exactly that new owner. The submitter
must be the approver and must still hold `organization_owner`.

The approval's step-up (taken at approval time, bound to the approval and its approver) is the transfer's assurance. No stored step-up
flag is replayed, and an ordinary (non-migration) transfer still needs a fresh step-up. This is the production design: a long import
cannot hold a live step-up, and the approval is the human decision the step-up protects.

## 6. Definitions

`definitions/forms/{formDefinitionId}.json`:

```json
{
  "schemaVersion": 1,
  "formDefinitionId": "uuid", "formDefinitionName": "…", "formDefinitionDescription": "…",
  "nameSourceLanguageCode": "en", "versionBehavior": "Latest", "lifecycleStatus": "Active",
  "currentFormVersionId": "uuid",
  "fields": [ { "fieldDefinitionId": "uuid", "fieldKey": "family_name", "fieldDisplayName": "…", "fieldDescription": "…",
                "fieldDataType": "String", "fieldClassification": "Confidential", "fieldProtectionMode": "ApplicationEncrypted",
                "isSearchable": false, "lifecycleStatus": "Available", "optionSelectionMode": "Single",
                "groupDefinitionId": "uuid | null",
                "options": [ { "fieldOptionId": "uuid", "optionKey": "active", "optionDisplayText": "…", "optionSortOrder": 1, "isActive": true } ] } ],
  "groups": [ { "groupDefinitionId": "uuid", "groupKey": "witnesses", "groupDisplayName": "…", "lifecycleStatus": "Available" } ],
  "relationships": [ { "formRelationshipDefinitionId": "uuid", "relationshipDefinitionKey": "addresses", "relationshipDisplayName": "…",
                       "childFormDefinitionId": "uuid", "minimumChildCount": 0, "maximumChildCount": 250, "lifecycleStatus": "Active" } ],
  "versions": [ { "formVersionId": "uuid", "versionNumber": 1, "layoutSchemaVersion": 3, "publishedOn": "ISO 8601 UTC",
                  "changeReason": "…", "restoredFromFormVersionId": "uuid | null" } ]
}
```

`definitions/versions/{formVersionId}.json`:
`{ "schemaVersion": 1, "formVersionId", "formDefinitionId", "versionNumber", "layoutSchemaVersion", "layout": <the immutable published
LayoutJson object, byte-for-byte JSON value> }`.

Field and option **keys** (`fieldKey`, `optionKey`, `groupKey`, `relationshipDefinitionKey`) are the stable mapping identities for an
importer (new ids are created in the target organization; layout references are rewritten through the key map). Designer metadata only:
no record values.

## 7. `identities/principals.json`

```json
{ "schemaVersion": 1,
  "users": [ { "sourceUserId": "uuid", "displayNameClaim": "…", "emailAddressClaim": "… | null", "subjectIdentifierClaim": "… | null" } ],
  "teams": [ { "sourceTeamId": "uuid", "teamNameClaim": "…" } ] }
```

Exactly the principals referenced by `ownerClaim`, `createdByClaim` and history `actorClaim` values (a principal the source directory no
longer knows has empty claims). Claims only (OD-AI-16): an email or
name is never a key that grants anything; the importer resolves them to active principals of the target organization and requires
OrganizationOwner approval for owner-type mappings.

## 8. `history/{formRecordId}/{contentRevision}.json` (MigrationPackage)

`{ "schemaVersion": 1, "formRecordId", "formDefinitionId", "formVersionId", "contentRevision", "committedOperationId", "recordStatus",
"submittedOn", "dateTimeTimeZone", "values": [same value objects as records/*.json], "documents": [{ "fileAttachmentId", "versionNumber",
"fieldDefinitionId" }], "acceptedOn", "actorKind", "actorClaim" }` for an earlier accepted revision (document **references** only; bytes
are exported only for versions also listed in `manifest.documents`). Provenance members:

| Member | Meaning |
|---|---|
| `acceptedOn` | Authority acceptance instant of that revision (provenance, never replayed as a native timestamp) |
| `actorClaim` | `{ "principalKind": "User", "sourcePrincipalId" }` or null (non-user revisions such as protection migration) |
| `actorKind` | `User`, `ProtectionMigration` or `Unknown` (Authority history) |

Each revision is read through the Authority's verified historic path (accepted manifest of that operation; complete leaf set, signatures
and root verified) before it is written. An importer replays history as successive content revisions through normal Prepare/Commit with an
imported-provenance marker; original actor and time remain provenance metadata (OD-AI-16, lane L-MIGI).

## 9. Verification by a recipient

1. Verify `manifest.signature.json` (ES256, pinned key) over the canonical statement; `intent` must be the expected governance intent.
2. SHA-256 of `manifest.json` equals the statement's `manifestSha256`; parse it strictly (schema 3 for governance intents).
3. Every entry's SHA-256 and length equals its `entries` line; no unlisted entry is accepted (except `manifest.signature.json`).
   A document listed in `withheldDocuments[]` has no entry: its content was withheld (DS-2a), and the package is partial. The C17
   migration reader binds `withheldDocuments` and `fidelity` with the shape rule of the strict parser (`RequireWithheldShape`) and
   refuses a record entry whose `withheldDocumentCount` differs from the list; a migration reader built before DS-2a tolerated unknown
   members and would not notice them. The importer accepts a partial package only with the approver's explicit acknowledgement of
   exactly its manifest digest: the Authority's identity-mapping approval compares it with its own publication (published manifest
   digest and withheld count) and keeps both (`IMPORT_PARTIAL_SOURCE_NOT_ACKNOWLEDGED` otherwise); every import step requires the
   recorded acknowledgement; affected records are reported with `MIGRATION_IMPORT_DOCUMENTS_WITHHELD`; the import ends
   `PartiallyCompleted`, and its outcome and audit evidence keep the withheld count and the excluded challenged record count.
4. Cross-organization: `governance.targetOrganizationId` must equal the importing organization, otherwise the package is for the same
   organization only. A valid signature proves origin and integrity; **it confers no permission** in the importing organization.
