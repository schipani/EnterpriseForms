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
documents/{fileAttachmentId}/{versionNumber}/{sanitizedFileName}   current and every retained version (plaintext; §4.2)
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
    "excludedChallengedRecordCount": 0,
    "retainedVersionsComplete": true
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
- `histories` (MigrationPackage with history only, otherwise `[]`): per record **exactly** its newest min(N, R − 1) earlier accepted
  revisions, ascending, where R is the record's exported `contentRevision` and N is `Exports:MaximumHistoryRevisionsPerRecord` (default
  50): revisions R − min(N, R − 1) … R − 1, each with the committed operation the Authority accepted at that revision. A record with
  R = 1 (or N = 0) has no entry. Subsets, extras and other revisions are refused (§4.1).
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
- `governance.retainedVersionsComplete` (WP-D round-2 N3) is `true` in every governance manifest the Authority publishes after WP-D: it
  asserts that the Authority verified the retained-version inventory of §4.2 (exact equality, legacy leaves refused) before signing. A
  governance manifest without it (a package published before WP-D) was never verified for retained-version completeness; the migration
  importer treats such a package as not complete: where an earlier version of a document is absent it reports the later versions
  (`MIGRATION_IMPORT_DOCUMENT_BYTES_MISSING`) instead of starting the document at the first present one (it never infers completeness from
  the documents listed), and the generator always writes `true`. The marker is part of the signed manifest, so a recipient cannot add or remove it.
- BL-DOCSEC-01 DS-2a (C-255, proposal §10.5): a governance export that withholds Protected document versions or excludes challenged records
  is partial, and its content is destroyed without transfer when the organization is disposed. The Authority binds an exclusion inventory
  (counts, classifications and identifiers only) from the export's publication evidence at the Export stage; both AuthorizeDisposition
  operators must acknowledge its digest, and the disposition evidence they bind (export, inventory, hold snapshot, revocation,
  generation) is revalidated before every disposition; any change fails the case closed. C17-D-05 is never an authorization to destroy.
  The receipt's `export` block then says `export_fidelity: "Partial"`, `full_fidelity_preservation: false` and how the destruction was
  acknowledged. Design, codes and operator recovery: `docs/architecture/BL_DOCSEC_01_DS2A_OFFBOARDING_DESTRUCTION_AUTHORIZATION.md`.
- The Authority checks before signing: the grant is the executed grant of this authorization and still `Executed` (not revoked); the
  governance block equals the grant; `records` equal the bound record set (complete projections, the accepted root/leaf count at the
  exported operation); the histories are exactly the revision inventory of §4.1, each revision with that commit's leaf count and
  exactly its field value and selection leaves as `items`; the documents are exactly the version inventory of §4.2; every version the
  Authority registered carries its registered `layoutDigest`; every `definitions[].formDefinitionId` is a form of the record set
  registered in the organization; every record's version is listed.

### 4.1 Exact history (BL-DOCSEC-01 DS-2a WP-D, C-255)

A MigrationPackage with history promises the history up to the configured maximum, so the Authority requires the exact revision
inventory, not any subset of accepted revisions:

- the records with an entry in `histories` are exactly the exported records with R > 1 (N > 0); each record appears once;
- per record the revisions are exactly R − min(N, R − 1) … R − 1, ascending, each the operation the Authority accepted at that revision.

Refusals (reason codes of `422 EXPORT_MANIFEST_REJECTED`, which also revokes the authorization): `HISTORY_INCOMPLETE` (a record of the
inventory is missing, or a record lists fewer revisions than expected, all of them in range), `HISTORY_MISMATCH` (an entry for a record
exported at R = 1, even an empty one; a record that lists more revisions than expected; a record outside the export or listed twice; a
revision outside R − min(N, R − 1) … R − 1, such as the exported head itself; a revision listed twice; or the revisions out of ascending
order; checked before the count is compared),
`HISTORY_REVISION_UNCONFIRMED` (a listed revision whose operation or content is not the one the Authority accepted, or the Authority's
own history below R is not contiguous). The business generator asks the Authority for the same inventory
(§4.3) and fails the export as an integrity failure (`HISTORY_INVENTORY_MISMATCH`, security incident
`EXPORT_HISTORY_INVENTORY_MISMATCH`) when the history it reads differs.

### 4.2 Retained document versions (BL-DOCSEC-01 DS-2a WP-D, C-255)

`documents/{fileAttachmentId}/{versionNumber}/…` carries the **current and every retained version** of each exported attachment. The
expected set of a record is computed from Authority state only (accepted manifest commits, their attachment leaves and the accepted
retention dispositions; never BusinessDb rows):

- the current version of each exported attachment (its leaf in the exported commit), plus
- every version carried by an attachment leaf of an accepted commit of the record at or below the exported revision, minus
- the versions the Authority recorded as disposed by an approved retention purge (`AttachmentVersionDisposed`);
- and (review M1) every attachment of the record with a non-disposed accepted version at or below the exported revision that is **no
  longer on the exported head** (soft-deleted or unlinked): each such version is classified `RemovedFromHead`.

Every version carries a head disposition: `Current` (the attachment's version on the exported head), `Retained` (an earlier version of an
attachment on the head) or `RemovedFromHead`. In the manifest, a document (`documents[]` or `withheldDocuments[]`) of a removed attachment
carries `headDisposition: "RemovedFromHead"` and no other document carries the member; the record entry lists such a version with
`removedFromHead: true` (written only when true). Its file field is the Authority's permanent binding of the attachment
(`content_item_identities.bound_field_definition_id`) and must be a listed field of the record's form. The published inventory counts
and digest carry the head disposition (`export-manifest-seal-format.md`, "Published document inventory"). A migration import never makes
a removed-from-head version a live document of the imported record (reported per document as
`MIGRATION_IMPORT_DOCUMENT_REMOVED_FROM_HEAD`; a record entry's flag that the signed manifest does not carry refuses the package).
When no earlier version of an attachment is in the package (each was disposed under retention before the export, or never accepted;
neither included nor withheld), the importer starts the imported document at the first present version; when an earlier version is in
the package but was not imported, its later versions are reported (`MIGRATION_IMPORT_DOCUMENT_BYTES_MISSING`), never attached to a
document that does not hold it (WP-D review minor 7). For governance intents (FullTenantAuthorized, MigrationPackage) the included versions (`documents[]`) and the
withheld versions (`withheldDocuments[]`, DS-2a) together must equal that set **exactly**, each version once. Refusals (reason codes of
`422 EXPORT_MANIFEST_REJECTED`):

| Reason | Meaning |
|---|---|
| `DOCUMENTS_INCOMPLETE` | a current version is neither included nor withheld (as in every export) |
| `RETAINED_VERSION_MISSING` | an expected retained version is neither included nor withheld (also a version left out as if it were disposed when the Authority has no disposal of it) |
| `DOCUMENT_VERSION_DUPLICATE` | a version is included twice or withheld twice |
| `RETAINED_VERSION_UNEXPECTED` | a listed version is not an accepted version of the attachment at or below the exported revision (also a version newer than the head) |
| `RETAINED_VERSION_RENUMBERED` | an attachment lists as many versions as expected but with other numbers, none disposed and none above its highest known version (a disposed one is classified `RETAINED_VERSION_DISPOSED` or `RETAINED_VERSION_INVENTORY_STALE`, one above every known version `RETAINED_VERSION_UNEXPECTED`, before the count is compared) |
| `DOCUMENT_VERSION_INCLUDED_AND_WITHHELD` | the same version is both included and withheld |
| `RETAINED_VERSION_DISPOSED` | a listed version was disposed before the export was authorized |
| `RETAINED_VERSION_INVENTORY_STALE` | a listed version was disposed after the export was authorized (a disposal raced the export) |
| `RETAINED_VERSION_INVENTORY_INVALID` | the Authority's own history is inconsistent (a foreign row, a revision outside 1 … R, two head leaves of one attachment, head leaves that differ from the verified head, a version above the current one, a disposal of a current or never-accepted version); the record is not counted |
| `CONTENT_CHANGED` | the exported revision is no longer the accepted one when the inventory is read (a content commit raced the export) |
| `RETAINED_VERSION_EVIDENCE_MISSING` | a relevant attachment leaf has no version number (§4.4) |
| `RETAINED_VERSION_INVENTORY_BOUND_EXCEEDED` | the record's accepted history is longer than the bound (§4.3) |
| `DOCUMENT_HEAD_DISPOSITION_MISMATCH` | a version of an attachment no longer on the head is not classified `RemovedFromHead`, or a version of a head attachment is |

A publication whose inventories together exceed the aggregate budget (§4.3) is refused with `422 RETAINED_VERSION_INVENTORY_BUDGET_EXCEEDED`
itself (not a manifest rejection reason) and revoked.

A withheld retained version is listed in `withheldDocuments[]` like a withheld current version (Protected at the claimed registration
revision; the level is per attachment, so every version of a Protected attachment is withheld). Ordinary (C12) exports keep optional
retained versions of head attachments: full readers may list any, and each listed one must be in the Authority's inventory (a version
of an attachment no longer on the head is `DOCUMENT_NOT_AUTHORIZED`) (a disposed one is
`RETAINED_VERSION_DISPOSED` or `RETAINED_VERSION_INVENTORY_STALE`, anything else `DOCUMENT_VERSION_UNCONFIRMED`); a legacy leaf keeps its
C12 behaviour (`DOCUMENT_VERSION_UNCONFIRMED` for a listed retained version, the current version is unaffected).

**Snapshot (owner decision C-255, item 3: inventory outside the organization lock).** Publication computes the inventories of every
governance record that carries documents **before** it takes the organization lock, in a scope of its own (a separate transaction, never the
snapshot used for the re-check). Per record the pre-lock step reads, in this order: the record's count of accepted
`AttachmentVersionDisposed` dispositions (one grouped query for all records), the head, the head's attachment leaves, and then the inventory
(§4.3) for exactly the head operation and revision named by the manifest. A record whose head is not the exported one is simply not
precomputed (the locked step reports the real failure). Under the lock the publication then **re-validates authoritatively** and signs
nothing if anything moved:

1. every exported record's head is still the exported operation and revision and not quarantined (pass 1 of the manifest validation:
   `CONTENT_CHANGED` or `RECORD_QUARANTINED`);
2. the per-record count of accepted attachment-version dispositions equals the count read before the inventory (dispositions are
   insert-only and every retention disposal takes the organization lock, so an equal count means none was accepted since):
   `RETAINED_VERSION_INVENTORY_STALE` otherwise;
3. the levels and registrations of every listed document are read under the lock, as for every export;
4. the precomputed inventory is used only for the exact head operation, revision and attachment set it was computed for (otherwise the
   locked step computes that record's inventory itself, slower but identical);
5. immediately before signing the heads are read again (WP-D round-2 N7): a head that moved since validation began (another operation or
   revision, a quarantine, a missing head) is `CONTENT_CHANGED`.

Commit rows and manifest leaves at or below the exported revision are append-only and immutable (the runtime role has no UPDATE or DELETE
on them), so they need no re-read. A content commit accepted after the N7 re-check and before the publication commits is not detected; it
cannot alter what is certified. Content commits do not take the organization lock. Every refusal revokes the authorization; nothing is
signed. A disposal recorded after `authorized_on` but before the inventory was computed is `RETAINED_VERSION_INVENTORY_STALE` as well.

**Generation.** The business generator never enumerates retained versions from BusinessDb. For each governance record it asks the
Authority for the record's inventory (§4.3) and reads each required version from its source operation's verified staged snapshot
(historic projection complete, same operation). A required version whose staged row is missing or whose stored content cannot be
verified is an **integrity failure** of the job (`RETAINED_VERSION_STAGED_ROW_MISSING`, `RETAINED_VERSION_INVENTORY_INCONSISTENT`,
`INTEGRITY_VERIFICATION_FAILED`, with a security incident) — never skipped and never withheld. A version is withheld only on the
Authority's `DOCUMENT_SECURITY_WITHHELD` release refusal (DS-2a); authorized exclusions (withheld Protected documents, excluded challenged
records) are reported separately from integrity and availability failures. Before a version is listed as withheld, its stored ciphertext
object is checked without decryption against the size and SHA-256 of its Authority-verified version row (WP-D review M2); a missing or
altered object is an integrity failure with a security incident (`EXPORT_WITHHELD_DOCUMENT_CONTENT_MISSING`,
`EXPORT_WITHHELD_DOCUMENT_CONTENT_MISMATCH`), never a withholding.

### 4.3 Inventory route, complexity and bounds

`POST /internal/v1/export-authorizations/{id}/retained-version-inventory` (Authority, governance exports only, read-only):
`{ organizationId, sessionDigestBase64, formRecordId, committedOperationId }` →
`{ formRecordId, committedOperationId, contentRevision, retainedVersions: [{ fileAttachmentId, versionNumber, sourceCommittedOperationId,
sourceContentRevision, removedFromHead }], historyRevisions: [{ contentRevision, committedOperationId }], correlationId }`. It requires everything the
generation check requires (the caller's own live governance authorization, the generation session binding, the executed grant), the
record of the resolved set at exactly its resolved operation, and that operation still the accepted head. Refusals:
`INVALID_COMMAND` (not a governance export, a record or operation outside the resolved set), `CONTENT_REVISION_CONFLICT` (409, the head
moved: the job is invalidated), `INTEGRITY_QUARANTINE`/`INTEGRITY_VERIFICATION_FAILED` (423, quarantined or inconsistent history: the job
fails), `RETAINED_VERSION_EVIDENCE_MISSING`, `RETAINED_VERSION_INVENTORY_BOUND_EXCEEDED` and `RETAINED_VERSION_INVENTORY_BUDGET_EXCEEDED`
(422: the job fails with that code, not retryable; the last also from publication). `retainedVersions` (including removed-from-head
versions, `removedFromHead: true`) is empty unless the export carries documents; `historyRevisions` is empty unless it carries history.
`sourceCommittedOperationId` is the latest accepted commit at or below the exported revision that carries the version.

Complexity (review M3). Per record with R accepted revisions: **one indexed query** reads only the attachment leaves of the record's
commits at revision ≤ R (`manifest_item_kind_code = 5`, the partial index `ix_manifest_leaf_attachment` on
`record_manifest_commit_id`, joined to the commits by the unique `(organization_id, form_record_id, committed_content_revision)` key), in
revision order, limited to the remaining leaf budget plus one row; then the record's disposals are read once. Work and memory are
O(A) for the A attachment leaves of one record; records are processed one at a time (publication and generation stream per record).
Every returned row is re-checked (organization, record, revision within 1 … R, the head's rows of the exported operation and equal to the
verified head). Two bounds, both fail closed and never truncate:

- per record: `Exports:MaximumRetainedVersionHistoryCommits` (Authority option, default 10 000, accepted 1 … 100 000) limits R; a
  longer history fails with `RETAINED_VERSION_INVENTORY_BOUND_EXCEEDED` (governance and ordinary exports alike for a listed retained
  version);
- per publication (aggregate, the time publication holds the organization lock): `Exports:MaximumRetainedVersionCommitsPerPublication`
  (default 1 000 000, accepted 1 … 10 000 000; the sum of the inventoried records' R) and
  `Exports:MaximumRetainedVersionLeavesPerPublication` (default 250 000, accepted 1 … 2 000 000; attachment leaves read). Beyond either,
  publication is refused `422 RETAINED_VERSION_INVENTORY_BUDGET_EXCEEDED` and revoked; the job fails with that code (raise the budget
  within its range or export fewer records). The inventory route applies the same budget to its one record. **The aggregate budget is
  checked at publication, not during generation:** the generator's per-record route calls start from a fresh budget, so a package that is
  within the per-record bounds can still be refused when every record is inventoried together at publication, after the archive was built.

Contiguity (round-2 minor 1). Before an inventory is computed, one index-only aggregate over the unique
`(organization_id, form_record_id, committed_content_revision)` index proves the accepted commits 1 … R contiguous (count R, lowest 1,
highest R); a gap fails the inventory with `RETAINED_VERSION_INVENTORY_INVALID` (a missing commit would silently remove its leaves from the
inventory). The record history check (§4.1) is therefore **not** the only detector of a missing commit: **governance export, with or without
history, refuses a record whose accepted history has a gap**, history export additionally compares the exact revisions. The previous fixed
10 000-commit read of the publication check is removed.

Measured lock hold time (review M3 and owner decision C-255 item 3; disposable PostgreSQL 18 gate, test
`JournalVerificationPostgresIntegrationTests.DocSecRetainedInventoryLockHoldIsMeasuredOnARealisticDataset`, local Docker on a developer
workstation, 2026-12-10; Development/Testing evidence, not a staging or production measurement). Scenario A is the governance maximum:
2 000 records × 25 revisions × (2 attachments + 8 fields): 50 000 commits, 500 000 leaves; 100 000 attachment leaves read, 72 000 retained
versions; 3 runs.

| Scenario A | Lock hold, 3 runs (ms) | Per record p50 / p95 (ms) |
|---|---|---|
| Before item 3: inventory of every record under the lock | 12 860 / 12 180 / 12 059 | 5.9–6.1 / 7.5–8.4 |
| After item 3: the lock plus the grouped disposition re-count | 7.1 / 6.3 / 6.5 | n/a |
| After item 3: the inventories, now before the lock | 12 028 / 11 825 / 12 006 (no lock held) | |

Scenario B (one record at the per-record history bound, 10 000 revisions × (3 attachments + 5 fields), 30 000 attachment leaves read,
18 331 retained versions) holds the lock for 92–111 ms in the in-lock form and the same time outside it after item 3. The query plan for
one scenario A record uses `uq_manifest_record_revision` and `ix_manifest_leaf_attachment` (0.2 ms, 153 buffer hits). The "after" lock
hold covers the lock and the grouped count of dispositions; the exported heads are read by the publication's existing bulk head checks
(pass 1 and the N7 re-check), which this synthetic dataset has no head rows for. The remaining cost under the lock of a 2 000-record
publication is therefore those bulk reads, the per-record level reads and the verification of the manifest claims, not the history read;
a staging measurement is still open. Earlier measurements of the in-lock form (2026-12-09: 19–30 s) were taken on a busier workstation.

### 4.4 Legacy attachment leaves (operational impact)

Attachment leaves accepted before C10 WP8 have no `attachment_version_number`. Their version cannot be proven, so a governance export
of a record whose exported head or an earlier commit carries such a leaf of an exported attachment fails closed with
`RETAINED_VERSION_EVIDENCE_MISSING` (Authority 422; the business job ends `Failed` with that code, not retryable). There is no inference
from version order, no fabricated number, no exemption and no repair. Ordinary C12 exports are unaffected (above).

**Who is affected.** Organizations with records whose document history was accepted before C10 WP8 and that request a FullTenantAuthorized
or MigrationPackage export (also the export step of organization offboarding) that includes documents. Records created later, and
attachments whose every leaf carries a version, are not affected.

**Diagnostic (read-only, run by an Authority operator on AuthorityDb):**

```sql
SELECT c.organization_id, c.form_record_id,
       count(*) AS legacy_attachment_leaf_count,
       min(c.committed_content_revision) AS first_legacy_revision,
       max(c.committed_content_revision) AS last_legacy_revision
FROM authority.record_manifest_leaves l
JOIN authority.record_manifest_commits c ON c.record_manifest_commit_id = l.record_manifest_commit_id
WHERE l.manifest_item_kind_code = 5   -- ManifestItemKind.Attachment
  AND l.attachment_version_number IS NULL
GROUP BY c.organization_id, c.form_record_id
ORDER BY c.organization_id, c.form_record_id;
```

It returns identifiers and counts only (no content). **Strict mode fails on any legacy attachment leaf at or below the exported revision R,
whichever attachment it belongs to: an attachment that is still on the head, an attachment no longer on the head (soft-deleted or unlinked,
review M1), and an earlier commit's leaf, regardless of the export's field selection.** A removed attachment's legacy leaf is not exempt
because the attachment is gone from the head: its versions must still be carried and cannot be numbered. Only an attachment whose every
leaf at or below R carries a version number is inventoried; an ordinary (C12) export is unaffected.

**Future remediation (not implemented; requires its own reviewed decision).** A verified backfill could record version evidence for
legacy leaves only from independently verifiable facts: for each legacy leaf, the immutable `FileAttachmentVersions` row of the same
attachment staged by the same committed operation, verified through that operation's accepted Merkle root and leaf signatures, would be
re-accepted through a new authorized, journaled Authority command (never by updating the leaf, never by re-signing history). Leaves
without such proof would stay legacy and their records would keep failing governance exports closed, with the owner deciding a reviewed
alternative (for example a documented partial-history package). Until then the only outcome is the refusal above.

### 4.5 Integration mapping for organization offboarding (WP-C)

Organization offboarding (`FullTenantAuthorized` export step) consumes the Authority's verified publication evidence through
`IExportAuthorizationStore.GetPublishedExportDocumentInventoryAsync(organizationId, exportAuthorizationId)` →
`PublishedExportDocumentInventory` (null for an unpublished export, another organization's export or a publication bound before WP-D).
It is evidence of the verified publication, never an authorization. Offboarding must map exactly this (nothing is recomputed from
BusinessDb, the archive or the manifest the business holds):

| `PublishedExportDocumentInventory` member | Meaning | Use in the destruction decision and the receipt |
|---|---|---|
| `IncludedCurrentDocumentCount` | included versions that are the attachment's version on the exported head | documents exported and verifiable |
| `IncludedRetainedDocumentCount` | included earlier versions of head attachments | retained versions exported |
| `IncludedRemovedDocumentCount` | included versions of attachments no longer on the head | exported versions of removed attachments (must be destroyed only after export is confirmed) |
| `WithheldCurrentDocumentCount` | withheld (Protected) versions that are the head version | **not exported**: reported, never counted as exported |
| `WithheldRetainedDocumentCount` | withheld earlier versions of head attachments | not exported |
| `WithheldRemovedDocumentCount` | withheld versions of removed attachments | not exported |
| `DocumentInventorySha256` | SHA-256 of the canonical sorted version list (`export-manifest-seal-format.md`, "Published document inventory") | the one digest the offboarding receipt and the destruction authorization bind; any difference between the receipt and the evidence blocks destruction |
| `WithheldDocumentsJson` | canonical JSON of every withheld version (identifier, level, registration revision, reason only) | the receipt's `withheld_documents` list |
| `ExportJobId`, `ExportAuthorizationId`, `PublishedManifestSha256`, `PublishedOn`, `DataGovernanceGrantId`, `ExportIntentName` | which publication this is | bind the receipt to the export job and grant; the intent must be `FullTenantAuthorized` |

Rules: the three included counts add up to the manifest's `documents` count (`published_document_count`) and the three withheld counts to
`published_withheld_document_count`; the sum of all six is the number of versions the Authority verified. Destruction of a version is
permitted only if it is included (a version withheld, or absent because the Authority recorded its disposal, is not an exported copy;
withheld Protected documents keep the `GovernanceExportWithheldProtectedDocuments` manual-review class of the receipt). Because the digest
covers every version once, offboarding never has to enumerate versions itself; a null result (no inventory) fails the destruction
authorization closed. Offboarding does not receive the inventory's per-version lines; it needs the digest and counts only.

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
   A package whose governance block lists excluded challenged records (`governance.excludedChallengedRecordCount` above zero) is partial
   in the same way (owner decision C-255), though it withheld no document: it needs the same acknowledgement of exactly its manifest
   digest, the Authority compares it with its own `excluded_challenged_record_count` of the export (the count the sealed governance block
   must equal at publication, never a business value) and stores that count beside the withheld count, and the import ends
   `PartiallyCompleted`, never complete or full fidelity.
4. Cross-organization: `governance.targetOrganizationId` must equal the importing organization, otherwise the package is for the same
   organization only. A valid signature proves origin and integrity; **it confers no permission** in the importing organization.
