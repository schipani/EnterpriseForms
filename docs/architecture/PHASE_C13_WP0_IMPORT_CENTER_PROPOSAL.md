# Phase C13 WP-0 — Import Center

**Status (2026-11-29, C-214): PROPOSED, NOT APPROVED.**
- The design is not authorized for implementation; owner decisions OD-C13-1…9 are open (§9).
- It was corrected after one focused fresh-context AI design review (§14).
- **Baseline:** `main` `6c0f6615` (C12 integrated at `997efaa6`, C-212; closeout C-212 docs at `6c0f6615`).
- **Formal acceptance:** C10, C11 and C12 Development/Test formal acceptance are pending and are not affected by this document.
  C12 acceptance is additionally blocked by C12-VF1 (C12 WP-0 §18).
- **What this is not:** an implementation, a production design approval or an independent validation.

Normative sources:
- **ADR-PB-013** §§15–18, 36–39, 48, 52, and `docs/data-lifecycle/PB13_IMPORT_EXPORT_OFFBOARDING_STANDARD.md` lines 9, 13–17,
  33 and 37.
- `docs/testing/PB13_DATA_LIFECYCLE_ACCEPTANCE_TESTS.csv` rows PB13-01…PB13-11, PB13-14 (round trip) and PB13-27 (import half).
- **`CLAUDE-DESIGN.MD`:** §25 (Import Center UX: per-field mapping with type and version, validation summaries,
  review/approval, per-batch progress, partial-success reporting, safe cancellation and reattempt); §16, §17 (page catalog).
- **CLAUDE.md:**
  - §4Y (PB-13: "no-write dry-run… idempotent partial-failure handling… the same trusted commands, scanning, encryption and
    integrity manifests as interactive changes; imported ownership/team values cannot manufacture permissions");
  - §4A (uploads, scanning, fail closed);
  - §4B (creator ownership, team owner only if authorized);
  - §4C, §4T.3 (Confidential by default; no plaintext downgrade);
  - §4G (disabled options are rejected in imports);
  - §4M/§4N (the Authority is authoritative, BusinessDb is untrusted, staged candidates are invisible until the CAS);
  - §4S (child records; one active parent; no cycles);
  - §11 #10 and #15 (per-record atomicity).
- **SECURITY_THREAT_MODEL.md SEC-32** (cross-tenant protection on nested references and imports).
- **ADR-PB-004** (no predicates over Confidential/Restricted values); **ADR-PB-006/007/008/009/010** as for C12.
- **C12 WP-0 §13:** "Phase C13: re-import of `JsonArchive` (verifying the §3.8.1 signature) and `MigrationPackage`"; §3.8.1
  (ES256 manifest seal); identifiers are organization-local, so re-import "needs an explicit identity mapping".
- **Roadmap row C13** (C-193): "Import Center: CSV/JSON mapping, dry run, idempotent durable jobs, trusted relationship and document
  handling (PB-13)". Depends on the Phase C12 job infrastructure and Phase C10 ownership.
  **Exit evidence:** the PB13 import rows executed.

**Approved scope (as interpreted, §7):** the Import Center and personal import jobs, covering:
- CSV and JSON record import into a published form;
- related child records;
- documents from a signed EnterpriseForms archive;
- no-write dry run, review and approval;
- durable session-driven processing with idempotent recovery;
- per-row reports;
- audit and notifications.

**Not in C13:**
- organization offboarding and the `FullTenantAuthorized` intent (Phase C17);
- retention and purge of job metadata (Phase C16);
- third-party connectors, two-way synchronization, complex mapping languages, fuzzy duplicate matching and automatic duplicate
  remediation, large migration campaigns (ADR:52, deferred);
- production key custody (PRD-3).

`MigrationPackage` and form-definition import are decided in OD-C13-5.

## 1. Baseline on `6c0f6615` (read-only assessment)

**Facts that shape the design** (verified in code; file references from the read-only assessment):

1. **Nothing for imports exists.** There is no table, permission, `ProtectedAction`, command, audit action, notification kind,
   route or frontend feature, and the C12 job code is export-specific. There is no generic job kernel.
2. **One record creation is one Authority security command.**
   - `RegisterRecord` (`CommandPlanner.RegisterRecordAsync`) advances the **organization authorization revision** under CAS
     (`SecurityCommandService.cs`:196) and loads the organization edge graph.
   - A record also costs at least six Authority calls in all: two permission checks, the command, status polling, a revision read,
     Prepare and Commit.
   - A bulk import made of single creations therefore produces one revision per record. Every revision restarts other users'
     trusted enumerations and search snapshots (C12 WP-0 §1 fact 2).
3. **Ownership at creation is limited to the actor, or a team of which the actor is an active member** (`CommandPlanner.cs`:864–870).
   Imported owner columns therefore cannot create permissions. Ownership transfer is a separate human command with step-up.
4. **A child is created only as a child of an existing parent** (`CreateChildAsync`; the Authority adds the `parent` edge and requires
   parent ownership). No command links an existing record to a parent. Child cardinality (`MaximumChildCount`) is checked in the
   business layer from untrusted links; the Authority does not check it (pre-existing).
5. **Record creation validates through `CandidateBuilder`/`FieldValueCodec`, but stops at the first type error**, collecting only
   missing-required and dependency errors.
   - Creation always uses `CurrentFormVersionId` and takes **no expected form version**.
   - The update path has `ExpectedLayoutVersionId` and `EditLayoutGuard`.
   - The Authority holds a `form_version_publications` registry (C-188).
6. **Creation idempotency:**
   - The record id is derived from the Idempotency-Key (`DeterministicId`).
   - A sealed request fingerprint (`IdempotencyProtection` purpose) refuses a different body (`IDEMPOTENCY_CONFLICT`).
   - Retries resume a partial creation.
7. **Document intake requires an existing record, a verified Edit read and the field's `documentCollection` policy.**
   - Each document commit is one content revision.
   - Scanning, quarantine and encryption run in the Worker (`DocumentProcessingService`). They fail closed and make no Authority call.
   - No entry point stages server-held bytes.
8. **No Worker makes a user-scoped Authority decision** (C12 fact 1, re-verified: no delegated user context in any Worker service).
9. **Key purposes are `field-value`, `document`, `auditor-reason-note`, `idempotency-protection` and `export-artifact`.**
   - The Authority accepts content rows only under `field-value` and `document` (`EnvelopeRules.cs`:36–37).
   - A new purpose touches the enum, the Vault provisioning scripts, the pinned-purpose tests and a sibling envelope. The startup
     guards enforce that purposes are distinct.
10. **No CSV or JSON parser exists**; only the C12 CSV writer and `ExportOutputSecurity` (formula neutralization).
    - Kestrel bodies are limited to 5 MiB.
    - Values are at most 4,000 characters; a record has at most 500 candidate items and at most 50 entries per repeating group;
      rules have at most depth 4 and 25 nodes.
11. **Step-up** (PB-08 synthetic marker in Dev/Test only) is required for sharing, ownership, exporter grants and export
    authorization, but **not** for `RegisterRecord` or content writes.
12. **`ORGANIZATION_OPTION_DISABLED` reflects `FieldOption.IsActive`.** Enforcement of §4G organization catalog policies in the record
    write path was not found (OPT-4G1, §9 note).
13. **The C12 archive is not a reusable import schema** (review finding B1).
    - It holds one `records/{formRecordId}.json` per record (`ExportDocuments.cs`:24–41).
    - Values are keyed by `FieldDefinitionId`, `FieldOptionId` and `ItemId`, with no field or option keys (`ExportDocuments.cs`:10–18).
    - Manifest fields carry the id, label, type and classification only (`ExportManifestV1.cs`:40).
    - Partial-projection records carry no lifecycle status and no repeating-group values (`ExportDocuments.cs`:24–26).
    - Identifiers are organization-local, so the archive cannot be mapped into another organization without keys.
14. **The Authority holds a `LayoutDigest` per published form version** (`PublishedFormVersion`). Record validation reads the layout,
    fields and options from BusinessDb (`CreateFormRecordHandler.cs`:124–146).
15. **A registered record without a content head is not fully invisible.**
    - The list API returns the count and up to 50 ids of records the caller can discover (`IndexedSearchService.RecordList.cs`:89, 159;
      `RecordListIndexedEngine.cs`:126).
    - Search reports `RecordsWithoutContent`.
    - Registration writes the business row and the child link (`CreateFormRecordHandler.cs`:189–231), and that link counts toward
      `MaximumChildCount`.
    - Creating a child needs a verified Edit read of a content-committed, editable parent (`CreateFormRecordHandler.cs`:66–73).
    - The planner refuses an already-registered record (`CommandPlanner.cs`:827–830).
16. **Scanner and upload limits.**
    - ClamAV runs with `StreamMaxLength`/`MaxScanSize` 600M (`compose.yaml`:181–183).
    - Documents are limited to 500 MiB (`UploadSessionHandlers.cs`:20).
    - `BeginAsync` requires a verified Edit read, `RequireContentEditable`, `EditLayoutGuard`, an Authority Edit check, the type allowlist,
      size and `MaxFiles` (`UploadSessionHandlers.cs`:50–95).
    - The Worker notifies `UploadRejected` (`DocumentProcessingService.cs`:198).
17. **The business key providers wrap keys and have no HMAC operation.** The creation fingerprint uses a random MAC key sealed under
    `idempotency-protection` (`CreationRequestFingerprint.cs`:56–70).
18. **Content commits advance the organization's `ContentIntegrityRevision`, which aborts concurrent search-snapshot creation**
    (`IndexedSearchService.cs`:203). Batching registration removes only the authorization-revision churn.
19. **The Authority does not check the relationship definition against the parent and child forms** (`CommandPlanner.cs`:836–859).
    The business layer checks it from untrusted data (pre-existing).

**Capabilities: reuse, extend, build**

| Capability | Verdict | C13 use |
|---|---|---|
| C12 session-driven advancing, leases (`ExportStepLease` pattern), conditional commits, advisory-lock submission and open-job limit, forward-only trigger, sweeper | **Copy the pattern** into `Imports` (no generic kernel exists; extracting one would touch C12 code, see §7 I-9) | Import job processing |
| C12 runner, Web Lock per job, job cards on PG-026, typed Problem Details handler | Pattern; handler **unchanged** | Import runner and import cards |
| `CreateFormRecordHandler` (create, create child), `RecordCandidateStager`, creation idempotency and fingerprint | **Reuse**, with a minimal extension: an expected form version and an import-batch registration path (§3.6) | Every committed record |
| `CandidateBuilder`/`FieldValueCodec` validation | **Reuse**, with a minimal extension: an error-collecting, no-write validation entry | Dry run and per-row validation |
| `RegisterRecord` Authority rules (creator/team owner, `CanCreateRecord`) | **Reuse unchanged** per item inside a bounded batch command (OD-C13-4) | Ownership |
| Document pipeline (Begin/Accept/Complete checks, staging area, `DocumentProcessingJob`, scanner, `document` purpose, user-context commit) | **Reuse**, with a minimal extension: a server-side Begin/Accept/Complete over held bytes, running every `BeginAsync` check | Archive documents |
| PB-07 chunked upload protocol and `upload-manager` transport | **Reuse the protocol and transport**; new target kind `ImportSource` owned by `Imports` (existing sessions are record and field bound) | Source upload |
| ES256 `ExportManifestSealV1` verification, the Authority's key pins and the host allowlist | **Reuse the verifier** with a small adapter (its `Verify` takes an `AuthorityExportPublication`; an import verifies the statement from the archive itself, then optionally confirms that the Authority still holds the publication) | Archive authenticity |
| C12 archive reader (`ArtifactFormat`) | Writer only; **build** a hardened reader for the C12 layout (ids, not keys; fact 13) | Archive parsing |
| `ExportOutputSecurity` formula neutralization | **Reuse unchanged** | Error reports |
| Envelope v2 core | **Reuse**; new sibling envelope and new purpose `import-staging` | Source and report encryption |
| C11 notifications | **Extend** (two kinds, one target column) | Completion and failure |
| Audit catalog | **Extend** (`IMPORT_*`; `importJobId` on `RECORD_CREATED`) | Audit |
| Export-authorization service | **Not reused**: its contract (read projection, signed publication, download) does not apply; an import authorization has its own contract (§3.4) | — |

## 2. Invariants C13 must preserve

1. **The Authority decides.**
   - Every record, child and document is created by the importer's own trusted commands, under the importer's current permissions,
     exactly as interactively.
   - There is no bulk SQL and no Worker decision for a user.
2. **Imported metadata confers nothing.**
   - Owner, team, share, role, classification, organization, record and authorization identifiers in a source are data.
   - They are never trusted as permissions, owners, target ids or policies.
3. **A no-write dry run** (§3.5).
4. **No validation weaker than interactive creation.**
   - Typed values, required fields, rules, dependent options, disabled options (including §4G organization policies), repeating-group
     bounds and the classification floor all apply.
   - Values are stored under the target field's current policy.
5. **Per-record atomicity** (§11 #10, #15). A security, integrity or Authority failure is never reported as partial success (STD:37).
6. **Exactly the approved rows, at most once.** The Authority holds the approved row set and refuses any item outside it or registered
   twice (§3.4).
7. **Documents are hostile until `Ready`.** They go through the existing upload checks, scanning, quarantine, encryption and commit
   path (§4A, STD:17).
8. **Key-purpose separation.**
   - `import-staging` wraps source and report data keys and the job seed.
   - `import-duplicate-mac` seals the organization's duplicate-ledger MAC keys.
   - Committed content uses `field-value` and `document` only.
   - No export, document or idempotency key is reused for an import purpose.
9. **Canadian residency.** Nothing from an import enters logs, telemetry, CI artifacts or URLs.
10. **Contributor writes stay disabled by default.** C13 creates records; it never updates an existing record.
11. **No claim beyond the evidence.** Terminal states and reports come from Authority evidence, not from BusinessDb row hints (§3.6).

## 3. Design

### 3.1 Approved input formats

| Format | Content | Notes |
|---|---|---|
| **CSV** (RFC 4180, UTF-8 with or without BOM) | One target form; one row per record; top-level non-repeating fields only | The ADR:16 "simple record-only CSV". A header row is required. Repeating groups, children and documents are refused (`IMPORT_CSV_SHAPE_UNSUPPORTED`). No formula is evaluated |
| **JSON** (RFC 8259, UTF-8): new versioned schema `enterpriseforms.import.records.v1` (`docs/dynamic-forms/import-records-format.md`, delivered with WP2) | Records keyed by **`fieldKey` and `optionKey`**, repeating-group entries, child records nested under a relationship key, and intra-source record keys; no documents | Review finding B1: no reusable C12 schema exists. The schema is closed: unknown properties are refused. Field ids are never accepted in this format (finding m8) |
| **EnterpriseForms JSON archive** (the C12 `JsonArchive` ZIP, stored entries) | `records/{id}.json` keyed by ids, documents with versions, the manifest and the signed statement | A re-import of a C12 export, **same organization only** (OD-C13-9). Ids resolve only within the target form of the same organization. Partial-projection records are imported with the values they carry and marked `PartialSource` in the report; their missing repeating groups and status are reported, never invented |

No other format is accepted: no XLSX, no deflated or nested archives. The format is identified from content.

### 3.2 Import Center UI (proposed PG-076, `imports`; OD-C13-6)

`/app/imports/new` takes the user through these steps:
1. **Upload** with the PB-07 chunked transfer. Progress continues across SPA navigation.
2. **Choose the target form.** Only forms on which the user has `import_records` and `create_record` are listed. The current published
   version is the target (OD-C13-8).
3. **Map.**
   - CSV headers are mapped to field keys; each is shown with its type, classification, required flag and options. Mappings may be
     suggested, but never auto-applied.
   - JSON uses `fieldKey` and `optionKey`.
   - An archive uses the same organization's ids.
   - Unknown keys are listed as not imported, by index, never echoed.
   - The owner choice: myself, or one of my teams.
   - An optional "source record key" column for duplicate detection.
   - Parsing presets: date and number formats and an IANA zone. Ambiguous values are rejected.
4. **Dry run:** a validation summary and per-row issues.
5. **Review and approve** with step-up (OD-C13-7).
6. **Progress:** per-batch counts, Pause, Cancel and Resume-here.

Import cards on PG-026 show the state, the counts from Authority evidence and the report downloads. Each card refreshes on its own.

### 3.3 Source upload, scanning and staging

- **Who may start.** `POST /imports` requires `import_records` on the chosen target form (finding m1). The same check runs again at
  upload completion and at the dry run.
- **Upload.** The source is uploaded through an `Imports`-owned PB-07 session: 4 MiB acknowledged chunks, resumable, bound to the user,
  the session digest and the organization.
- **Staging.** Chunks are written to the existing staging area under `imports/`. Each part is encrypted under `import-staging`, with
  AAD binding the organization, the purpose token, the import job id, the part sequence and the attempt id.
- **Parts digest.** At completion the business computes a **parts digest**: the sequence, attempt and ciphertext SHA-256 of every part,
  and the final count. It follows the C12 `artifactPartsDigest` pattern and is bound in the Authority at the dry run (§3.4). A missing,
  extra, truncated or other-attempt part is then detected (finding M1).
- **Scanning.**
  - CSV and JSON sources are scanned whole; they are capped at 100 MiB, below the scanner's 600M limit.
  - An archive is not scanned whole (finding M7). Each document entry goes through the document pipeline's own scan, and each JSON or
    manifest entry is scanned on its own before parsing.
  - A scanner that is unavailable pauses the job as `ScanPending`, fail-closed and retryable. It is never a partial success.
- **Keyed digests.** BusinessDb stores only keyed digests of plaintext, computed with the job seed (§3.6), never an unkeyed SHA-256
  of Confidential plaintext (finding m5).

### 3.4 Authorization and the Authority-held approval

**Permission (OD-C13-2).**
- A per-form `record_importer` relation grants the new `import_records` action.
- It is granted by Security Administrators with step-up, to users only. Direct and indirect self-grant are refused.
- Importing needs `import_records` and `create_record` on the target form and on every child form.
- No organization, designer or security role confers it.

**Import authorization.** This is a small Authority service with its own tables. It is not the export-authorization service.
- **`ApproveImport`.** It requires step-up and binds to the user, the session digest, the organization and the **import job id**
  (finding M2). It checks both permissions on every form involved and reads each form's latest published version from
  `form_version_publications`.

  It stores, write-once:
  - the **dry-run digest** (§3.5);
  - the parts digest;
  - for each form version, the form version id and the Authority's **`LayoutDigest`** (finding M10);
  - the owner subject;
  - the digest of the sealed **job seed** (§3.6);
  - an expiry of 24 h;
  - the **approved item set** `import_authorization_items`. Each item holds the row number, the item path, the parent item path, the
    target form, the row-content digest and the derived record id. The set holds at most 2,000 items.

  The approval is journaled through the AuditJournal executions. It is not a security command, so it causes no revision change.
- **`CheckImport`.** It verifies that the authorization exists, is unrevoked and unexpired, and belongs to the caller's user. It
  rechecks:
  - both permissions;
  - that each form's latest published version and `LayoutDigest` are unchanged;
  - that the owner team membership still holds.

  It returns the bound digests.
- **`RebindImportSession`.** It requires step-up and rebinds the authorization to a new session of the same user after sign-in again
  (finding m2). The items, digests and expiry are unchanged, apart from a single bounded extension of 24 h.
- **`RevokeImport`.** The user cancels, or the workload sweeper revokes an expired, failed or abandoned job. Revocation is final.
- **`GetImportEvidence`.** For each approved item, the Authority reports registered or not and its content head or none, from its own
  tables (finding M9).

**Authority-side enforcement during execution** (finding M4).
- `RegisterImportedRecords` (§3.6) accepts only items of the approved set, each at most once.
- An item already registered **under the same authorization** returns idempotent success (finding M6). Anything else is refused.
- A record registered under an import authorization records that authorization. Until its first content head exists, the Authority
  refuses that record's content `Prepare` and `Commit` unless the authorization is live. So a revoked import cannot commit content that
  was registered before the revocation.
- Document Begin and Commit for an imported record call `CheckImport` from the business side as well.

**Hostile BusinessDb.** A rewrite of any of these is detected by the Authority-held binding and stops the job without creating
anything extra (AC-C13-16):
- the mapping, the row index, the owner choice or the digest columns;
- the authorization id, including by re-pointing it at another job;
- the job id or the form version;
- the row outcomes.

### 3.5 No-write dry run (definition)

**Permitted:** only these may be written.
- The import job row and its per-row outcome rows (codes only).
- The encrypted source parts.
- The sealed job seed.
- The encrypted dry-run report.
- Authority read checks.
- `IMPORT_*` audit events.

**Prohibited** (tested as zero, AC-C13-01):
- any `form_records`, value, group, relationship or attachment row;
- any Authority security command or content `Prepare`/`Commit`;
- any edge;
- any document upload session, staging object outside `imports/`, or `DocumentProcessingJob`;
- any notification other than the importer's own job notification;
- any ownership, share or classification change;
- any search-index write;
- any duplicate-ledger entry (the ledger is written only on commit).

**Validation.** Each row goes through a new **error-collecting, side-effect-free validation entry** over `CandidateBuilder` and
`FieldValueCodec`. It is the same code, but collects every error instead of stopping at the first throw. It checks:
- every interactive rule;
- §4G organization option policies (see OPT-4G1, §9 note);
- the document field policies (type allowlist, sizes, counts, `UploadLimits`);
- the classification floor, with source classification claims ignored;
- tree consistency (§3.7).

It runs as the requesting user. The validation reads the layout from BusinessDb, so the dry run first checks that the layout's
canonical hash equals the Authority's `LayoutDigest` for that version.

**Dry-run digest.** SHA-256 over the canonical, versioned structure `DynamicForms/ImportDryRun/v1`. The structure is RFC 8785
canonical JSON and contains:
- the organization id, user id and import job id;
- the parts digest;
- the canonical mapping and the presets;
- for each form, the form id, form version id and `LayoutDigest`;
- the validator rule-set version;
- the owner subject;
- the digest of the sealed job seed;
- the approved item set digest, from the sorted item tuples.

**Use at execution (finding M1).** The digest is not recomputed from a re-validation. At each step the business:
1. reads only the parts it needs, and verifies them against the parts digest;
2. recomputes each item's content digest;
3. registers only items whose tuple is in the approved set, which the Authority enforces.

Execution-time validation, of the same rules, is still performed on each item through the normal create path. A failure there, such as
an option disabled after the dry run, is a **per-item data error**: the item is not created, the job can end at best as
`PartiallyCompleted`, and the bound digests are not affected.

A change to the source, mapping, owner, form version or layout, or an expired or revoked approval, needs a new dry run and a new
approval.

### 3.6 Execution, commit boundary and durable processing

**Session-driven processing (OD-C13-1 A).** The importer's open tab advances the job through `POST /imports/{id}/advance`. Steps are
bounded and use a lease with conditional commits. The job pauses when every tab is closed. Resuming is idempotent; after the session
ends it needs `RebindImportSession` with step-up. The Worker only sweeps and scans documents.

**Commit boundary (OD-C13-3 A).**
- **Atomic unit:** one record content revision. That is a root record with its groups, or one child record, or one document version
  commit, each through the existing trusted path.
- **Ordering:** a parent's content commits before its children are registered, because child creation needs a committed, editable
  parent (finding M6).
- **Trees:** a root's tree is completed by deterministic resume. A root whose tree is incomplete is shown as *In progress*, and a job
  cannot be `Completed` while any root is incomplete.
- **Partial success:** `PartiallyCompleted` is used only for per-item data errors and rejected documents (§3.8).
- **Failure:** an Authority, integrity, permission or digest failure stops the job as `Failed`, or `Quarantined` for an integrity
  incident. Items already committed are reported as committed, from Authority evidence.
- **No rollback:** nothing is rolled back automatically. PB13-11 "compensation" is the accurate report plus the existing per-record
  lifecycle actions, done by people.

**Registration batching (OD-C13-4 B).**
- `RegisterImportedRecords` registers up to 25 approved items in one security command, so one authorization revision per batch.
- Each item is planned with the unchanged `RegisterRecord` rules.
- A batch is **just-in-time** (finding M5): it contains only items whose content will be committed in the same step, which is one level
  of the tree at a time.
- A batch is atomic. Its idempotency key is the hash of the authorization id and the sorted item tuples. Items already registered under
  the same authorization are idempotent, so replay after a crash cannot fail a batch whose composition changed.

Content commits still advance the content-integrity revision, so the dry run's throughput is bounded, and the PB-09 pacing default
(finding m3) is at most 5 records per second per organization.

**Deterministic identity (finding M3).**
- At the dry run, a random 256-bit **job seed** is generated and sealed under `import-staging`. Its digest is bound in the Authority.
- Each item's Idempotency-Key is `HMAC-SHA-256(seed, "DynamicForms/ImportItem/v1" ‖ importJobId ‖ rowNumber ‖ itemPath)`. The HMAC is
  computed in process with the unsealed seed, so the record id (`DeterministicId`) is stable.
- Key rotation does not change it: the seed is unwrapped with its recorded key version.
- A replay finds the registered record and resumes. A different body for the same key is refused by the sealed fingerprint.

**Lease and concurrency.**
- One lease per job, of 120 s, renewed during long steps.
- Every commit is conditional on the lease owner and the job revision.
- A second tab gets `IMPORT_STEP_IN_PROGRESS`.
- Separate jobs are independent. The open-job limit is 3 per user, under an advisory lock.

**Expected form version.** Import creations pass the expected form version id. The step also verifies the layout hash against the bound
`LayoutDigest`. A mismatch gives `IMPORT_FORM_VERSION_CHANGED`, and the job becomes `Stale`.

**Cancellation** takes effect at the next item boundary. It calls `RevokeImport`, and the Authority then refuses content commits for
items registered without a content head.

**Authorization change.** `CheckImport` runs before each step, before each content commit and before each document Begin and Commit.
The Authority also refuses inside the batch command and inside `Prepare`/`Commit` (§3.4). A loss of permission, a team change, the end
of the session or an organization switch, a republication, or an Authority outage therefore stops the job before its next item. An
Authority outage pauses it, retryably.

**Registered but uncommitted (finding M5).** A crash between registration and content commit leaves a registered record without a
content head. Just-in-time batches keep this to at most one batch. Such a record:
- is counted in record lists;
- is discoverable by id to users who can discover it, such as team members of a team owner;
- is reported by search as `RecordsWithoutContent`;
- uses a child-cardinality slot when it is a child.

It is resumed within the approval window, or after `RebindImportSession`, with the same deterministic id. After revocation or expiry it
stays an empty registration. The report lists it as `RegisteredNotCommitted`. Authority-side abandonment of such registrations is
Phase C16 (§13). Stage B shows this visibility explicitly.

**Evidence-derived results (finding M9).** Before any terminal state, and for every report, the business calls `GetImportEvidence`. It
derives the committed, registered-only and not-started lists from the Authority. BusinessDb row outcomes are display hints only.

### 3.7 Ownership and relationships

**Ownership.**
- The owner of every root is the importer, or one team chosen per job of which the importer is an active member. The Authority validates
  the team.
- Children inherit ownership in the Authority.
- Source owner, team, share and role columns can only be mapped to "ignored". A source that claims them produces
  `IMPORT_OWNER_CLAIM_IGNORED`.

**Relationships.**
- Children are created under their imported parent, which is identified by an intra-source key in JSON or by the archive's parent link
  when that link is in the signed manifest.
- The dry run refuses:
  - cycles and self-references;
  - two parents for one child;
  - a missing parent key;
  - a child form not related to the parent form.
- Linking to records that already exist is out of scope (I-4).
- Cross-organization ids are never used as targets (SEC-32).

**Residuals (pre-existing).**
- Child cardinality and the relationship definition are checked only in the business layer (facts 4 and 19).
- Under the job lease the import is the only writer for its own new parents, so these checks cannot race within one job.

### 3.8 Documents

Documents come only from an archive. For each imported document version, in version order (OD-C13-8):
1. **Verify the entry** against the signed manifest (§3.10): its SHA-256 and size. The declared type in the archive is not trusted; the
   Worker's content sniffing decides.
2. **Stage it from held bytes.** After the record commits, a server-side Begin/Accept/Complete over the held bytes runs **every**
   `BeginAsync` check under the importer's context:
   - a verified Edit read;
   - `RequireContentEditable` and `EditLayoutGuard`;
   - the Authority Edit check;
   - the type allowlist, the size against `UploadLimits` and the field policy, and `MaxFiles`.

   It writes the bytes to the existing staging area and enqueues the existing `DocumentProcessingJob` (finding M8).
3. **Scan, quarantine and encrypt.** The Worker scans, quarantines and encrypts under `document`. The importer's session commits a
   `Ready` version through the existing user-context commit. Each later version uses the existing replace path.
4. **Rejected documents.** A `Rejected` document, whether malware or a type mismatch, is never visible. It is reported as
   `DocumentRejected` and recorded as `IMPORT_DOCUMENT_REJECTED`. The record stays committed without that version, and the job can end
   at best as `PartiallyCompleted`. The importer also receives the existing `UploadRejected` notification.

A scanner outage pauses the job and is never a partial success. The archive's encryption metadata is ignored. Plaintext exists only in
memory and in the existing quarantine path.

### 3.9 Duplicate detection (where explicitly configured)

Duplicate detection is optional for each job. It needs an explicit source record key: a CSV column, a JSON record key, or the archive's
record id.

**Ledger.** The organization keeps a duplicate ledger `(target form, MAC key version, keyed MAC of the source key)` for committed import
items.
- It uses a separate organization-scoped MAC key, sealed under the new purpose **`import-duplicate-mac`**. The key is versioned, and
  each entry stores its key version.
- Lookups check every retained version (finding M3).
- Rotation tests are required.

**Collisions.** A collision with an earlier import, within the file, or with a re-upload of the same keyed source digest gives
`ReviewRequired`, with the rows listed by number.
- The importer chooses, per collision group, to exclude the rows or to import them as new records.
- The choice is bound into the item set at approval and recorded as `IMPORT_DUPLICATES_RESOLVED`. It is never a silent merge.
- No field-value or fuzzy matching is used (ADR-PB-004, ADR:11).

### 3.10 Signed archives (same organization; OD-C13-9)

The checks are independent; none implies the next.

1. **Authenticity.**
   - The ES256 statement verifies against the Authority's export key pins and the configured host allowlist. This uses the existing
     `ExportManifestSealV1` verifier, through an adapter that reads the statement and `manifestSha256` from the archive (finding m4).
   - An unknown key, or a statement for another organization, is refused.
   - Optionally, the Authority confirms that it still holds the publication (`artifact_expires_on` may have passed; this is not
     required).
   - The importer cannot recompute `artifactPartsDigest`, which covers server-side ciphertext. Authenticity therefore rests on the
     signed `manifestSha256` and the manifest's entry list.
2. **Integrity.**
   - Every entry other than `manifest.json` and `manifest.signature.json` must be listed in the manifest with an equal SHA-256 and size.
   - Missing, extra or duplicate entries, and overlapping or gapped local data, are refused before any row is validated.
3. **Trust.** None follows from the signature. Owners, shares, record ids, classification and authorization evidence in the archive are
   ignored.
4. **Authorization.** The current import authorization applies (§3.4).

A valid signature means only that this installation produced these bytes for this organization.

**Hardening.**
- Entries are stored only, with a 1.0 ratio, and the central directory must match the local headers.
- Limits apply to the entry count and to per-entry and total sizes.
- Entry names must be NFC and relative. They may not contain `..`, a backslash, a drive or control characters, and must be unique
  ignoring case.
- No symlinks and no nested archives are accepted.

### 3.11 Untrusted input and limits (engineering defaults; validated as configuration at startup)

**Default limits.**

| Limit | Default |
|---|---|
| Source size | CSV/JSON 100 MiB (scanned whole); archive 2 GiB, with each document within `UploadLimits` (500 MiB) and the scanner's 600M |
| Items (roots + children) per job | 2,000 |
| Fields per row | 250 |
| Value length | the field's limit (at most 4,000 characters) |
| JSON depth | 32 |
| JSON tokens | 5 million |
| Archive entries | 10,000 |
| Documents per record | 100 |
| CSV columns | 1,024 |
| CSV line length | 1 MiB |
| Open jobs per user | 3 |

**Rejected input.**
- **CSV:** bare quotes, invalid UTF-8 and duplicate headers.
- **JSON:** duplicate keys and lone surrogates.

**Identifier spoofing.** Field keys, option keys and team names match exactly after NFC. A non-exact identifier whose Unicode TR39
skeleton equals a target identifier is refused with `IMPORT_IDENTIFIER_SPOOFED`. The skeleton uses Unicode's `confusables.txt`, version
16.0.0, vendored with a SHA-256 pin (finding m6).

**Reports.**
- Report cells are neutralized with `ExportOutputSecurity`.
- Reports carry codes, row numbers, item paths, field keys of the target, and source headers **by index only**. They contain no source
  values.

**Parsers** stream with bounded memory. A limit breach stops the whole dry run with `IMPORT_LIMIT_EXCEEDED`.

### 3.12 Lifecycle, reports, audit, notifications and retention

**States** (STD:15), plus `ScanPending`, `Paused` and `Stale`:

`Created → Uploaded → Validated → ReviewRequired → Approved → Processing → Completed | PartiallyCompleted | Failed | Cancelled | Quarantined`

A forward-only trigger guards the states, identity columns, digests, the authorization id and committed outcomes. The runtime role has
no DELETE.

**Reports.**
- The dry-run and execution reports are CSV, encrypted under `import-staging`.
- They are downloadable by the importer only, through the authenticated session: `no-store`, `attachment`, and a CONS-23-style recheck
  of the session and permission.
- The execution report comes from `GetImportEvidence`.

**Audit (finding M12).** Events carry ids, counts and codes, never values or file names:
- `IMPORT_SUBMITTED`
- `IMPORT_SOURCE_UPLOADED`
- `IMPORT_SOURCE_REJECTED` (scan, format or limit)
- `IMPORT_DRY_RUN_COMPLETED`
- `IMPORT_DUPLICATES_RESOLVED`
- `IMPORT_APPROVED`
- `IMPORT_SESSION_REBOUND`
- `IMPORT_RESUMED` and `IMPORT_RETRIED` (each with its idempotency key digest; STD:13)
- `IMPORT_PAUSED`
- `IMPORT_STALE`
- `IMPORT_DOCUMENT_REJECTED`
- `IMPORT_COMPLETED`, `IMPORT_PARTIALLY_COMPLETED`, `IMPORT_FAILED`, `IMPORT_CANCELLED`, `IMPORT_QUARANTINED`
- `IMPORT_EXPIRED` (sweeper revocation)
- `IMPORT_ARTIFACTS_ERASED` (crypto-erase)
- `IMPORT_REPORT_DOWNLOADED`
- `RECORD_CREATED` and `CHILD_RECORD_LINKED` with an allowlisted `importJobId`

The Authority journals approvals, rebinds and revocations. `RegisterImportedRecords` is a journaled security command.

**Notifications.** `ImportReviewRequired`, `ImportCompleted` and `ImportFailed` go to the importer only. The existing `UploadRejected`
notifications for rejected documents also go to the importer.

**Retention.**
- Source parts, reports and the sealed seed expire 7 days after the job is terminal, or 24 h after an approval is abandoned.
- The sweeper revokes the authorization, deletes the blobs and erases the wrapped keys.
- Job metadata and the duplicate ledger are retained under C16.

### 3.13 Feature ownership

- **Backend `Imports` (new).** It owns `import_jobs`, `import_job_parts`, `import_job_rows` and `import_duplicate_keys`. It calls
  `FormRecords` (create and create child, with an expected version), `Documents` (held-bytes Begin/Accept/Complete and commit) and
  `Notifications` through their public ports.
- **Authority `Imports`.** It owns `import_authorizations`, `import_authorization_items`, `record_importer` and
  `RegisterImportedRecords`, and enforces content `Prepare`/`Commit` for import-registered records.
- **Frontend.** `features/imports` (PG-076 and the runner) and `features/jobs` (import cards).

## 4. Revocation and G10

These events are checked before every step, content commit and document Begin/Commit, and the Authority also enforces them:
- a revoked `import_records` or `create_record`;
- a removed team membership (team owner);
- a session end, sign-out or organization switch;
- an expired authorization;
- an Authority outage.

Content already committed stays committed and is reported; nothing partial becomes visible. Report downloads recheck as CONS-23 does.

## 5. Schema and API

**BusinessDb** (UUIDv7 keys, descriptive snake_case columns):
- `import_jobs`. Columns include:
  - `requested_by_user_id`, `target_form_definition_id`, `target_form_version_id`, `import_source_format`, `import_job_state`,
    `import_job_revision`;
  - `source_keyed_digest_hex`, `parts_digest_hex`, `mapping_configuration_json`, `dry_run_digest_hex`;
  - `sealed_job_seed_bytes`, `job_seed_key_reference`, `authority_import_authorization_id`, `owner_subject_kind`, `owner_team_id`;
  - lease columns, evidence-derived counts, `expires_on`, `idempotency_key_digest`.
- `import_job_parts`.
- `import_job_rows`, with `row_number`, `item_path`, `row_outcome_code` and `created_form_record_id`; display hints.
- `import_duplicate_keys`, with `duplicate_mac_key_version` and `source_key_mac_hex`.
- A guard trigger. The runtime role has no DELETE.

**AuthorityDb:**
- `import_authorizations` (write-once digests, layout digests, owner subject, seed digest and expiry; revocation is final);
- `import_authorization_items`;
- the `import_authorization_id` on a record registration;
- the `record_importer` relation (the SpiceDB schema pin is updated).

**Key purposes:** `import-staging` and `import-duplicate-mac`. Each needs its Vault provisioning, its pinned-purpose tests and the
startup distinctness guard.

**API** (`/api/v1`, generated client):

| Endpoint | Notes |
|---|---|
| `POST /imports` | Idempotency-Key; `import_records` |
| `PUT /imports/{id}/source/chunks/{n}` | |
| `POST /imports/{id}/source/complete` | |
| `PUT /imports/{id}/mapping` | If-Match |
| `POST /imports/{id}/dry-run` | 202 |
| `POST /imports/{id}/duplicates` | the explicit choice |
| `POST /imports/{id}/approve` | step-up; If-Match |
| `POST /imports/{id}/rebind` | step-up |
| `POST /imports/{id}/advance` | |
| `POST /imports/{id}/cancel` | |
| `GET /imports` | |
| `GET /imports/{id}` | |
| `GET /imports/{id}/reports/{kind}` | |
| `GET/PUT /form-definitions/{id}/record-importers` | Security Administrators |

**Private Authority API:**
- `ApproveImport`
- `CheckImport`
- `RebindImportSession`
- `RevokeImport`
- `GetImportEvidence`
- `RegisterImportedRecords`

## 6. Acceptance criteria

| AC | Criterion | PB13 |
|---|---|---|
| AC-C13-01 | A dry run writes nothing prohibited by §3.5. Business and Authority rows, the journal, SpiceDB edges, blobs, upload sessions, document jobs and the ledger are compared before and after | 01 |
| AC-C13-02 | Malformed, oversized and over-nested input, duplicate keys or headers and identifier spoofing are refused safely; no partial dry run | 02 |
| AC-C13-03 | Unknown fields and source classification claims are refused or ignored. Values are stored under the field's current policy; no plaintext downgrade | 03 |
| AC-C13-04 | Cross-tenant ids, team ids and organization ids cause no link, owner or grant. An archive from another organization is refused | 04 |
| AC-C13-05 | Forged owner, permission and role columns are ignored and reported. Owner is the importer or the importer's team | 05 |
| AC-C13-06 | A crash after a batch, between registration and content commit, or during a batch resumes without a duplicate. A replayed batch with a different composition succeeds idempotently | 06 |
| AC-C13-07 | A valid tree is preserved, and the parent commits before its children. Cycles, double parents and unrelated forms are refused | 07 |
| AC-C13-08 | Archive and source content is scanned. A malware document is never visible. A bomb or traversal entry is refused. A document over the scanner or upload limit is refused | 08 |
| AC-C13-09 | Documents are encrypted under `document` and all versions are committed in order in the record manifest; download only through authorized download | 09, 14 |
| AC-C13-10 | A duplicate collision needs an explicit, recorded choice; no silent merge. MAC key rotation keeps detection | 10 |
| AC-C13-11 | Cancellation after partial success gives an accurate committed, registered-only and not-started report from Authority evidence; no rollback is claimed | 11 |
| AC-C13-12 | A stale dry run, or an expired, revoked or other-job approval, cannot import. Only approved items, at most once, are registered | 01, 05, 06 |
| AC-C13-13 | Without `import_records`, or without `create_record` on the target or a child form, an import is refused at creation, dry run and approval. Self-grant is refused | 05 |
| AC-C13-14 | Revocation, team removal, session end, organization switch, republication or an Authority outage stops the job before the next item, including a content commit already registered | G10 |
| AC-C13-15 | An unknown key, another organization's statement, a substituted manifest, a missing, extra or reordered entry, or tampered bytes are refused before any row. A valid signature confers nothing | 14 |
| AC-C13-16 | Hostile BusinessDb rewrites (§3.4) stop the job and create nothing extra. Terminal states come from Authority evidence | 05, 11 |
| AC-C13-17 | One lease per job, concurrent jobs and the open-job limit all hold | 06 |
| AC-C13-18 | Audit events and reports carry no values or file names. Cells are neutralized. Every retry, resume, duplicate choice, expiry and erase is audited | 02, 27 |
| AC-C13-19 | PG-076 and the import cards pass axe at 320/768/1440 px and 200%/400% zoom, in live states, with keyboard operation, independent refresh and no stale cross-tenant data | 27 |
| AC-C13-20 | Report downloads are importer-only, `no-store`, and session and permission rechecked. Staging and reports are ciphertext at rest under `import-staging`. No import content appears in logs | 27 |
| AC-C13-21 | §4G organization option policies are enforced at dry run and at execution (OPT-4G1) | 01 |
| AC-C13-22 | Orphan registrations after a crash are visible exactly as §3.6 states and resume to the same ids after a rebind | 06 |

## 7. Interpretations recorded (not owner decisions; the owner may overrule)

- **I-1.** "JSON" means the new `enterpriseforms.import.records.v1` schema (§3.1). No C12 schema exists for standalone JSON.
- **I-2.** Imports create records only. There are no updates or merges, and contributor writes stay disabled.
- **I-4.** Relationships are built only within one source.
- **I-5.** Ownership is chosen per job.
- **I-9.** The C12 job pattern is copied, not extracted into a shared kernel, to avoid changing integrated C12 code.

The target-version selection, document-version fidelity and cross-organization archives were interpretations in the first draft. They
are now owner decisions OD-C13-8 and OD-C13-9 (finding M11).

## 8. Technical defaults (engineering defaults, not owner decisions)

| Default | Value |
|---|---|
| Batch size | at most 25 items, just-in-time |
| Step bounds | 25 items, 64 MiB or 10 s |
| Lease | 120 s |
| Approval expiry | 24 h, with one rebind extension of 24 h |
| Pacing | 5 records/s per organization |
| Source and report retention | 7 days |
| Limits | §3.11 |
| Step-up | at approval and at rebind |

## 9. Owner decisions

| Id | Requirement or ambiguity | Options | Recommendation | Security implications | Implementation implications (actual estimate) |
|---|---|---|---|---|---|
| OD-C13-1 | ADR:18 and ADR:36 call for "durable jobs… worker job handlers", but no Worker may make a user's decision (PB-08) | **A:** session-driven, as OD-C12-1. **B:** Authority on-behalf-of import delegation for the Worker | **A** | A keeps the user's own decisions. B needs a delegated identity, revocation and PRD-7 review | B adds about 150–200 min and a security design |
| OD-C13-2 | ADR:18 "import-specific scopes" are undefined | **A:** per-form `record_importer` (Security Administrators; users only; step-up; no self-grant) plus `create_record`. **B:** organization-wide importer role. **C:** `create_record` only | **A** | A is least privilege. C makes every form user a bulk importer | A about 40 min; C fails ADR:18 |
| OD-C13-3 | Commit boundary. §11 #15 requires per-record atomicity; STD:37 allows per-item partial results | **A:** one record revision is atomic; trees complete by deterministic resume; partial success only for data errors. **B:** an atomic root tree in one new multi-record Authority commit | **A** | A equals interactive semantics and claims no rollback. B needs a new Authority protocol, Merkle v2 links and DR review | B adds about 300+ min |
| OD-C13-4 | One `RegisterRecord` per record advances the authorization revision per record, restarting others' trusted enumerations | **A:** per-record registration with pacing. **B:** a just-in-time `RegisterImportedRecords` batch (at most 25 items; atomic; per-item rules unchanged; approved-set enforcement) | **B** | B is a new security command; each item keeps the existing checks. Content commits still advance the content-integrity revision (fact 18) | B adds about 100 min; A about 20 min |
| OD-C13-5 | C12 §13 assigns "re-import of `JsonArchive`… and `MigrationPackage`" to C13. ADR:16 lists form definitions. `MigrationPackage` needs a data-governance approval that does not exist | **A:** C13 = CSV, JSON and same-organization archive re-import; the `MigrationPackage` intent and format, record histories and form-definition import move to C17 with `FullTenantAuthorized`. **B:** A plus form-definition and version import. **C:** A plus `MigrationPackage` | **A** | A adds no export intent without a governance model | B adds about 150 min; C about 200 min plus a governance design |
| OD-C13-6 | No Import Center page id exists; STD:33 and DES:1533 require catalog changes | **A:** PG-076 "Import Center" (`imports`, `/app/imports/new`), import cards on PG-026. **B:** fold into PG-026 | **A** | None | A adds the catalog rows, the ownership matrix and the test range 75 → 76 with the implementation |
| OD-C13-7 | Who approves in `ReviewRequired → Approved` (STD:15, DES:1529 do not say) | **A:** the importer, with step-up. **B:** a second person (Security Administrator) for every import | **A** | B adds dual control against one compromised account bulk-creating its own records. The permission is already Security-Administrator granted | B adds about 60 min (C11 task pattern) |
| OD-C13-8 | STD:9 "choose target form/version" and ADR:16 "selected published form versions"; PB13-09 and PB13-14 mention document versions | **A:** current published version only; all document versions imported in order. **B:** A plus import into a chosen historical published version (a new create path with the historical layout). **C:** current version and latest document version only | **A** | B creates records under an old layout, which interacts with Historical/Latest/Hybrid behaviour; it needs its own validation design. C loses version history (PB13-14 round trip not met) | B adds about 90 min; C saves about 30 min |
| OD-C13-9 | Cross-organization archive re-import (C12 WP-0: "needs an explicit identity mapping") | **A:** same organization only in C13. **B:** extend the C12 manifest with field and option keys and add a mapping UI (a change to integrated C12) | **A** | B makes another organization's archive importable, which needs key mapping and a cross-organization trust review | B adds about 150 min plus a C12 change |

**Authorizations needed outside this design (not C13 decisions):**
- **DOC-MO1** (C12 WP-0 §18 R7): a missing staged or committed blob must quarantine, not retry. It is a prerequisite for C13 document
  import.
- **OPT-4G1**: if WP2 confirms that §4G organization option policies are not enforced in the shared record write path, it is a
  pre-existing defect. It affects interactive creation too. It must be fixed in the shared validator before C13 can satisfy §4G for
  imports, and fixing it touches C4 and C8 code. C13 must not ship with weaker option enforcement.

## 10. Implementation work packages (one consolidated implementation PR)

| WP | Deliverables | Reuse | Change | Estimate |
|---|---|---|---|---|
| C13-WP1 Authority | `record_importer` and `import_records`; `UpdateRecordImporters`; `import_authorizations` and items with Approve, Check, Rebind, Revoke and Evidence; `RegisterImportedRecords` (just-in-time, approved set, idempotent per authorization); the Prepare/Commit guard for import-registered records; contracts, port, schema pin, journal kinds, tests | the exporter grant pattern, the `RegisterRecord` planner, the AuditJournal executions | new service, command, tables and guard | 180 min |
| C13-WP2 Intake and dry run | `Imports` tables and trigger; source sessions; `import-staging` and `import-duplicate-mac` purposes and envelope (with Vault provisioning); parts digest; scanning; CSV, the new JSON schema and its format document, and the hardened archive reader; ES256 adapter; mapping; error-collecting validation; layout digest check; dry-run digest; job seed; duplicate ledger; encrypted reports; OPT-4G1 verification | `ExportManifestSealV1`, `ExportOutputSecurity`, envelope v2 core, scanner, `CandidateBuilder`/`FieldValueCodec` | new parsers, envelope, purposes and feature | 180 min |
| C13-WP3 Execution | approve and rebind; session-driven advance with leases; deterministic keys; expected version on create; just-in-time batches; parent-first ordering; held-bytes document intake with all checks and version order; cancel and resume; evidence-derived results; sweeper; notifications; audit | create and create-child handlers, the stager, the document pipeline, the C11 writer | minimal create and Documents extensions | 180 min |
| C13-WP4 Frontend | PG-076, the runner, import cards, the record-importers card, notifications, catalog and ownership rows; prepared `e2e/c13-pages.spec.ts` with live states | C12 runner, cards, upload-manager transport, design system | new feature | 110 min |
| Review fixes | fresh-context AI reviews and their fixes | — | — | 90 min |

**Total with the recommended options:** about 740 min expected, 580 best case and 1,050 worst case, in actual Claude Code time. This is
calibrated on C12: 322 min for a smaller scope, where the estimate was 408. DOC-MO1 and OPT-4G1, if authorized, are separate: about
60 min and 60–90 min.

## 11. Required targeted verification (in the implementation assignment)

- Contract and unit tests for every AC, including store-level no-write assertions.
- Parser fuzz cases: CSV quoting and UTF-8; JSON depth, duplicate keys and unknown properties; ZIP names, sizes and directory
  consistency.
- TR39 cases against the pinned data, and MAC and seed rotation determinism.
- Authority tests: grant rules; Approve, Check, Rebind, Revoke and Evidence; approved-set enforcement; batch atomicity and idempotent
  replay; the Prepare/Commit guard after revocation.
- Architecture boundaries, OpenAPI drift, the generated client, vitest, ignored sources and strict specification validation.

## 12. Eventual focused Stage B (release-testing authorization, C-131; fresh isolated stack; not run in this assignment)

- **`C13ImportDryRunTests`:**
  - no-write enforcement across BusinessDb, AuthorityDb, the journal, SpiceDB, blobs, upload sessions, document jobs and the ledger;
  - stale dry runs after a change to the source, mapping, owner, form version or layout;
  - expired, revoked and other-job approvals;
  - a cloned job id;
  - §4G at the dry run.
- **`C13ImportAuthorizationTests`:**
  - no `import_records`, or no `create_record` on the target or a child form, at creation, dry run and approval;
  - an Organization Owner or Designer without grants;
  - self-grant and team subjects;
  - cross-tenant ids, team ids and organization ids;
  - another organization's archive;
  - forged owner, role and share columns;
  - a team owner only when the importer is a member;
  - another organization's job (one 404).
- **`C13ImportExecutionRecoveryTests`:**
  - crashes after registration, after a content commit and in the middle of a batch, resuming without duplicates;
  - a batch replayed with a different composition;
  - orphan-registration visibility and resume after a rebind;
  - two tabs with one lease, concurrent jobs and the open-job limit;
  - cancellation at an item boundary with an evidence-derived report;
  - an option disabled after the dry run, giving `PartiallyCompleted`;
  - an Authority outage, giving a retryable pause;
  - G10 revocation, team removal, sign-out, organization switch and republication during execution, including a content commit
    already registered;
  - the sweeper's expiry and crypto-erase.
- **`C13ImportHostileInputTests`:**
  - malformed CSV and JSON;
  - every §3.11 limit;
  - duplicate keys and headers;
  - TR39 spoofing;
  - formula payloads in values, never echoed, with report cells neutralized;
  - unsafe file names;
  - a source at the scanner limit.
- **`C13ImportArchiveAndDocumentTests`:**
  - a same-organization round trip of a C12 export (values, groups, children, all document versions in order);
  - a partial-projection archive;
  - an unknown key and another organization's statement;
  - substituted manifest and statement;
  - reordered, missing, extra, duplicate and overlapping entries;
  - traversal, a bomb, and a deflated or nested archive;
  - an EICAR document never visible, with `UploadRejected` and `IMPORT_DOCUMENT_REJECTED`;
  - a document over the limit;
  - raw staging blobs being ciphertext.
- **`C13ImportHostileDatabaseTests`:**
  - rewrites of the mapping, row index, owner, digests, authorization id (re-pointed), form version, layout, requester and row outcomes;
  - the real runtime-role and trigger enforcement for BusinessDb and AuthorityDb.
- **`C13ImportAuditAndDuplicateTests`:**
  - every `IMPORT_*` event, without values;
  - `importJobId` on `RECORD_CREATED`;
  - notifications to the importer only;
  - duplicate collisions with an explicit choice;
  - re-upload flagging;
  - MAC rotation.
- **Playwright `c13-pages.spec.ts`:** PG-076 and the import cards at the five widths and zooms in live `Processing`, `Paused`, `Stale`,
  `ReviewRequired`, `Failed`, `Cancelled` and `PartiallyCompleted` states, with keyboard operation and independent refresh.
- **Regression classes:**
  - `DocumentTests`, `DocumentEncryptionAuditTests` and `C10DownloadRecheckTests` (the pipeline extension);
  - a record-creation class and `C10ShareLifecycleTests`;
  - related-forms child creation;
  - `C11NotificationTests`;
  - `FieldSearchExecutionTests` (revision behaviour under batching);
  - `C12ExportArtifactTests` (the shared seal verifier).
- **Estimate:** 4–5 h including stack setup; 7 h worst case, with two correction cycles.

## 13. Production and later-milestone dependencies (unchanged by C13)

**Prerequisites for implementation:**
- DOC-MO1 and OPT-4G1 (§9), each authorized separately.

**Production and later milestones:**
- **PRD-3:** custody of `import-staging` and `import-duplicate-mac`, and cross-installation seal trust.
- **PRD-1:** passkey step-up.
- **PB-10:** a residency row for the `imports/` staging prefix.
- **PB-09:** throughput of batches, validation and pacing at staging scale.
- **PB-12:** evidence.
- **The PB-13 production gate:** stays open (C17, PB13-28).
- **C16:** retention of job metadata and the duplicate ledger, and Authority-side abandonment of registrations that were never committed.
- **C17:** `MigrationPackage`, `FullTenantAuthorized` and form-definition import (if OD-C13-5 A).
- **C19:** manual NVDA and VoiceOver review.

**Residuals (pre-existing):**
- Child cardinality and the relationship definition are checked only in the business layer.
- Orphan registrations remain visible (§3.6).

**Not designed here:**
- form-definition import;
- cross-installation or cross-organization archive trust;
- connectors and synchronization.

## 14. Focused AI design review (C-214; one Claude Code subagent with fresh, read-only context; not independent human review)

The review checked the first draft against the code at `6c0f6615`. It found 1 blocking, 12 material and 9 minor findings. It found no
authorization bypass or ownership escalation path: every creation remains the importer's own `RegisterRecord` under the unchanged rules.
All findings were confirmed and corrected in this version:

| # | Severity | Finding | Correction |
|---|---|---|---|
| B1 | Blocking | The "C12 record schema" used for standalone JSON does not exist; archives are keyed by ids and partial projections lack groups and status | A new `enterpriseforms.import.records.v1` schema keyed by field and option keys (§3.1); archives are same-organization only (OD-C13-9); partial-projection handling defined |
| M1 | Material | The digest bound an execution-time row list; per-part AAD did not stop omission or truncation | Parts digest and approved item set bound in the Authority; execution verifies parts and membership; execution-time validation failures are per-item data errors (§3.3–§3.5) |
| M2 | Material | Job id not bound; the approval was reusable by another job | Job id bound; item set consumed at most once; re-pointing detected (§3.4) |
| M3 | Material | HMAC under key-wrap purposes, and rotation instability | Sealed per-job seed under `import-staging`; a separate versioned `import-duplicate-mac` purpose; rotation tests (§3.6, §3.9) |
| M4 | Material | Content commits and document steps were not checked after revocation | `CheckImport` before every commit and document step; Authority guard on `Prepare`/`Commit` for import-registered records (§3.4, §3.6) |
| M5 | Material | Orphan registrations are visible and consume child slots | Just-in-time batches; visibility documented; resume after rebind; Stage B case; C16 abandonment (§3.6) |
| M6 | Material | Children need a committed parent; replay with a different composition fails | Parent-first ordering; batch idempotency; per-authorization idempotent re-registration (§3.4, §3.6) |
| M7 | Material | The 2 GiB archive exceeds the 600M scanner limit | Sources scanned whole only up to 100 MiB; archive documents scanned per entry within `UploadLimits` (§3.3, §3.11) |
| M8 | Material | Held-bytes intake skipped the `BeginAsync` checks; rejected documents undefined | Server-side Begin/Accept/Complete with every check; declared type untrusted; rejected-document semantics and notification (§3.8) |
| M9 | Material | Row outcomes are database hints | Terminal states and reports from `GetImportEvidence` (§3.6) |
| M10 | Material | Only the version id was bound; the layout is read from BusinessDb | Authority `LayoutDigest` bound and checked at dry run and every step (§3.4–§3.6) |
| M11 | Material | Interpretations narrowed STD:9, PB13-09/14 and cross-organization handling; §4G gap | OD-C13-8 and OD-C13-9 added; OPT-4G1 recorded; AC-C13-21 |
| M12 | Material | Missing audit events | Catalog extended (§3.12, AC-C13-18) |
| m1–m9 | Minor | Who may start; resume after a session; churn rationale; seal adapter wording; unkeyed source digest; TR39 data and header echo; relationship-definition residual; field-id matching; missing ACs and Stage B cases | §3.3, §3.4 (rebind), §3.6 (pacing rationale), §3.10, §3.3 (keyed digests), §3.11, §3.7, §3.1, §6 and §12 |

No second review was run; the owner may request one before approval.
