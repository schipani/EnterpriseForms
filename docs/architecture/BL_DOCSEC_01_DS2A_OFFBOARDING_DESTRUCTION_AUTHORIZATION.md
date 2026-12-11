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
   `VerificationPreview`) and the *binding inventory* at Export (labelled `Binding`), derived from the bound export's Authority publication
   evidence, never from the business database. The approvers of each of those stages see the inventory before they approve (review B2):
   the open stage's inventory is in the case detail (`openStageInventory`; for Export, the detail names the export with `exportJobId`) and
   in the review (dry run) response (`stageInventory`). The Verify and Freeze statements bind the preview's digest and counts, labelled as
   a preview (`verification_preview`): it authorizes no destruction, and a statement signed against one preview is refused once the
   preview changes. The Export statement binds the binding inventory.

   **Freeze on a live organization (re-review N1).** Before the freeze the organization still accepts edits, so the preview can change
   between the two Freeze approvals. When an approval is recorded against a different statement (another preview) than an open approval of
   the same stage, the open approval is invalidated (`Invalidated`, `RequestChanged`); the decision response lists it
   (`invalidatedApprovalIds`) and the platform journal and organization audit bodies name it (`invalidated_approvals`). Its operator can then
   approve the current preview. Operators may ask the organization to pause edits while they verify and freeze, so that both approvals
   review the same preview; nothing enforces that before the freeze.
2. A partial export is never presented as full fidelity: the inventory, the operator statements and the receipt say `Partial`. A
   **full-fidelity preservation** (re-review N2) is claimed only when the fidelity is `Full` **and** nothing is destroyed without transfer
   (`full_fidelity_preservation` = `Full` and `destroyed_without_transfer` = 0): value history or deleted-record content destroyed without
   transfer makes it false. It also requires retained-version evidence `AuthorityVerified` and a complete inventory (round-2 re-review
   m1): an inventory that lacks a member, in particular the destroyed-without-transfer count, never yields it. The receipt, the Export, AuthorizeDisposition and Complete statements (`exclusion_inventory`) and the inventory
   view (`fullFidelityPreservation`) apply the same rule. While the
   Authority has not verified the export's retained-version evidence (review B1), the fidelity is `Unverified`, never `Full`, and nothing
   is bound or destroyed: Export and AuthorizeDisposition are refused with `OFFBOARDING_RETAINED_VERSION_EVIDENCE_UNVERIFIED` (the review
   still shows the inventory) and the execution-time revalidation refuses every case-backed disposition.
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
| `export_fidelity` | `Partial` when anything is withheld or excluded; otherwise `Unverified` while the retained-version evidence is not Authority-verified; `Full` only when nothing is withheld or excluded **and** that evidence is verified |
| `included` | exported record and document version counts |
| `retained_versions` | `evidence_state` `AuthorityVerified` (with `included_retained_version_count`, `withheld_retained_version_count`, `destroyed_without_transfer_retained_version_count` and `published_document_inventory_sha256`), `NotVerified` (no evidence: counts null, never zero) or `NotEvaluatedInPreview`. The counts are also in the export evidence whose digest the inventory binds, so they are covered by the inventory digest |
| `withheld_protected_documents` | the Protected document versions the export withheld (record, attachment, version, level, registration revision, reason) |
| `excluded_challenged_records` | the challenged records the export excluded; their number must equal the count the Authority bound when it authorized the export |
| `other_exclusions` | each class has `record_count`, `document_version_count`, `superseded_revision_count`, `treatment`, `destroyed_without_transfer`, `destroyed_item_count`, `form_record_ids`. `RecordValueHistory` (review M2): the superseded accepted content revisions of the exported records (content revision R has R − 1), from the Authority's content heads; a full-tenant export carries current values only, so they are destroyed without transfer. `OrganizationDeletedRecords` (review M3): records the organization deleted whose accepted content is not purged yet; the business retention engine's DeletedRecords category selects every non-archived record, so the disposition destroys them without transfer (purged ones are gone and not listed). `RegistrationsWithoutContent` (informational). The preview also lists `QuarantinedRecords` and `UnexportableDocuments`, which block publication |
| `destroyed_without_transfer` | withheld Protected versions (current and retained) + excluded challenged records + `other_item_count` (value-history revisions + deleted records); `total_item_count` |
| `destruction_acknowledgement_required` | true when `total_item_count` > 0 |

Missing or inconsistent evidence (a withheld count without its list, a challenged count the registry does not support, an excluded set
that is not exactly the set the record-challenge gate locks, an export without documents or related records, retained-version counts
that disagree with the publication, a content leaf without a version) fails closed with `OFFBOARDING_EXCLUSION_EVIDENCE_UNAVAILABLE` and is
never treated as zero.

**Excluded challenged records (review M5).** The excluded set is derived from the frozen registry (candidates the export did not resolve);
its size must equal the count the Authority bound when it authorized the export, and every excluded id, and no other candidate, must be
locked by `RecordChallengeGate` on the bulk path (no session). Any difference fails closed.

**Export evidence port.** The Authority reads export evidence through `IOffboardingExportEvidence`, registered once in the Authority's
dependency injection and injected into both `OrganizationOffboardingService` and `RetentionPurgeService` (review minor 1). Its default,
`AuthorityOffboardingExportEvidence`, reads the export authorization row and asks the retained-version hook
`IOffboardingRetainedVersionEvidence`, a required port (no unwired fallback). `StoreOffboardingRetainedVersionEvidence` implements it over WP-D's
`IExportAuthorizationStore.GetPublishedExportDocumentInventoryAsync` (integration, C-255): it maps the six counts (included and withheld, each
current, retained and removed from head) and the inventory digest as lower-case hex of `DocumentInventorySha256`. A null inventory (a publication
from before WP-D) stays `NotVerified`, so offboarding stops at Export. The Authority checks that the three included counts equal the published
document count, that the three withheld counts equal the withheld list's length, that the list's `RemovedFromHead` entries equal the withheld
removed count, and that the inventory digest is a lower-case hex SHA-256. The canonical `OffboardingExportEvidence/v1` JSON carries
`included_removed_from_head_version_count` and `withheld_removed_from_head_version_count` in `retained_versions`.

**Enumeration limit (review minor 5).** The inventory enumerates at most 10 000 candidate records (the governance export ceiling). Beyond
it the Authority refuses with `OFFBOARDING_INVENTORY_LIMIT_EXCEEDED` (never truncated); escalate to platform engineering. The preview reads
one manifest's leaves per exportable record sequentially under the organization lock, which this ceiling bounds; a decision reuses the
inventory it computed for the post-decision detail instead of enumerating twice. Batching the manifest reads needs a new store method on a
port WP-D also changed and remains open.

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
(`OFFBOARDING_DESTRUCTION_ACKNOWLEDGEMENT_REQUIRED` otherwise; a different digest is `OFFBOARDING_ACKNOWLEDGED_INVENTORY_MISMATCH`,
review minor 4, while a change of the inventory or its export is `OFFBOARDING_EXCLUSION_INVENTORY_CHANGED`). When it is
false, supplying an acknowledgement is refused (`INVALID_COMMAND`): a full-fidelity export needs none and its behaviour is unchanged.
The stage completes only when two distinct operators' approvals bind the same evidence digest. The binding inventory's `exclusion_inventory`
statement object also carries `inventory_kind`, the retained-version evidence state and counts, the value-history revision count and the
deleted-record count. The Complete statement binds the same summarized fidelity and counts of the stored inventory (review minor 3).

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
  `Failed` (interrupted at `Revoked`, failure code `DISPOSITION_EVIDENCE_MISMATCH`, `DISPOSITION_EVIDENCE_MISSING` or, when the
  Authority no longer verifies the retained document versions it verified at binding, `OFFBOARDING_RETAINED_VERSION_EVIDENCE_UNVERIFIED`),
  invalidates the evidence and raises a Critical alert (`OffboardingDispositionEvidenceInvalidated`). The invalidation column admits only
  the three invalidation codes, so it records the retained-version reason as `DISPOSITION_EVIDENCE_MISMATCH`; the case's failure code, the
  journal and audit bodies (`failure_code`) and the alert carry the distinct reason. A legal hold added after authorization is refused
  here. Every case-backed disposition uses the authorization **computed from the case at that moment** (its current bound approvals and
  completing operator), never the `retention_purge_authorizations` row materialized under the case id at its first use (re-review N7); that
  row exists only so disposition rows can reference the id, and a row of another basis under the case id refuses. The export evidence port
  is a required dependency of both services (re-review N8); there is no static fallback.
- **Worker reads (review M1).** The two reads the business worker makes under a case id
  (`RetentionPurgeService.GetAsync` and `GetActiveLegalHoldsAsync`) run the same revalidation. For an offboarding case id of the
  organization they answer only while the case awaits its disposition and its disposition evidence holds, and they answer with the case's
  own authorization, never with a persisted `retention_purge_authorizations` row stored under that id (a forged row is ignored). Otherwise
  they refuse with `RETENTION_PURGE_AUTHORIZATION_CONFLICT` (409; before C-255 a case id that did not await its disposition was
  `NOT_FOUND`). The reads write nothing; the next disposition attempt or pending poll fails the case as above. In the business-only
  offboarding classes (`RetentionDispositionService.DisposeOffboardingClassesAsync`), which the Authority does not decide item by item,
  the worker re-reads the active holds under the case **before every batch of at most 100 candidates** (re-review N4), so a hold
  re-evaluation or invalidation in the middle of a pass stops it before the next batch: at most one batch of business-only deletions can
  follow such a change. In the retention categories the content dispositions (records, attachment versions, history) are revalidated
  by the Authority for every item; the metadata categories (import and export job metadata, resolved access requests) read the holds
  once per batch of at most 100 items under an offboarding case (re-review N6) and for every item in an ordinary run.
- **Database.** `trg_offboarding_case_disposition_evidence_update` keeps the preview unchanged after the freeze, the binding inventory
  write-once, generations advancing one at a time only from no evidence or an invalidated generation, invalidations naming the current
  generation, and nothing after the report; `trg_offboarding_approval_acknowledgement_update` makes an approval's schema, acknowledgement
  and bound evidence immutable. Check constraints shape the columns. Both functions run with invoker rights and are not executable by
  PUBLIC.

### 4.1 Open gap: approval rows written by a compromised Authority runtime (review M4)

**Status: OPEN GAP (owner decision pending). Not an accepted risk.** The disposition evidence, its generation, the stored inventory and
the approval rows (statement schema, acknowledgement, acknowledged digest, bound evidence digest) are stored in AuthorityDb and checked
against one another by the Authority. The database guards stop ordinary updates of those columns, but an attacker holding the Authority
runtime database role (or the Authority runtime itself) can insert approval rows with statement schema 2, a matching evidence digest and a
matching generation and inventory, and the revalidation accepts them: the approvals are not individually signed by the approving
operators' step-up, and the evidence digest is recomputed from the same writable store. Closing this needs the approvals (or the journal
bodies that carry them) to be authenticated independently of AuthorityDb, which is the pending journal-authentication decision (M-2).
Until that decision, this design resists a compromised **business** database (the Level 2 threat model, §4M), not a compromised
Authority runtime role. Test `DS2aOpenGapForgedSchema2ApprovalRowsAreAcceptedByTheRevalidation` pins the current behaviour and must change
when the gap is closed.

### 4.2 Costs of the revalidation (re-review N6)

- **Binding inventory.** `OffboardingExclusionInventory.BindingAsync` checks the resolved records against a set of the registry's
  candidates (constant time per record).
- **Worker hold reads.** Under a case id every hold read runs the full revalidation (`OffboardingDispositionEvidence.MismatchAsync`). It
  does **not** recompute the binding inventory from the registry (round-2 re-review m2). It verifies the stored inventory against its
  digest and its completeness, re-fetches the bound export's Authority publication evidence (the export row, its resolved record set and
  withheld document list, and the retained-version evidence) and compares the export authorization, the verified manifest SHA-256 and the
  export-evidence digest the inventory recorded. It then recomputes the disposition evidence digest, compares the active hold snapshot
  and checks the bound, acknowledged approvals. The cost grows with the export's resolved record set (at most `MaximumPreviewRecords`,
  10,000 records). The worker therefore reads once per batch of at most 100 items, not once per item (§4). Caching across batches is not done: it would widen the window in which a re-evaluated hold or a revoked export is not
  seen. Each content disposition is still revalidated by the Authority individually; that is the per-item check the design relies on.
- **Detail view preview.** While Verify or Freeze is open, the case detail recomputes the verification preview on every view, because the
  organization is still live before the freeze and the operators must review the current state. It is not cached: the Authority has no
  organization-wide generation that advances with every registration, content commit, record challenge and quarantine change, so a
  cached preview could not be proven current. The cost is bounded by `MaximumPreviewRecords` (beyond it the preview refuses with
  `OFFBOARDING_INVENTORY_LIMIT_EXCEEDED` rather than truncate), views are operator-only and journalled, and decisions never use a view's
  preview (each decision computes its own statement).

### 4.3 Open item: a revoked case whose export predates WP-D (re-review N5)

**Status: OPEN (owner decision needed).** A case that reached `Revoked` before WP-D is wired into the retained-version hook has a bound
export whose retained document versions the Authority has not verified. AuthorizeDisposition refuses it
(`OFFBOARDING_RETAINED_VERSION_EVIDENCE_UNVERIFIED`), and a case past revocation cannot be cancelled: `ck_offboarding_never_reopened` and the
state machine (`OFFBOARDING_IRREVERSIBLE`) forbid it, because cancellation would release the fence of an organization whose access is
already revoked. Such a case therefore stays `Revoked` with the fence held, nothing disposed, until a decision is made. No bypass exists
and none is added here; cancellation after revocation is **not** an already-modelled transition and is not recommended as a quick fix.
Options for the owner:

1. **Verify retrospectively (preferred).** When WP-D is wired, the hook verifies the retained versions of exports published before it
   (from the published document inventory those exports already carry, if it is sufficient); the case then authorizes normally. Needs
   WP-D to confirm the published inventory of an earlier export is complete enough to verify.
2. **Re-bind a fresh export at `Revoked`.** A new two-operator transition binds a new post-WP-D governance export, produced by the platform
   because no organization user holds access after revocation. Not modelled today (platform-initiated export, new statement, binding
   rules).
3. **Close without disposition.** A new two-operator terminal state (for example "Retained for manual review") that keeps the fence and
   the revocation, disposes nothing and issues a receipt saying so. Needs a new state, receipt class and constraint change.
4. **Cancellation after revocation.** Reopening the organization is excluded by the irreversibility rule; allowing it needs a constraint
   and state-machine change and a security review. Not recommended.

Until then the operator procedure is §6 step 4: record the exception for manual review and escalate; do not dispose.

**Write-once export binding and option 2.** The bound export job, its authorization and its manifest digest are write-once in the database
(`trg_offboarding_case_export_binding_update`, like `offboarding_exported_on`): once set they are neither changed nor cleared, and the first
binding at the Export stage, Cancel and Withdraw (which never touch them) are unaffected. This guard is compatible with a future authorized
re-bind (option 2): such a re-bind would need its own insert-only binding-history generation (the earlier binding kept, a new generation
appended) and a new controlled transition, and would not update these columns in place. No re-bind is authorized or implemented now.

**No new stranded cases (round-2 re-review M1).** Revoke now refuses a case whose binding inventory could not authorize the disposition,
so new cases do not reach this position. Before revoking, the Authority takes the binding inventory (the stored one, verified against its
digest, its completeness and the bound export's current publication evidence; or, for a case exported before C-255, the one computed now
from that evidence) and applies the same retained-version check as Export (review B1) and AuthorizeDisposition. A case without
Authority-verified retained-version evidence is refused with `OFFBOARDING_RETAINED_VERSION_EVIDENCE_UNVERIFIED`; a revoked or changed
export or missing evidence is refused with its own code (`OFFBOARDING_EXPORT_NOT_VERIFIED`, `OFFBOARDING_EXCLUSION_INVENTORY_CHANGED`,
`OFFBOARDING_EXCLUSION_EVIDENCE_UNAVAILABLE`). The case stays at `HoldsEvaluated`, access is not revoked and the case can still be
cancelled by two operators. **Warning:** this check does not help a case that was already revoked before it existed; such a case remains
the open item above. The check holds only at the moment of revocation: evidence that changes later (for example the export is revoked
afterwards) still fails AuthorizeDisposition and the execution-time revalidation closed, and that case follows §6 step 4.

### 4.4 Visibility of the case detail (review minor 6)

The case detail, its inventory (preview, binding or open-stage) and every identifier in it (record, attachment and version ids, export job
and authorization ids, digests) are returned only to an active platform operator through the operator assertion (Platform Console BFF →
Authority internal endpoint, which resolves the caller as an active platform operator and journals each view as `OffboardingCaseViewed`). Organization users, including the Organization Owner, see the case status and the receipt, never the
detail or the inventory.

## 5. Receipt

For a case with a stored binding inventory, the receipt's `export` block is derived from that inventory and the bound approvals, never from
the export row (review minor 2): `export_fidelity` (`Full`, `Partial` or `Unverified`), `full_fidelity_preservation` (true only for
`Full` with retained-version evidence `AuthorityVerified`, a complete inventory and nothing destroyed without transfer, re-review N2 and
round-2 m1), `retained_version_evidence`, the withheld documents and counts, `excluded_challenged_record_count`,
`record_value_history_revision_count`, `organization_deleted_record_count`, `destroyed_without_transfer_count`,
`exclusion_inventory_sha256` and `destruction_acknowledgement`: `AcknowledgedByTwoOperators` when at least two distinct bound approvals
acknowledged the stored digest, `NotRequired` when nothing was destroyed without transfer. Before Complete the Authority verifies the stored
inventory against its digest; an acknowledgement the bound approvals do not support refuses the stage
(`OFFBOARDING_EXCLUSION_INVENTORY_CHANGED`). Only a case without a stored inventory (disposed before C-255) keeps the earlier shape:
`NotRecordedBeforeC255`, partial from the export row, unchanged block when nothing was withheld or excluded. An inventory stored by an
earlier build that lacks members added since (value-history counts, destroyed item counts, retained-version destruction counts) is
summarized tolerantly for the views (re-review N9): a missing count is shown as zero and a missing classification as the conservative one
(`Unverified`, `NotVerified`), the summary names the missing members, and it never claims a full-fidelity preservation (round-2
re-review m1). The decision paths do not tolerate it: Revoke, AuthorizeDisposition, the execution-time revalidation and Complete refuse
an incomplete stored inventory with `OFFBOARDING_EXCLUSION_EVIDENCE_UNAVAILABLE` (fail closed), so no receipt is issued from one. No governance setting
currently declares a full-fidelity preservation requirement; if one is introduced it must refuse a non-`Full` export at Export.

## 6. Existing cases and operator recovery

The migration `20261206045557_AuthorityBlDocSec01OffboardingDestructionAcknowledgement` adds columns only; it rewrites no row. Existing
cases read as follows:

| Case position at upgrade | Behaviour |
|---|---|
| Before Export | Unchanged, except that a Verify or Freeze completed before the upgrade has no stored preview (the detail view shows none). Export binds the inventory once the Authority has verified the export's retained-version evidence; until WP-D is wired into the retained-version hook the case stops at Export (`OFFBOARDING_RETAINED_VERSION_EVIDENCE_UNVERIFIED`, nothing bound or destroyed). |
| Exported or HoldsEvaluated, not yet revoked | Revoke is refused unless the binding inventory (stored, or computed from the bound export for a case exported before C-255) is current, complete and has Authority-verified retained-version evidence (`OFFBOARDING_RETAINED_VERSION_EVIDENCE_UNVERIFIED` or the evidence code; round-2 re-review M1). The case is not revoked and can still be cancelled by two operators. **Do not look for a way around this refusal:** revoking such a case would strand it (§4.3). |
| Exported, HoldsEvaluated or Revoked, not yet authorized | AuthorizeDisposition binds the inventory from the case's bound export (the export must still be published and unrevoked, and its retained-version evidence Authority-verified; otherwise it is refused with `OFFBOARDING_RETAINED_VERSION_EVIDENCE_UNVERIFIED`) and requires the acknowledgement when content would be destroyed without transfer. |
| AuthorizeDisposition approvals open (statement schema 1) | Invalidated by the first current approval; both operators approve again on the current statement. |
| Disposition authorized before C-255 (no evidence) | Not executable. Evidence state `RequiresReauthorization`. The next pending poll or disposition attempt fails the case closed (`DISPOSITION_EVIDENCE_MISSING`, Critical alert); no content is disposed. |
| Disposition in flight at upgrade (the business worker mid-pass under a pre-C-255 authorization) | Refused at the worker's next class (its hold read is refused) or next item (its disposition call is refused); the disposition call or the next pending poll fails the case closed (`DISPOSITION_EVIDENCE_MISSING`, Critical alert) and nothing more is disposed. What the worker disposed before the upgrade stays disposed and appears in the retention journal; recover as below. |
| Disposed or Retained before C-255 | Completes normally; the receipt says `NotRecordedBeforeC255`. |

**Recovery for a case failed by `DISPOSITION_EVIDENCE_MISSING`, `DISPOSITION_EVIDENCE_MISMATCH` or `OFFBOARDING_RETAINED_VERSION_EVIDENCE_UNVERIFIED`:**

1. Open the case detail. Read the disposition evidence state and invalidation code and the exclusion inventory (stored, or computed for
   display when the case has none). Confirm that no disposition ran (the receipt classes and the retention journal show none).
2. Investigate the cause: a revoked or republished export (`OFFBOARDING_EXPORT_NOT_VERIFIED`), a changed publication record, a new legal
   hold, or a pre-C-255 authorization. A changed export or inventory without an authorized reason is a security event: follow the
   incident procedure before resuming.
3. Two operators Resume the case (it returns to `Revoked`, awaiting AuthorizeDisposition).
4. If a new legal hold applies, re-evaluate holds (two operators). If the bound export is no longer published or was revoked, the case
   cannot be re-authorized (AuthorizeDisposition is refused with `OFFBOARDING_EXPORT_NOT_VERIFIED`, and a case past revocation cannot be
   cancelled): record the exception for manual review and escalate; do not dispose. The same applies when the bound export predates
   WP-D and its retained versions can never be verified (open item, §4.3). A case that has **not** been revoked yet is never in this
   position: Revoke refuses it (round-2 re-review M1); while it is at `HoldsEvaluated` either wait until the evidence is verified or have
   two operators cancel the case.
5. Each of two distinct operators reviews the binding inventory, then approves AuthorizeDisposition with step-up, acknowledging the
   displayed inventory digest when acknowledgement is required. The case then carries evidence generation `n + 1` and the business worker
   resumes the disposition.

Never edit inventory, evidence or approval columns by SQL; the guards refuse it, and a manual change is not an authorization.

## 7. Codes

Error codes (en-CA and fr-CA catalogue entries, `be-text-codes.md`): `OFFBOARDING_DESTRUCTION_ACKNOWLEDGEMENT_REQUIRED`,
`OFFBOARDING_EXCLUSION_INVENTORY_CHANGED`, `OFFBOARDING_EXCLUSION_EVIDENCE_UNAVAILABLE`, `OFFBOARDING_RETAINED_VERSION_EVIDENCE_UNVERIFIED`,
`OFFBOARDING_ACKNOWLEDGED_INVENTORY_MISMATCH`, `OFFBOARDING_INVENTORY_LIMIT_EXCEEDED`. Invalidation codes: `LEGAL_HOLDS_REEVALUATED`,
`DISPOSITION_EVIDENCE_MISSING`, `DISPOSITION_EVIDENCE_MISMATCH`; the execution-time failure code may also be
`OFFBOARDING_RETAINED_VERSION_EVIDENCE_UNVERIFIED` (recorded in the invalidation column as `DISPOSITION_EVIDENCE_MISMATCH`, §4). Evidence states: `NotBound`, `Current`, `Invalidated`,
`RequiresReauthorization`. Fidelity: `Full`, `Partial`, `Unverified`. Preservation (from the boolean `fullFidelityPreservation`):
`FullFidelity`, `NotFullFidelity`. Retained-version evidence: `AuthorityVerified`, `NotVerified`,
`NotEvaluatedInPreview`. Receipt acknowledgement: `AcknowledgedByTwoOperators`, `NotRequired`, `NotRecordedBeforeC255`.

## 8. Not in scope

The Platform Console pages and web UI (a separate task uses the contracts above), BL-OFFB-01, and any change to the PIN core. (The wiring of WP-D's published document
inventory into the retained-version port is done at integration; a publication without that evidence still stops offboarding at Export with
`OFFBOARDING_RETAINED_VERSION_EVIDENCE_UNVERIFIED`.)
