# BL-DOCSEC-01 DS-2a — Offboarding destruction authorization (C-255)

Status: implemented for Development/Testing on `feat/bl-docsec-01-ds2a-offboarding-disposal` (work package WP-C). Not reviewed, not
merged, not accepted. Executed tests are listed in the work package report; nothing here is production evidence, and no claim of
completed Level 2 or AODA certification is made.

Source decisions: proposal §10.5 (`BL_DOCSEC_01_DOCUMENT_SECURITY_LEVELS_PROPOSAL.md`), C-251 A-9, owner decision C-255. This note
supplements the C17 offboarding design (`docs/data-lifecycle/C17_MIGRATION_PACKAGE_FORMAT.md`, `PB13_IMPORT_EXPORT_OFFBOARDING_STANDARD.md`).

## 1. What changes

A governance export can be **partial**: it withholds the content of Protected document versions (DS-2a, C-254) and it excludes
challenge-locked records (C17-D-05). Before C-255 an ordinary two-operator AuthorizeDisposition approval could then destroy that content
without anyone acknowledging that it was never transferred. C-255 closes that gap:

1. The Authority computes an **exclusion inventory** for every case: a *verification preview* at Verify and Freeze (labelled
   `VerificationPreview`; it authorizes nothing) and the *binding inventory* at Export (labelled `Binding`), derived from the bound
   export's Authority publication evidence, never from the business database.
2. A partial export is never presented as full fidelity: the inventory, the operator statements and the receipt say `Partial`.
3. When the disposition destroys content without transfer, **both** AuthorizeDisposition operators explicitly acknowledge the same
   inventory digest. The acknowledgement is bound into a **disposition evidence** digest that the Authority revalidates before every
   disposition; any change invalidates the approvals and fails the case closed.
4. Legal holds prevail over every acknowledgement. Nothing in C-255 bypasses a hold, the two-operator separation, the step-up, the audit or
   the journal bodies.

C17-D-05 (challenged records are excluded from the export) is **never** an authorization to destroy them: excluded challenged records join
the same acknowledgement as withheld Protected documents.

## 2. Exclusion inventory

Canonical JSON (`DynamicForms/OffboardingExclusionInventory/v1`; snake_case members in declared order, every list sorted by identifier,
UTF-8, no timestamps other than the export's publication time). The **exclusion inventory digest** is the lower-case hex SHA-256 of those
bytes. The test vector is pinned in
`OrganizationOffboardingTests.DS2aTheExclusionInventoryAndDispositionEvidenceDigestsAreCanonical`.

Content: counts, classifications and identifiers only (organization, case, export job and authorization, record, file attachment and
version identifiers, document security level, registration revision, withheld reason code). Never content, file names, PINs, labels or
field values (test `DS2aTheInventoryCarriesOnlyCountsClassificationsAndIdentifiers`).

| Member | Meaning |
|---|---|
| `inventory_kind` | `VerificationPreview` or `Binding` |
| `export` | bound export job, authorization, manifest SHA-256, publication time and `export_evidence_sha256` (the digest of the Authority publication evidence the inventory was derived from) |
| `export_fidelity` | `Full` or `Partial` (`Partial` when anything is withheld or excluded) |
| `included` | exported record and document version counts |
| `retained_versions` | `evidence_state` `PendingIntegration` until WP-D's published document inventory is wired in (then `AuthorityVerified` with counts); never reported as zero |
| `withheld_protected_documents` | the Protected document versions the export withheld (record, attachment, version, level, registration revision, reason) |
| `excluded_challenged_records` | the challenged records the export excluded; their number must equal the count the Authority bound when it authorized the export |
| `other_exclusions` | `OrganizationDeletedRecords` and `RegistrationsWithoutContent` (informational: not destroyed without transfer by this case); the preview also lists `QuarantinedRecords` and `UnexportableDocuments`, which block publication |
| `destroyed_without_transfer` | withheld Protected versions + excluded challenged records + other items; `total_item_count` |
| `destruction_acknowledgement_required` | true when `total_item_count` > 0 |

Missing or inconsistent evidence (a withheld count without its list, a challenged count the registry does not support, an export without
documents or related records, more than 10 000 records in a preview, a content leaf without a version) fails closed with
`OFFBOARDING_EXCLUSION_EVIDENCE_UNAVAILABLE` and is never treated as zero. The Authority reads export evidence through the feature port
`IOffboardingExportEvidence` (default implementation: the export authorization row).

## 3. Acknowledgement and disposition evidence

The AuthorizeDisposition statement (statement schema 2, `DynamicForms/OrganizationOffboardingStatement/v2`) carries an
`exclusion_inventory` object (digest, fidelity, counts, whether acknowledgement is required) and a `disposition_evidence` object. The
**disposition evidence** (`DynamicForms/OffboardingDispositionEvidence/v1`, canonical JSON, SHA-256) binds:

- organization and case;
- bound export job, export authorization and verified manifest SHA-256;
- exclusion inventory digest and whether it destroys content without transfer;
- legal-hold snapshot digest and count;
- revocation security command and authorization revision;
- the evidence **generation** (starts at 1; each re-authorization after an invalidation is the next generation).

Each operator's approval also stores the statement schema, whether it acknowledged destruction, the acknowledged inventory digest and the
bound evidence digest. When `destruction_acknowledgement_required` is true, an approval requires
`acknowledgeDestructionWithoutTransfer = true` and `acknowledgedExclusionInventorySha256` equal to the binding digest
(`OFFBOARDING_DESTRUCTION_ACKNOWLEDGEMENT_REQUIRED` otherwise; a different digest is `OFFBOARDING_EXCLUSION_INVENTORY_CHANGED`). When it is
false, supplying an acknowledgement is refused (`INVALID_COMMAND`): a full-fidelity export needs none and its behaviour is unchanged.
The stage completes only when two distinct operators' approvals bind the same evidence digest.

## 4. Invalidation and revalidation

- **Approval time.** If the export, its publication evidence or the inventory changes after an operator approved, the next signed
  approval is refused and the open AuthorizeDisposition approvals are invalidated (`RequestChanged`; journal and audit event
  `OffboardingApprovalsInvalidated`). A refusal caused only by an operator's own input (a wrong digest) leaves the other approval open.
  A review (dry run) reports the change without writing.
- **Hold re-evaluation.** Re-evaluating holds after authorization invalidates the current generation (`LEGAL_HOLDS_REEVALUATED`); a
  fresh, acknowledged AuthorizeDisposition binds the next generation.
- **Execution time.** Before every case-backed disposition (`RetentionPurgeService.RequireAuthorizationForDispositionAsync`), at the
  disposition report and when the business worker asks for pending cases, the Authority recomputes the evidence from its own state
  (stored inventory against its digest and the bound export's current publication evidence, evidence digest, active hold snapshot,
  consumed approvals bound to this evidence with matching acknowledgements). Any mismatch refuses the disposition, marks the case
  `Failed` (interrupted at `Revoked`, failure code `DISPOSITION_EVIDENCE_MISMATCH` or `DISPOSITION_EVIDENCE_MISSING`), invalidates the
  evidence and raises a Critical alert (`OffboardingDispositionEvidenceInvalidated`). A legal hold added after authorization is refused
  here.
- **Database.** `trg_offboarding_case_disposition_evidence_update` keeps the preview unchanged after the freeze, the binding inventory
  write-once, generations advancing one at a time only from no evidence or an invalidated generation, invalidations naming the current
  generation, and nothing after the report; `trg_offboarding_approval_acknowledgement_update` makes an approval's schema, acknowledgement
  and bound evidence immutable. Check constraints shape the columns. Both functions run with invoker rights and are not executable by
  PUBLIC.

## 5. Receipt

A partial export's receipt `export` block adds `export_fidelity: "Partial"`, `full_fidelity_preservation: false`,
`excluded_challenged_record_count`, `exclusion_inventory_sha256` and `destruction_acknowledgement` (`AcknowledgedByTwoOperators`, or
`NotRecordedBeforeC255` for a case disposed before this change). A full-fidelity receipt's `export` block is unchanged. No governance
setting currently declares a full-fidelity preservation requirement; if one is introduced it must refuse a partial export at Export.

## 6. Existing cases and operator recovery

The migration `20261206045557_AuthorityBlDocSec01OffboardingDestructionAcknowledgement` adds columns only; it rewrites no row. Existing
cases read as follows:

| Case position at upgrade | Behaviour |
|---|---|
| Before Export | Unchanged, except that a Verify or Freeze completed before the upgrade has no stored preview (the detail view shows none). Export binds the inventory. |
| Exported, HoldsEvaluated or Revoked, not yet authorized | AuthorizeDisposition binds the inventory from the case's bound export (the export must still be published and unrevoked) and requires the acknowledgement when content would be destroyed without transfer. |
| AuthorizeDisposition approvals open (statement schema 1) | Invalidated by the first current approval; both operators approve again on the current statement. |
| Disposition authorized before C-255 (no evidence) | Not executable. Evidence state `RequiresReauthorization`. The next pending poll or disposition attempt fails the case closed (`DISPOSITION_EVIDENCE_MISSING`, Critical alert); no content is disposed. |
| Disposed or Retained before C-255 | Completes normally; the receipt says `NotRecordedBeforeC255`. |

**Recovery for a case failed by `DISPOSITION_EVIDENCE_MISSING` or `DISPOSITION_EVIDENCE_MISMATCH`:**

1. Open the case detail. Read the disposition evidence state and invalidation code and the exclusion inventory (stored, or computed for
   display when the case has none). Confirm that no disposition ran (the receipt classes and the retention journal show none).
2. Investigate the cause: a revoked or republished export (`OFFBOARDING_EXPORT_NOT_VERIFIED`), a changed publication record, a new legal
   hold, or a pre-C-255 authorization. A changed export or inventory without an authorized reason is a security event: follow the
   incident procedure before resuming.
3. Two operators Resume the case (it returns to `Revoked`, awaiting AuthorizeDisposition).
4. If a new legal hold applies, re-evaluate holds (two operators). If the bound export is no longer published or was revoked, the case
   cannot be re-authorized (AuthorizeDisposition is refused with `OFFBOARDING_EXPORT_NOT_VERIFIED`, and a case past revocation cannot be
   cancelled): record the exception for manual review and escalate; do not dispose.
5. Each of two distinct operators reviews the binding inventory, then approves AuthorizeDisposition with step-up, acknowledging the
   displayed inventory digest when acknowledgement is required. The case then carries evidence generation `n + 1` and the business worker
   resumes the disposition.

Never edit inventory, evidence or approval columns by SQL; the guards refuse it, and a manual change is not an authorization.

## 7. Codes

Error codes (en-CA and fr-CA catalogue entries, `be-text-codes.md`): `OFFBOARDING_DESTRUCTION_ACKNOWLEDGEMENT_REQUIRED`,
`OFFBOARDING_EXCLUSION_INVENTORY_CHANGED`, `OFFBOARDING_EXCLUSION_EVIDENCE_UNAVAILABLE`. Invalidation codes: `LEGAL_HOLDS_REEVALUATED`,
`DISPOSITION_EVIDENCE_MISSING`, `DISPOSITION_EVIDENCE_MISMATCH`. Evidence states: `NotBound`, `Current`, `Invalidated`,
`RequiresReauthorization`.

## 8. Not in scope

The Platform Console pages and web UI (a separate task uses the contracts above), BL-OFFB-01, WP-D's retained-version evidence (the
inventory reports `PendingIntegration` until then), and any change to the PIN core.
