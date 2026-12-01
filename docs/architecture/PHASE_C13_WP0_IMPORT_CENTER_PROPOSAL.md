# Phase C13 WP-0 — Import Center

**Status (2026-11-29, C-215): APPROVED DESIGN; owner decisions OD-C13-1…9 taken (§9.1).** Implementation and verification: §16 (C-218), §17 (C-220), §18 (C-221 final closure); Development/Test only, not accepted.
- Proposed under C-214. The owner chose OD-C13-1 A, 2 A, 3 A, 4 B, 5 A, 6 A, 7 A, 8 A and 9 A and authorized Development/Test
  implementation in one consolidated PR (C-215). §9.2 records the prerequisite dispositions (DOC-MO1, OPT-4G1).
- It was corrected after one focused fresh-context AI design review (§14), and after a second focused review of the amended
  design (§15). Neither is an independent human review.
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
  - §4G (organization-disabled options are rejected in imports — unmet until Phase C14 delivers the policies; §9.2);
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

`MigrationPackage`, form-definition and selected-historical-version import, and record histories move to **Phase C17** (OD-C13-5 A;
§9.1). They stay PB-13 production-gate obligations (ADR-PB-013 line 16, STD line 21) and are recorded in the C17 roadmap row.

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
12. **`ORGANIZATION_OPTION_DISABLED` reflects `FieldOption.IsActive`** (designer deactivation). The OPT-4G1 investigation (§9.2)
    found no organization option-policy store: §4G organization availability is an unimplemented, owner-deferred feature (D8-9,
    roadmap C14), not a write-path defect. Designer deactivation is enforced on every record create path C13 reuses.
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
   - Typed values, required fields, rules, dependent options, designer-deactivated options (§4G organization policies are not implemented yet; §9.2), repeating-group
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
   - Nothing is discarded silently (OD-C13-8). Every source column or key is either mapped or explicitly marked **Do not import**
     by the user; a source key holding data that is neither is refused at dry run (`MAPPING_INCOMPLETE`). Archive values for a field
     that is not in the target version are a row error `FIELD_NOT_IN_TARGET_VERSION` unless the user explicitly excludes fields not in
     the current version. Every exclusion is listed in the report by index (never echoed) and is part of the dry-run digest.
   - The owner choice: myself, or one of my teams.
   - An optional "source record key" column for duplicate detection.
   - Parsing presets: date and number formats and an IANA zone. Ambiguous values are rejected.
4. **Dry run:** a validation summary and per-row issues.
5. **Review and approve** with step-up (OD-C13-7).
6. **Run.** The page and the PG-026 card state plainly that processing runs while one of the importer's tabs is open, **pauses when
   every tab is closed**, and resumes from the last committed item (OD-C13-1).
7. **Progress:** per-batch counts, Pause, Cancel and Resume-here.

Import cards on PG-026 show the state, the counts from Authority evidence and the report downloads. Each card refreshes on its own.

### 3.3 Source upload, scanning and staging

- **Who may start.** `POST /imports` requires `import_records` on the chosen target form (finding m1). The same check runs again at
  upload completion and at the dry run.
- **Upload.** The source is uploaded through an `Imports`-owned PB-07 session: 4 MiB acknowledged chunks, resumable, bound to the user,
  the session digest and the organization.
- **Staging.** Chunks are written to the existing staging area under `imports/`. Each part is encrypted under `import-staging`, with
  AAD binding the organization, the purpose token, the import job id, the part sequence, the attempt id and an **object kind**
  (`SourcePart`, `DryRunReport`, `ExecutionReport`, `JobSeed`; the two report kinds are bound separately, §3.14), so a sealed
  seed, a source part and a report of either kind can never be substituted for one another (review 2, m5).
- **Parts digest.** At completion the business computes a **parts digest**: the sequence, attempt and ciphertext SHA-256 of every part,
  and the final count. It follows the C12 `artifactPartsDigest` pattern and is bound in the Authority at the dry run (§3.4). A missing,
  extra, truncated or other-attempt part is then detected (finding M1).
- **Scanning.**
  - CSV and JSON sources are scanned whole; they are capped at 100 MiB, below the scanner's 600M limit.
  - An archive is not scanned whole (finding M7). Each document entry goes through the document pipeline's own scan, and each JSON or
    manifest entry is scanned on its own before parsing.
  - A scanner that is unavailable pauses the job as `ScanPending`, fail-closed and retryable. It is never a partial success.
- **Keyed digests.** BusinessDb stores only keyed digests of plaintext, never an unkeyed SHA-256 of Confidential plaintext (finding
  m5). Per-job digests use keys derived from the job seed (§3.6), each under its own label. The **source re-upload digest**, which must
  match across jobs, uses the organization's `import-duplicate-mac` key (§3.9), not the job seed (review 2, M5).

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
    target form and form version, the derived record id, the **item candidate digest** (below) and its ordered document entries
    (target file field id, manifest SHA-256, size, version number). The set holds at most 2,000 items.

  **Item candidate digest** (review 2, B1). `HMAC-SHA-256(K_item, canonical mapped candidate)`, where `K_item` is derived from the
  sealed job seed with the label `DynamicForms/ImportItemDigest/v1` (HKDF-SHA-256; each seed use has its own label, m5). The canonical
  mapped candidate is the RFC 8785 serialization of what will be written, after mapping and parsing presets: organization id, import
  job id, item path, parent item path, target form id and form version id, owner subject, every target `FieldDefinitionId` with its
  typed canonical value (the `RowHmac/v1` typed encodings: UTF-8 NFC strings, invariant decimals, ISO dates, UTC instants, option ids),
  the repeating-group entries in order, and the document entries. A change to the mapping, a preset, an exclusion, the owner, the
  parent or the form therefore changes the digest of every affected item.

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

**Authority-side enforcement during execution** (finding M4; review 2, B1).
- `RegisterImportedRecords` (§3.6) checks, for the batch: the authorization is live (unrevoked, unexpired), belongs to the actor and
  its bound session, `import_records` and `create_record` still hold on every form of the batch, and each form's latest published
  version and `LayoutDigest` are unchanged. For each item: it is in the approved set and registered at most once; the presented item
  candidate digest equals the approved one; the record id is the approved derived id; the form and form version are the approved
  ones; the owner is the bound owner subject (or, for a child, the parent's inherited ownership); the parent is the approved parent
  item's record, already registered under the same authorization.
- An item already registered **under the same authorization** returns idempotent success (finding M6). Anything else is refused.
- A record registered under an import authorization records that authorization. Until its first content head exists, the Authority
  refuses that record's content `Prepare` and `Commit` unless the authorization is live **and the actor is the importer** (review 2,
  m1), and it records on that first head the authorization it was committed under. So a revoked import cannot commit content that was
  registered before the revocation.
- Document versions are committed after the first head under the importer's ordinary Edit permission, which the Authority checks as
  for any upload; the import-specific check there is the business-side `CheckImport` before each document Begin and Commit. This is
  not an escalation (the importer holds Edit on its own records), but it is not Authority-enforced import binding (AC-C13-14).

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
- option validity as the shared validator enforces it today: designer-deactivated options are row errors; §4G organization
  availability policies do not exist yet (OPT-4G1, §9.2; C14 acceptance must include the import path);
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

**Use at execution (finding M1; review 2, B1).** At each step the business:
1. recomputes the dry-run digest from the stored mapping, presets, exclusions, owner choice and form versions and compares it with the
   digest `CheckImport` returns; a mismatch is a security failure (`Failed`, incident), never a row error;
2. reads only the parts it needs, and verifies them against the parts digest;
3. rebuilds each item's mapped candidate and recomputes its **item candidate digest**; the Authority refuses registration of an item
   whose digest differs (§3.4), and the business refuses to stage content whose candidate digest differs from the approved one
   returned by `CheckImport`, before any `Prepare`;
4. registers only approved items, which the Authority enforces with the checks of §3.4.

A BusinessDb rewrite of the mapping (for example a flipped date preset, or a "Do not import" column mapped onto a field) therefore
changes the recomputed digests and stops the job before any record is registered or any content is staged.

Execution-time validation, of the same rules, runs on each item **before it is placed in a registration batch** (review 2, M2), as
interactive creation validates before `RegisterRecord`. A failure there, such as an option deactivated after the dry run, is a
**per-item data error**: the item is not registered and not created, the job can end at best as `PartiallyCompleted`, and the bound
digests are not affected. A change that lands between that validation and the content commit (a race, as in interactive creation)
leaves a registered record without content, reported as `RegisteredNotCommitted` (below).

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
- A batch is atomic. Its idempotency key is the hash of the authorization id, the sorted item tuples **and an attempt number**
  (review 2, M1): the Authority stores refused commands under their key and replays the refusal, so a `STALE_AUTHORIZATION_REVISION`
  or `AUTHORITY_NOT_READY` refusal is retried with the next attempt number, as the share handlers do. Idempotency across attempts and
  crashes comes from the Authority rule that an item already registered under the same authorization succeeds again.

Content commits still advance the content-integrity revision, so execution throughput is bounded, and the PB-09 pacing default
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
stays an empty registration. The report lists it as `RegisteredNotCommitted`. Users cannot remove it before Phase C16: lifecycle
actions need content `Prepare`/`Commit`, which the guard refuses, and a child's cardinality slot stays consumed (review 2, m6).
Authority-side abandonment of such registrations is Phase C16 (§13). Stage B shows this visibility explicitly.

**Evidence-derived results (finding M9).** Before any terminal state, and for every report, the business calls `GetImportEvidence`. It
derives the committed, registered-only and not-started lists from the Authority. An item counts as committed only when the Authority
recorded that its first content head was committed **under this import authorization** by the importer (the guard records it; review
2, m1); a head committed otherwise is reported `ChangedOutsideImport`. Data-error (`Failed` row) outcomes are business-derived from
validation and are labelled as such; BusinessDb row outcomes are otherwise display hints only (review 2, m3).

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
   - **Deterministic identity** (review 2, M3): the Begin and Commit idempotency keys are
     `HMAC-SHA-256(K_doc, importJobId ‖ itemPath ‖ attachment ordinal ‖ version number)`, with `K_doc` derived from the seed under
     `DynamicForms/ImportDocument/v1`, so a replayed Begin returns the same upload session and a replayed Commit is idempotent.
   - **Bound entries:** each document entry (target file field, manifest SHA-256, size, version number, order) is part of the item
     candidate digest and of the approved item (§3.4).
   - **Evidence and resume:** `GetImportEvidence` reports, for each approved item, the attachment versions in its accepted content head.
     Resume continues a document at the committed version count plus one; it never re-adds a version that the head already holds.
   - **Version chain:** versions are imported strictly in order. If a version is rejected (malware, type), the later versions of that
     document are not imported (`DocumentChainStopped`), because a replacement needs its accepted predecessor and order fidelity would
     be lost; a rejected first version skips the whole document.
4. **Rejected documents.** A `Rejected` document, whether malware or a type mismatch, is never visible. It is reported as
   `DocumentRejected` and recorded as `IMPORT_DOCUMENT_REJECTED`. The record stays committed without that version, and the job can end
   at best as `PartiallyCompleted`. The importer also receives the existing `UploadRejected` notification.

A scanner outage pauses the job and is never a partial success. The archive's encryption metadata is ignored. Plaintext exists only in
memory and in the existing quarantine path.

**Missing staged import parts** (review 2, m2): a source part that storage confirms missing (DOC-MO1's `StoredObjectMissingException`
semantics, applied to the `imports/` prefix) is an integrity failure (`Quarantined`, incident); a transient storage outage pauses the
job retryably. A part that is present but fails its digest is tamper evidence (`Failed`, incident).

### 3.9 Duplicate detection (where explicitly configured)

Duplicate detection is optional for each job. It needs an explicit source record key: a CSV column, a JSON record key, or the archive's
record id.

**Ledger.** The organization keeps a duplicate ledger `(target form, MAC key version, keyed MAC of the source key)` for committed import
items, and a keyed digest of each committed source (re-upload detection, §3.3). The MAC key versions are stored sealed in a new table
`import_duplicate_mac_keys` (random 256-bit key per version, wrapped under `import-duplicate-mac`; §5).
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

**Fidelity of an archive re-import** (review 2, M4).
- Records are created as `Draft` through the existing create path; the source status and `SubmittedOn` are not reproduced. This is
  interpretation I-10 (§7): PB13-14's round trip is met for values, groups, child lists and document versions only; status and
  historical-version fidelity are part of the C17 migration scope.
- The manifest names a child's parent but not the relationship list. A child is placed only when exactly one active relationship
  definition links the parent form to the child form; otherwise the row error `AMBIGUOUS_RELATIONSHIP` refuses it (never a guess).
- **Requester binding** (interpretation I-11, review 2, m4): an archive is importable only by the user who requested its export (the
  signed statement's requester). Another member of the organization who holds the file cannot launder it into records that they own.
  The owner may relax this.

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
- `IMPORT_OUTCOMES_RECONCILED` (sweeper: outcomes of a job that ended without readable evidence, derived later; §3.14)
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

- **Backend `Imports` (new).** It owns `import_jobs`, `import_job_parts`, `import_job_rows`, `import_duplicate_keys` and
  `import_duplicate_mac_keys`. It calls
  `FormRecords` (create and create child, with an expected version), `Documents` (held-bytes Begin/Accept/Complete and commit) and
  `Notifications` through their public ports.
- **Authority `Imports`.** It owns `import_authorizations`, `import_authorization_items`, `record_importer` and
  `RegisterImportedRecords`, and enforces content `Prepare`/`Commit` for import-registered records.
- **Frontend.** `features/imports` (PG-076 and the runner) and `features/jobs` (import cards).

### 3.14 Implementation clarifications (C-218, 2026-11-29, Dev/Test, unreviewed)

These record how the Development/Test implementation on `c13/import-center` resolved points that the design above left open, after a
focused AI review of the backend (one Claude Code subagent; not an independent human review). They change no owner decision and are
not accepted.

- **Staging object kinds (review m8).** The staging AAD binds `DryRunReport` and `ExecutionReport` as separate object kinds, next to
  `SourcePart` and `JobSeed` (§3.3), so a dry-run report cannot be served as the execution report or the reverse.
- **Pacing (review M8).** The PB-09 default of §3.6 is implemented as 5 records per second sustained per organization, with a burst of
  one registration batch (25 items). The reservation is taken under a per-organization advisory lock and kept in
  `import_jobs.pacing_reserved_until`, so over any t seconds an organization commits at most 5·t + 25 imported records.
- **Duplicates after approval (review M1).** An execution step does not recompute collision groups from the live ledger. A source record
  key that another import committed after this approval is a per-item outcome, `IMPORT_DUPLICATE_DETECTED`, checked before registration
  and again under the organization's import lock at commit; it is not a job failure.
- **Catalog changes after approval (review M1).** Each step first authenticates the import's own inputs (mapping, presets, exclusions,
  owner, approved duplicate resolution, digests) against the Authority's dry-run digest; a rewrite fails the job with an integrity
  incident. A business catalog change after approval (a deactivated relationship, changed fields or options) that no longer reproduces
  the approved item set makes the job `Stale`, without an integrity incident.
- **Document resume (review M3).** Document versions resume from the Authority evidence head (committed version + 1). Upload sessions
  only name the attachment that a deterministic key produced; any disagreement with the evidence fails closed with
  `IMPORT_DOCUMENT_EVIDENCE_MISMATCH`.
- **One more internal Authority route.** Besides the six operations of the original §5 inventory, the Authority exposes the read-only
  `CheckImportPermission` (`POST /import-authorizations/permission`): `import_records` and `create_record` on the named forms, for the
  business checks at job creation, source completion and dry run, before an approval exists. It records nothing and never advances the
  authorization revision. **Owner decision (2026-11-29): approved, subject to verification**, now listed in §5. Verified by code reading
  and the Authority unit tests `ImportPermissionCheckTests`: the caller is the delegated, independently verified principal, bound to the
  named organization by an enabled identity binding (`ACTOR_NOT_BOUND` otherwise); the decision uses only Authority facts (the
  organization's desired-state graph and resource registry, behind the organization gate); the authorization revision, the journal, the
  commands, the edges, the resources and the import authorizations and items are unchanged on success and on refusal; an absent, foreign,
  inactive or unpermitted form gets one indistinguishable `403 IMPORT_PERMISSION_REQUIRED`, in any position of the request; and a passed
  check confers nothing, because `ApproveImport`, `CheckImport` and `RegisterImportedRecords` each evaluate `import_records` and
  `create_record` again (a permission lost after a passed check refuses each of them and registers nothing).
- **Reopening a job (C-218).** `GET /imports/{id}` (and the other single-job responses) return the job's saved mapping to the importer
  only, as structure: CSV column targets by index, archive exclusions as field ids, presets, owner and duplicate detection. No value or
  header is stored or returned; JSON keys marked Do not import are stored only as keyed MACs and are returned as a count. Import
  notifications carry the import job id, so PG-009 links to `/app/imports/new?job=<id>`.

Second focused AI review (one Claude Code subagent, 2026-11-29; not an independent human review; Dev/Test, unreviewed):

- **Integrity refusals of the existing paths (B1, B3, B4, B5).** A 423 from the document path (Begin, a chunk, Complete or Commit; the
  verified record reader recorded its incident) stops the job `Failed`, as a 423 of the create path already did; it is never a stopped
  document chain. A creation `IDEMPOTENCY_CONFLICT` on the deterministic, digest-bound request (`IMPORT_CREATION_FINGERPRINT_MISMATCH`), a
  create-child `NOT_FOUND` for a parent that the Authority's evidence shows this import committed (`IMPORT_PARENT_MISSING`), the same
  bound form version id with another layout digest (`IMPORT_LAYOUT_TAMPERED`; published versions are immutable, a new version id stays
  `Stale`) and an upload session reporting another chunk size than the pipeline's 4 MiB (`IMPORT_DOCUMENT_EVIDENCE_MISMATCH`) are integrity
  failures with an incident.
- **Duplicate ledger evidence (B2; owner decision 2026-11-29: the earlier residual is not accepted and is corrected).** The record's
  commit at the Authority precedes its ledger entry, so a crash or a failure in between leaves a committed record without an entry. The
  duplicate semantics of §3.9 are unchanged (an entry per committed import item and per committed source, every retained MAC key version
  checked, an explicit choice per collision, no silent merge, no value matching); what changes is where the entry's evidence lives:
  - **At approval** (option (b) of the decision), under the organization's current `import-duplicate-mac` key (version 1 is created then if
    the organization has none, instead of at the first commit), the business computes the keyed source-key MAC of every approved item that
    carries a source record key and stores it, with its key version, on the item's `import_job_rows` row (`source_key_mac_hex`,
    `duplicate_mac_key_version`; never the key or the source key); when the dry run computed no keyed source digest, it is computed now and
    stored on the job. The guard keeps both once set (new migration `BusinessC13ImportLedgerEvidence`). An unavailable MAC key or storage
    answers the approval 503 before the Authority is asked; nothing is approved.
  - **Every ledger write** takes the entries from these stored MACs, under the organization's import lock, idempotently. The write right
    after a commit takes the record from that commit's own success (the derived record id the create path just committed); every other
    write (at the start of each step, in the transaction that ends the job whatever ends it: completion, cancellation, a stop, the sweeper's
    expiry; and the sweeper's later passes) takes it from the Authority's evidence (`GetImportEvidence`, `FirstContentCommittedUnderImport`;
    the ledger's record id is the evidence's deterministic derived id). It needs neither the source, the job seed nor the MAC key, creates no record and calls nothing; so cancellation,
    expiry and the source's erasure can neither erase nor prevent it, and an unavailable MAC key during cleanup loses nothing. The MAC key
    is still needed before a commit (the duplicate check of §3.14 "Duplicates after approval"), where its absence pauses the step before
    anything is created; that check also verifies that the stored MAC is the item's own.
  - **When the job ends without readable Authority evidence** (a stop whose evidence read failed), `import_jobs.ledger_reconciled_on` stays
    unset and the sweeper reconciles the job later from the workload's `GetImportEvidence` (the evidence path it already uses; no user
    impersonation), retrying while the Authority is unavailable. This pass is independent of erasure: erasure keeps its approved windows
    (§3.12: 7 days after the end, or at once for an abandoned approval) and neither waits for nor prevents the reconciliation.
  - A stored MAC that is missing for an approved keyed item, or that is not the item's own, can only come from a rewrite outside the runtime
    role. For an item **not yet committed** the step stops the job (`IMPORT_DIGEST_MISMATCH`, integrity incident) before that item is
    created: the pre-commit check recomputes the MAC from the source. A stored MAC rewritten to another value **after** its item committed
    cannot be detected without the source, which the cleanup paths do not read; a removed or added MAC is detected through the count of
    approved keyed items frozen with the approval (`approved_keyed_item_count`, AI review minor 1 below).
  - Tests: `C13ImportLedgerEvidenceTests` (crash after create then cancel; then sweeper expiry; MAC key unavailable during both; a job ended
    without evidence reconciled by the sweeper before and after erasure; a removed or rewritten stored MAC; no MAC without duplicate
    detection) and `C13ImportSecondReviewTests` (B2). The second B2 test changed with this design: an unavailable MAC key now pauses the step
    at the pre-commit check with nothing created (it could previously fail the ledger write after a create).

AI review of the duplicate-ledger correction (one Claude Code subagent, 2026-11-29; not an independent human review; Dev/Test, unreviewed;
contract tests `C13ImportLedgerReviewTests`):

- **The organization lock during a keyed commit (M1).** A keyed commit holds the organization's import lock (a transaction advisory lock on
  its own connection) around the duplicate check, the create and its ledger entry. A refusal of the create path (a republished form, an
  integrity refusal, an Authority refusal such as a revocation from another tab, an outage at the failure cap) is now captured and handled
  only after that lock is released, because ending the job takes the same lock on another connection; the job ends with its own state and
  error, never `IMPORT_BUSY`. The contract tests' store now models the lock as PostgreSQL does (reentrant within one transaction, released
  at commit or rollback, a second transaction waits and then times out), so a nested acquisition fails the tests.
- **Another open import's commit of the key (M2).** A record key that another import of the organization approved for the same form, and
  may have committed at the Authority before writing its ledger entry (a crash), is a per-item outcome
  `IMPORT_DUPLICATE_IN_ACTIVE_IMPORT` (no value reported): at the pre-registration check and under the organization's import lock at commit,
  the stored MACs of the other import's rows are consulted when that import is open, or ended without a reconciled ledger, and the row is
  not one that can never be a commit (`Invalid`, `Excluded`, `DataError`). Of two open imports of one key, the one that reaches it first
  under the lock yields it and reports it, so the key is imported at most once (possibly by neither, if the other ends without importing
  it; the report says which rows to import again). In addition, the sweeper stages the ledger entries of an open job whose step lease
  expired without being released (a crashed step) from the same stored MACs and workload evidence, without changing the job, and releases
  that expired lease, which bounds how long a committed record lacks its entry.
- **The sweeper's reconciliation (M3).** A failed reconciliation is counted on the terminal job (`ledger_reconciliation_attempt_count`,
  `ledger_reconciliation_attempted_on`, forward-only in the guard; a partial index serves the queue) and the least recently attempted jobs
  are taken first, so a job that keeps failing never blocks the others. An integrity failure there (evidence re-pointed, stored evidence not
  whole) records the existing `ConfirmedIntegrityMismatch` incident (source `ImportSweeper`; the recorder folds repeats into one active
  incident). Each job's expiry, ledger staging, reconciliation and erasure is isolated: an outage, a busy organization lock or an integrity
  failure of one job never ends the sweep for the others.
- **Minors.** (1) `import_jobs.approved_keyed_item_count` is set with the approval and frozen by the approval binding; every pass over all
  of a job's rows (each step, the job's end, the sweeper) requires exactly that many stored MACs, else it is an integrity failure and the
  ledger is not marked reconciled (the job still ends). (2) After approval an empty MAC key list fails closed (`IMPORT_DIGEST_MISMATCH`).
  (3) An item without a source record key writes the source-digest entry at its commit. (4) A commit no longer re-reads the job's rows.
  (5) Data minimization: once a terminal job's ledger is reconciled and its artifacts are erased, the stored MACs of its rows whose final
  outcome is not a commit are cleared (the row guard allows exactly this, and nothing else; a committed row keeps its MAC). This does not
  weaken tamper detection: after reconciliation the stored MACs are no longer used, and committed records are in the ledger. The ledger
  itself and job metadata stay retained under C16. (6) Jobs approved before migration `BusinessC13ImportLedgerEvidence` (no stored MACs,
  no frozen count) fail at their next step with `IMPORT_DIGEST_MISMATCH` and a `ConfirmedIntegrityMismatch` incident that is a false
  positive; accepted on this undeployed branch (no such job exists outside Development/Test). (7) `GET /api/v1/teams/mine` reads only the
  caller's memberships (filtered in SQL); its OpenAPI responses match the other teams routes (none document 401/403), so the artifact is
  unchanged. (8) The ledger-write wording above was corrected.
- **An unauthenticated import-duplicate-mac key.** A wrapped duplicate-ledger MAC key version that fails to unwrap or authenticate (a
  rewritten or substituted `import_duplicate_mac_keys` row) is an integrity failure `IMPORT_DUPLICATE_MAC_KEY_TAMPERED` with an incident:
  at the dry run and in a step the job fails (never a retryable pause or a 500); at approval the job fails before the Authority is asked, so
  nothing is bound. An unavailable key service remains the retryable `ENCRYPTION_UNAVAILABLE`.
- **Pacing hint (B6).** An advance of a `Processing` job whose next work is registering records, while the organization's pacing budget
  has room for none, does nothing (no lease, CheckImport, evidence read or re-plan) and answers the job with the new optional response
  field `retryAfterMilliseconds` (OpenAPI and generated client regenerated); the runner waits that long (at most 10 s). The decision uses
  the job's rows as scheduling hints only.
- **Import form filtering (f5; owner decision 2026-11-29: approved).** The PG-076 form list offers the forms the person can create
  records in (`canCreateRecord`); no API exposes the import permission per form. This deviates from §3.2 step 2 ("only forms on which the
  user has `import_records` and `create_record` are listed") and is approved on the condition that the explicit import permission stays
  enforced wherever it is required and that the selector does not imply that record creation alone authorizes importing. The PG-076 copy
  therefore says that the list shows the forms the person can create records in and that importing additionally requires the import
  permission, granted by a security administrator; the empty state says the same; the `IMPORT_PERMISSION_REQUIRED` sentence is unchanged.
  The server refuses a person who holds record creation but not `import_records` at job creation, source completion, dry run, approval
  and the execution step, independently of the UI (contract test
  `C13ImportJobTests.Ac13CreatingRecordsWithoutTheImportPermissionIsRefusedAtEveryImportStep`; the Authority's own checks in
  `ImportPermissionCheckTests`, `ImportAuthorizationServiceTests` and `RegisterImportedRecordsTests`).
- **Owner picker (f5; owner decision 2026-11-29: narrow correction authorized).** The picker offers "Me" and only the teams of which the
  importer is an active member, the targets eligible under §3.7. Record creation has no owning-team choice in the UI (it sends no owner
  team) and no endpoint listed a person's own teams, so the `Teams` feature adds the minimal read `GET /api/v1/teams/mine` (`ListMyTeams`,
  `MyTeamsHandler`): the active teams of the active organization in which the caller's membership projection is active, ids and names only,
  nothing about other teams or members, `no-store`; OpenAPI and the generated client are regenerated. It confers nothing and is not an
  authorization control: the Authority remains the final ownership validator and refuses a team the importer is not an active member of at
  approval, at every check and in `RegisterImportedRecords` (the existing refusal tests are unchanged). Contract tests
  `C13ImportOwnerTeamsTests`; PG-076 tests for the picker and its empty state.
- **A file chosen again for a job still receiving its source (f6).** The server records neither a file name nor a digest of a source that
  is still being sent, and `sourceBytes` is set only at `source/complete`. The tab refuses a file that has fewer 4 MiB chunks than the
  server already acknowledged; a different file of a compatible size is caught only by `source/complete` (the total size) and the dry
  run. After `source/complete` a re-chosen file must have exactly `sourceBytes`.
- **Dry run lane (f7).** The dry-run request is answered (202) only when the whole source is scanned and validated, so the client waits
  for it (timeout 300 s); it runs on the file-transfer lane, as the export and import steps do, and does not hold one of the two
  interactive-write slots.

Late outcome reconciliation (C13 accuracy gap, 2026-11-29; Dev/Test, unreviewed; contract tests `C13ImportLateReconcileTests`):

- **The gap.** A job that ended without readable Authority evidence (a stop whose evidence read failed, typically after the failure cap during
  an Authority outage) took its row outcomes, counts and execution report from empty evidence, so a record committed just before the stop was
  reported `NotStarted` and never corrected: the sweeper's later pass reconciled the duplicate ledger only. This contradicted §3.6
  "Evidence-derived results" and the owner requirements of accurate partial completion and authoritative per-row reports.
- **Provisional outcomes.** `import_jobs.outcome_evidence_read_on` (new, in the unmerged migration `BusinessC13ImportLedgerEvidence`) is set
  once, on an approved terminal job, when its outcomes were derived from the Authority's complete evidence: in the transaction that ends the
  job when that evidence was read, otherwise later by the sweeper (check `ck_import_jobs_outcome_evidence`: only on an approved terminal job).
  Until then the job response carries the additive field `outcomesProvisional` (true only for an approved, ended job without that marker;
  OpenAPI and the generated client regenerated), PG-076 and the PG-026 card show the counts with the sentence that they and the report are
  provisional and are corrected automatically (PG-076 then omits "Counts come from the authorization service's evidence"), and the
  execution report labels the evidence-type outcomes `ProvisionalNoAuthorityEvidence` instead of `AuthorityEvidence` in `outcome_source`.
- **The sweeper's correction.** Its reconciliation queue (`ix_import_jobs_evidence_reconciliation`, which replaces
  `ix_import_jobs_ledger_reconciliation`) now holds every approved terminal job whose outcomes are provisional, with or without duplicate
  detection, besides the unreconciled ledgers. From the workload's `GetImportEvidence` it applies only evidence-driven row changes:
  `NotStarted` to `RegisteredNotCommitted`, `ChangedOutsideImport` or `Committed`, and `RegisteredNotCommitted` to `ChangedOutsideImport` or
  `Committed` (`ChangedOutsideImport` is included because it, too, is the evidence of an existing record); never away from `Committed`, never
  toward `NotStarted`, and a business-derived `DataError` stays one. It recomputes the committed, registered-only, not-started and committed
  document version counts, adds the report codes (`DOCUMENT_VERSIONS_NOT_IMPORTED`, `CONTENT_HEAD_QUARANTINED`), sets the marker with a
  revision bump and records `IMPORT_OUTCOMES_RECONCILED` (service actor; job id, corrected row count, the three counts and whether the report
  was regenerated; no values), in one transaction that also writes the ledger when that is due. The terminal state is not changed (a job can
  only end without evidence through a stop, which never claimed success; `Failed`, `Cancelled` or `Stale` stay). Idempotent: a second pass
  finds the marker and does nothing; it creates no record, needs no source, seed or MAC key, and uses only the workload evidence path.
- **The report.** While the job's artifacts exist, the corrected execution report is written (encrypted under `import-staging`, next
  sequence) **before** the correction commits; if it cannot be written the job stays provisional, the failed attempt is counted and the
  sweeper retries, so the latest report served is never older than the outcomes. Once the artifacts are erased (the 7-day window is
  unchanged and does not wait for the correction), the corrected rows and counts stay readable through the job API, no report is written,
  and the report endpoint serves none (`IMPORT_REPORT_NOT_READY`; every part is purged). A report that a pass wrote but did not need (a
  concurrent pass corrected first), or that is left on a job erased meanwhile, is crypto-erased by that pass; the erasure marks a job erased
  only when no unpurged part remains (otherwise the next sweep erases it first). The correction's and the erasure's job updates are exclusive
  through the job revision (concurrency token).
- **Guard.** The `import_jobs` guard keeps a terminal job frozen except for the earlier erasure and reconciliation markers and, in the one
  update that sets `outcome_evidence_read_on` (set once, `IMPORT_JOB_TIMESTAMP_IMMUTABLE` afterwards), a correction of
  `committed_item_count`, `registered_only_item_count`, `not_started_item_count` and `committed_document_version_count` in the evidence
  direction only (committed and document versions never fall, not started never rises, their total never rises); any other count change of
  a terminal job remains `IMPORT_JOB_TERMINAL`. A `Committed` row stays final (`IMPORT_JOB_ROW_COMMITTED_FINAL`), and clearing a stored MAC now
  also requires the outcome marker. Residual (unchanged in kind): the runtime role can still write a plausible-looking correction or a
  non-`Committed` row outcome of a terminal job, because business rows are display hints (§3.6); the Authority's evidence stays the authority,
  and a SQL-capable attacker cannot make the guard accept a correction away from a committed record or a second correction.
- **Before this migration.** Jobs that ended before the column existed have no marker and are reconciled once by the sweeper (this branch
  is undeployed; no such job exists outside Development/Test).

Third AI review of the Import Center (one Claude Code subagent, 2026-11-29; not an independent human review; Dev/Test, unreviewed; contract
tests `C13ImportThirdReviewTests`):

- **Erasure versus a late correction (M-A).** The erasure's final update loaded the job only after checking that no part was left, so a
  late correction (on another sweeper instance) could write its corrected report and commit its job update in between; the job was then
  marked erased while that report kept its wrapped data key, and the report endpoint still served it. The erasure now loads the job first
  and checks the parts afterwards: either the report is already visible (the job is not marked erased; the next sweep erases the report
  first), or the correction's job update commits after the load and the erasure's update fails on the job revision (a concurrency token),
  or the erasure commits first and the correction's update fails (the job stays provisional and erased, and its next pass crypto-erases the
  report it left). Defence in depth: once `artifacts_erased_on` is set, the job lists no report and the report endpoint answers
  `IMPORT_REPORT_NOT_READY`, whatever parts remain.
- **Store failures in the sweeper (M-B).** A concurrency conflict on the job revision, a guard or constraint refusal or a lost connection
  escaped the per-job handling (the filter listed outage and business types only), ended the sweep and, in the reconciliation queue, was
  never counted, so the failing job stayed at the head. Every sweeper loop (expiry, open-job ledger staging, reconciliation, erasure) now
  confines every exception of one job other than a requested cancellation, counts it (`ExpiryFailures`, `OpenJobLedgerFailures`,
  `EvidenceReconciliationFailures` — also counted on the job — and `ErasureFailures`) and continues; store failures are recognised by type
  name (`DbUpdateException`, which `DbUpdateConcurrencyException` derives from, and `NpgsqlException`, which `PostgresException` derives
  from), as `FieldProtectionMigrationService` does, so no exception translation is added to the store and no other catch site changes;
  failures of any other kind are counted as `UnexpectedJobFailures`, which the Worker logs as a warning. The Worker's log line now also
  carries the outcome reconciliations, the open-job ledger stagings and the reconciliation failures and stops.
- **Two imports of one key (M-C).** The pre-registration check ran without the organization's import lock and the yielding row's data
  error was written after the lock was released, so two open imports of one key could both see the other's row as a possible commit and
  both give the key up, with reports that blamed each other. The yield is now deterministic: an import yields to another import's row that
  the business shows registered or committed, and to any row of an import that ended without a reconciled ledger, always; to a row not yet
  registered (`Valid`, `NotStarted`) of an open import only when that import comes first in a total order (approval time, then job id).
  The check runs under the organization's import lock at the pre-registration check and at commit, and the yielding row's data error is
  written and committed in that same transaction, before the lock is released. A later import yields at every check while the earlier one's
  row is open and not yet registered, so it never commits a key the earlier import may commit, and the earlier import does not yield to it;
  in the one ordering where the earlier import's rows became visible after the later import had checked (two approvals at the same time:
  the later import's business approval committed while the earlier one was still being approved at the Authority), the earlier approval,
  which now stores its MACs under the organization's import lock, yields each keyed row that such a later import holds not yet registered
  (a per-item `IMPORT_DUPLICATE_IN_ACTIVE_IMPORT`, written at approval; `yieldedItemCount` in the approval audit). Two imports of one key
  therefore never both import it, whatever order their steps run in. Stated exactly (fourth AI review F1): when neither row is refused by
  its create path or given up for another reason, exactly one of the two imports the key; a row whose create path refused is always
  yielded to (it may hold a commit), so with such a refusal the key may be imported by neither import, and the other row's report names the
  code (whose sentence is in the fourth review's F5 below).
- **Minors.** (1) The reconciliation queue query adds `terminal_on IS NOT NULL` (and the new stop marker), so its predicate implies the
  partial index's filter exactly. (2) The lookup of other imports' stored MACs casts the MAC array to the column's type
  (`character(64)[]`), so the comparison is `bpchar = bpchar` and `ix_import_job_rows_ledger_mac` is usable whatever type the driver infers;
  semantics unchanged. (3) The late correction now agrees with the job's end: a `DataError` row that the evidence shows committed under the
  import becomes `Committed` (only that transition; a data error still never becomes registered-only or changed outside the import). The
  guard's count rule in the update that sets `outcome_evidence_read_on` is relaxed exactly for it: committed and document versions never
  fall, not started never rises, registered-only plus not started never rises (it replaced "their total never rises", since the count moves
  from the uncounted data errors to committed), and the three never exceed the job's approved (valid) item count (fourth AI review F4; it
  first said the item count, which includes Invalid and Excluded rows). (4) A job whose reconciliation stopped on
  an integrity failure (the evidence names another authorization, `IMPORT_AUTHORIZATION_REPOINTED`; or its stored duplicate-ledger evidence
  is not whole) is not an outage: `import_jobs.evidence_reconciliation_stopped_on` is set once, in the stop that could not verify the
  evidence (with an incident from the execution or the sweeper's expiry) or by the sweeper's first failed reconciliation (with one
  incident and one counted attempt), and the job leaves the reconciliation queue (the index filter and the query exclude it), so it is no
  longer retried with an incident every sweep. Its ledger stays unreconciled, so its rows keep blocking their keys (fail closed; see the
  residuals). The job response carries the additive `outcomesCorrectionStopped` (OpenAPI and generated client regenerated), and PG-076 and
  the PG-026 card replace the outage sentence ("corrected automatically") with one that says the counts are provisional and will not be
  corrected automatically because the records failed a security verification and an incident was recorded. (5) The corrected report is
  written before the job update that makes the outcomes evidence-derived, so for a moment the newest report already shows the corrected
  outcomes while the job still says they are provisional; this is harmless (the report is never older than the outcomes, which was the
  goal) and is not changed. (6) Evidence is complete only when it was read from the Authority and holds exactly the approved item count every
  page reported, as distinct item paths; any other answer leaves the outcomes provisional (and is retried). (8) The attempt columns are
  renamed `evidence_reconciliation_attempt_count` / `evidence_reconciliation_attempted_on` (they count both reconciliations), with the check
  `ck_import_jobs_evidence_attempts` and the guard code `IMPORT_JOB_EVIDENCE_ATTEMPTS_FORWARD_ONLY`.
- **Migration edited in place (minor 9).** `BusinessC13ImportLedgerEvidence` is unmerged and was edited in place again (renamed columns,
  the stop marker, the relaxed count rule, the index filter). A development or sectest database migrated with an earlier version of it must
  be recreated (`down -v`); the upgrade path from `main` is unaffected.
- **Residuals (minor 10).** (a) A job whose ledger never reconciles (an Authority that stays unavailable, or a reconciliation stopped on an
  integrity failure) keeps blocking the source keys of its rows for every later import of the organization (`IMPORT_DUPLICATE_IN_ACTIVE_IMPORT`,
  or `IMPORT_DUPLICATE_HELD_BY_STOPPED_IMPORT` for a stopped reconciliation, fourth AI review F5): fail closed, with an incident where
  integrity is the cause; an operator resolves it (Phase C16). (b) A SQL-capable attacker on BusinessDb can copy stored MACs into the rows
  of a fake open job and so block those keys for other imports: availability only, never a duplicate record, since a planted row can only
  make an import yield. (c) Withdrawn by the fourth AI review (F1): a `DataError` row whose record the Authority committed (a refusal of the
  create path after the commit) was not consulted by other imports' checks until its ledger entry was written, so another import could
  commit a second record of the key in between; it is now consulted (below).
- **Test enablement (Stage B).** The import endpoints take the caller's context through the IX-4 rule of `SearchTestingSession`, as the
  export endpoints do: in the `Testing` environment only, a caller without a browser session may name an Authority session of the same
  identity with `X-Testing-Session-Digest`; the header is ignored everywhere else (architecture test
  `C13ImportSchemaTests.TheImportEndpointsHonourTheTestingSessionHeaderOnlyInTheTestingEnvironmentAsTheExportEndpointsDo`). Nothing else
  about authentication changes.

Fourth AI review of the Import Center (one Claude Code subagent, 2026-11-29; not an independent human review; Dev/Test, unreviewed; contract
tests `C13ImportFourthReviewTests`; Stage B not run):

- **A refused create path that committed (F1, material).** The create path can refuse an item with a 4xx after the Authority committed
  its content (for example its read-back answers 403 or 404 with a head already accepted). The row became a `DataError` after the guard
  lock was released, no ledger entry was written (that happens on success only), and other imports' holder lookup skipped every
  `DataError` row, so until this import's next step backfilled the entry, another import of the same key found neither an entry nor a
  holder and committed a second record. Two corrections: (a) the holder lookup (`FindImportRowsHoldingLedgerMacAsync`) skips only a
  `DataError` row that is a yield (its issue codes hold `IMPORT_DUPLICATE_DETECTED`, `IMPORT_DUPLICATE_IN_ACTIVE_IMPORT` or
  `IMPORT_DUPLICATE_HELD_BY_STOPPED_IMPORT`; `ImportErrorCodes.IsDuplicateYield`); any other data error of an open or unreconciled import
  is a holder that is always yielded to (`MustYieldTo`), since it may hold a commit and its import never commits it again. Two yields
  never hold each other's key, so the M-C property holds as restated above. This is fail closed: a data error of another kind (for example
  a value refused at execution time) also keeps its key from other imports until its import ends with a reconciled ledger (availability
  only). (b) With duplicate detection, the refusal reads the item's Authority evidence (a one-item page at its Authority ordinal) under the
  organization's import lock before it writes the outcome: a first content head committed under this import makes the row `Committed`
  and writes its ledger entry from the MAC stored at approval in the same transaction, so the next import's check under the lock meets the
  entry (`IMPORT_DUPLICATE_DETECTED`); otherwise the row is a data error with the create path's code. When that evidence cannot be read (an
  outage), the data error stays a holder under (a) and the job's next step, its end or the sweeper derive the commit later. Without
  duplicate detection the refusal remains a data error corrected from the evidence at the job's end (third review minor 3).
- **Every retained key version at approval (F2).** The approval's yield to a later import whose approval became visible first looked the
  other import's rows up under the current MAC key version only; a version added between the two approvals hid them. It now computes each
  keyed item's MAC under every retained version under the lock, as the commit check does (`ItemMacsAsync`, shared). A retained version
  that refuses authentication at that point fails the job with an integrity incident and revokes the unbound Authority approval; an
  unavailable key service answers 503 (approving again replays the identical Authority approval).
- **Order at storage precision (F3).** The approval passed the Authority's in-memory approval time (100 ns ticks) while other jobs' times
  come from PostgreSQL (microseconds), so two approvals within one microsecond could be ordered differently by the two imports. The stored
  approval time is truncated to microseconds when it is written, and the total order (`Precedes`) compares both times at that precision
  everywhere it is evaluated.
- **Correction bound (F4).** The guard's evidence-direction correction bounded committed + registered-only + not started by `item_count`,
  which includes Invalid and Excluded rows; it is now bounded by `valid_item_count` (the approved item count, frozen on a terminal job),
  in the unmerged migration `BusinessC13ImportLedgerEvidence` (edited in place again; recreate dev and sectest databases), the contract
  tests' guard emulation, the architecture test and the Stage B migration test (refused cases counting Invalid or Excluded rows).
- **Accurate duplicate text (F5).** The `IMPORT_DUPLICATE_IN_ACTIVE_IMPORT` sentence now says the other import "has not finished, or whose
  results are not yet confirmed" and to re-import once it has finished and its results are confirmed. A holder whose import's
  reconciliation stopped on an integrity failure yields with the distinct `IMPORT_DUPLICATE_HELD_BY_STOPPED_IMPORT`, whose sentence routes
  the importer to a security administrator (no value, no job identity).
- **Minors.** (F6) The yield loads only the yielding row, by job and item path (`FindImportJobRowAsync`, `uq_import_job_rows_path`), not
  every row of the job under the organization lock. (F7) Each unexpected per-job sweeper failure is reported with its job id, sweep phase
  and exception type name (`ImportSweepResult.UnexpectedFailures`; never the message or a payload), and the Worker logs one warning per job
  besides the count.

Fifth AI review of the Import Center (one Claude Code subagent, 2026-11-30; not an independent human review; Dev/Test, unreviewed; contract
tests `C13ImportFifthReviewTests`; Stage B not run):

- **Completion revokes before the final evidence read (F1-4, verified real).** The completion path read the final evidence and ran
  `FinalizeAsync` (outcomes from the evidence, ledger marked reconciled, the job no longer a holder) before it revoked the authorization;
  `StopAsync` revokes first. The Authority checks the import authorization's liveness at Prepare and again at Commit of a first content head,
  under the organization lock that the revocation also takes (`ImportContentGuard`), but it knows nothing of the business step lease, so a
  step whose lease expired while it was still inside the create path could land a first commit after the final read: a record with no ledger
  entry under a reconciled job, which another import of the key would then import again. The completion now revokes first
  (`RevokeForCompletionAsync`, not best effort: an outage pauses the job, and the next step completes it — corrected by the sixth AI review
  m1: the revocation's outcome is then unknown, not "still live", since the Authority may have committed it before the answer was lost;
  an Authority refusal is handled as every other), then reads the evidence it ends with (readable after revocation); if that read fails after
  the revocation, the job ends with provisional outcomes and an unreconciled ledger, which the sweeper derives later, as after a stop. A
  late first commit after the revocation is refused (`IMPORT_AUTHORIZATION_NOT_LIVE_BEFORE_COMMIT`). The contract test fails without the
  change. A stop (`StopAsync`) and the sweeper's expiry still do not wait for the revocation, but a revocation that failed, or whose outcome
  is unknown, no longer lets the job be reconciled: evidence is final only when read after a confirmed revocation (`FinalizeAsync`'s
  `revocationConfirmed`; the completion and a cancellation confirm it), so such a job ends with its committed records' ledger entries
  written but `ledger_reconciled_on` and `outcome_evidence_read_on` unset: it stays a holder of its keys and its outcomes provisional. The
  expiry also no longer fails when the revocation or the evidence read fails (it used to be retried by the next sweep without ending the job).
  Every sweeper reconciliation now first revokes through the existing workload route (`RevokeAsWorkloadAsync`, idempotent; an authorization
  already revoked is acknowledged, an expired one is revocable, and a refusal reporting it revoked or expired counts), and only after that
  confirmation reads the evidence again and reconciles the outcomes and the ledger; otherwise nothing is reconciled and the attempt is
  counted. A late first commit that lands in between is therefore in the outcomes and the ledger (contract tests: a stop and an expiry with
  a failing revocation, a late commit, another import that yields to the job, the sweeper's confirmation, then a later import flagged at its
  dry run; both fail without the rule). No Worker impersonation was added. Consequence of revoking first (superseded by the sixth AI review
  m1): when the revocation's answer or the terminal transaction was lost after the revocation committed, the job's next step met a revoked
  authorization and ended the job `Failed` (`IMPORT_AUTHORIZATION_REVOKED`) instead of `Completed`; it now completes it.
- **Valid item count in the approval binding (F4-1).** `valid_item_count`, which bounds the late correction (fourth review F4), was not in the
  `IMPORT_JOB_APPROVAL_BINDING_IMMUTABLE` list, so the runtime role could raise it between approval and the job's end. It is now (unmerged
  migration `BusinessC13ImportLedgerEvidence` edited in place again; recreate dev and sectest databases), with the contract tests' guard
  emulation, the architecture test and the Stage B migration test (refused as the runtime role and as the attacker, on an approved and a
  terminal job; still set by the dry run before approval).
- **Minors.** (F1-1) The refusal's one-item evidence read no longer falls back to reading every evidence page (up to N/250 Authority calls)
  under the organization's import lock when the page holds another item: such a page is treated as unreadable and the row stays a data error
  that holds its key (fail closed), corrected later from the full evidence. (F1-2) The refusal of an item without a source record key takes no
  organization lock and asks the Authority nothing, as at `CommitItemAsync` (such an item holds no key). (F1-3) A create-path refusal whose
  code is one of the three yield codes (`IMPORT_DUPLICATE_DETECTED`, `IMPORT_DUPLICATE_IN_ACTIVE_IMPORT`,
  `IMPORT_DUPLICATE_HELD_BY_STOPPED_IMPORT`) is recorded as `IMPORT_ITEM_REFUSED`, so a row refused after a commit can never pose as a yield.
  (F5-1) The `IMPORT_DUPLICATE_HELD_BY_STOPPED_IMPORT` sentence now says that the other import's results could not be verified, and no
  longer says that its records failed a security verification or that a security incident was recorded (the importer learns nothing about
  another import's incident). (c7da237d defence in depth) The archive reader's entry-order check also compares the two lists' lengths.
- **Availability (recorded, unchanged).** A data error that is not a yield, of an open or unreconciled import, blocks its source key for
  every other import of the organization until that import ends with a reconciled ledger; while its reconciliation is stopped on an
  integrity failure that is unbounded, until an operator resolves it (Phase C16). Fail closed, availability only.

Sixth AI review of the Import Center (one Claude Code subagent, 2026-11-30; an AI review, not an independent human review; Dev/Test,
unreviewed; contract tests `C13ImportSixthReviewTests`; Stage B not run; it corrects a regression of 7ac83f9b; its commit 1300d151 was
reviewed again by a further AI review, whose corrections are recorded at the end of this section and amend the text below):

- **Revoke by job and verify the answer (M1, material).** The sweeper's reconciliation and expiry revoked by the business-held
  `import_jobs.authority_import_authorization_id`. A BusinessDb rewrite of that id to a nonexistent or another organization's authorization
  made every revocation answer 404 `IMPORT_AUTHORIZATION_NOT_AVAILABLE`, which counted as an outage: the job was retried every sweep for ever,
  with no incident, and its own authorization stayed live; a rewrite to another live import of the same organization made the sweeper revoke
  that import on every pass (the returned ids were never compared). Every RevokeImport of the business now names the job
  (`ImportRevocations.ForJob`: the Authority finds the job's single authorization in the organization), and the answer must name the job and
  the bound authorization (`ImportRevocations.RequireOwn`; at approval, the authorization the Authority has just answered). Another answer,
  or (as corrected by F1 below) the Authority's own `IMPORT_AUTHORIZATION_NOT_AVAILABLE` to the sweeper's workload revocation or evidence
  read for a job the business shows approved, is an integrity failure (`IMPORT_AUTHORIZATION_REPOINTED`): the incident is recorded and the
  job's reconciliation stops; it is never a confirmation and never an outage. Since the revocation is by job, the job's own authorization is revoked in that case and the other import's never is. This applies
  to the sweeper's reconciliation, its expiry and its integrity stop, and to the importer's cancellation, a stop (`StopAsync`), the
  completion and the two revocations of an unbound approval (integrity failure at approval, stale dry run). Contract tests: a binding
  rewritten to a nonexistent authorization, to another organization's and to another live import of the same organization, in the
  reconciliation queue and at expiry, and at a cancellation (incident, reconciliation stopped, the job's own authorization revoked, the other
  one not); they fail without the change.
- **A lost completion answer (m1).** The completion's revocation is sent with `CancellationToken.None`, by job, with the reason
  `COMPLETED` (reserved: `ImportRevocations.Reason` maps it to `STOPPED` for every other path). When its answer is lost (a timeout, a
  retryable `AUTHORITY_UNAVAILABLE`) the job pauses with the revocation's outcome unknown (the previous comment said "still live", which was
  wrong). The next step's CheckImport then meets `IMPORT_AUTHORIZATION_REVOKED`; it reads the job's evidence (as the user), whose
  Authority-held revocation reason (`AuthorizationRevocationReasonCode`, now exposed with `AuthorizationRevokedOn` and the expiry on
  `ImportEvidenceItems`) is `COMPLETED`, and ends the job `Completed` (or `PartiallyCompleted`) from that evidence with the revocation
  confirmed, instead of `Failed` with "approval withdrawn", an `ImportFailed` notification and a `Denied` audit. The document counts that
  decide between the two are the Authority's approved counts (F3 below; at first they came from the rows); any other reason still fails the
  job. Contract test
  with a revocation that commits and loses its answer; it fails without the change.
- **Integrity stops leave the queue only revoked (m2).** A stop or an expiry whose revocation failed and whose evidence then failed
  integrity marked the reconciliation stopped at once, leaving the job's authorization live until the Authority's expiry. The stop is now
  marked only with the revocation confirmed (`FinalizeAsync`); otherwise the job stays in the sweeper's queue, which revokes it by job before
  it marks the reconciliation stopped (idempotent; an answer of another authorization than the bound one is expected there and confirms it;
  the incident is recorded again on each attempt and folded into one active incident by the recorder's deduplication). An unanswered
  revocation is retried by the next sweep until the Authority's maximum authorization lifetime has passed since the approval (F7 below; at
  first a bound of 20 attempts), after which the job is marked stopped all the same.
- **Minors.** (m3) The sweeper revokes with the job's own state reason, sanitized as every reason is (the Authority keeps the first reason
  permanently), no longer always `STOPPED`. (m4) The reconciliation reads the evidence first; when the Authority already states the
  authorization revoked, the evidence is final as read and no revocation (and no Authority organization lock) is taken; otherwise it revokes
  by job and requires the evidence read afterwards to state the revocation (a refusal reporting it revoked is no longer taken as
  confirmation by itself). (m5) A data error that the Authority's evidence shows committed under the import (an unkeyed item, or a job without
  duplicate detection, whose create path refused after the commit) is corrected to `Committed` at the start of the next step, before its
  documents and children are planned, so its children are no longer reported `ParentNotImported`; the evidence's record must be the planned
  one (else an integrity failure). (m6) A job whose revocation the sweeper cannot confirm is named in a warning (job id, phase
  `RevocationConfirmation`, failure kind, attempt count; no payload) after 5 consecutive failed attempts and again at 10, 20, 40, ...
  (a doubling interval, since an integrity stop may now wait up to the authorization's lifetime; `ImportSweepResult.RevocationEscalations`,
  logged by the Worker).
- **Residual (recorded).** A revocation by job names the job's business-held `tenant_id`; a BusinessDb rewrite of that column makes the
  Authority answer 404, which is now an integrity incident that stops the reconciliation, but the real authorization in the real organization
  then stays live until the Authority's own expiry (24 h, one bounded extension). Fail closed for reconciliation, bounded for the
  authorization. *C-221 correction (delta review m2): "the job keeps holding its keys" was not true — the holder query filtered on the job's
  tenant too, so the rows held their keys in neither organization, and the incident went only to the rewritten tenant; corrected in
  `0c80d58b` (a row/job tenant mismatch is always a holder; the incident also reaches the rows' organization) and proved on the stack, §18.3
  (b).*

Corrections of 1300d151 after a further AI review (seventh AI review; one Claude Code subagent, 2026-11-30; not an independent human
review; Dev/Test, unreviewed; contract tests `C13ImportSeventhReviewTests`, Authority test
`ImportAuthorizationServiceTests.EvidenceCarriesEachItemsApprovedDocumentEntryCount`; Stage B not run):

- **Only the Authority's own "no authorization" (F1, material, a regression of 1300d151).** 1300d151 took any non-retryable 403/404 as a
  rewritten binding. The Authority answers 403 `ACTOR_NOT_BOUND` when the importer's identity binding is disabled, and the business client
  turns an unbodied 403/404 (a proxy or workload misconfiguration) into non-retryable `FORBIDDEN`/`NOT_FOUND`; an importer disabled mid-import
  therefore made the stop record a false `ConfirmedIntegrityMismatch` incident, take the revocation as confirmed although nothing was revoked,
  and mark the reconciliation stopped, leaving the authorization live and the job's keys held for ever. Now `IsNoAuthorizationRefusal`
  matches only `IMPORT_AUTHORIZATION_NOT_AVAILABLE` (the Authority's `AuthorizationNotFound`), and only the sweeper's workload calls (by job,
  which need no identity binding) treat it as an integrity failure. A user's revocation (stop, cancellation, completion) treats every
  refusal as "not confirmed": the stop ends the job unreconciled (a holder of its keys, outcomes provisional, no incident), a cancellation
  returns the refusal to the caller and does not cancel, and the completion handles it as every Authority refusal; the sweeper then revokes
  as the workload and reconciles. A revocation counts as confirmed only when the Authority answered it (including an answer of another
  authorization than the bound one, which revoked the job's own) or, for the workload by job, when the Authority holds none of the job in the
  organization. Contract tests: an importer disabled mid-import (`ACTOR_NOT_BOUND`: no incident, the job ends a holder, the sweeper revokes
  as the workload and reconciles it), a cancellation refused for that importer, and an unbodied 403 and 404 to the workload revocation (not
  confirmed, retried, no incident); the rules test now asserts that `FORBIDDEN`, `NOT_FOUND` and `ACTOR_NOT_BOUND` are not such a refusal.
- **First page only (F2).** The revocation the evidence states is taken from its first page only. A revocation first seen on a later page
  happened while the earlier pages were read, which may predate a late first commit; the reconciliation then revokes (idempotent) and reads
  the evidence again. Contract test with 251 items and a late commit plus revocation between the pages.
- **The Authority's approved document counts (F3; the preferred option was chosen).** The Authority's evidence now carries each item's
  immutable approved document entry count (`import_authorization_items.document_entry_count`; private contract `ImportItemEvidence`
  `approved_document_entry_count`, private OpenAPI regenerated; business port `AuthorityImportItemEvidence.ApprovedDocumentEntryCount`).
  `ApplyEvidence` takes the expected document versions of a committed item from it on every path that ends a job or corrects its outcomes
  (completion, a completion found from its revocation, cancellation, stop, expiry, late reconciliation); the rows' counts and the step's
  plan are no longer used for it (the plan's count equals the Authority's, both bound by the approved item set), so a BusinessDb rewrite of
  the rows' counts no longer decides between Completed and PartiallyCompleted.
- **Minors.** (F4) An evidence outage while a step tells the completion's revocation apart pauses the step (counted toward the failure
  limit) instead of escaping without a pause. (F5) When a revocation is answered "already revoked" with the reason `COMPLETED` (the job's
  own completing step revoked and its answer or terminal transaction was lost), a stop that would fail the job after repeated outages or on
  the revocation, a cancellation and the sweeper's expiry end the job `Completed` (from the evidence) instead of failing or cancelling it.
  (F6) Every revocation path revokes by job whenever the job may hold an authorization (a bound id, an approval time, or an approved,
  processing or paused state), so a BusinessDb rewrite that clears the id no longer makes the stop, the cancellation or the expiry skip the
  revocation; the Authority's answer then names an authorization the business does not hold, an integrity failure. Contract tests at expiry
  and at a cancellation. (F7 a) The bound after which an integrity stop is marked stopped without a confirmed revocation is no longer an
  attempt count (which counted earlier outage attempts); as corrected by the eighth AI review (3, below) it is the Authority-held expiry of
  the job's own authorization plus one hour of clock skew (at first 49 h after the business-held approval time); no schema change.
  (F7 b) Recorded: the sweeper revokes a terminal job with that job's own sanitized state reason, which a BusinessDb writer can choose, so a
  hostile database can choose the Authority's revocation reason label of a terminal job (labels only; never `COMPLETED`, which only the
  completion sends, and the Authority keeps the first reason it receives) — **superseded by C-226 (R10 corrected, §18.12)**. (F7 c) Recorded: m4's evidence-first read adds one evidence read
  (all pages) to the reconciliation of a job whose authorization is not yet revoked (read, revoke, read again); for an already revoked one it
  saves the revocation and the Authority's organization lock.
- **Residuals (recorded).** A BusinessDb rewrite of both the authorization id and the approval time of a job, together with its state
  rewritten to a terminal state or to a non-executable state before approval (Created, Uploaded, ScanPending, Validated, ReviewRequired),
  leaves no business trace that the job held an authorization, so no path revokes it: the Authority's own expiry bounds it. An integrity stop
  whose revocation is never answered keeps the job in the sweeper's queue, retried every sweep, until the Authority states its
  authorization revoked or expired (eighth AI review 3); the incident is recorded again on each attempt and folded into one active incident
  by the recorder's deduplication. Pre-existing (recorded here): an approval the Authority answered but the business did not bind (a
  crash, an outage or a refused business commit between the Authority's ApproveImport and the job's approval transaction) stays a live,
  unbound authorization until its Authority expiry; nothing can be registered or committed under it without the job's binding and the
  importer's session, and approving the job again replays the identical approval and binds it.

Eighth AI review of the Import Center (corrections of 08b82ab8; one Claude Code subagent, 2026-11-30; not an independent human review;
Dev/Test, unreviewed; contract tests `C13ImportEighthReviewTests`, the client wire fixture `C13ImportAuthorizationClientTests` and a vitest
case in `importText.test.ts`; Stage B not run):

1. **No Completed after an integrity failure (material, narrow).** The stop's conversion of a job whose own completion had revoked it
   (`COMPLETED`, seventh review F5) to `Completed` was decided before the stop read the evidence, so evidence that then failed integrity left
   the job `Completed` from BusinessDb rows only (with `ImportCompleted` audit and notification) and its reconciliation stopped, never
   corrected. It is now decided after the evidence read and only without an integrity failure (of the revocation's answer or of the
   evidence), as the expiry does; otherwise the job fails. Contract test: a lost completion answer, outages to the failure limit, then
   evidence of another authorization: the job fails, with the incident.
2. **An omitted document count is not 0 (fail closed).** The business port's `ApprovedDocumentEntryCount` is now `int?`: an Authority that
   does not send it (a business deployed before its Authority, PB-05) yields null, never 0. Evidence with a null count is incomplete
   (`ImportEvidenceItems.IsComplete`): the job never ends `Completed` (at most `PartiallyCompleted`), its outcomes stay provisional and its
   ledger unreconciled until evidence with the count is read; the row's count then only labels the report. Tests: the wire fixture reads
   and asserts the count and reads a missing one as null; a job run against such an Authority ends partially completed and provisional,
   and the sweeper completes the reconciliation once the count is sent. The private Authority contract is unchanged (an `int`).
3. **The Authority-held expiry bounds an integrity stop.** The bound after which an integrity stop is marked stopped without an answered
   revocation is the Authority's own statement, read by job as the workload from the job's first evidence page (the page is the job's even
   when the business-held id was rewritten): revoked, or its Authority-held expiry plus one hour of clock skew passed
   (`ImportSweeperService.AuthorityExpirySkew`; an expired authorization admits nothing and cannot be rebound). No business-held time is
   used any more, so backdating the approval cannot stop it early and clearing it cannot keep it for ever; while the Authority cannot be
   read the job stays in the queue (fail closed, escalated). No schema change.
4. **A refused evidence read while recognising a completion.** A non-retryable refusal of the user's evidence read that tells a
   completion's revocation apart (403 `ACTOR_NOT_BOUND`, `IMPORT_AUTHORIZATION_NOT_AVAILABLE`) no longer escapes the step raw: it falls
   through to the revoked case, so the job stops, and the stop's revocation answer ("already revoked, COMPLETED") still lets it end
   `Completed` (F5, subject to 1), but only when that revocation is answered (not refused, for example for an importer whose identity
   binding is disabled: then the job fails unreconciled and the sweeper's workload reconciles it) and the evidence the stop reads is
   complete (final review F1, below). Contract test for both refusals.
5. **Cancellation.** A non-retryable refusal of the importer's cancellation is now `IMPORT_CANCEL_REFUSED` (403 when the importer may no
   longer act, for example `ACTOR_NOT_BOUND`, else 409, including `IMPORT_AUTHORIZATION_NOT_AVAILABLE`, which was shown as "import not
   found" while the job was on screen), with the text that nothing was cancelled and the approval expires by itself (backend detail and
   the frontend's `importText.ts`); outages still pass through unchanged. Evidence of another authorization read after the cancellation's
   revocation is an integrity failure (incident, stop, `INTEGRITY_VERIFICATION_FAILED`), no longer an unhandled exception. Tests for both
   and a vitest case.
6. **Erasure at expiry kept immediate.** A job that the sweeper's expiry ends as `Completed` (its own completion had revoked it) keeps the
   state reason `IMPORT_EXPIRED`, so its artifacts are erased at once like every job that ends through the expiry (§3.12); the user-visible
   state is the outcome (`Completed`; the page shows no reason for a completed job). Contract test (with the seventh review's F5 at expiry).
7. **Missing tests and wording.** Added: F5 at the sweeper's expiry (above), the F4 non-retryable branch (4), finding 1, and F6 on the stop
   path (a binding cleared after the step was admitted is now an integrity failure at the step, whose stop revokes by job; previously the
   step would have failed with an unhandled null dereference). The residual wording above now includes the non-executable pre-approval
   states, and the pre-existing unbound live approval residual is recorded.

Final AI review pass of the Import Center (corrections of 65915d3c; one Claude Code subagent, 2026-11-30; not an independent human review;
Dev/Test, unreviewed; contract tests `C13ImportFinalReviewTests` and vitest cases in `importText.test.ts`; Stage B not run):

- **F1 (material, the outage form of the eighth review's finding 1).** After the Authority answered "already revoked, COMPLETED", an
  evidence outage (not an integrity failure) left the evidence empty, and the stop and the sweeper's expiry still converted the job to
  `Completed`, with outcomes decided from BusinessDb rows only (a rewritten `NotStarted` row reads as committed), the `ImportCompleted` audit
  and notification, and nothing to correct them. The conversion now requires the job's complete evidence (`ImportEvidenceItems
  { IsComplete: true }`). Otherwise the stop is deferred: the job pauses (`AUTHORITY_UNAVAILABLE`; its authorization is already revoked, so
  nothing more can be committed) and the next step's completion recognition reads the evidence again; the sweeper's expiry finalizes
  nothing in that sweep (an expiry failure, retried by the next sweep). Contract tests at the stop's outage limit and at the expiry: not
  ended until a complete evidence read, then `Completed` from it; both fail without the change. The seventh review's F5 test now reads the
  complete evidence at the stop.
- **Minors.** (F3) Evidence that stays incomplete after a confirmed revocation (for example an Authority that omits the document counts) is
  escalated on the same doubling schedule with its own failure kind (`EvidenceIncomplete`, phase `EvidenceReconciliation`); the Worker's
  warning now says the job is not reconciled. (F4 b) A job that the expiry ends `Quarantined` keeps `CONTENT_HEAD_QUARANTINED` as its state
  reason (it used to keep `IMPORT_EXPIRED`); the reason it was ended with stays its last error code, and the immediate erasure keys on
  either (`EndedThroughExpiry`; the erasure queries, real and emulated, include the last error code). PG-076's retention sentence says the
  reports and file of an import that ended through the expiry were deleted at once (`importRetentionText`). (F5) `IMPORT_CANCEL_REFUSED` is
  answered only for a 403 and for the Authority's own 404 `IMPORT_AUTHORIZATION_NOT_AVAILABLE`; 401, 409, 423, 429, 5xx and an unbodied 404
  pass through unchanged. The cancel endpoint declares 403 and 423 Problem Details (public OpenAPI and TypeScript client regenerated).
  (F6) The eighth review's item 4 wording is corrected above; contract test with an importer whose identity binding is disabled after the
  completion's revocation: the job fails unreconciled, without an incident, and the sweeper reconciles it. (F7) Contract test: backdated
  business approval and end times do not end the integrity stop's wait before the Authority-held expiry plus the skew margin. (F8) An
  Authority-held expiry that is not a real time (a default value) is treated as unknown and never ends that wait; contract test.
- **Residuals (recorded, no code change).** (F2) A job that is partially completed only because the Authority omitted the approved
  document counts (an older Authority) stays `PartiallyCompleted` with the generic partial-completion text, although every record and
  document may have been imported; its outcomes stay provisional until the count is sent, but the state is not raised to `Completed`
  afterwards. (F8, second item) An evidence outage after a cancellation's revocation was answered leaves the cancellation's request failing
  with the outage; the job then ends through a later path (for example the sweeper's expiry, as `Failed`) rather than `Cancelled`. A
  stop deferred by F1 repeats on every step while the evidence stays unreadable, and an expiry deferred by F1 is retried by every sweep.
  *C-221 correction (delta review m1): this ended only when complete evidence could be read, so readable-but-incomplete evidence deferred
  for ever; since `0c80d58b` only an evidence outage defers (incomplete evidence ends the job with provisional outcomes, escalated as
  `EvidenceIncomplete`), and a deferred expiry is taken last by the next sweeps (§18.2).*

## 4. Revocation and G10

These events are checked before every step, content commit and document Begin/Commit, and the Authority also enforces them:
- a revoked `import_records` or `create_record`;
- a removed team membership (team owner);
- a session end or sign-out (organization switching does not exist yet, MO-2; when it does, it ends the session);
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
- `import_job_rows`, with `row_number`, `item_path`, `row_outcome_code` and `created_form_record_id`; display hints. From the approval on,
  `source_key_mac_hex` and `duplicate_mac_key_version` hold the keyed source-key MAC of an approved keyed item (owner decision 2026-11-29,
  §3.14), set once (cleared only for a row that did not commit, after its job is reconciled and erased); `import_jobs.ledger_reconciled_on`
  records that the ledger holds every committed record's entry; `import_jobs.approved_keyed_item_count` is frozen with the approval, and
  `evidence_reconciliation_attempt_count` / `evidence_reconciliation_attempted_on` (named `ledger_reconciliation_*` before the third AI
  review) count the sweeper's failed reconciliations (AI review, §3.14); `import_jobs.outcome_evidence_read_on` records that the outcomes
  come from the Authority's complete evidence (late outcome reconciliation, §3.14; the job response's `outcomesProvisional` is its absence
  on an approved, ended job); `import_jobs.evidence_reconciliation_stopped_on` records that the job's reconciliation stopped on an integrity
  failure (third AI review, §3.14; the job response's `outcomesCorrectionStopped`).
- `import_duplicate_keys`, with `duplicate_mac_key_version` and `source_key_mac_hex`.
- `import_duplicate_mac_keys` (review 2, M5): one row per organization and key version, with `duplicate_mac_key_version`,
  `wrapped_mac_key_bytes`, `mac_key_reference` (the `import-duplicate-mac` wrap reference) and `mac_key_created_on`; the MAC key is
  random, never derived from a wrap key.
- A guard trigger. The runtime role has no DELETE.

**AuthorityDb:**
- `import_authorizations` (write-once digests, layout digests, owner subject, seed digest and expiry; revocation is final);
- `import_authorization_items` (with the item candidate digest and the ordered document entries);
- the `import_authorization_id` on a record registration, and the authorization under which its first content head was committed;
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
- `CheckImportPermission` (read-only; `POST /import-authorizations/permission`; added during implementation and approved by the owner on
  2026-11-29, §3.14)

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
| AC-C13-09 | Documents are encrypted under `document` and all versions are committed in order in the record manifest, with deterministic Begin/Commit keys and resume from Authority evidence (no duplicate version after a crash); a rejected version stops its chain; download only through authorized download. Records are created as `Draft` (I-10); PB13-14 is met for values, groups, child lists and document versions only | 09, 14 |
| AC-C13-10 | A duplicate collision needs an explicit, recorded choice; no silent merge. MAC key rotation keeps detection | 10 |
| AC-C13-11 | Cancellation after partial success gives an accurate committed, registered-only and not-started report from Authority evidence; no rollback is claimed | 11 |
| AC-C13-12 | A stale dry run, or an expired, revoked or other-job approval, cannot import. Only approved items, at most once, are registered | 01, 05, 06 |
| AC-C13-13 | Without `import_records`, or without `create_record` on the target or a child form, an import is refused at creation, dry run and approval. Self-grant is refused | 05 |
| AC-C13-14 | Revocation, team removal, session end, republication or an Authority outage stops the job before the next item, including a first content commit of a record already registered (Authority guard). Later document versions are stopped by the business-side `CheckImport` and the ordinary Edit check (§3.4). Organization switching does not exist yet (MO-2); when it does, it ends the session | G10 |
| AC-C13-15 | An unknown key, another organization's statement, a substituted manifest, a missing, extra or reordered entry, or tampered bytes are refused before any row. A valid signature confers nothing | 14 |
| AC-C13-16 | Hostile BusinessDb rewrites (§3.4) stop the job and create nothing extra. Terminal states come from Authority evidence | 05, 11 |
| AC-C13-17 | One lease per job, concurrent jobs and the open-job limit all hold | 06 |
| AC-C13-18 | Audit events and reports carry no values or file names. Cells are neutralized. Every retry, resume, duplicate choice, expiry and erase is audited | 02, 27 |
| AC-C13-19 | PG-076 and the import cards pass axe at 320/768/1440 px and 200%/400% zoom, in live states, with keyboard operation, independent refresh and no stale cross-tenant data; the page and card show the statement that processing pauses when every tab is closed (OD-C13-1) | 27 |
| AC-C13-20 | Report downloads are importer-only, `no-store`, and session and permission rechecked. Staging and reports are ciphertext at rest under `import-staging`. No import content appears in logs | 27 |
| AC-C13-21 | Option values are validated by the shared record validator at dry run and at execution: an inactive (designer-deactivated) option is a row error `ORGANIZATION_OPTION_DISABLED`, never imported, never remapped. §4G organization availability policies do not exist yet (OPT-4G1, §9.2); when C14 adds them, the same validator hook (`FieldValueCodec.ValidateOption`) applies to imports | 01 |
| AC-C13-23 | A BusinessDb rewrite of the mapping, a preset, an exclusion, the owner choice, a parent or the target form after approval stops the job before any registration or staging (recomputed dry-run and item candidate digests; Authority digest check) | 05, 11 |
| AC-C13-22 | Orphan registrations after a crash are visible exactly as §3.6 states and resume to the same ids after a rebind | 06 |

## 7. Interpretations recorded (not owner decisions; the owner may overrule)

- **I-1.** "JSON" means the new `enterpriseforms.import.records.v1` schema (§3.1). No C12 schema exists for standalone JSON.
- **I-2.** Imports create records only. There are no updates or merges, and contributor writes stay disabled.
- **I-4.** Relationships are built only within one source.
- **I-5.** Ownership is chosen per job.
- **I-9.** The C12 job pattern is copied, not extracted into a shared kernel, to avoid changing integrated C12 code.
- **I-10.** Imported records are created as `Draft`; source status is not reproduced (§3.10).
- **I-11.** A signed archive is importable only by its export requester (§3.10).
- **I-12.** ADR-PB-013's "imported user references must be mapped to trusted identities": C13 maps no user reference — every owner,
  team, share and role column can only be ignored (§3.7). Trusted identity mapping of user references is assigned to the C17 migration
  scope (review 2, m7).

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

**Authorizations needed outside this design (not C13 decisions):** DOC-MO1 and OPT-4G1, both authorized on 2026-11-29 (C-215);
their dispositions are in §9.2.

### 9.1 Owner decisions (C-215, 2026-11-29) and their binding conditions

| Id | Decision | Conditions the owner attached, and where the design meets them |
|---|---|---|
| OD-C13-1 | **A** session-driven | No Worker impersonation and no Authority on-behalf-of mechanism. Server-side leases, concurrency limits, session binding, cancellation and authorization rechecks per step (§3.6). PG-076 and the import cards state plainly that **processing pauses when every tab of the importer is closed** and resumes from the last committed item (§3.2, AC-C13-19) |
| OD-C13-2 | **A** per-form `record_importer` | Enforced by the Authority (§3.4). Granted by Security Administrators with step-up, to users only; direct and indirect (team) self-grant refused. The permission confers **no** ownership, record creation or field permission: every item still needs `create_record` and the existing `RegisterRecord` rules, and every value goes through the unchanged field validation and the importer's own scope |
| OD-C13-3 | **A** per-record atomicity, deterministic resume | Parents commit before children (§3.6, §3.7). Duplicates are prevented by the Authority approved set and deterministic idempotency keys at every boundary; committed/failed/pending/cancelled counts come from Authority evidence (`GetImportEvidence`); no rollback is claimed for committed records. Security failures end the job (`Failed`) and are never row errors. **Conflict check:** no stronger binding consistency requirement conflicts. CLAUDE.md §11 #15 requires a record save to commit or roll back completely, which per-record atomicity is; §4S requires an accepted parent link to be revision-bound and fail closed on partial commit, which the create-child path already is; PB-13 STD:37 allows per-item partial results. No requirement asks for a multi-record atomic tree |
| OD-C13-4 | **B** batched `RegisterImportedRecords` | Bounded (at most 25 items) and just in time. Each item keeps the unchanged ownership and relationship rules; approved-set enforcement, revocation, idempotency per authorization and audit are as §3.4/§3.6. The batch advances the authorization revision **once per batch** because it is one security command that changes the resource registry; no revision change that security correctness needs is suppressed (content commits still advance the content-integrity revision). Orphan registrations are handled as §3.6 states (AC-C13-22) |
| OD-C13-5 | **A** defer to C17 | Verified against the authoritative sources: ADR-PB-013 line 16 ("Support importing form definitions/selected published form versions, records…"; "a simple record-only CSV is acceptable as the first deliverable") and STD line 21 (`MigrationPackage` intent) bind the **first production release** (the PB-13 production gate), not C13. No binding milestone assignment puts them in C13; only the C12 WP-0 §13 dependency list did. Deferred to C17: the `MigrationPackage` intent and format, form-definition and selected-historical-version import, record-history import, and cross-organization migration. They are recorded in the roadmap C17 row and §13 and remain PB-13 production-gate obligations; nothing is removed |
| OD-C13-6 | **A** PG-076, `imports` | PG-076 verified unassigned (catalog, ownership matrix and route registry; PG-071 stays reserved). Catalog, ownership-matrix and architecture-test rows ship with the implementation through the established screen-catalog process; import cards on PG-026 |
| OD-C13-7 | **A** importer approves with step-up | For ordinary authorized record imports. The approval binds the exact source (parts digest), mapping and dry-run digest, target form versions with their Authority `LayoutDigest`, approved item set, requester, owner choice and organization (§3.4). Authorization and mutable state are rechecked at execution. No existing dual-approval rule applies to imports today; if an organization policy or later decision requires dual control, it overrides this default |
| OD-C13-8 | **A** current version; all document versions in order | Records are created in the form's current published version; document versions import in their order (§3.8). No historical form-version fidelity is claimed; historical-version import is part of the C17 migration scope. Incompatible mappings (an unmapped required field, a value with no target field, a type the field cannot hold) are refused at dry run, never silently dropped |
| OD-C13-9 | **A** same organization only | A valid archive signature establishes authenticity only; it confers no import permission, ownership, relationship or current authorization (§3.10). Cross-organization migration stays a separately governed C17 capability |

### 9.2 Prerequisite dispositions (2026-11-29)

- **DOC-MO1** (C12 WP-0 §18 R7). Corrected under its own authorization in a separate signed PR: a confirmed missing committed object
  (Azure `BlobNotFound` on a document version or export part) is now an integrity failure — refused, never substituted, with the
  existing deduplicated integrity incident; a transient outage stays retryable. **C13 document import is not integrated before
  DOC-MO1 is integrated** (§13).
- **OPT-4G1.** Investigated (read-only trace of every record write path). **No write-path defect for the suspected gap:** §4G
  organization option-availability policies have no store, catalog or API in the product; they are an unimplemented feature that
  the owner deferred (C8 decision D8-9, C-78; roadmap Phase C14). Designer option deactivation (`FieldOption.IsActive`) is enforced on
  create, child create, owner update, submit and restore, so the C13 import, which reuses the create path, inherits it. The
  investigation also found narrower items **outside** the suspected gap, recorded for the owner and not corrected under OPT-4G1:
  - off-layout fields (and sections no longer in the layout) are revalidated on update, so a deactivated option held by a field the
    user cannot see blocks every update, submit and restore of that record, against §4G scenario 5 (`CandidateBuilder.Carry`);
  - the shared contributor path does not block an unchanged deactivated value in its editable scope when another field changes;
  - the error carries the field key but not the historical option id;
  - a possible decrypt-direction protection-migration stall on a deactivated option (not verified).
  None of them affects C13 import correctness (a create carries no stored values).
  They were corrected afterwards under their own owner authorization (OPT-4G1-1…4, C-222, §9.2.1).

#### 9.2.1 OPT-4G1 corrections (C-222, 2026-11-30; Development/Test; AI-reviewed only; not acceptance)

Owner decisions OPT-4G1-1…4 (2026-11-30) authorized a narrow correction PR, independent of C13 (branch
`fix/opt-4g1-option-policy`). §4G organization option-availability policies remain unimplemented (D8-9, Phase C14); everything
below concerns designer-deactivated options (`FieldOption.IsActive`), which C-06 already treats with the §4G rule ("a stored
selection that is no longer selectable … blocks a save that still contains it until replaced").

**Effective editable submission scope (§4G "document this scope deterministically").** A stored option that is no longer
available blocks a save only when its field is changed, or when the field is in the scope: placed in the edit layout (a field or a
repeating section no longer placed is outside), shown in the form (`showInForm`), not read-only for a user write, visible under
the candidate's rules, and — for a share editor — one of the editor's editable fields. This is the same definition the record
form already uses for what it submits (`recordModel.ts` `layoutValues`). Outside the scope the value is carried unchanged (same
item, same option id) and never blocks a save, submission or restore. Any change of such a field, and any new selection of a
deactivated option, is still refused.

| Item | Finding | Decision / ambiguity | Change | Evidence (contract) |
|---|---|---|---|---|
| OPT-4G1-1 | Confirmed: `CandidateBuilder.Carry` re-validated every carried option, so a deactivated option in a field or section no longer placed blocked every owner update, submission and restore | Fix authorized | `Carry` keeps an unavailable stored option (`FieldValueCodec.CreateStoredRow`: the option must exist for the field) and records it; after the rules ran, it is refused only when its field changed or lies in the scope above | `OptionAvailabilityCorrectionTests` (7 record-write tests; failed before the fix) |
| OPT-4G1-2 | Confirmed: the share-editor path never checked unchanged values, so it saved where the owner path refused | Not ambiguous: C-06 (approved) applies the §4G rule to designer-deactivated options, and the owner path implements it; the share-editor path now applies it to the editor's own editable scope. **Interpretation recorded for owner review:** read-only, not-shown and rule-hidden fields are outside the scope (they cannot be changed in that submission); this narrows the previous owner-path behaviour, which also refused them | `SharedFieldWriteBuilder` refuses an unchanged unavailable option in an editable, shown, visible field; it decrypts only fields the editor can read (eligibility rule R1). Contributor writes stay off by default (D10, unchanged) | `PhaseC5SharedEditTests` (3 new; failed before the fix) |
| OPT-4G1-3 | The refusal named the field, not the historical option | Fix authorized | `OptionUnavailableException` (code unchanged, 422) adds the Problem Details extension `unavailable_options: [{ field_key, field_option_id, reason }]`, built only for fields in the caller's scope (readable by construction). A refused new selection keeps its previous shape. Additive: the OpenAPI `ProblemDetails` schema is open, so the Release build produced no contract or client change | `OptionAvailabilityCorrectionTests` (Problem Details) |
| OPT-4G1-4 | Confirmed: the decrypt-direction migration re-encoded a deactivated option with full validation; the refusal escaped the per-record outcome handling, parked the migration as `Blocked/UNEXPECTED_WORKER_FAILURE` without recording the item and repeated on every retry (a stall). Same defect class, also confirmed: the encrypt-direction reconciliation's logical-type check reported `LOGICAL_TYPE_MISMATCH` for a deactivated option, so the migration could not complete | Fix authorized (correct only if confirmed) | Both use `CreateStoredRow` (carry as stored; an unknown option still fails). No change to leases, attempts, the Authority reprotection contract or the reconciliation attestation | `OptionAvailabilityCorrectionTests` (migration with stubbed store and Authority; reconciliation check); both failed before the fix |

The client mirror (`form-renderer` `validateElement`) now also skips not-shown fields, as it already skipped read-only and
rule-hidden ones, so the form does not refuse what the server accepts.

**Review minors (fresh-context AI review, no blocking or material finding; corrected in a follow-up commit):**
- Refusal order: a change of a read-only or rule-hidden field is refused for that reason (`403 FIELD_READ_ONLY`,
  `422 FIELD_HIDDEN_BY_RULE`) before option availability is checked; option availability is still checked before the
  dependent-dropdown and requiredness refusals. (Before OPT-4G1, `Carry` refused a kept deactivated key first, during value
  building; the field's own refusal first is the clearer order and discloses nothing new.)
- A decrypted value the field cannot hold (an option key the field does not have) now fails only that record's self-check
  (`DEPROTECT_SELF_CHECK_FAILED`, bounded attempts, then Failed) instead of escaping as a worker failure.
- **Known gap (UX only, pre-existing, not changed):** the share-editor page (`EditRecordPage.tsx`, `applyRules=false` for a
  partial projection) does not evaluate rules, so for an editable shared field holding a deactivated option and hidden by a
  rule the client asks for a replacement that the server would not require. The server decides; the client is only stricter.

**Owner confirmation requested:** rule visibility is evaluated on the candidate, after the change (consistent with
`layoutValues` and `EnforceRules`). A field hidden by a rule in the same request keeps its stored value and is not checked;
it cannot be re-selected or revealed again without its stored option being replaced.

**Executed evidence (contract tests, Development/Test, 2026-11-30, worktree `C:/t/opt4g1`):**
- `OptionAvailabilityCorrectionTests` 11/11, `PhaseC5SharedEditTests` 13/13 (3 new), `PhaseC2RulesAndOptionsTests` 20/20;
  full contract project 1353 total, 1341 passed, 0 failed, 12 skipped (the existing Vault-environment-gated skips);
  architecture tests 239/239; frontend `npm run check` (745 tests) after the client change.
- Before the fixes (product files reverted, tests unchanged): `OptionAvailabilityCorrectionTests` 7 of 9 failed (the
  record-write tests with `BusinessException: option 'retired' of field '…' is no longer available`; the decrypt-migration
  test with that exception escaping `ProcessOnceAsync`; the reconciliation check returned `(False, True)`); the 3 new
  `PhaseC5SharedEditTests` failed ("No exception was thrown"). The two review-minor tests
  (`ChangingAReadOnlyOrRuleHiddenSelectionIsRefusedForThatReasonBeforeOptionAvailability`,
  `ADecryptedValueTheFieldCannotHoldFailsOnlyThatRecordAndNeverStallsTheMigration`) failed before their correction (an
  `OptionUnavailableException` instead of `FIELD_READ_ONLY`; `BusinessException: field 'case_status' has no option 'retired'`
  escaping the worker).

**Stage B (fresh isolated stack, C-131 `-Class` runs, 2026-11-30) and the Authority corrections it required.**
- At `22d9db6f`: `OptionAvailabilityCorrectionTests` `20261130-075746-4450dbd2` and the regressions `DropdownTests`
  `20261130-080810-2feb6277`, `ContributorWriteTests` `20261130-080844-7e2462ce`, `RecordRestoreTests` `20261130-080953-dccd58f5`,
  `RecordLifecycleTests` `20261130-081135-e08b645c`, `RulesTests` `20261130-081457-75257a95`, `RepeatingGroupsTests`
  `20261130-081533-2b3475b1`, `DesignerTests` `20261130-081627-3663dd17` passed. **The two OPT-4G1-4 Stage B tests failed**
  (`FieldProtectionDowngradeTests` `20261130-075831-ee3ae437`, `FieldProtectionMigrationTests` `20261130-080220-dd647006`): every
  record failed with `ITEM_IDENTITY_CHANGED: a retained item id may not change its item kind`.
- **Finding (pre-existing, not caused by OPT-4G1): an option field's protection migration could never complete, for any dropdown.**
  `ReprotectionRules` requires the selection row (`FieldSelection`) to become its encrypted row (`FieldValue`) under the same item id,
  and back; the R-53 identity rule added with E3 (PR #57) refused that kind change, and the commit step then counted the old leaf as a
  removal (`a protection migration operation may only carry reprotect/deprotect mutations`). The contract tests (stubbed Authority)
  could not show it. Corrected in the Authority (`36c646cb`, `f8fe5417`, `6644d003`, `10b10058`): a value and a selection of the
  same field and group occurrence are one identity class (the binding keeps the original kind; a move to another field or group, any
  other kind change, and a switch other than a selection and its encrypted row stay refused; a legacy snapshot holding one id under
  both kinds fails closed); export binding compares identity classes; at commit, for a protection-migration operation only, the
  converted leaf of the other kind in the matching direction is not a removal. Authority tests 2487 (0 failed); each new test failed
  before its correction (identity, export binding, Prepare and Commit end to end).
- Fresh-context AI reviews (Claude Code subagents; not independent human review): of `36c646cb` — no blocking, one material (export
  binding compared raw kind codes, so a migrated dropdown failed every export) and two minors, corrected in `f8fe5417`; of `f8fe5417`
  and of `6644d003` — no blocking or material finding; the direction check suggested for `6644d003` was applied in `10b10058`.
- At the final head `10b10058` (images rebuilt): `FieldProtectionDowngradeTests` `20261130-085019-67d68ccc` 9/9,
  `FieldProtectionMigrationTests` `20261130-085424-92756eff` 9/9, `SearchAccessItemIdentityTests` `20261130-085848-9ab8f32d`,
  `C12ExportArtifactTests` `20261130-085911-010b1d8e` passed; at `f8fe5417` also `ContributorWriteTests` `20261130-083251-b2fc78bf`
  and `OptionAvailabilityCorrectionTests` `20261130-083351-10af1db9`. Architecture tests 239/239; strict specification validation passed.
- Remaining minors (recorded, not changed): the selection/encrypted pair check does not read the encrypted row's logical type; a legacy
  record holding one id under both kinds blocks its field's migration until repaired (runbook item, C16); **a multi-select dropdown's
  protection migration is still refused before commit (`REPROTECT_ITEM_REMOVED`: several selections cannot pair with one encrypted
  row) — a pre-existing limitation, fail closed, assigned to C16**; the export test covers one direction (the code is symmetric).

**Prepared, not run (shared stack in use; release-testing authorization per C-131):** Stage B
`OptionAvailabilityCorrectionTests` (new, group `records-lifecycle`, 2 tests: owner save/submit/restore and refusal shape;
share editor), `FieldProtectionDowngradeTests.ReleasingADropdownWhoseRecordHoldsADeactivatedOptionCompletesAndKeepsTheStoredOption`,
`FieldProtectionMigrationTests.StrengtheningADropdownWhoseRecordHoldsADeactivatedOptionCompletesAndKeepsTheStoredOption`;
regressions `DropdownTests`, `ContributorWriteTests`, `RecordRestoreTests`, `RecordLifecycleTests`, `RulesTests`,
`RepeatingGroupsTests`, `DesignerTests`.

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
  - designer-deactivated options at the dry run and at execution (§4G organization policies: C14).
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

**Prerequisites (§9.2):**
- DOC-MO1: integrated before C13 document import is integrated.
- OPT-4G1: closed for the suspected gap (no defect; §4G organization policies are C14 scope).

**Production and later milestones:**
- **PRD-3:** custody of `import-staging` and `import-duplicate-mac`, and cross-installation seal trust.
- **PRD-1:** passkey step-up.
- **PB-10:** a residency row for the `imports/` staging prefix.
- **PB-09:** throughput of batches, validation and pacing at staging scale.
- **PB-12:** evidence.
- **The PB-13 production gate:** stays open (C17, PB13-28).
- **C16:** retention of job metadata and the duplicate ledger, and Authority-side abandonment of registrations that were never committed.
- **C17** (OD-C13-5 A): `MigrationPackage`, `FullTenantAuthorized`, form-definition and selected-historical-version import, record
  histories, cross-organization migration. PB-13 production-gate obligations (ADR-PB-013 line 16, STD line 21).
- **C14:** §4G organization option availability policies (D8-9); imports then use the same validator hook.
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

A second focused review of the amended design followed (§15).

## 15. Second focused AI design review (C-215; one Claude Code subagent, fresh read-only context; not independent human review)

The review checked the design amended for the owner decisions against the code at `6c0f6615`. It found 1 blocking, 6 material and
7 minor findings and no authorization bypass or ownership escalation path (the `RegisterRecord` planner checks `CanCreateRecord`,
parent ownership and team membership and is reused unchanged). All were confirmed and corrected:

| # | Severity | Finding | Correction |
|---|---|---|---|
| B1 | Blocking | The mapping, presets, exclusions, owner, parent and form were not bound at execution: the dry-run digest was not recomputed and the "row-content digest" was undefined, so a BusinessDb rewrite of the mapping would store values against what was approved | Item candidate digest defined (keyed, over the canonical mapped candidate); dry-run and item digests recomputed every step; the batch command checks digest, record id, form, owner and parent, plus its own liveness and permission checks (§3.4, §3.5, AC-C13-23) |
| M1 | Material | A fixed batch idempotency key replays an Authority refusal forever | Attempt number in the key; idempotency from "already registered under this authorization" (§3.6) |
| M2 | Material | Batching registered items before validating them | Validation before batching; failures never registered (§3.5) |
| M3 | Material | Documents had no deterministic identity, Authority evidence or chain rule | Seed-derived Begin/Commit keys, bound document entries, evidence of committed versions, resume rule, chain stop on rejection (§3.8, AC-C13-09) |
| M4 | Material | Archive fidelity overstated (status lost; ambiguous relationship lists) | Draft creation stated (I-10), PB13-14 partly met, `AMBIGUOUS_RELATIONSHIP` row error (§3.10) |
| M5 | Material | Re-upload detection keyed with a per-job seed cannot match across jobs | Organization `import-duplicate-mac` key and its sealed key table (§3.3, §3.9, §5) |
| M6 | Material | §4G still claimed as enforced in three places | Reworded; the CLAUDE.md §4G import obligation is unmet until C14 (§2, §3.5, §12) |
| m1 | Minor | Guard actor and evidence attribution; document commits not Authority-bound | Guard requires the importer and records the authorization on the first head; `ChangedOutsideImport`; AC-C13-14 states the business-side document check (§3.4, §3.6) |
| m2 | Minor | Missing staged import parts; DOC-MO1 only on its branch | Integrity vs transient handling (§3.8); DOC-MO1 integrates before C13 document import (§9.2, §13) |
| m3 | Minor | Pause statement untested; step numbering; data-error counts | AC-C13-19; numbering; business-derived data-error outcomes labelled (§3.6) |
| m4 | Minor | Another member could re-import a colleague's archive and own the copies | Requester binding, interpretation I-11 (§3.10) |
| m5 | Minor | AAD object kinds and per-use seed labels | Object kind in the staging AAD; HKDF labels per seed use (§3.3, §3.4) |
| m6 | Minor | Orphans cannot be removed before C16; "dry run's throughput" | Stated (§3.6) |
| m7 | Minor | Identity mapping of imported user references | I-12: none in C13; assigned to C17 (§7) |

## 16. C13 implementation (C-218; Development/Test; AI-reviewed only; not accepted; Stage B prepared, not run)

One consolidated branch `c13/import-center`, based on `main` `f97e15f5` (design PR #96 and DOC-MO1 PR #97 integrated). All commits
signed. Nothing here is production evidence, a human review or acceptance.

| Work package | Commits | Content |
|---|---|---|
| WP1 Authority | `2a87d95d`, `6cd3d765` | `record_importer` relation and `import_records` permission; import authorizations (approve, check, rebind, revoke, evidence); batched `RegisterImportedRecords`; first-head content guard; migration `AuthorityC13ImportAuthorizations`; read-only `CheckImportPermission` (§3.14) |
| WP2 intake and dry run | `cd74a8ca`, `e168365e`, `218831a5`, `df5c121c` | `import-staging` / `import-duplicate-mac` purposes; staging envelope; job persistence and guard triggers (migration `BusinessC13ImportJobs`); hardened CSV, JSON and same-organization archive readers (TR39 confusables, ZIP structure checks); mapping; no-write dry run |
| WP3 execution | `df5c121c` | approval with step-up; session-driven leased steps; deterministic ids and document keys; recovery from Authority evidence; sweeper and crypto-erase; audit and three notification kinds |
| Contracts | `5a58163e`, `19cb5f20`, `5b47c483` | OpenAPI and generated client; notification `importJobId`; saved mapping on job reads; `retryAfterMilliseconds` |
| WP4 frontend | `e0445528`, `ce379156` | PG-076 Import Center (`/app/imports/new`), import cards on PG-026, record-importers card, notifications; PG-076 registered (it was unassigned) |
| Review corrections | `824cedb0`, `5b47c483` | §16.2 |
| CodeQL remediation | this commit | PR #99 hosted CodeQL `cs/user-controlled-bypass` (high) at `ImportAuthorizationService.GetEvidenceAsync`: a request value selected the lookup (authorization id or job id). Fixed by code change, not dismissed (C-168 precedent): evidence is always found by job (one authorization per job, unique on organization and job); the business compares the returned authorization id with the bound one; private contract `ImportEvidenceRequest` loses `import_authorization_id`. The re-run still flagged the paging check that preceded the requester check; paging is now validated after the authorization and requester checks (PR #88 precedent). Gate rerun: .NET 4,198/4,198, vitest 807, strict validation |

### 16.1 Reuse and extension

Reused without a generic framework: the C12 job pattern (session-driven leased steps, advisory-lock open-job limit, sweeper, envelope v2,
runner modelled on the export runner), the existing create-record and upload-session paths (scanning, encryption, integrity manifests,
DOC-MO1 classification extended to the `imports/` prefix), the canonical audit catalogue, notifications and the request coordinator.
Extended: `CandidateBuilder` (validate without sealing), `CreateFormRecordHandler.CreateImportedAsync`, the upload-manager chunk reader
export, the record-importers card next to record exporters. Clarifications and deviations: §3.14.

### 16.2 Focused AI implementation reviews (Claude Code subagents, fresh read-only context; not independent human review)

| Review | Range | Result | Disposition |
|---|---|---|---|
| First | `f97e15f5..5ddc09d6` (WP1–WP3) | 1 blocking (evidence requests carried both identifiers; every step refused by the real Authority, masked by a lenient test fake), 8 material (false integrity incidents from the live duplicate ledger; document-phase livelock; resume not from Authority evidence; archive bytes not verified before rows; whole-version buffering; stuck jobs on per-item refusals; expired sessions reported as rejected; no pacing), 10 minor | all corrected in `824cedb0` except m7 (no rotation operation: the design requires detection across retained versions, which exists); the test fake now enforces the real Authority's validation |
| Second | `5ddc09d6..19cb5f20` (fixes, WP4, follow-up) | 0 blocking, 3 material (a 423 in the document path did not end the job; a duplicate after a crash between the record create and the ledger write; the e2e partial job could not reach PartiallyCompleted), 7 backend and 10 frontend minor | corrected in `5b47c483`; f5 recorded as deviations (§3.14); residual: a job cancelled or expired between such a crash and its next step is not backfilled (§3.14) |

### 16.3 Verification (final CI-equivalent checkpoint at `5b47c483`)

- `dotnet build EnterpriseForms.All.slnx`: 0 warnings, 0 errors.
- `scripts/ci/run_dotnet_tests.py`: 4,421 total, 4,198 executed and passed, 0 failed, 223 authorized skips (Authority 2,318; contract
  1,533; architecture 251; integrity 73; platform console 23). C13 contract classes 206/206; Authority import tests 45/45. The
  previously flaky `IndexedFieldSearchEngineTests` did not fail.
- `npm run check`: lint, typecheck, build, vitest 98 files / 807 tests.
- `validate-specifications.py --strict`: pass (76 owned pages).
- Not executed: the migrations' trigger SQL against PostgreSQL (source-text and C# tests only), every C13 Stage B class, the Playwright
  spec, Azure, production.

### 16.4 Acceptance criteria to tests (contract classes: J `C13ImportJobTests`, A `C13ImportArchiveTests`, R `C13ImportSourceReaderTests`, C `C13ImportStagingCipherTests`, F1 `C13ImportReviewFixTests`, F2 `C13ImportSecondReviewTests`, M `C13ImportSavedMappingTests`; Authority `ImportAuthorizationServiceTests`, `RegisterImportedRecordsTests`, `RecordImportersCommandTests`, `ImportPermissionCheckTests`)

| AC | Contract and unit evidence | Prepared Stage B (not run) |
|---|---|---|
| 01 | J dry run writes only §3.5; repeatable | DryRun `TheDryRunWritesNothingOutsideSection35` |
| 02 | J malformed sources, limits, confusables; R | HostileInput `MalformedOrSpoofedSourcesAreRefusedWhole…`, `ASourceOverTheItemLimitIsRefusedWhole` |
| 03 | J unknown source keys; A fields not in the target version | — |
| 04 | J another user's or organization's job; A; R | Authorization `AnotherOrganizationsJobIsOneNotFound` |
| 05 | J owner, team and role columns; team owner only for members | Authorization `ForgedOwnerColumnsAreIgnored…` |
| 06 | J crash between registration and commit, after commit, refused batch; F1 per-batch attempts | ExecutionRecovery `AnAuthorityOutagePausesRetryably…` |
| 07 | J parents before children | ExecutionRecovery `AnImportCompletesWithOneRegistrationCommandPerBatch…` |
| 08 | J infected source; A rejected version; R | HostileInput `AnInfectedSourceIsRejectedByTheRealScanner` |
| 09 | A round trip, replayed document steps; F1 resume from Authority evidence, hostile upload-session rewrite | ArchiveAndDocument `ASameOrganizationRoundTrip…` |
| 10 | J explicit duplicate choice, re-upload, MAC versions; F1 ledger after approval; F2 backfill after a crash | AuditAndDuplicate `DuplicatesNeedAnExplicitChoice…` |
| 11 | J cancellation after partial success; F1 document incompleteness | ExecutionRecovery `CancellationAtAnItemBoundary…` |
| 12 | J repeatable dry run, step-up approval, re-pointed authorization; F1 approval recheck | DryRun `AStaleDryRunAndAnotherJobsApprovalCannotImport` |
| 13 | J without the import permission; Authority `ImportPermissionCheckTests`, `RecordImportersCommandTests` (self-grant) | Authorization `WithoutTheImportPermission…`, `SelfGrantAndTeamSubjectsAreRefused` |
| 14 | J revocation, registered record without content, republication, outage | ExecutionRecovery `RevocationTeamRemovalSignOutAndRepublication…` |
| 15 | A mismatching bytes, other organization; F1 dry-run archive hashing; R | ArchiveAndDocument `AnArchiveWithATamperedEntry…`, `AnotherOrganizationsArchiveIsRefused` |
| 16 | J preset rewrite, re-pointed authorization, rewritten outcomes; F2 layout digest rewrite, creation fingerprint, missing parent | HostileDatabase `ARewriteAfterApproval…`, `ARePointedAuthorizationId…`, `TheRuntimeRoleAndTheGuardTriggers…` |
| 17 | J one lease per job, open-job limit; F1 pacing | ExecutionRecovery `TwoTabsShareOneLease…` |
| 18 | J every lifecycle step audited, no values | AuditAndDuplicate `EveryLifecycleEventIsAudited…`, HostileInput `FormulaPayloadsAreNeverEchoed…` |
| 19 | vitest (keyboard, roles, focus return, independent refresh, organization-keyed queries, pause statement) | Playwright `e2e/c13-pages.spec.ts` (axe at 320/768/1440 px and 200%/400% zoom, live states); manual NVDA/VoiceOver stays C19 |
| 20 | J ciphertext at rest; C purpose separation; M saved mapping without source text | ArchiveAndDocument `RawStagingBlobsAreCiphertext` |
| 21 | J deactivated options | DryRun `ADeactivatedOptionIsARowError…` |
| 22 | J crash between registration and commit | ExecutionRecovery `AnAuthorityOutagePausesRetryably…` |
| 23 | J mapping rewrite after approval | HostileDatabase `ARewriteAfterApproval…` |

### 16.5 Stage B coverage (group `imports` in `stage-b-groups.json`; built, never run; C-131)

Seven classes, 25 tests, harness `Harness/C13ImportHarness.cs`: `C13ImportDryRunTests` (3), `C13ImportAuthorizationTests` (4),
`C13ImportExecutionRecoveryTests` (5), `C13ImportHostileInputTests` (4), `C13ImportArchiveAndDocumentTests` (4),
`C13ImportHostileDatabaseTests` (3), `C13ImportAuditAndDuplicateTests` (2); Playwright `e2e/c13-pages.spec.ts` (7 tests). Some
assertions name Authority tables and columns not checked against a live stack; a correction pass is expected when Stage B is
authorized. Running them requires release-testing authorization on a fresh isolated stack.

### 16.6 Outstanding (not done; not claimed)

Owner review and formal acceptance; C13 focused Stage B and the Playwright run; execution of the migrations against PostgreSQL;
manual screen-reader review (C19); the §3.14 deviations and the backfill residual for owner decision; staging/production evidence
(PB-09 throughput of pacing, PB-10 residency, PB-12); MigrationPackage and form-definition import (C17, OD-C13-5).

## 17. Focused verification (C-220; owner authorization of 2026-11-29; Development/Test; AI review only; not acceptance)

Executed on `c13/import-center` (PR #99, not merged) from `bbd0f577` to the final head `c05f2f56`, on fresh isolated
`enterpriseforms-sectest` stacks with the real Authority, SpiceDB, Vault Transit, Azurite, the real scanner and PostgreSQL. All commits
signed. Nothing here is staging or production evidence, an independent human review or acceptance. The §16 record is not rewritten; the
status header of `tests/integration/EnterpriseForms.StageBTests/Tests/C13_STAGE_B_COVERAGE.md` ("prepared, not run") predates these runs
and was not edited in this records commit.

### 17.1 Owner decisions applied (this assignment)

- **C12-VF1** (C-219; C12 WP-0 §20.2). R3: the substitute (a download authorization used from the same person's assertion naming another
  organization, refused) is approved within its tested scope only; an actual organization switch during a download was not tested and the
  switching test is a mandatory MO-2 acceptance criterion. F1 (account menu at 400% zoom) corrected in `cba6424a`, F2 (stale record
  overview) in `ae182c4b`, review corrections `b23ff073`. PR #98 merged into `main` as `577f781b`, pinned to its head `c88196d5` (tree
  identical; tag `archive/c12-vf1-final-head-c88196d5`), and merged into this branch at `bbd0f577`. C12 formal acceptance remains pending;
  the R4 retryable `Failed` card is an open decision (§17.2).
- **The four deviation dispositions of 2026-11-29** (§3.14):

| # | Owner decision | Change | Verification |
|---|---|---|---|
| 1 | Read-only `CheckImportPermission` Authority route: approved, subject to verification | `c70a2595` (verification tests; no product change) | Authority `ImportPermissionCheckTests`; Stage B `AuthorityContract.TheReadOnlyImportPermissionCheckBindsThePrincipalAnswersEveryRefusalAlikeAndRecordsNothing` (one indistinguishable 403 in every request position, `ACTOR_NOT_BOUND`, no write and no revision change, the approval re-evaluates) |
| 2 | PG-076 lists the forms the person can create records in; the import permission stays enforced server-side | `ab6feadf` (copy and contract test) | contract `C13ImportJobTests.Ac13CreatingRecordsWithoutTheImportPermissionIsRefusedAtEveryImportStep`; Stage B `Authorization.RecordCreationWithoutTheImportPermissionIsRefusedAtEveryImportStep` (5 rows: creation, source completion, dry run, approval, step); Playwright PG-076 copy |
| 3 | Owner picker limited to the importer's active teams (narrow correction) | `7bb87eb1` (`GET /api/v1/teams/mine`) | contract `C13ImportOwnerTeamsTests`; Stage B `Authorization.TheOwnerPickerListsOnlyTheImportersActiveTeamsAndTheAuthorityStillValidatesTheOwner` (the Authority still refuses a foreign or left team) |
| 4 | Duplicate-ledger residual: **not accepted, corrected** | `d93e13e5` (stored MACs at approval; migration `BusinessC13ImportLedgerEvidence`), then the further corrections `4cb8b9ab` (ledger review M1–M3), `bf2abf66` (late outcome reconciliation), `875e3bea`, `cfe667a4`, `a0ff7774`, `7ac83f9b`, `bb9008d4`, `dff4bc6d`, `577ed445`, `c05f2f56` (§3.14, §17.7) | Stage B `LedgerEvidence`, `CrashRecovery`, `DuplicateLedgerReview`, `LateOutcomeReconciliation`, `HostileDatabase`, `Migration` (§17.4) |

Stage B alignment (test-only) commits: `deaf68d5`, `c9d25f2f`, `329cb582`, `84573de9`, `97d8f7e6`. Product defect found by Stage B:
`c7da237d` (§17.4).

### 17.2 Outstanding owner decisions

| Item | Requirement / source | Current behaviour | Classification | Recommendation | Estimate (fix + verify) | Blocks C13 |
|---|---|---|---|---|---|---|
| OPT-4G1-1 off-layout Carry revalidation | CLAUDE.md §4G ("values hidden outside the effective edit scope do not unexpectedly block saving"), scenario 5; §9.2 | `CandidateBuilder.Carry` revalidates off-layout values; a deactivated option in an invisible field blocks every update, submit and restore of that record | confirmed defect (liveness; fails closed, no bypass) | narrow correction PR (record update scope) | 45–90 min | no (a create carries no stored values) |
| OPT-4G1-2 contributor path | §4G ("Block the save … even when the user changed only another field", stated for tenant-disabled options) | the shared contributor path does not block an unchanged deactivated value in its editable scope | defect if the §4G rule applies to designer deactivation; otherwise an interpretation for the owner | owner confirms the rule applies to designer-deactivated options, then correct with item 1 | 30–60 min | no |
| OPT-4G1-3 error detail | §4G ("structured validation error with field path, historical option ID, and reason") | the error carries the field key, not the historical option id | missing requirement (contract detail) | correct with item 1 (additive Problem Details extension) | 15–30 min | no |
| OPT-4G1-4 protection-migration stall | §4C.2 (resumable migration); G19 | a possible decrypt-direction migration stall on a deactivated option; not verified | unverified potential defect | targeted verification test; fix only if confirmed | 30–60 min | no |
| I-10 Draft | ADR-PB-013 fidelity; §3.10 | imports create `Draft`; the source status is not reproduced | interpretation | approve (keeps submit validation and workflow authority) | 0 | no |
| I-11 requester-only archives | §3.10; OD-C13-9 | a signed archive is importable only by its export requester | interpretation (conservative) | approve | 0 | no |
| I-12 no user-reference mapping | ADR-PB-013 ("imported user references must be mapped to trusted identities") | every owner, team, share and role column can only be ignored; mapping assigned to C17 | interpretation and production dependency | approve for C13; keep the PB-13 production obligation on C17 | 0 | no (the PB-13 production gate: yes) |
| R4 retryable `Failed` card (C12) | C12 WP-0 §20 R4; the owner's "failure presentation" | the integrity `Failed` card is reached by a hostile superuser delete; the retryable `Failed` (5 consecutive transient failures) is not covered | test-approach interpretation and coverage gap | accept hostile SQL for the integrity `Failed` card (that is how it occurs); add the retryable `Failed` card through a controlled outage | 30–45 min | no (a C12 acceptance item) |
| DOC-MO1 residual: no Authority record quarantine | CLAUDE.md §4R.3 ("Missing bytes => quarantine the affected record"); §4L.5 | refusal plus a deduplicated integrity incident; other record content stays readable; the document stays listed | production dependency (G14 recovery control plane) | keep open on G14; no business-API quarantine command | n/a (G14) | no (C13 resume uses Authority evidence, not blob presence) |

Residuals recorded in §3.14 by the review rounds that remain open (no code change; for the owner):
- ledger correction: a stored MAC rewritten **after** its item committed is not detected by the cleanup paths, which do not read the source
  (a removed or added MAC is detected through `approved_keyed_item_count`); ledger review minor (6): jobs approved before
  `BusinessC13ImportLedgerEvidence` fail with a false-positive incident (undeployed branch);
- late outcome reconciliation: the runtime role can still write a plausible correction or a non-`Committed` row outcome of a terminal job
  (business rows are display hints; Authority evidence stays the authority);
- third review minor 10 (a) and (b), fifth review "Availability": an unreconciled job, or a non-yield data error of an open or unreconciled
  import, keeps blocking its source keys (fail closed, availability only; operator resolution in C16); a SQL-capable BusinessDb attacker can
  block keys with planted rows (availability only);
- sixth review: a rewrite of the job's `tenant_id` leaves the real authorization live until the Authority's own expiry (C-221: proved
  availability and detection only, holder semantics corrected, §18.3 b);
- seventh review: a rewrite of the authorization id, the approval time and the state leaves no business trace (Authority expiry bounds it);
  an integrity stop whose revocation is never answered stays in the sweeper's queue; an Authority approval answered but not bound stays live
  until its expiry; F7 b: a hostile database can choose the revocation reason label of a terminal job (never `COMPLETED`) — superseded by C-226 (§18.12);
- final review: F2 (a job partially completed only because an older Authority omits the approved document counts is not raised to
  `Completed` afterwards); F8 second item (an evidence outage after a cancellation's answered revocation ends the job through a later
  path, not as `Cancelled`); stops and expiries deferred by F1 repeat until the evidence is readable;
- §16.2 m7: no MAC key rotation operation (detection across retained versions exists).

### 17.3 Real PostgreSQL migration verification

The migrations' SQL, which §16.3 recorded as not executed, ran against real PostgreSQL in every focused run; at `c05f2f56`:
`C13ImportMigrationTests` run `20261130-032639-e294291c` and `C13ImportUpgradeTests` run `20261130-041458-de88ad0b`, both passed.

- **Migrations:** business `20261129200000_BusinessC13ImportJobs` and `20261130004939_BusinessC13ImportLedgerEvidence`; Authority
  `20261129173220_AuthorityC13ImportAuthorizations`.
- **`C13ImportMigrationTests`** asserts the migration histories (`public."__EFMigrationsHistory"`, `authority.ef_migrations_history`);
  tables, column types, nullability and defaults; the exact per-table constraint, index, trigger and runtime UPDATE-grant lists; functions;
  the guard triggers as the runtime role (`business_api_runtime`, `authority_runtime`) and as the attacker, with their exact refusal codes
  (set-once MAC and markers, forward-only attempts, the frozen approval binding including `valid_item_count` and
  `approved_keyed_item_count`, MAC clearing only on a not-committed row of a terminal, erased, reconciled job, the evidence-direction count
  correction bounded by `valid_item_count`, `Committed` rows final); and the Authority's write-once import evidence.
- **`C13ImportUpgradeTests`** builds images from `f97e15f5` in a temporary worktree, migrates scratch databases with them, upgrades them
  with the branch images (two business migrations, one Authority migration) and asserts that the upgraded import schema equals the fresh
  one object by object. Schema only: no pre-C13 rows are seeded.
- **In-place edits:** `BusinessC13ImportLedgerEvidence` is unmerged and was edited in place (third review minor 9, fourth review F4, fifth
  review F4-1). A development or sectest database migrated with an earlier version must be recreated (`down -v`); the upgrade path from
  `main` is unaffected.

### 17.4 Focused Stage B (group `imports`, 15 classes; under the owner authorization of 2026-11-29; C-131)

Final run at `c05f2f56` on a fresh stack: **all 15 classes passed.**

| Order | Class | Run id | Result |
|---|---|---|---|
| 1 | `C13ImportMigrationTests` | `20261130-032639-e294291c` | passed |
| 2 | `C13ImportAuthorityContractTests` | `20261130-032916-d7a8e9b5` | passed |
| 3 | `C13ImportDryRunTests` | `20261130-033133-9656a775` | passed |
| 4 | `C13ImportAuthorizationTests` | `20261130-033359-540d7326` | passed |
| 5 | `C13ImportHostileInputTests` | `20261130-033540-1b8d8cb2` | passed |
| 6 | `C13ImportHostileDatabaseTests` | `20261130-033703-44d3fe19` | passed |
| 7 | `C13ImportExecutionRecoveryTests` | `20261130-033911-df31b6de` | passed |
| 8 | `C13ImportConcurrencyAndPacingTests` | `20261130-034040-41c4ed14` | passed |
| 9 | `C13ImportArchiveAndDocumentTests` | `20261130-034131-2b638122` | passed |
| 10 | `C13ImportAuditAndDuplicateTests` | `20261130-034411-1fdf8932` | passed |
| 11 | `C13ImportLedgerEvidenceTests` | `20261130-034442-a82f4e15` | passed |
| 12 | `C13ImportDuplicateLedgerReviewTests` | `20261130-034953-93896d09` | passed |
| 13 | `C13ImportLateOutcomeReconciliationTests` | `20261130-035758-2efc0df3` | passed |
| 14 | `C13ImportCrashRecoveryTests` | `20261130-040738-07bdcdc2` | passed |
| 15 | `C13ImportUpgradeTests` | `20261130-041458-de88ad0b` | passed |

Earlier runs:
- **Early probe at `f62cb1c9`** (a signed merge of `84573de9` and `main` `577f781b` in a run worktree): Migration
  `20261129-221835-2e68b914` 2/5, AuthorityContract `20261129-222016-91d1760e` 0/4, DryRun `20261129-222116-7913c524` 0/8. Causes: the
  import endpoints took the caller's context through `BusinessAuthentication.RequireContext` and not the Testing-only IX-4
  `SearchTestingSession` hook used by the export endpoints, so every Stage B call was `IMPORT_SESSION_INVALID` (test enablement corrected
  in `875e3bea`, Testing environment only, architecture test; §3.14); and a `"char"` concatenation in the test's SQL (test defect).
- **Run 1 at `bbd0f577`:** 7 of 15 classes passed (AuthorityContract `20261129-224114-8f8a61f0`, Authorization `-224541-a200314d`,
  HostileDatabase `-224852-e90617c9`, ConcurrencyAndPacing `-225239-7a2280f7`, AuditAndDuplicate `-225640-cbc23a83`, CrashRecovery
  `-230904-193fdc55`, Upgrade `-231646-f033b643`); 8 classes failed with 19 tests (Migration `-223929-c0ac7a17`, DryRun
  `-224321-e1e9f969`, HostileInput `-224729-2241d9cf`, ExecutionRecovery `-225106-f91a2579`, ArchiveAndDocument `-225335-370380eb`,
  LedgerEvidence `-225724-87164cde`, DuplicateLedgerReview `-225851-2fdb8a33`, LateOutcome `-230551-0503a1bc`). Triage: **1 product
  defect** (a signed archive whose entries were consistently reordered was accepted, against AC-C13-15; corrected in `c7da237d`, the
  entry order is bound to the signed manifest), **13 test or harness defects** (corrected in `97d8f7e6`) and **5 cascade failures**. The
  failing classes then passed when re-run individually.
- **Runs 2–4, all 15 classes passed:** at `cfe667a4` (`20261130-002130-c931466e` … `20261130-011320-525c4cbf`), at `7ac83f9b`
  (`20261130-011844-2d496806` … `20261130-021028-db5f6b75`) and at `dff4bc6d` (`20261130-022558-52e045ff` …
  `20261130-031850-025d1b62`), each on a fresh stack (first and last run ids shown).

### 17.5 Regression classes

Run at `f62cb1c9` (`84573de9` plus `main` `577f781b`), **not at the final head**; product commits after it (`875e3bea` … `c05f2f56`,
`c7da237d`) were not re-run against these classes. All passed:

| Class | Run id |
|---|---|
| `DocumentTests` | `20261129-215326-7102824f` |
| `DocumentEncryptionAuditTests` | `20261129-215427-eaf09687` |
| `DocMo1MissingObjectStageBTests` | `20261129-215549-9c5b9bfd` |
| `C10DownloadRecheckTests` | `20261129-215728-95d68314` |
| `RecordCreationIdempotencyTests` | `20261129-220001-882f0dbc` |
| `ParentChildTests` | `20261129-220256-6e3e9f1c` |
| `C10ShareLifecycleTests` | `20261129-220327-7096ed28` |
| `C11NotificationTests` | `20261129-220857-b8e95c61` |
| `C12ExportArtifactTests` | `20261129-220935-d2f093ce` |
| `FormVersionPublicationBarrierTests` | `20261129-221613-65d45491` |

`FieldSearchExecutionTests`, named in §12 (revision behaviour under batching), is not among the recorded runs.

### 17.6 Playwright

`src/frontend/e2e/c13-pages.spec.ts` **16/16 passed at `c05f2f56`** (3.0 min); also 16/16 at `dff4bc6d` (2.7 min). At `7ac83f9b` 12
passed, 1 failed (the Running test met a blank page at `/login`, a Vite infrastructure failure; it passed in both later runs) and 3 did not
run (serial). Checked: axe (WCAG 2.0/2.1/2.2 A and AA tags) at 320, 768 and 1440 px and at 640 and 320 px for a 1280 px window zoomed to
200% and 400%, on PG-076 start, Draft, DryRunReady, ReviewRequired, Paused (approved in another session), Running, PartiallyCompleted,
Completed, Failed and Cancelled, and the PG-026 import cards of two importers; the statement that processing pauses when every tab is
closed; keyboard operation of the approval (step-up checkbox); one card refreshing on its own; focus after cancel. Not covered: a `Stale`
state page; no stale cross-tenant data (vitest, organization-keyed queries). Manual NVDA and VoiceOver review remains C19.

### 17.7 AI reviews (Claude Code subagents with fresh, read-only context; not independent human review)

| Round | Commit(s) reviewed | Blocking / material / minor | Corrected in |
|---|---|---|---|
| First (C-218, §16.2) | `f97e15f5..5ddc09d6` | 1 / 8 / 10 | `824cedb0` |
| Second (C-218, §16.2) | `5ddc09d6..19cb5f20` | 0 / 3 / 17 (7 backend, 10 frontend) | `5b47c483` |
| Deviation corrections (unnumbered, §3.14 "AI review of the duplicate-ledger correction") | `c70a2595`, `ab6feadf`, `7bb87eb1`, `d93e13e5` | 0 / 3 / 8 | `4cb8b9ab` |
| Third | `4cb8b9ab`, `bf2abf66` | 0 / 3 / 10 | `875e3bea` |
| Fourth | `875e3bea` | 0 / 1 / 6 | `cfe667a4` |
| Fifth | `c7da237d`, `cfe667a4` | 0 / 0 / 7 (one minor, F1-4, verified real) | `a0ff7774`, follow-up `7ac83f9b` |
| Sixth | `a0ff7774`, `7ac83f9b` | 0 / 1 / 6 | `bb9008d4` |
| Seventh | `bb9008d4` | 0 / 1 / 6 | `dff4bc6d` |
| Eighth | `dff4bc6d` | 0 / 1 / 6 | `577ed445` |
| Ninth (final) | `577ed445` | 0 / 1 / 7 | `c05f2f56` |

Reviews of the fourth to ninth rounds ran on fix worktrees; the reviewed and corrected commits were cherry-picked with new hashes, shown
here as on the branch. No review found an authorization bypass. Ten reviews in total: nine numbered rounds and the unnumbered review of
the deviation corrections; eight of them in this assignment. The review loop was stopped after the ninth round by decision: its material
finding and the minors listed in §3.14 were corrected in `c05f2f56`, F2 and the second item of F8 are recorded residuals (§17.2), and
`c05f2f56` itself was not reviewed again (it was verified by Stage B and Playwright, §17.4, §17.6).

### 17.8 AC-C13-01…23 evidence reconciliation

*Superseded for the result column by §18.7 (C-221); the twelve partially verified criteria are reconciled element by element in §18.5.*

Tested commit for every row: `c05f2f56` (Stage B run ids from §17.4, Playwright §17.6). Contract evidence: §16.4 letters (J, A, R, C, F1,
F2, M) and the later review classes (`C13ImportLedgerReviewTests`, `C13ImportLateReconcileTests`, `C13ImportThirdReviewTests` …
`C13ImportFinalReviewTests`, `C13ImportOwnerTeamsTests`). **Passed** means every clause of the criterion was exercised end to end in Stage
B or Playwright (sub-cases that remain contract-only are listed as limitations); **Partially verified** means at least one clause was not
exercised end to end.

| AC | Required verification | Evidence (contract; Stage B or Playwright) | Run id(s) | Result | Remaining limitation |
|---|---|---|---|---|---|
| 01 | Before/after comparison of every store of §3.5 | J; `DryRun.TheDryRunWritesNothingProhibited…` (21 business and 8 Authority tables, revision, notifications, audits, staging only under `imports/`, repeated dry run), `ADuplicateDetectingDryRunWritesNoLedgerOrMacKey…` | `20261130-033133-9656a775` | Passed | SpiceDB compared through its source, the Authority's `authority_relationship_edges`; search-index writes through their prerequisites (no content head, record or security command) |
| 02 | Malformed, oversized, over-nested, duplicate keys and headers, spoofing; no partial dry run | J, R; `HostileInput.MalformedOrSpoofed…` (8 rows), `InvalidUtf8AndUnsupportedFormats…`, `EverySection311Limit…` | `20261130-033540-1b8d8cb2` | Passed | JSON token limit (5 M), archive entry count (10,000), documents per record (100), the 2 GiB archive and the scanner's 600M limit are contract/unit-tested only (cost) |
| 03 | Unknown fields and classification claims; current policy, no downgrade | J, A; `Authorization.FieldRestrictionsUnknownKeysAndSourceClaimsAreRefusedExcludedOrIgnored` | `20261130-033359-540d7326` | Passed | — |
| 04 | Cross-tenant ids; another organization's archive | J, A, R; `Authorization.CrossTenantTeamsAndFormsConferNothing`, `AnotherOrganizationsJobIsOneNotFound`; `ArchiveAndDocument.AnotherOrganizationsOrAnotherUsersArchiveIsRefused` | `20261130-033359-540d7326`, `20261130-034131-2b638122` | Passed | — |
| 05 | Forged owner, permission and role columns; owner is the importer or the importer's team | J, `C13ImportOwnerTeamsTests`; `Authorization.ForgedOwnerColumnsAreRefusedOrIgnored…`, `TheOwnerPickerListsOnlyTheImportersActiveTeams…` | `20261130-033359-540d7326` | Passed | a deactivated team is contract-tested only (no deactivation route in the harness) |
| 06 | Crash after a batch, between registration and commit, during a batch; replay with another composition | J, F1, F2; `CrashRecovery.ACrashInTheMiddleOfABatch…` (2 rows), `ACrashBetweenARecordCommitAndItsLedgerEntry…` (3 rows); `LedgerEvidence.ALostLedgerEntry…` (5 rows); `AuthorityContract.TheRegistrationCommand…ReplaysADifferentCompositionIdempotently`; `ExecutionRecovery.AnAuthorityOutage…` | `20261130-040738-07bdcdc2`, `20261130-034442-a82f4e15`, `20261130-032916-d7a8e9b5`, `20261130-033911-df31b6de` | Passed | a crash inside the Authority's batch command (between its journal and its response) is not injectable from the business side |
| 07 | Valid tree, parent first; cycles, double parents and unrelated forms refused | J, R; `Authorization.EveryChildFormNeedsTheImportPermissionAndATreeImportsParentsBeforeChildren` (commit order, separate registration commands, links; an unrelated relationship key is a row error) | `20261130-033359-540d7326` | Partially verified | cycles and double parents cannot be expressed in nested JSON and are archive-reader unit tests only |
| 08 | Scanning; a malware document never visible; bomb and traversal refused; over-limit document refused | J, A, R; `HostileInput.AnInfectedSourceIsRejectedByTheRealScanner`; `ArchiveAndDocument.AnUnchangedRebuild…` (traversal, deflate, nested), `DocumentLimitsOfTheTargetVersionAreRowErrorsAtTheDryRun` | `20261130-033540-1b8d8cb2`, `20261130-034131-2b638122` | Partially verified | a malware (EICAR) document inside a signed archive is not executed: the stack signs only its own exports, the upload path rejects EICAR before export, and forging needs the Authority's export key; the scanner's 600M limit is not exercised |
| 09 | `document` encryption, versions in order, deterministic keys, resume from evidence, a rejected version stops its chain, authorized download, `Draft` | A, F1; `ArchiveAndDocument.ASameOrganizationRoundTrip…`, `DocumentsResumeFromAuthorityEvidence…`, `ALargeDocumentIsTransferredInBoundedChunks…`, `StagingIsCiphertext…`, `APartialProjectionArchive…` | `20261130-034131-2b638122` | Partially verified | a rejected version stopping its chain needs a malware version (see 08); repeating groups are absent from the Stage B Accused workspace; PB13-14 met for values, child lists and document versions only (I-10) |
| 10 | Explicit recorded duplicate choice; no silent merge; MAC rotation keeps detection | J, F1, F2, `C13ImportLedgerReviewTests`, `C13ImportThirdReviewTests`; `AuditAndDuplicate.DuplicatesNeedAnExplicitChoiceAndAReUploadIsFlagged`; `DryRun.ADuplicateDetectingDryRun…`, `ATamperedMacKeyFails…`; `CrashRecovery`, `LedgerEvidence`, `DuplicateLedgerReview` | `20261130-034411-1fdf8932`, `20261130-033133-9656a775`, `20261130-040738-07bdcdc2`, `20261130-034442-a82f4e15`, `20261130-034953-93896d09` | Partially verified | no MAC key rotation operation exists (§16.2 m7): detection across retained versions is contract-tested only; a key-provider outage (503 `ENCRYPTION_UNAVAILABLE`) at approval and during cleanup is unreachable on this stack (local keyring; the in-memory Vault serves only the Authority); two open imports racing at the pre-registration check are not forced (contract-tested) |
| 11 | Cancellation after partial success reported from Authority evidence; no rollback claimed | J, F1; `ExecutionRecovery.CancellationAtAnItemBoundary…`; `CrashRecovery`, `LedgerEvidence` (cancel rows); `AuthorityContract` (cancel of an unregistered job) | `20261130-033911-df31b6de`, `20261130-040738-07bdcdc2`, `20261130-034442-a82f4e15`, `20261130-032916-d7a8e9b5` | Passed | — |
| 12 | Stale dry run; expired, revoked or other-job approval; approved items at most once | J, F1; `DryRun.AChangedMapping…`, `ARepublishedFormOrARevokedPermission…`, `AChangedSource…`, `AnApprovalIsBoundOnce…`; `HostileDatabase.ARePointedAuthorizationId…`; `AuthorityContract.AnApprovalReplayWithOtherInputs…` | `20261130-033133-9656a775`, `20261130-033703-44d3fe19`, `20261130-032916-d7a8e9b5` | Partially verified | the Authority's own 24 h approval expiry is not waited for (unit-tested); the expiry exercised is the business sweeper's (`expires_on`; LedgerEvidence and CrashRecovery expiry rows) |
| 13 | Refused without `import_records` or `create_record` (target or child) at creation, dry run and approval; self-grant refused | J; Authority `ImportPermissionCheckTests`, `RecordImportersCommandTests`; `Authorization.WithoutTheImportPermission…`, `RecordCreationWithoutTheImportPermissionIsRefusedAtEveryImportStep` (5 rows), `GrantsNeedASecurityAdministratorWithStepUpAndAreNeverSelfOrTeamGrants`, `EveryChildFormNeedsTheImportPermission…`; `AuthorityContract.TheReadOnlyImportPermissionCheck…` | `20261130-033359-540d7326`, `20261130-033133-9656a775`, `20261130-032916-d7a8e9b5` | Partially verified | indirect self-grant through a team, and `CheckImportPermission`'s 50-form limit and inactive form, are Authority unit-tested only |
| 14 | Revocation, team removal, session end, republication, Authority outage stop the job before the next item, including a registered record's first content commit; later document versions stopped | J; `ExecutionRecovery.RevocationTeamRemovalSignOutAndRepublication…`, `AnAuthorityOutage…`; `DuplicateLedgerReview.ARefusalDuringAKeyedCommit…` (the Authority's first-content guard after revocation) | `20261130-033911-df31b6de`, `20261130-034953-93896d09` | Partially verified | the business-side stop of later document versions (`CheckImport`, Edit check) is not exercised in Stage B; organization switching does not exist (MO-2) |
| 15 | Unknown key, another organization's statement, substituted manifest, missing, extra or reordered entry, tampered bytes refused before any row | A, R; `ArchiveAndDocument.AnUnchangedRebuild…` (substituted statement, forged manifest, altered signature, missing, extra, duplicate and reordered entries, tampered document bytes), `AnotherOrganizations…` | `20261130-034131-2b638122` | Partially verified | an unknown signing key needs a second key pair, not configured on the stack; the reordered-entry case found defect `c7da237d` (corrected) |
| 16 | Hostile BusinessDb rewrites stop the job and create nothing extra; terminal states from Authority evidence | J, F2; `HostileDatabase` (11 bound-input rewrites, re-pointed authorization, forged outcomes, completion and duplicate choice, expanded item set, row index, target version, layout, requester, stored ledger MAC); `LedgerEvidence`; `DryRun` (tampered MAC key); `DuplicateLedgerReview` | `20261130-033703-44d3fe19`, `20261130-034442-a82f4e15`, `20261130-033133-9656a775`, `20261130-034953-93896d09` | Passed | a DBA rewrite of the stored MAC of an already committed row is not detected by the cleanup paths (recorded residual, §17.2) |
| 17 | One lease per job; concurrent jobs; open-job limit | J, F1; `ConcurrencyAndPacing.TwoTabsOnTwoApiInstancesShareOneLease…`, `PacingHoldsAcrossConcurrentJobs…`; `ExecutionRecovery.IndependentJobs…`; `DuplicateLedgerReview` (organization lock) | `20261130-034040-41c4ed14`, `20261130-033911-df31b6de`, `20261130-034953-93896d09` | Passed | — |
| 18 | No values or file names in audit and reports; cells neutralized; every retry, resume, duplicate choice, expiry and erase audited | J; `AuditAndDuplicate.EveryLifecycleEventIsAudited…`, `TheExecutionReportIsAuthoritativePerRow…`; `HostileInput.FormulaPayloads…`; `ArchiveAndDocument` round trip; `CrashRecovery`, `AuthorityContract` (expiry, erase) | `20261130-034411-1fdf8932`, `20261130-033540-1b8d8cb2`, `20261130-034131-2b638122`, `20261130-040738-07bdcdc2`, `20261130-032916-d7a8e9b5` | Partially verified | `IMPORT_RETRIED` needs a stale-revision refusal of a batch, which the stack does not produce on demand |
| 19 | PG-076 and import cards: axe at 320/768/1440 px and 200%/400% zoom in live states, keyboard, independent refresh, no stale cross-tenant data, pause statement | vitest; Playwright `e2e/c13-pages.spec.ts` | Playwright 16/16 at `c05f2f56` (§17.6) | Partially verified | automated axe only; manual NVDA/VoiceOver is C19; no `Stale` state page; no stale cross-tenant data is vitest-only |
| 20 | Importer-only, `no-store`, rechecked report downloads; ciphertext at rest under `import-staging`; no import content in logs | J, C, M; `AuditAndDuplicate.TheExecutionReportIsAuthoritativePerRow…` (no-store, attachment, 404 for others, sign-out, revocation); `ArchiveAndDocument.StagingIsCiphertext…` | `20261130-034411-1fdf8932`, `20261130-034131-2b638122` | Partially verified | logs were not scanned for import content |
| 21 | Inactive options are row errors at dry run and execution, never imported or remapped | J; `DryRun.ADeactivatedOptionIsARowErrorAtTheDryRunAndAPerItemDataErrorAtExecution` | `20261130-033133-9656a775` | Passed (designer-deactivated options) | §4G organization availability policies do not exist (OPT-4G1, C14) |
| 22 | Orphan registrations visible as §3.6 states; resume to the same ids after a rebind | J; `CrashRecovery.ACrashInTheMiddleOfABatch…` (Authority-side visibility, rebind, same ids); `ExecutionRecovery.AnAuthorityOutagePausesRetryablyAndTheJobResumesToTheSameIdsAfterARebind` | `20261130-040738-07bdcdc2`, `20261130-033911-df31b6de` | Partially verified | the business-side visibility of orphans in record lists and search (`RecordsWithoutContent`) is not asserted |
| 23 | Rewrite of the mapping, a preset, an exclusion, the owner, a parent or the target form after approval stops the job before any registration | J; `HostileDatabase.ARewriteAfterApprovalStopsTheJobBeforeAnyRegistration` (exclusion, preset, column index, zone, digests, owner, duplicate detection, rule set, format), `AnExpandedItemSet…` (target version) | `20261130-033703-44d3fe19` | Passed | a parent rewrite is exercised as a rewrite of the source (the parts digest), not of a JSON tree job's parent link |

### 17.9 Status

Development/Test verification of C13 was executed (§17.3–§17.8). This is **not formal acceptance**: PR #99 is not merged, C13 is not
accepted, and no review was an independent human review. Remaining before integration and beyond:
- the owner decisions of §17.2 that the owner may treat as blocking (OPT-4G1 1–4, I-10, I-11, I-12, R4, the DOC-MO1 residual) and the
  §3.14 residuals;
- staging and production evidence: PB-09 (throughput of pacing, bulk verification at scale), PB-10 (residency row for `imports/`), PB-12
  (release evidence), PRD-1, PRD-3;
- C17 deferrals (`MigrationPackage`, form-definition and historical-version import, record histories, cross-organization migration,
  identity mapping of user references); C16 operator resolution and retention; manual screen-reader review (C19).

### 17.10 Final checkpoint at the final code head `c05f2f56` (records commit `b05ebb52`)

- **Regression classes at the final head** (fresh isolated stack, all passed): `DocumentTests` `20261130-042936-db879ea0`,
  `DocumentEncryptionAuditTests` `20261130-043031-33686cac`, `DocMo1MissingObjectStageBTests` `20261130-043127-461aebf0`,
  `C10DownloadRecheckTests` `20261130-043304-8f02207a`, `RecordCreationIdempotencyTests` `20261130-043523-4a97b53e`, `ParentChildTests`
  `20261130-043803-ef7bcb6e`, `C10ShareLifecycleTests` `20261130-043831-ab98c863`, `C11NotificationTests` `20261130-044326-020fd549`,
  `C12ExportArtifactTests` `20261130-044355-32c58679`, `FormVersionPublicationBarrierTests` `20261130-044911-9713614f`,
  `FieldSearchExecutionTests` `20261130-045046-928a6ee6`. This supersedes the §17.5 caveat (earlier run at `f62cb1c9`).
- **CI-equivalent gate at `c05f2f56`:** build 0 warnings, 0 errors; .NET 4,330 executed, 4,329 passed, **1 failed on the first run** —
  `IndexedFieldSearchEngineTests.AChangedSnapshotIsRetriedWithBoundedBackoffThenReported`, the timing-sensitive search test that also failed
  under load at C13 WP1 (no search code is changed by C13); it passed 5/5 alone and the full contract project then passed on rerun
  (1,671 total, 1,659 executed and passed, 12 authorized skips). Strict specification validation passed; `npm run check` passed. Recorded
  as a first-run failure with a passing rerun, not as a clean first pass.
- **Hosted CI at `b05ebb52`:** every required check passed — .NET build/architecture/contract tests, frontend lint/typecheck/tests/build and
  generated-client drift, specifications/manifest/integrity vectors, Docker Compose profiles, CodeQL (actions, csharp,
  javascript-typescript, python) — with 0 open code-scanning alerts.

## 18. C13 final closure (C-221; owner authorization of 2026-11-30; Development/Test; AI-reviewed only; not acceptance)

Executed on `c13/import-center` (PR #99, not merged; not pushed in this assignment) from `95af82f8` (final tested code `c05f2f56`). All
commits signed. The focused Stage B of this assignment ran on the isolated `enterpriseforms-sectest` stack under the owner's release-testing
authorization for C13 focused classes (C-131: `-Class` runs only). Nothing here is staging or production evidence, an independent human
review or acceptance. §17 is not rewritten; where this section supersedes a §17 row it says so.

### 18.1 Owner decisions recorded (2026-11-30)

- **I-10 approved.** Imports create `Draft` records; nothing bypasses validation, submission or publication. Evidence: every imported record
  goes through the shared create handler, which writes `RecordStatus = "Draft"` (`CreateFormRecordHandler.cs`); submission is the ordinary
  submit path with its own validation and workflow authority; Stage B asserts `Draft` (`ArchiveAndDocument.ASameOrganizationRoundTrip…`,
  `ClosureArchive.AnInfectedDocumentVersion…`, `ClosureArchive.RepeatingGroupEntries…`).
- **I-11 approved for C13.** Only the original exporter may import a signed archive, subject to the current import authorization and every
  check; broader authorized migration is preserved for C17. Evidence: `ArchiveImportReader` refuses another requester
  (`IMPORT_ARCHIVE_REQUESTER_MISMATCH`; Stage B `ArchiveAndDocument.AnotherOrganizationsOrAnotherUsersArchiveIsRefused`). **Finding:** the
  binding was a configuration option "the owner may relax" (`Imports:RequireArchiveRequesterBinding`); with the decision taken, startup now
  refuses `false` (`2d0b1c54`; contract `C13ImportFinalClosureTests.TheArchiveRequesterBindingCannotBeDisabledByConfiguration`).
- **I-12 approved for C13.** Trusted identity mapping of imported user references is deferred to **C17**, recorded as an explicit C17
  obligation in `docs/architecture/FORWARD_ROADMAP_PROPOSAL.md` and as a **PB-13 production-gate obligation**. **C13 does not claim
  full-fidelity migration.** Ignored owner, team, share and role columns are reported, not silently discarded — verified, and corrected where
  it was not true:
  - JSON: every ownership, team, share, role or classification claim is a per-row warning `IMPORT_OWNER_CLAIM_IGNORED` (`ImportPlanner`), in
    the dry-run response, the dry-run report and the execution report (report column `issue_codes`).
  - CSV: such a column cannot be mapped (`IMPORT_OWNER_CLAIM_MAPPING_REFUSED`) and must be marked Do not import (a stored, digest-bound
    mapping decision returned by `GET /imports/{id}`). **Finding:** the reports then said nothing about it. Since `91c1a501` every row
    carries `IMPORT_OWNER_CLAIM_IGNORED` with the column's index (never the header or a value); contract
    `C13ImportFinalClosureTests.AnIgnoredCsvOwnershipColumnIsReportedOnEveryRow…`, Stage B
    `ClosureSecurity.AnIgnoredOwnershipColumnIsReportedInTheDryRunAndExecutionReportsAndConfersNothing` (dry-run response and report,
    execution report, records owned by the importer, nothing by the column's user).
  - Signed archives: C12 record entries carry no owner, team, share or role values (identifiers are organization-local; the manifest states
    `reimportRequiresIdentityMapping`), so there is nothing to ignore; ownership is the importer's choice (§3.7). The source's original
    ownership and shares are not reproduced — that is the C17 scope this decision records.
- **DOC-MO1 residual retained as an open G14 production obligation** (no Authority record-level quarantine of a record whose committed object
  is missing). It does not weaken C13 authorization, integrity or recovery:
  - **Resume uses Authority evidence, not blob presence.** Document versions resume at the Authority evidence head's committed version + 1
    (`ImportExecutionService.DocumentsAsync`); upload sessions only name what a deterministic key produced, and any disagreement with the
    evidence is the integrity failure `IMPORT_DOCUMENT_EVIDENCE_MISMATCH`. The import never reads committed document objects: it streams
    from its own staged source parts, whose bytes are checked against the signed manifest before and after the transfer
    (`IMPORT_DOCUMENT_TAMPERED`).
  - **A missing object is refused with an incident, never substituted.** A missing staged import object is an integrity failure with an
    incident (`ImportSourceStore`; contract `C13ImportStagingCipherTests.AConfirmedMissingStagedImportObjectIsAnIntegrityFailure`, Stage B
    `ArchiveAndDocument.StagingIsCiphertextUnderPurposeSeparatedKeysAndMissingStagedObjectsAreIntegrityFailures`); a committed document object confirmed missing at
    download releases nothing, substitutes no other version and records the integrity incident (`DocumentHandlers.cs`, DOC-MO1; Stage B
    `DocMo1MissingObjectStageBTests`).
- **R4 (C12 retryable `Failed` card) and OPT-4G1** are handled in separate PRs by others; nothing here depends on them.

### 18.2 Final fresh-context AI delta review of `c05f2f56` (one Claude Code subagent; not an independent human review)

| Finding | Correction | Tests |
|---|---|---|
| **M1 (material).** The job's own completion could end `Completed` without complete evidence: after a successful completion revocation an evidence outage gave empty evidence, and `FinalizeAsync(Completed)` decided the outcomes from BusinessDb rows (a quarantined head missed; a rewritten row read as committed); the late reconciliation never changes the state. The same narrower gap in `CompletedRevocationAsync` and the cancellation's completed branch with read-but-incomplete evidence. | `0c80d58b`: one central guard — `FinalizeAsync` never ends an approved job `Completed` unless the job's complete evidence was read after a confirmed revocation (otherwise `PartiallyCompleted` with provisional outcomes); the completion path defers on an evidence outage (the job pauses; the next step recognises the `COMPLETED` revocation and ends it from complete evidence). | contract `C13ImportFinalClosureTests.M1AnEvidenceOutageAfterTheCompletionRevocation…` (Completed), `M1AQuarantinedHeadSeenOnlyInTheLaterCompleteEvidence…` (Quarantined), `M1TheCentralGuardNeverEndsAJobCompletedFromRewrittenRows…`; `C13ImportFifthReviewTests.F14…` and `C13ImportSixthReviewTests.M4…` updated for the new behaviour. Stage B: not induced — the outage would have to fall between two consecutive Authority calls inside one business step (the revocation and the evidence read), with no business write between them to hold and no Authority-side hold available to the harness; the contract level, which can fail exactly that call, is the right level, and every Stage B class that completes a job re-ran at the final head through the guarded path (§18.6). |
| **m1.** The F1 deferral never ended when the evidence was readable but incomplete (an older Authority omitting the document counts); such jobs stayed in the sweeper's due batch (ordered by creation) and could crowd out later expiries and erasures. | `0c80d58b`: a stop or expiry defers only when the evidence could not be read; readable-but-incomplete evidence ends the job with provisional outcomes (escalated as `EvidenceIncomplete`); a deferred expiry touches the job and the due query takes the least recently modified jobs first. | contract `M1ReadableButIncompleteEvidenceEndsTheJobProvisionally…`, `M1ADeferredExpiryIsTakenLastSoItCannotStarveTheOtherDueJobs` |
| **m2.** The tenant-rewrite residual text was inaccurate (rows held their keys in neither organization; the incident went to the attacker-chosen organization). | `0c80d58b`: §18.3 (b). | contract `M2…`; Stage B `ClosureSecurity.ARewrittenJobOrganization…` |

### 18.3 Residual review (§3.14)

**(a) Duplicate-ledger reconciliation fail-closed limitation.** The owner accepts it only under five conditions; each was checked against the
code at the final head and the tests.

| Condition | Result | Evidence |
|---|---|---|
| No duplicate creation is possible | **Met for every non-hostile failure** (crash, outage, cancellation, stop, expiry, revocation, refused create path): a job whose ledger is not reconciled keeps every row that may hold a commit as a holder of its source key (`FindImportRowsHoldingLedgerMacAsync`: open jobs, and terminal jobs with `ledger_reconciled_on` unset, including stopped reconciliations; `MustYieldTo` always yields to a non-open holder; the check runs under the organization's import lock at the pre-registration check and at commit). Since `0c80d58b` this also holds after a BusinessDb rewrite of the job's `tenant_id` (delta review m2: a row whose job names another tenant is always a holder). **Not a guarantee against a hostile BusinessDb writer**: the ledger and the stored MACs are BusinessDb rows (§3.9), so a DBA who deletes ledger entries, or rewrites a committed row's stored MAC before its entry is written, can defeat duplicate *detection*; it cannot create a record beyond the importer's Authority-approved items (every registration is bound by the Authority, §3.4). Duplicate detection is a data-quality control, not an authorization control. | Stage B `DuplicateLedgerReview.AKeyCommittedByACrashedImportIsNotImportedAgain…`, `CrashRecovery.ACrashBetweenARecordCommitAndItsLedgerEntry…` (3 rows), `LedgerEvidence` (all rows), `ClosureSecurity.ARewrittenJobOrganization…` (IMPORT_DUPLICATE_HELD_BY_STOPPED_IMPORT); contract `C13ImportLedgerReviewTests`, `C13ImportThirdReviewTests` M-C, `C13ImportFourthReviewTests` F1, `C13ImportFinalClosureTests.M2…` |
| No committed evidence is lost | **Met.** Every ledger write comes from the MACs stored at approval and the Authority's evidence (never from the source, the seed or the MAC key), in the transaction that ends the job whatever ends it, and again in the sweeper's later passes; the guard keeps stored MACs set-once and allows clearing only on rows that did not commit, of a terminal, erased job whose ledger **and** outcomes are reconciled (`IMPORT_JOB_ROW_LEDGER_MAC_IMMUTABLE`); erasure neither waits for nor prevents the reconciliation; the Authority's evidence (`import_authorization_items`, write-once) is authoritative and is never erased by the business. | Stage B `LedgerEvidence.ALostLedgerEntry…` (5 rows), `AJobThatStopsWhileTheAuthorityIsDown…`, `Migration` (guard as runtime and attacker); contract `C13ImportLedgerEvidenceTests`, `C13ImportLateReconcileTests` |
| Keys and evidence are appropriately protected | **Met.** The MAC key versions are random 256-bit keys wrapped under the distinct purpose `import-duplicate-mac` (an unwrap or authentication failure is `IMPORT_DUPLICATE_MAC_KEY_TAMPERED`, an integrity incident, never a pause); the stored MACs are keyed (never the key or the source key); the runtime role has column-level UPDATE grants only on the reconciliation columns; the Authority evidence is in AuthorityDb under its own write-once triggers. | Stage B `DryRun.ATamperedMacKeyFails…`, `Migration`; contract `C13ImportStagingCipherTests` |
| The condition is observable and auditable | **Not fully met before this assignment; corrected in `0c80d58b`.** Before: the importer saw `outcomesProvisional` / `outcomesCorrectionStopped` (PG-076, PG-026), other importers saw `IMPORT_DUPLICATE_IN_ACTIVE_IMPORT` / `IMPORT_DUPLICATE_HELD_BY_STOPPED_IMPORT`, an integrity stop recorded a `ConfirmedIntegrityMismatch` incident, and the Worker logged escalations only for an unconfirmed revocation or incomplete evidence; a job left unreconciled by an Authority outage after its revocation was visible in logs only, and nothing was in the audit trail. Now: the catalogued audit event **`IMPORT_RECONCILIATION_UNRESOLVED`** (service actor; job id, condition `RevocationNotConfirmed` / `EvidenceUnavailable` / `EvidenceIncomplete` / `IntegrityStopped`, attempt count; no value) is recorded in the same transaction as the counted attempt on the escalation schedule (5, 10, 20, 40, … failed attempts) whatever the failure, and when a reconciliation stops on an integrity failure (sweeper and execution paths); it is visible in the audit explorer. The sweeper's integrity incident now also reaches every organization the job's rows belong to (delta review m2). | contract `C13ImportFinalClosureTests.AnUnreconciledJobIsRecordedOnTheEscalationScheduleWithItsCondition`, `…TheEscalationScheduleIsFiveThenEachDoubling` (7 rows), `M2ARewrittenJobTenant…` (IntegrityStopped); Stage B `ClosureSecurity.ARewrittenJobOrganization…` (event and incident on the real stack) |
| C16 explicitly includes authorized operator reconciliation and recovery tooling | **Met.** `docs/architecture/FORWARD_ROADMAP_PROPOSAL.md` Phase C16 row now lists "C13 import operator reconciliation and recovery (C-221, mandatory)": an authorized, audited operator workflow to reconcile or resolve imports with `IMPORT_RECONCILIATION_UNRESOLVED` or a stopped reconciliation, releasing held source keys only from Authority evidence, plus Authority-side abandonment of orphan import registrations (§3.6). | roadmap |

Conclusion: with `0c80d58b`, every condition is met for non-hostile failures. The owner should note one boundary the conditions do not
state: against a hostile BusinessDb writer, duplicate *detection* can be defeated (never authorization); this is inherent in a
BusinessDb-resident ledger (§3.9) and is listed in (c) for the owner's explicit acceptance.

**(b) Hostile BusinessDb rewrite of `import_jobs.tenant_id` (sixth AI review residual).** The owner requires proof that the surviving live
Authority authorization cannot authorize additional record creation, be used by another principal or organization, reopen the approved
item set, permit unauthorized document commits or bypass cancellation or revocation.

*Reasoning from the Authority code (the Authority's own facts; BusinessDb is not consulted):*
1. **No additional record creation.** A record can be created under an import only by `RegisterImportedRecords`
   (`CommandPlanner.RecordImporters.cs`), which requires the authorization to belong to the command's organization and to the bound actor
   (`authorization.OrganizationId`, `RequestedByAuthorityUserId`), the bound live session (`ImportRules.RequireSessionAsync`,
   `BoundAuthenticatedSessionId`), liveness (`RequireLive`), current `import_records` and `create_record` on every form, the approved form
   versions and the owner (`RequireFormsAsync`, `RequireOwnerAsync`), and every item to equal an approved item (path, record id, form, version,
   relationship, parent, candidate digest); an item already registered is an idempotent no-op. A first content head of an import-registered
   record needs the importer's live authorization (`ImportContentGuard`). The business cannot drive the job at all after the rewrite: every
   job route reads it by organization **and** requester (`FindImportJobAsync`), so the importer gets one 404.
2. **No other principal or organization.** `CheckAsync`, `RebindAsync`, `RegisterImportedRecords`, `GetEvidenceAsync` (as a user),
   `RevokeAsync` (as a user) and `ImportContentGuard` all compare the Authority-held organization and requester; sessions are bound to the
   identity binding and organization. A rewrite of the business requester to a user of the chosen organization reaches the Authority with
   that organization, which holds no such authorization (`IMPORT_AUTHORIZATION_NOT_AVAILABLE`).
3. **No reopened item set.** Items are created only by `ApproveAsync`, once per job: an identical replay by the same user returns the existing
   authorization; any other input is `IMPORT_AUTHORIZATION_CONFLICT`; items are immutable (`trg_import_authorization_item_update`).
4. **No unauthorized document commit.** The import's document versions are committed only by import steps (CheckImport before every Begin and
   Commit), which the job's own importer can no longer reach; a first head is guarded as in 1; later versions on a committed record need the
   ordinary record Edit authority of the caller (the importer's own ownership, nothing conferred by the import authorization).
5. **Cancellation and revocation are bounded, not bypassed.** The importer cannot cancel through the business (404), and the sweeper's revocation
   by job in the chosen organization is answered `IMPORT_AUTHORIZATION_NOT_AVAILABLE` (an integrity failure: incident, reconciliation stopped).
   The real authorization therefore stays unrevoked until its Authority-held expiry (24 h; a single 24 h extension needs a step-up rebind from
   the importer's live session through the job, which the business no longer finds). Every Authority call still evaluates current
   permissions, team membership and the session, so a revocation of the importer's permission or team or the end of the session refuses
   everything as before. Nothing can be committed under it meanwhile (1–4).

*Stage B proof* (`C13ImportClosureSecurityTests.ARewrittenJobOrganizationLeavesALiveAuthorizationThatAuthorizesNothingMoreAndKeepsItsKeysHeld`,
run ids in §18.6): a 40-row duplicate-detecting job partly committed in organization A is moved to organization B by the attacker; the
importer, another member of A and a member of B get one 404 on step, read and cancel; the Authority's own check passes only for the importer's
bound session (another member, another organization: refused; another session of the importer: `IMPORT_RESUME_REQUIRED`); direct
registrations outside the approved set or with an expanded record id are `IMPORT_ITEM_NOT_APPROVED`, from another member or another
organization `IMPORT_AUTHORIZATION_NOT_AVAILABLE`, a replay of an already registered item registers nothing; the approved item count, the
single authorization per job, zero authorizations in B and the record counts of A and B are unchanged; another import in A of a key the
rewritten job has not committed yields with `IMPORT_DUPLICATE_HELD_BY_STOPPED_IMPORT`; after a further rewrite of the requester to a member of
B, that member's step is refused and nothing is registered or created anywhere; the Worker's sweeper records the integrity incident in
organization A (the rows' organization), stops the reconciliation with `IMPORT_RECONCILIATION_UNRESOLVED`, and the authorization stays
unrevoked with `authorization_expires_on <= approved_on + 48 h`.

*Finding (material, corrected; delta review m2).* The recorded residual said the job "keeps holding its keys". It did not: the holder query
filtered on both the row's and the job's tenant, so after the rewrite the rows held their keys in **neither** organization and another
import in A could import an uncommitted approved key a second time if the original import later resumed; and the integrity incident went
only to the attacker-chosen organization. This is a duplicate-detection and reporting defect, not an authorization bypass (every record
remains an importer-approved item). Corrected in `0c80d58b` (holder keyed on the row's tenant; a row/job tenant mismatch is always a holder;
incident to the job's and the rows' tenants); contract `C13ImportFinalClosureTests.M2…` fails without it; Stage B above. The fresh-context
AI delta review's independent reading reached the same conclusion on points 1–5 (availability and detection only); it is an AI review, not
an independent human review.

Conclusion: **availability and detection only, bounded by the Authority's own expiry**; no security violation remains after `0c80d58b`.

**(c) Classification of every remaining §3.14 residual** (categories: accepted limitation — only where the owner accepted it or the design
says so; availability-only; production dependency; C16; C17; defect; *owner acceptance requested* marks a classification the owner has
not yet accepted).

| # | Residual (§3.14 / §17.2) | Classification | Basis |
|---|---|---|---|
| R1 | A stored MAC rewritten by a DBA **after** its item committed is not detected by the cleanup paths (they do not read the source) | **Accepted by the owner (C-226, option A)** within the documented threat boundary only, as a data-quality integrity limitation (not availability-only); option C (Authority-bound duplicate evidence with operator reconciliation detection) recorded as a C16 design consideration; options B and C not implemented | it can only make duplicate detection miss a key (a later import of it is a new, importer-approved Draft record); it creates nothing outside the Authority-approved items; a removed or added MAC is detected (`approved_keyed_item_count`); the ledger is BusinessDb-resident by design (§3.9) |
| R2 | Jobs approved before migration `BusinessC13ImportLedgerEvidence` fail with a false-positive incident (ledger review minor 6) | Not applicable (no deployed data) | the migration is unmerged; no such job exists outside Development/Test (§17.3 in-place edits: recreate databases) |
| R3 | The runtime role can write a plausible-looking correction or a non-`Committed` row outcome of a terminal job | Accepted limitation (design) | §3.6 "BusinessDb row outcomes are otherwise display hints only"; the Authority's evidence stays authoritative; the guard refuses a correction away from a committed record or a second correction |
| R4 | (minor 10 a) An unreconciled job keeps blocking its keys; a stopped reconciliation blocks them until an operator acts | Availability-only (fail closed) + **C16** | owner condition (a) above: observable and auditable since `0c80d58b`; operator reconciliation and recovery recorded on C16 |
| R5 | (minor 10 b) A SQL-capable BusinessDb attacker can plant rows that hold keys | Availability-only | a planted row can only make an import yield, never create a record |
| R6 | (sixth review) A rewrite of `import_jobs.tenant_id` leaves the real authorization live until its Authority expiry | Availability-only (bounded by the Authority expiry, detected) | (b) above; the recorded wording ("keeps holding its keys") was wrong — corrected by `0c80d58b` (m2) |
| R7 | (seventh review) A rewrite of the authorization id, the approval time and the state leaves no business trace; the Authority expiry bounds it | Availability-only | the same Authority bindings as (b) 1–5 apply; nothing can be registered or committed without the job, the importer's session and the approved items |
| R8 | (seventh review) An integrity stop whose revocation is never answered stays in the sweeper's queue | Availability-only (operational) | retried each sweep until the Authority states the authorization revoked or expired (+1 h skew); now also recorded as `IMPORT_RECONCILIATION_UNRESOLVED` on the escalation schedule |
| R9 | (seventh review) An approval answered by the Authority but not bound by the business stays live until its expiry | Availability-only | nothing can be registered or committed without the job's binding and the importer's session; approving again replays and binds it |
| R10 | (seventh review F7 b; historical) A hostile database chose the revocation reason recorded in the Authority journal and timeline (never `COMPLETED`) — no longer possible after C-226 | **Corrected (C-226, owner authorization)**: the reason reached the Authority journal and the security timeline, so it was not label-only; the business now sends fixed code-path reasons, the Authority enforces a closed allowlist per revoker and records EXPIRED / APPROVAL_NOT_BOUND only when its own facts support them (else STOPPED), and the journal records the Authority-held counts | §18.12: fixed reasons, Authority allowlist per revoker, fact-based normalization, Authority-held counts in the journal |
| R11 | (final review F2) A job partially completed only because an older Authority omitted the approved document counts is not raised to `Completed` later | **Production dependency** (PB-05 deployment order: Authority before business) | the outcomes stay provisional and are corrected; only the state label stays `PartiallyCompleted` |
| R12 | (final review F8, second item) An evidence outage after a cancellation's answered revocation ends the job through a later path (for example the expiry, as `Failed`), not as `Cancelled` | Availability-only (terminal label) | the revocation is final at the Authority; counts and report come from the Authority's evidence |
| R13 | (final review) Stops and expiries deferred by F1 repeat until the evidence can be read | Availability-only (outage-bound) — **wording corrected** | since `0c80d58b` (delta review m1) only an evidence **outage** defers; readable but incomplete evidence ends the job with provisional outcomes, escalated as `EvidenceIncomplete`; a deferred expiry is taken last (no starvation) |
| R14 | (§16.2 m7) No MAC key rotation operation (detection across retained versions exists) | **C16** (operator key management) — **assigned by the owner (C-226)**; obligations recorded in §18.12 | design §3.9 "Rotation tests are required": multi-version lookup and determinism are contract-tested; the rotation operation itself does not exist in C13 |
| R15 | DOC-MO1: no Authority record-level quarantine for a missing committed object | **Production dependency (G14)** | §18.2; does not weaken C13 |
| R16 | (delta review M1) A completion that read no complete evidence ended `Completed` from BusinessDb rows | **Defect — corrected** `0c80d58b` | §18.4 |
| R17 | (delta review m1) A deferral on readable-but-incomplete evidence never ended; deferred jobs could crowd out other expiries and erasures | **Defect — corrected** `0c80d58b` | §18.4 |
| R18 | (delta review m2) Tenant-rewrite holder semantics and incident routing | **Defect — corrected** `0c80d58b` | (b) |
| R19 | (I-12 verification) Ignored CSV ownership columns were not reported in the dry-run or execution report | **Defect — corrected** `91c1a501` | §18.1 |
| R20 | (I-11) The archive requester binding could be disabled by configuration | **Defect against the approved decision — corrected** `2d0b1c54` | §18.1 |
| R21 | (F-PACE, found by this assignment's Stage B) Two concurrent imports of one organization: the second failed with `AUTHORITY_NOT_READY` after five consecutive pauses while the first registered batches | **Defect (liveness, availability-only) — corrected** `0703bafe` | reproduced identically at `c05f2f56` on a fresh and on a reused stack the same day (it had passed five times at C-220), so it predates C-221 and is timing-sensitive; §18.6 |

### 18.4 Product corrections of this assignment (signed; each with its own contract tests)

| Commit | Correction |
|---|---|
| `0c80d58b` | Delta review M1 (central `Completed` guard; deferral on an evidence outage at completion), m1 (defer only on an outage; no starvation), m2 (tenant-rewrite holders; incident to the rows' organizations); the owner's observability condition (`IMPORT_RECONCILIATION_UNRESOLVED`, catalogued; the audit catalog now holds 124 actions) |
| `91c1a501` | I-12 verification: ignored CSV ownership columns are reported on every row (`IMPORT_OWNER_CLAIM_IGNORED`, column index) |
| `2d0b1c54` | I-11: the archive requester binding cannot be disabled by configuration |
| `0703bafe` | AC-C13-17 liveness: `AUTHORITY_NOT_READY` (the Authority converging) pauses an import but never fails it; outages still fail a job after the 5-in-a-row cap (§18.6, finding F-PACE) |

Tests: `f7aca2d4`, `e5eabd16`, `e083d1f9`, `cc1a4ad8` (contract `C13ImportFinalClosureTests`, 17 cases: 10 facts and 7 theory rows; updated
`C13ImportFifthReviewTests.F14…`, `C13ImportSixthReviewTests.M4…`, `AuditExplorerTests` count, the contract world's holder and due-query
emulations); `b7c6980b` (Stage B `C13ImportClosureArchiveTests`, 8 cases; `C13ImportClosureSecurityTests`, 6 cases; harness
`C13ArchiveForge`; both registered in the `imports` group). No schema, migration, Authority, endpoint or OpenAPI change.

### 18.5 AC reconciliation of the twelve partially verified criteria (§17.8)

Classes of a missing element: **DT** mandatory Development/Test automated verification (implemented and run here as Stage B, or already
met at contract/unit level where no product route reaches it end to end — then the reason is stated); **C19** manual screen-reader
acceptance only; **STG** explicitly assigned staging/production verification; **ACC** accepted limitation (owner or design, cited); **N/A**
not applicable, with the binding justification. No DT element is moved to C19 or to staging.

| AC | Missing element (§17.8) | Class | Disposition and evidence |
|---|---|---|---|
| 07 | Cycles and double parents | DT | Stage B `ClosureArchive.ASignedArchiveWithACycleADoubleParentOrASelfChildIsRefusedBeforeAnyRow`: behind a **valid** signature (the stack's synthetic seal key, as a faulty or compromised signer), a cycle, a double parent and a self-child are each `IMPORT_ARCHIVE_INVALID` before any row; the re-signed unchanged control is accepted |
| 07 | … in nested JSON and CSV | N/A | not expressible: JSON nesting gives each child exactly one parent by construction, CSV has no tree (§3.1) |
| 08 | An EICAR document inside a signed archive, never visible | DT | Stage B `ClosureArchive.AnInfectedDocumentVersionInASignedArchiveIsRejectedByTheScannerNeverVisibleAndStopsItsChain` (the archive scan covers JSON and manifest entries; documents are scanned by the document pipeline, §3.3): `UploadRejected`, `IMPORT_DOCUMENT_REJECTED`, no attachment version or manifest leaf, the projection shows no document |
| 08 | The scanner's 600M limit | N/A | unreachable by construction: every scanned import stream is below it — text sources are capped at 100 MiB, archive JSON and manifest entries at 64 MiB (`MaximumArchiveJsonEntryBytes`), documents at the 500 MiB upload limit (`ImportSourceModel.MaximumDocumentBytes`, refused before the pipeline in `ArchiveImportReader`), and smaller field limits are refused as row errors at the dry run (`ArchiveAndDocument.DocumentLimitsOfTheTargetVersionAreRowErrorsAtTheDryRun`); a stream the scanner does not report Clean fails closed (`ImportSourceParser.ScanAsync`). Real-size uploads are PB-09 capacity evidence (STG), not a C13 control |
| 09 | A rejected version stops its chain | DT | Stage B EICAR test above: version 1 rejected, version 2 never gets an upload session (`DocumentRejected`, `DocumentChainStopped`) |
| 09 | Repeating groups | DT | Stage B `ClosureArchive.RepeatingGroupEntriesAreImportedInOrderWithTheirValuesAsDraftRecords` (a form with a repeating section; three entries in source order with their values, Draft) |
| 09 | PB13-14 limited to values, groups, child lists and document versions | ACC | I-10 approved (§18.1): imports create `Draft`; source status, history and identities are C17 |
| 10 | MAC key rotation | C16 + owner decision | no rotation operation exists (R14); multi-version detection is contract-tested (`C13ImportJobTests.Ac10DuplicatesNeedAnExplicitRecordedChoiceAndTheLedgerSurvivesKeyRotation`, `C13ImportFourthReviewTests.F2AnApprovalYieldsToALaterVisibleImportWhoseMacIsUnderAnotherKeyVersion`); a Stage B rotation needs the operation |
| 10 | Key-provider outage (503) at approval and during cleanup | DT (contract) + STG | not injectable on the stack without a product seam (the business key provider is the local keyring); contract `C13ImportSecondReviewTests` B2, `C13ImportLedgerReviewTests`; a real Key Vault outage is staging evidence |
| 10 | Two open imports racing at the pre-registration check | DT | met at contract level with the PostgreSQL-faithful lock model (`C13ImportThirdReviewTests` M-C, `C13ImportFourthReviewTests` F1/F3) and on the stack by the organization-lock serialization (`DuplicateLedgerReview.ARefusalDuringAKeyedCommit…`, `AKeyCommittedByACrashedImport…`); the M2 tenant-rewrite holder case is new Stage B |
| 12 | The Authority's own approval expiry | DT | Stage B `ClosureSecurity.TheAuthoritysOwnApprovalExpiryStopsTheJobAndRefusesRegistrationAndRebind` (a test-only time shift of the Authority's clock by its administrator): CheckImport `IMPORT_EXPIRED`, a direct registration not Effective, the job `Failed` (`IMPORT_EXPIRED`), rebind refused, counts unchanged |
| 13 | Indirect self-grant through a team | N/A | not expressible: `record_importer` has user subjects only (the grant route takes user ids; `CommandPlanner.RecordImporters`), so no team can carry the permission; Authority `RecordImportersCommandTests` |
| 13 | `CheckImportPermission`'s 50-form bound | DT | Stage B `ClosureSecurity.ThePermissionCheckRefusesMoreThanFiftyFormsAndRecordsNothing` (51 forms → 422, no revision change) |
| 13 | An inactive form | DT (unit) | no product route deactivates a form before Phase C16 (form archive/retire, roadmap R3); Authority `ImportPermissionCheckTests` covers the lifecycle state check, which is the same `ResourceLifecycleState` test Stage B exercises for an absent form |
| 14 | Business-side stop of later document versions | DT | Stage B `ClosureArchive.LaterDocumentVersionsAreNotProcessedAfterAG10EventInTheMiddleOfTheChain` (revocation, session end, team removal): no further committed version, no new or advanced upload session, no further Authority commit |
| 14 | Organization switching | N/A | MO-2 does not exist; when it does, the switching test is a mandatory MO-2 acceptance criterion (C-219) |
| 15 | An unknown signing key | DT | Stage B `ClosureArchive.AnUnknownOrUnpinnedSigningKeyIsRefusedBeforeAnyRowWhileASyntheticKeyControlIsAccepted` (a fresh P-256 key under an unknown key name, and under the pinned name: `IMPORT_ARCHIVE_SIGNATURE_INVALID` before any row) |
| 18 | `IMPORT_RETRIED` | DT | Stage B `ClosureSecurity.ARegistrationBatchThatNeverReachedTheAuthorityIsRetriedUnderTheNextAttemptAndAudited` (the attempt recorded, the Authority down before the batch is sent; the next step retries under attempt 2, audited once, one Effective registration) |
| 19 | Manual NVDA and VoiceOver | C19 | manual screen-reader acceptance |
| 19 | A `Stale` state page | DT (Playwright) | **Playwright gap** (§18.8), owned by the Playwright step |
| 19 | No stale cross-tenant data | DT (vitest) + N/A (browser) | organization-keyed queries are vitest-tested; a browser cannot hold two organizations' data in one session until MO-2 adds switching (then a mandatory MO-2 criterion) |
| 20 | Logs scanned for import content | DT | Stage B `ClosureArchive.NoImportValueOrFileNameReachesTheServiceLogs` (API, second API, Worker and Authority logs after an archive import with a sentinel value, file name and document body) |
| 22 | Business-side visibility of orphans | DT | Stage B `ClosureSecurity.ACrashAfterARegistrationBatchLeavesOrphansVisibleInRecordListsAndSearchAndTheResumeCompletesToTheSameIds`: the record list counts the 10 orphans (`unavailableRecordCount` 10, their ids), the search scope reports `RecordsWithoutContent` 10, no business record row; the resume completes to the same ids without a duplicate |

### 18.6 Focused Stage B of this assignment (fresh-built isolated stack; C-131 `-Class` runs)

All on `enterpriseforms-sectest`, images rebuilt from the worktree at each `-Rebuild`/`-Fresh`; `-ExcludeBenchmarks`; no `-Group`/`-All`.

**1. New classes (first runs).** `C13ImportClosureSecurityTests` at `91c1a501` (fresh stack): `20261130-055022-8aa10682`, 3 of 4
passed — the crash test's `IMPORT_RETRIED` assertion failed because a crash *after* an Effective batch never re-registers (the resume reads
the Authority's evidence); test defect, the retry got its own test (`ARegistrationBatchThatNeverReachedTheAuthority…`) and the orphan
assertions (which had passed) stayed. Then both classes at `e083d1f9` (rebuilt): Security `20261130-060041-e38c001e` 6/6, Archive
`20261130-060625-41a3f300` 8/8.

**2. Classes affected by the product corrections, at `2d0b1c54` (tests `b7c6980b`; images rebuilt).** `0c80d58b` changes every import's
completion (the central guard), every duplicate-holder lookup and the sweeper; `91c1a501` every CSV plan. Every C13 class that runs an
import was therefore re-run; `C13ImportMigrationTests` and `C13ImportUpgradeTests` were not (no schema, migration or Authority change since
their C-220 runs):

| Class | Run id | Result |
|---|---|---|
| `C13ImportClosureSecurityTests` | `20261130-061113-2d95c50e` | 6/6 passed |
| `C13ImportClosureArchiveTests` | `20261130-061607-027f735d` | 8/8 passed |
| `C13ImportAuthorityContractTests` | `20261130-061816-d6bf5b4b` | 4/4 passed |
| `C13ImportDryRunTests` | `20261130-062008-18d218fb` | 8/8 passed |
| `C13ImportAuthorizationTests` | `20261130-062246-31c43605` | 13/13 passed |
| `C13ImportHostileInputTests` | `20261130-062436-340b43c9` | 12/12 passed |
| `C13ImportHostileDatabaseTests` | `20261130-062610-37aea2cc` | 17/17 passed |
| `C13ImportExecutionRecoveryTests` | `20261130-062831-42a426f2` | 5/5 passed |
| `C13ImportConcurrencyAndPacingTests` | `20261130-063010-3fceb6da` | **1/2 — failed** (F-PACE, below) |
| `C13ImportArchiveAndDocumentTests` | `20261130-063106-23837f3b` | 8/8 passed |
| `C13ImportAuditAndDuplicateTests` | `20261130-063356-988f55d5` | 3/3 passed |
| `C13ImportLedgerEvidenceTests` | `20261130-063432-5448178a` | 6/6 passed |
| `C13ImportDuplicateLedgerReviewTests` | `20261130-064028-d9312def` | 4/4 passed |
| `C13ImportLateOutcomeReconciliationTests` | `20261130-064838-d1b2ab90` | 2/2 passed |
| `C13ImportCrashRecoveryTests` | `20261130-065827-cfe7f341` | 5/5 passed |

**3. F-PACE (finding, corrected).** `PacingHoldsAcrossConcurrentJobsOfOneOrganization…` failed: one of the two concurrent imports of
organization A ended `Failed` with `AUTHORITY_NOT_READY` after five consecutive pauses (12–31 records committed). It failed again on the
same stack (`20261130-070500-42b68749`), at the C-220 head `c05f2f56` on that stack (`20261130-070800-0ff5a742`, temporary worktree), at
the final head on a fresh stack (`20261130-071044-14a8716a`) and at `c05f2f56` on a fresh stack (`20261130-071256-b0b208c6`): the same
failure at the code C-220 had passed five times, so it predates C-221 and is timing-sensitive (most likely the Authority's organization gate
staying closed while its projection catches up after the other job's registration batch, which the runner's short retry turned into five
failures). `AUTHORITY_NOT_READY` is the Authority converging, not an outage: since `0703bafe` it pauses retryably without ever failing the
job (contract `C13ImportFinalClosureTests.AnAuthorityThatIsNotReadyPauses…`); outages still fail a job after the cap.

**4. After `0703bafe` (tests `cc1a4ad8`; images rebuilt).** The pause-path change re-ran the pacing class and every class that drives the
failure cap or an Authority outage:

| Class | Run id | Result |
|---|---|---|
| `C13ImportConcurrencyAndPacingTests` | `20261130-071833-b91436cf` | 2/2 passed (80 records of two concurrent jobs over 13.65 s, worst window excess 18.03 ≤ 25; organization B 3.5 s for 10 records) |
| `C13ImportExecutionRecoveryTests` | `20261130-071951-7e60a947` | 5/5 passed |
| `C13ImportLateOutcomeReconciliationTests` | `20261130-072132-da853df9` | 2/2 passed |
| `C13ImportLedgerEvidenceTests` | `20261130-073109-195ca1c2` | 6/6 passed |
| `C13ImportDuplicateLedgerReviewTests` | `20261130-073616-362c4752` | 4/4 passed |
| `C13ImportClosureSecurityTests` | `20261130-074422-1a9ecedd` | 6/6 passed |

The other classes of table 2 were not re-run after `0703bafe`: the change only stops counting `AUTHORITY_NOT_READY` toward the failure cap,
and none of them asserts a job failing on that code.

Regression (non-C13) classes were not re-run: C-221 changes only the `Imports` feature, the audit catalog (one added action) and nothing in
documents, records, sharing, search or exports; their C-220 runs at `c05f2f56` stand (§17.10).

### 18.7 Final AC table (supersedes the result column of §17.8)

Passed = every clause exercised end to end in Stage B or Playwright; Partially verified = at least one clause is not. Final code head
`0703bafe` (tests `cc1a4ad8`); Stage B run ids in §18.6, earlier ones in §17.4; Playwright in §17.6 (at `c05f2f56`; no frontend change
since).

| AC | Result | Evidence added by C-221 | Remaining (classified in §18.5) |
|---|---|---|---|
| 01 | Passed | — (re-run `DryRun`) | — |
| 02 | Passed | — | JSON token limit, archive entry count, documents per record, 2 GiB archive: contract/unit (cost); the scanner limit is unreachable (N/A, §18.5) |
| 03 | Passed | — | — |
| 04 | Passed | `ClosureSecurity.ARewrittenJobOrganization…` (another organization confers nothing) | — |
| 05 | Passed | `ClosureSecurity.AnIgnoredOwnershipColumnIsReported…` (I-12) | an inactive team is contract-tested (no deactivation route) |
| 06 | Passed | `ClosureSecurity.ACrashAfterARegistrationBatch…` | a crash inside the Authority's batch command is not injectable from the business side |
| 07 | **Passed** (was partially) | `ClosureArchive.ASignedArchiveWithACycleADoubleParentOrASelfChild…` | JSON/CSV cannot express a cycle (N/A) |
| 08 | **Passed** (was partially) | `ClosureArchive.AnInfectedDocumentVersionInASignedArchive…` | scanner 600M limit N/A |
| 09 | **Passed** (was partially) | EICAR chain stop; `ClosureArchive.RepeatingGroupEntries…` | PB13-14 limited per I-10 (approved) |
| 10 | Partially verified | — | MAC key rotation operation absent (C16; owner decision R14); key-service outage contract + STG |
| 11 | Passed | — | — |
| 12 | **Passed** (was partially) | `ClosureSecurity.TheAuthoritysOwnApprovalExpiry…` | — |
| 13 | **Passed** (was partially) | `ClosureSecurity.ThePermissionCheckRefusesMoreThanFiftyForms…` | team self-grant N/A; inactive form unit-level until C16 form archive |
| 14 | **Passed** (was partially) | `ClosureArchive.LaterDocumentVersionsAreNotProcessed…` (3 rows) | organization switching N/A (MO-2) |
| 15 | **Passed** (was partially) | `ClosureArchive.AnUnknownOrUnpinnedSigningKey…` | — |
| 16 | Passed | tenant and requester rewrites (§18.3 b) | R1 (owner acceptance requested) |
| 17 | Passed | F-PACE corrected (`0703bafe`); `ConcurrencyAndPacing` re-run | — |
| 18 | **Passed** (was partially) | `ClosureSecurity.ARegistrationBatchThatNeverReachedTheAuthority…` | — |
| 19 | Partially verified | — | manual NVDA/VoiceOver (C19); `Stale` state page (Playwright gap §18.8); cross-tenant staleness in a browser needs MO-2 |
| 20 | **Passed** (was partially) | `ClosureArchive.NoImportValueOrFileNameReachesTheServiceLogs` | — |
| 21 | Passed (designer-deactivated options) | — | §4G organization policies are C14 (OPT-4G1) |
| 22 | **Passed** (was partially) | `ClosureSecurity.ACrashAfterARegistrationBatch…` (record list and search) | — |
| 23 | Passed | — | — |

Totals: **21 Passed, 2 Partially verified (AC-C13-10, AC-C13-19), 0 Not executed, 0 N/A.**

### 18.8 Playwright gaps (owned by the Playwright step; not edited here)

- AC-C13-19: no `Stale` state page is driven in `src/frontend/e2e/c13-pages.spec.ts` (axe at 320/768/1440 px and 200%/400% zoom, the
  stale-state copy and the new-dry-run action, keyboard). A job becomes `Stale` by republishing the target form after approval (Stage B
  `RepublishAccusedAsync` pattern) — the spec needs that setup.
- The new provisional / correction-stopped copy is unchanged by C-221; the new `IMPORT_OWNER_CLAIM_IGNORED` rows of a CSV with a Do not
  import ownership column are not shown in any Playwright state (the report is a download; PG-076 shows the counts) — optional.
- No other gap: C-221 changed no frontend code.

### 18.9 Gate and status

Checks at the final code head `0703bafe` (tests `cc1a4ad8`): `dotnet build EnterpriseForms.All.slnx` and the Stage B project, 0 warnings,
0 errors; contract `C13Import*` 349/349 passed; `AuditExplorerTests` 29/29; architecture tests 253/253; specification manifest regenerated
and strict validation passed (records commit). The full `scripts/ci/run_dotnet_tests.py` gate, `npm run check` (no frontend change),
Playwright and hosted CI were not run in this assignment; the branch is not pushed. The isolated stack was left running.

This is **not formal acceptance**: PR #99 is not merged or pushed in this assignment; no review was an independent human review. Open for
the owner: R1, R10 and R14 (acceptance or decision requested, §18.3 c); AC-C13-10 and AC-C13-19 remain partially verified as classified;
staging/production evidence (PB-09, PB-10, PB-12, PRD-1, PRD-3, G14); C16 and C17 obligations as recorded in the roadmap.

### 18.10 Closure verification, the delta re-review and integration readiness (C-221, continued 2026-11-30)

**AI delta re-review of the C-221 corrections** (`0c80d58b`, `91c1a501`, `2d0b1c54`, `0703bafe`; one fresh-context Claude Code subagent;
not an independent human review): no blocking finding; **two material findings**, both in `0703bafe`, corrected in `d3e033fe` (tests
`696e6b26`):
- **M-1:** past the Authority's 1..1000 registration attempts a job paused for ever under a literal `AUTHORITY_NOT_READY` (exempt from the
  outage cap since `0703bafe`), holding its source keys until expiry; it now fails at once with `AUTHORITY_UNAVAILABLE`.
- **M-2:** `AUTHORITY_NOT_READY` pauses still added to the consecutive-outage count, so one outage after convergence pauses failed the job;
  a not-ready answer now restarts the count (only five consecutive outages fail a job).
- Minors corrected in the same commit: m-2 (the `IMPORT_RECONCILIATION_UNRESOLVED` condition after a failed second evidence read is
  `EvidenceUnavailable`; an integrity stop that could not be marked is `IntegrityStopped`) and m-4 (the 100-row inline issue list puts
  rows with errors first, so ownership warnings cannot push errors out). Recorded, not changed: m-1 (sweeper ordering: failed erasures
  and always-touched unreconciled jobs can still crowd a batch; availability only, C16) and m-3 (the incident path loads all job rows to
  collect tenants; performance only).
- Each new contract test failed without its correction; `C13Import*` contract tests 353/353.
- **Targeted AI re-review of `d3e033fe`:** no blocking or material finding. Minors recorded, not changed: the exhausted-attempts failure
  reuses the outage wording (a dedicated code would be clearer); the M-1 test does not assert the revocation or cover the deferred path;
  no alternating outage/not-ready test (bounded by the approval's expiry); the m-2 escalation phase can still differ from the condition
  label in two rare paths; the inline issue table is no longer in row order and its UI caption ("the first n rows") is now approximate;
  every status poll parses and sorts all issue rows. The review loop was stopped here (owner restriction on review cycles).

**New tests (test code only):** `dce254f8` Stage B `C13ImportMacKeyRotationTests` (AC-C13-10: a simulated operator rotation inserts a
correctly wrapped version 2 key, the harness first proving its wrapping against the stack's own version 1 row; a key committed under
version 1 is still detected under version 2, the new import's MACs are version 2, and a version-2 key is detected by a further import);
`541e8257` Playwright Stale state (AC-C13-19: PG-076 and PG-026, axe at 320/768/1440 px and 200%/400% zoom, stale copy, keyboard reach
and the new-dry-run action); `f736ae79` corrects a test defect in its Tab helper (a finished import focuses its heading on load, the
PG-076 focus contract; the helper assumed focus on the body).

**Main brought in by signed merges:** `d7c6adaa` (PR #100, OPT-4G1 and the Authority option-reprotection correction, `17a75178`) and
`63038818` (PR #101, C12 R4, `8cd83924`). The merged code builds with 0 warnings; Authority tests 2536 (0 failed); architecture tests
253/253; contract tests: **one first-run failure** outside C13, `FieldSearchRetryPolicyTests.TheWaitHonoursCancellation` (timing under
full-suite load; code unchanged since C10), which then passed 5/5 run alone; recorded as a first-run failure, not as a clean pass.

**Focused Stage B at `d7c6adaa`** (fresh isolated stack, images rebuilt; C-131 `-Class` runs; every class passed on its first run, no
rerun). Main's Authority change (value/selection identity class, commit-side pairing) touches every content commit, so every C13 class
that commits content was run, 104 tests:

| Class | Run id | Result |
|---|---|---|
| `C13ImportMacKeyRotationTests` | `20261130-093809-382eef68` | 1/1 |
| `C13ImportDryRunTests` | `20261130-093902-4b28be85` | 8/8 |
| `C13ImportAuthorityContractTests` | `20261130-094140-80f3c4ff` | 4/4 |
| `C13ImportAuthorizationTests` | `20261130-094404-76bcf95d` | 13/13 |
| `C13ImportHostileInputTests` | `20261130-094551-0dd3ddcb` | 12/12 |
| `C13ImportHostileDatabaseTests` | `20261130-094720-d712b9d3` | 17/17 |
| `C13ImportExecutionRecoveryTests` | `20261130-094939-d39071bf` | 5/5 |
| `C13ImportArchiveAndDocumentTests` | `20261130-095114-cbcf9565` | 8/8 |
| `C13ImportAuditAndDuplicateTests` | `20261130-095403-ebe265a4` | 3/3 |
| `C13ImportLedgerEvidenceTests` | `20261130-095437-998550b0` | 6/6 |
| `C13ImportDuplicateLedgerReviewTests` | `20261130-100016-83befabe` | 4/4 |
| `C13ImportLateOutcomeReconciliationTests` | `20261130-100822-b8d12e4c` | 2/2 |
| `C13ImportCrashRecoveryTests` | `20261130-101809-2f556f4a` | 5/5 |
| `C13ImportConcurrencyAndPacingTests` | `20261130-102429-9348fb10` | 2/2 |
| `C13ImportClosureArchiveTests` | `20261130-102525-ef4cd8d6` | 8/8 |
| `C13ImportClosureSecurityTests` | `20261130-102739-bcfd51b6` | 6/6 |

Not re-run, with reason: `C13ImportMigrationTests` and `C13ImportUpgradeTests` (no schema, migration or Authority-schema change since
their C-220 runs); the non-C13 regression classes of §17.10 (since then C13 changed only the `Imports` feature and one audit action; the
main changes were verified by PR #100's own focused Stage B).

**Playwright `e2e/c13-pages.spec.ts`** (`chromium-desktop`, same stack, branch head `63038818`; the only difference from the image head is
documentation and an end-to-end spec): first run 19 passed, **1 failed** (the Stale keyboard test, the test defect above), 1 skipped (the
serial block stopped); after `f736ae79` the Stale block ran 5/5. All 21 tests (16 earlier states, 5 Stale) have passed at the final code.

**CI-equivalent gate at `f736ae79`:** build `EnterpriseForms.All.slnx` 0 warnings, 0 errors; `scripts/ci/run_dotnet_tests.py` **first run clean**: 4,591 total, 4,368 executed and passed, 0 failed, 223 authorized skips (Authority 2,325 + 211 skips; contract 1,694 + 12 skips; architecture 253; integrity 73; Platform Console 23); strict specification validation passed; `npm run check` (lint, typecheck, unit tests, build) passed.

**Final AC table (supersedes §18.7 for AC-C13-10 and AC-C13-19).** Passed = every Development/Test automated clause exercised, end to end
in Stage B or Playwright where a product route reaches it, at contract level where none does (stated, as for AC-C13-02).
- **AC-C13-10: Passed.** Rotation keeps detection: `C13ImportMacKeyRotationTests` (above). The key-provider outage clause is exercised at
  contract level only (`C13ImportSecondReviewTests` B2, `C13ImportLedgerReviewTests`): the stack's business key provider is the local
  keyring and injecting its outage needs a product seam; a real Key Vault outage is staging evidence (STG, PB-12). The rotation
  *operation* stays a C16 obligation (R14).
- **AC-C13-19: automated clauses Passed; Partially verified overall** until the manual NVDA and VoiceOver review (C19). The Stale state is
  now covered; cross-tenant staleness in a browser needs MO-2 switching (then a mandatory MO-2 criterion).
- Totals: **22 Passed, 1 Partially verified (AC-C13-19: manual screen-reader review only, C19), 0 Not executed.**

**Status.** C13 is implemented in Development/Test, AI-reviewed only, ready for integration under the owner's §8 conditions. **Not**
formal acceptance, not production-ready. Open: R1, R10 and R14 owner acceptance or decision (§18.3 c); manual screen-reader review (C19);
staging/production evidence (PB-09, PB-10, PB-12, PRD-1, PRD-3, G14 including DOC-MO1); C16 operator reconciliation and recovery and MAC
key rotation; C17 identity mapping and the other PB-13 production-gate deferrals.

### 18.11 Integration record (C-224, 2026-11-30)

- **Integrated:** PR #99 squash-merged into `main` as `37e0d5dd` (`--match-head-commit 2171dcd8`), under the owner's §8 conditions;
  the tree of `main` equals the tree of the verified head `2171dcd8`. The signed branch history is preserved by the signed tag
  `archive/c13-final-head-2171dcd8`.
- **Prerequisites integrated first:** PR #100 (OPT-4G1, C-222) as `17a75178` and PR #101 (C12 R4, C-223) as `8cd83924`, each squash-merged
  pinned to its verified head with an identical tree, and each brought into the C13 branch by a signed merge before its final verification.
- **Conditions at merge:** hosted CI (.NET, frontend, specifications and manifest, Docker Compose profiles) and CodeQL (actions, C#,
  JavaScript/TypeScript, Python) passed at `2171dcd8` with 0 open code-scanning alerts; all 59 branch commits signed and verified; the three
  merge commits verified by GitHub; A-24 repository protection effective (17 PASS, 0 FAIL, 7 DEFERRED under A-21); strict specification
  validation passed; generated-client drift check passed.
- **Post-merge CI on `main` `37e0d5dd`:** `ci` (.NET, frontend, specifications and manifest, Docker Compose profiles) and CodeQL (`Push on main`) both completed successfully.
- **Status:** C13 is **implemented and integrated in Development/Test; formal acceptance pending; not production-ready.** The open items
  of §18.10 stay open and assigned.

### 18.12 Owner decisions on the C13 residuals (C-226, 2026-11-30)

- **R1, option A accepted** — only within the documented threat boundary (a hostile BusinessDb administrator, who can rewrite a stored
  duplicate MAC or ledger row after commit with owner/superuser privileges) and only as a **data-quality integrity limitation** of
  cross-job duplicate detection. The acceptance does **not** cover: unauthorized record creation; duplicate registration within an
  approved import job (Authority-enforced); modification of Authority evidence; bypass of import approval; or cross-organization
  authorization violations. Option C (bind each item's source-key MAC into the Authority approved-item set; detect ledger rewrites in C16
  operator reconciliation) is a **C16 design consideration**; options B and C are not implemented.
- **R10, corrected** (owner authorization; separate signed PR). The sweeper took the Authority revocation reason from the BusinessDb
  `import_jobs.state_reason_code`, so a hostile BusinessDb chose the reason in the Authority journal (`ImportAuthorizationRevoked`) and the
  security command timeline. Now:
  - the business sends only fixed code-path reasons (`ImportRevocations`): the importer's cancel `CANCELLED`, the completion
    `COMPLETED`, an approval the business refused to bind `APPROVAL_NOT_BOUND`, every stop before completion (a step's stop or the
    sweeper's reconciliation of an ended job) `STOPPED`, the sweeper's expiry `EXPIRED`; `ForJob` refuses any other value;
  - the Authority accepts only the reasons permitted for the revoker (requester: CANCELLED, COMPLETED, APPROVAL_NOT_BOUND, STOPPED;
    business workload: EXPIRED, STOPPED), refused before anything is read;
  - because a hostile BusinessDb can still steer which path runs (for example by moving the job's expiry forward), the Authority records
    `EXPIRED` only when its own expiry has passed and `APPROVAL_NOT_BOUND` only while no item is registered, otherwise the neutral, accurate
    `STOPPED`; the journal entry and the timeline also carry the Authority-held approved, registered and first-committed item counts;
  - `COMPLETED` means "the completion step ran", not "every approved item was committed": a legitimate partial completion and a completion
    a hostile BusinessDb steered (for example by marking rows as data errors or duplicate collisions, R1) look alike to the Authority, so the
    journaled counts — not the reason — tell them apart; the Authority does not normalize `COMPLETED` because the business's completion
    invariant depends on it;
  - deployment rule: the Authority and the business are deployed together for this change (an older business sending its former stop
    codes would be refused with 422 and its revocations retried until the Authority expiry); a refused revocation is never treated as
    confirmed;
  - preserved: revoker identity, authorization identity, revocation time, the completion invariant (`COMPLETED` is sent only by the
    completion path and is the only reason a decision reads), cancel and expiry behaviour, idempotency (the first recorded reason is kept)
    and the immutable journal. The job's own state reason stays non-authoritative BusinessDb presentation metadata.
- **R14, assigned to C16.** The operator MAC key rotation tooling is a C16 deliverable with these obligations: an explicit key-management
  permission held by the Organization Owner or a security operator (never the importer); fresh phishing-resistant step-up (PB-08);
  separation of duties (a second approver is the recommended C16 default, §4C.3); a catalogued audit event with old/new key versions,
  actor, reason and correlation id, never key material; idempotent, crash-safe insert of the new version and atomic current-version
  switch; in-flight imports keep the version captured at approval; retention of every version while any ledger entry uses it (the ledger
  cannot be re-keyed); retirement only after C16 retention purges its entries; wrapping-key rewrap separate from MAC re-keying; backup and
  DR of every wrapped version and KEK version (G14); compromise response (a leaked MAC key allows brute force of low-entropy source keys).
  The existing multi-version detection (`C13ImportJobTests.Ac10…`, `C13ImportFourthReviewTests.F2…`) is preserved; C16 adds Stage B
  rotation coverage. Not implemented now.
- **OPT-4G1, assessed behaviour approved.** A field hidden by a rule during the same save is outside the editable scope; historical values
  are preserved; field-level authorization is maintained; hidden values cannot be modified (`FIELD_HIDDEN_BY_RULE` for user writes);
  required validation is not bypassed (requiredness follows the designer's rules on the post-change candidate); visibility changes never
  confer write authority. The designer-configured clear-when-hidden semantics, immutable historical revisions and the share-editor
  restriction (`CHANGE_AFFECTS_OTHER_FIELDS`) are preserved.

C13 formal acceptance remains pending.

### 18.13 R10 correction verification (C-226; Development/Test; AI-reviewed only)

- **Unit and contract:** Authority `AuthorizationAuthority.Tests` (allowlist per revoker, refusal before any read, fact-based
  normalization, first reason kept, journaled counts, timeline counts) and contract `C13R10RevocationReasonTests` (each code path's reason
  and revoker; hostile state reason and hostile expiry; `ForJob` refuses non-fixed reasons) plus the updated C13 contract classes.
- **CI-equivalent .NET gate** (`scripts/ci/run_dotnet_tests.py`, Release, at `a3f14cca`): 4 404 passed, 0 failed, 223 authorized skips
  (Authority 2 341, contract 1 714, architecture 253, integrity 73, Platform Console 23).
- **Focused Stage B** (C-131 release-testing authorization of 2026-11-30; fresh isolated `enterpriseforms-sectest` stack):
  - at `0743852f`: `C13ImportRevocationReasonTests` 3/3 (`20261130-220937-2e6381b5`), `C13ImportLateOutcomeReconciliationTests` 2/2
    (`20261130-221156-a52b2efb`), `C13ImportClosureSecurityTests` 6/6 (`20261130-222128-23117365`), `C13ImportExecutionRecoveryTests` 5/5
    (`20261130-222531-fb7b693f`), `C13ImportCrashRecoveryTests` 5/5 (`20261130-222708-4e3ba451`), `C13ImportLedgerEvidenceTests` 6/6
    (`20261130-223323-2b61ec14`), `C13ImportAuthorityContractTests` 4/4 (`20261130-223905-d2a1851c`),
    `C13ImportDuplicateLedgerReviewTests` 4/4 (`20261130-224137-095cfd43`) — 35/35, first run, no retries;
  - after the review minors, at `a3f14cca` on a fresh rebuilt stack: `C13ImportRevocationReasonTests` 3/3 (`20261130-225752-67083f07`),
    `C13ImportAuthorityContractTests` 4/4 (`20261130-225900-ebeb785d`), `C13ImportClosureSecurityTests` 6/6 (`20261130-230105-c4fdb0c6`).
  - Two existing expectations changed by design: the crash-recovery and ledger-evidence cases whose business expiry a DBA moves now record
    `STOPPED` (the Authority-held expiry had not passed).
- **AI review** (one fresh-context Claude Code subagent; not an independent human review): no blocking or material findings; minors fixed
  (`a3f14cca`: the already-revoked answer never echoes the caller's reason; completion through `ForJob`; permitted reasons in the RevokeImport
  summary and internal OpenAPI; timeline count test; records on partial completion, deployment order and superseded text). Open minor test
  gaps (accepted for now): no contract test drives the approval-refusal paths to `APPROVAL_NOT_BOUND` end to end (covered by the Authority
  unit tests and `ForJob`), and no real-stack test of a requester sending `STOPPED`.
