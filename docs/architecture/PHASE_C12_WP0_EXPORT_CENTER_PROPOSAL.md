# Phase C12 WP-0 — Export Center and personal export jobs

**Status (2026-11-28, C-209): DESIGN APPROVED by the owner with OD-C12-1 = A, OD-C12-2 = A, OD-C12-3 = A and OD-C12-4 = C
(asymmetric manifest signatures, §3.8.1); C12 Development/Test implementation AUTHORIZED (C-209) as one consolidated, unmerged PR.**
**Implementation (C-210):** implemented in Development/Test on branch `c12/export-center` (one unmerged PR; §15). Not accepted;
focused Stage B and Playwright executed under C-211 (§16); integrated into `main` as `997efaa6` (C-212, §17); outstanding-evidence reconciliation C-213 (§18: four integration-evidence
discrepancies; C12 acceptance blocked by C12-VF1); R7 corrected by DOC-MO1 (C-216, §19); not accepted; no production or Azure change.
Proposed C-208; corrected after two focused AI design reviews (§14, §14.1). Approval covers this design as amended by C-209 (§9).
- **Baseline:** `main` `90d3dedb` (C11 integrated at `32b81772`, C-207).
- **Formal acceptance:** C10 and C11 Development/Test formal acceptance are both pending and are not affected by this document.
- **What this is not:** a production design approval or an independent validation.
- **Name:** the file name keeps "PROPOSAL" for link stability, as for C10 and C11.

Normative sources:
- **`CLAUDE-DESIGN.MD`:**
  - PG-068 (authorized export builder, `/app/exports/new`);
  - PG-026 (personal exports and background jobs, `/app/jobs`);
  - PG-015 ("initiate authorized export");
  - §16 rule 6 (scope and privacy);
  - §25 (Export Center UX).
- **ADR-PB-013** and `docs/data-lifecycle/PB13_IMPORT_EXPORT_OFFBOARDING_STANDARD.md` (export contract); `docs/testing/PB13_DATA_LIFECYCLE_ACCEPTANCE_TESTS.csv` rows PB13-12…PB13-18 and PB13-27.
- **`SECURITY_GAP_ASSESSMENT.md` G10** (live revocation and long-running operations) and SEC-12/SEC-22.
- **ADR-PB-004** and `security_hardening/SEARCH_CAPABILITY_MATRIX.csv` row `authorized_export` ("Export is not search; requires audit and data minimization").
- **CLAUDE.md:**
  - §4A, §4C.4 (encrypted attachments, plaintext authorized download);
  - §4C.6, §4D (audit, denials visible);
  - §4E (exports choose invariant or presentation values and identify locale/zone);
  - §4H (scoped projections);
  - §4J ("exports and bulk downloads require short-lived re-authentication");
  - §4M/§4T (the Authority is authoritative and BusinessDb rows are untrusted);
  - §4S (child records independently authorized).
- **ADR-PB-006** (202 + status resource, idempotency, ETag), **ADR-PB-007** (coordinator, independently refreshing cards), **ADR-PB-008** (step-up; tenant switch invalidates step-up grants and queued work), **ADR-PB-010** (Canadian residency).
- **C10 WP-0:** §3.7 (step-up, G27; G25 no self-grant) and §10.11 (CONS-23 download re-check).
- **C11 WP-0 §13:** "exports and their notifications (Phase C12)".
- **Roadmap:** §3 Phase C12 row; §6 (PRD-1 gates exports requiring step-up; PRD-3 gates new key custody).

**Approved scope** (roadmap, C-193): the Export Center (PG-068), personal exports and jobs (PG-026), the PB-13 export rows, and G10 revocation during long exports and downloads.
**Exit evidence:** PB-13 export rows executed; G10 tests.

## 1. Baseline on `90d3dedb` (read-only assessment)

No export capability exists. There is:
- no export permission or Authority action;
- no `export_*` table;
- no `EXPORT_*` audit action;
- no CSV writer or formula-injection escaping;
- no PG-068 or PG-026 page.

`/app/jobs` today hosts only the PG-010 upload centre. Register rows #14, #25, #30, #37, #45, #60 and #78 list "exports absent (Phase C12)".

**Facts that shape the design:**
1. **No Worker can make a user's authorization decision.** Every user-scoped Authority decision takes a `DelegatedUserContext` carrying the user's raw assertion.
   - `RequestContext` is built only in the API, from the session principal (`BusinessAuthentication.RequireContext`); sessions last at most 8 hours.
   - Worker services hold workload credentials only (`SearchIndexBuilderHttpClient`: "No user assertion is ever sent").
   - PB-08 forbids persisting user tokens. OD-C12-1 decides how generation runs.
2. **Every security command advances the organization authorization revision.** `SecurityCommandService` sets `revision = AuthorizationRevision + 1` behind a CAS. That restarts other users' enumerations and invalidates their search snapshots.
   - So export authorization must **not** be a security command.
   - The precedent for user-assertion Authority evidence without a revision change is the catalogue `executions` endpoint (`SearchCatalogueService.RecordExecutionAsync`, journalled to the Authority `AuditJournal`).
3. **The Authority already holds the facts a complete scope needs:**
   - record-to-form binding (the authority-complete leaf index binds the header leaf to its form);
   - parent edges (`form_record#parent`);
   - discover.

   BusinessDb child links (`GetActiveChildLinksAsync`) and attachment version lists (`GetAttachmentVersionsAsync`) are untrusted projections, so they cannot prove completeness.
4. **Verification APIs:**
   - `VerifyRecordProjectionsAsync` (1..50) is Read-only, requires `ExpectedCommittedOperationId` (otherwise `HEAD_CHANGED`) and returns no `DownloadableItems`;
   - per-record `VerifyRecordProjection` returns `ReadableItems` and `DownloadableItems`;
   - `DocumentStreamAdmission` refuses a replaced version (`DOCUMENT_VERSION_CHANGED`).

| Capability | Reuse unchanged | Minimum extension | Missing (build) |
|---|---|---|---|
| Verified record content | `VerifiedRecordReader.ReadAsync` (head, staged rows, Authority `VerifyRecordProjection`, partial projection by `ReadableItems`, decryption of released rows only); `VerifyRecordProjectionsAsync` for records without documents | — | — |
| Field and document scope | `ReadableItems` and `DownloadableItems`; `AuthorizedLayout` | Expose `AuthorizedLayout` through a `FormRecords` public port (it is a static on `GetFormRecordHandler` today; ADR-ARCH-001) | — |
| Complete scope resolution | Authority leaf index (record → form), parent edges, discover; `HumanCommandStepUpGate`; `AuditJournal`; the catalogue evidence pattern | **Authority export-authorization service** (§3.4): scope resolution, step-up, journalled evidence, generation, publication and download bindings, in one new Authority table. No security command and no revision change | — |
| Explicit export permission | Per-form `field_searcher` relation pattern, changed only by `administer_security` | `record_exporter` relation and `export_records` permission; `UpdateRecordExporters` (a security command, rare, stricter than `UpdateFieldSearchers` because it requires step-up) | — |
| Download re-check (CONS-23) | `RecheckedDownloadStream`, `DocumentStreamRechecks.RequireValidSessionAsync`, 5 s interval, 64 KiB slices, `DocumentStreamInterruptedException` | An export-scope recheck delegate | — |
| Document bytes | `DocumentStreamAdmission`; `IFileEncryptionService.DecryptVerifiedAsync` | — | — |
| Artifact encryption | Envelope v2 segment construction (HKDF segment keys, key commitment) of `DocumentEnvelopeV2Cipher`; `IEncryptionKeyProvider`; Vault Transit `{prefix}-{org}-{purpose}` | New purpose `ExportArtifact` ("export-artifact") and a new AAD domain; share the internal core without changing document envelopes or vectors | — |
| Storage | `IFileStorageProvider` with Azure Blob/Azurite | `StorageArea.Exports` (container `exports`) | — |
| Durable state and sweeping | Lease and backoff pattern of `DocumentProcessingService` (hosted today in the API through `DocumentProcessingHost`); row-driven `SweepStagingAsync` | An export sweeper hosted in the Worker (service identity; deletes only by part-attempt rows) | Four business tables (§5) |
| Idempotency and concurrency | `RequireIdempotencyKey` (428), `RequireIfMatch` (412), `"{id}:{revision}"` ETags | — | — |
| Notifications | `NotificationWriter`, `InsertNotificationIfAbsentAsync` | Two kinds and one target column (§3.9) | — |
| Audit | `AuditRecorder`, `AuditEventCatalog`; existing security-incident recording | `EXPORT_*` actions | — |
| Frontend | Coordinator lanes; upload-manager pattern (survives SPA navigation); TanStack per-card refresh; browser-native download pattern | App-shell export runner | PG-068, PG-026, "Record exporters" card |
| Output writers | `System.Text.Json`, `System.IO.Compression` | — | CSV writer with formula neutralization; archive assembler |

## 2. Invariants C12 must preserve

1. The Authority is the only authorization and scope source. BusinessDb rows (job state, record lists, links, versions, form ids, authorization flags) are untrusted hints; each inclusion and each binding is decided or held by the Authority.
2. An export is never a search. There are no value predicates, filters or sorts. A scope is a form or an explicit record list, never "records whose field X = v" (ADR-PB-004). The Authority journals an export as an export, not as a search.
3. Default deny. Read alone does not permit export (PG-068): `export_records` is required on every form whose records are exported, child forms included, together with current item read and download rights.
4. Organization Owner, System Administrator and Designer status give no export or decryption right (ADR-PB-013).
5. No partial, unlabelled export. A scope the caller cannot fully see is refused with one non-enumerating answer (§25), and any later loss of access or change of content invalidates the whole job.
6. There is no plaintext at rest: no temporary files, logs, telemetry or unencrypted blobs. Artifacts are ciphertext-only under a purpose-separated key, and purge destroys the wrapped data keys.
7. Canadian processing and storage only (PB-10).
8. Existing controls are not weakened. C10 step-up, CONS-23, contributor writes (off by default), the encryption floor and C11 notification minimization stay unchanged. No command advances the authorization revision merely to authorize an export.
9. Bytes already transmitted or buffered can never be recalled. Re-checks bound further release only (G10).

## 3. Design

### 3.1 Approved export types and formats (requirements)

- **Intent:** `AuthorizedProjection` only (OD-C12-2). The caller exports what the Authority currently lets them read. `FullTenantAuthorized` and `MigrationPackage` return `422 EXPORT_INTENT_NOT_AVAILABLE` (PB13-12).
- **Format `JsonArchive`:** the full-fidelity logical representation of the authorized projection (ADR-PB-013), delivered as a ZIP of stored (uncompressed) entries containing:
  - `manifest.json` (§3.8);
  - `records/{formRecordId}.json`: record header, form version id, content revision and committed operation id; authorized typed values keyed by `fieldDefinitionId` and group occurrence id; option ids with the published labels; authorized child links;
  - `layouts/{formVersionId}.json`: the authorized projected layout, the union of fields readable in that version's exported records;
  - `documents/{fileAttachmentId}/{versionNumber}/{sanitized file name}`.
- **Format `Csv`:** the lossy tabular convenience (ADR-PB-013), labelled as lossy in the builder and the file name.
  - One form per export.
  - One row per record and one column per included field.
  - No documents, related records or repeating-group values.
- **Not offered:** any other format, delivery channel or schedule.

### 3.2 Selection and configuration (PG-068)

1. **Preview** (`POST /exports/preview`; requires `export_records`, no step-up, creates no job, decrypts nothing).
   - The Authority resolves the complete scope (§3.3), and the API verifies the items of every record, but not their values.
   - It returns:
     - the record count;
     - the document count and total bytes;
     - the **field picker**, made of fields readable in at least one in-scope record, with label, type and **classification badge** (§25 "visibly classified field/file scopes");
     - the document classification badges;
     - whether the bounds hold.
   - It discloses nothing the caller cannot already read.
2. **Submit** (`POST /exports`; step-up) with the chosen fields, or "all readable fields" (the default), plus options. The selection is part of the Authority-held scope digest.
3. **Options:**
   - documents and related records (`JsonArchive` only);
   - value conventions: invariant values (ISO 8601 dates, decimal point, option ids). The caller chooses the IANA time zone for date-time values, offset-bearing ISO 8601; the default is their effective zone, passed explicitly by the client. Recorded in the manifest and in CSV column headers (I-2).
4. **Notice:** the page states:
   - lossiness (CSV);
   - that the artifact is encrypted at rest and expires;
   - that a downloaded file is plaintext on the user's device;
   - that any later change to an included record invalidates the export (§4);
   - the counts from the preview.

### 3.3 Authorization, scope and completeness

**Scope resolution happens only in the Authority**, from Authority-held facts, at preview, at submission and at every resume.
- **Form scope:** every record the Authority binds to the form and the caller can discover.
- **Explicit list** (at most 500 ids, from PG-015 results or PG-016): every id must be discoverable by the caller. If one is not, the whole request is refused with one answer, `404 EXPORT_SCOPE_NOT_AVAILABLE`, whatever the cause.
- **Children** (when requested): every record whose Authority parent edge points to an in-scope record and that the caller can discover. BusinessDb links are not consulted.

**Order of checks** (DR-4):
1. Discoverability of the whole resolved set, which gives the single 404.
2. Bounds, which give `422 EXPORT_SCOPE_TOO_LARGE`.
3. `export_records` on every form in the resolved set, child forms included (DR-5), which gives `403 EXPORT_PERMISSION_REQUIRED`. Because it runs only after discoverability, this refusal cannot reveal the forms of ids the caller cannot see.

The Authority returns:
- the resolved record ids with their Authority-bound form ids;
- the current committed operation ids;
- the earliest grant-expiry instant over the set (`scopeExpiresOn`, as `VerifiedScope.SnapshotExpiresOn` does);
- a record-set digest;
- a journal entry (§3.4).

**Inclusion rule** (DR-12): every resolved record is included. Its contents are exactly its verified `ReadableItems`, plus its `DownloadableItems` when documents are requested. A discoverable record with no readable item contributes only its header (record id, form definition id, form version id), which discover already reveals. This rule is identical for both scope kinds.

**Content:** each record is read through `VerifiedRecordReader` under the user's current context.
- Partial projections drop repeating-group values, as today.
- **Documents and versions:**
  - partial readers get the released version only (D-3);
  - full readers get the retained versions, enumerated from the Authority-verified content history (`GetContentHistoryAsync`), never from BusinessDb version lists;
  - each version must pass `DocumentStreamAdmission`.
- **Integrity:** an `INTEGRITY_VERIFICATION_FAILED` or quarantined (423) record, child included, makes the job `Failed` (reason `INTEGRITY_VERIFICATION_FAILED`) and records the existing security incident. The export never skips a record.

**Classification:** Confidential and Restricted values are included only through this path (authorized read, `export_records`, step-up; the `authorized_export` "protected export policy"). They never enter job metadata, audit, notifications, logs or file names.

### 3.4 Authority export-authorization service and export permission

**Permission (OD-C12-3 A, C-209):** `form_definition#record_exporter: user`, with `permission export_records = record_exporter`.
- **Users only in C12** (C12-DR2-2). Team membership can be changed by an Organization Owner (`CommandPlanner.TeamMembershipAsync`), so a team grant would let someone who is not a Security Administrator confer export by adding a member. Team grants are therefore not designed (a later milestone, with `administer_security` control over membership of exporting teams).
- **Granting:** only `administer_security`, through the security command `UpdateRecordExporters`, which requires step-up (stricter than `UpdateFieldSearchers`).
- **Self-grant is prohibited directly and indirectly, in the Authority:**
  - `UpdateRecordExporters` refuses (`403 EXPORT_SELF_GRANT_REFUSED`) a subject equal to the actor;
  - with user-only tuples, no indirect path through teams exists;
  - self-join to teams is already refused by the planner.
- **Read and export are independent:** a Record exporter still needs read on every exported item. Read never confers export, and export never confers read.
- **Where it is evaluated:** only through the export-authorization service, against the gated projection (the same barrier as every Authority decision). An architecture test confirms that no other business path checks `export_records`.

**Export-authorization service** (Authority, user-assertion endpoints, catalogue evidence pattern; **no security command and no revision change**, DR-6). It has its own AuthorityDb table, `export_authorizations`, holding:
- organization, user, session digest;
- export job id;
- scope digest and record-set digest;
- `scopeExpiresOn`;
- the generation deadline;
- the publication binding (manifest digest);
- revocation state;
- single-use download authorizations (id, session digest, expiry, consumed time).

| Call | Checks | Records |
|---|---|---|
| Resolve (preview, submission, resume) | Assertion; §3.3 scope and order; `export_records` | Preview: nothing. Submission: the authorization row and a journal entry `ExportAuthorized`. Resume from a new session: atomically rebinds the authorization to that session and revokes the old binding (C12-DR2-11) |
| Step-up (submission, resume in a new session, download) | `HumanCommandStepUpGate` (synthetic in Development/Testing only; `PB08_STEP_UP_NOT_AVAILABLE` elsewhere) | — |
| Check (every advance step, every publication step, every download re-check) | Same user; the session digest of the current binding (generation) or of the consumed download authorization (download); not revoked; before the deadline and `scopeExpiresOn`; `export_records` | — |
| Bind publication (user assertion and session digest) | Receives the **manifest bytes** and the committed part list `(sequence, attemptId, ciphertextSha256)`, then validates the manifest against Authority facts (§3.8.1); once per **job**: an identical retry returns the stored result, a different one refuses and invalidates | The statement, signature, part list and manifest digest; journal entry `ExportPublished` |
| Issue download authorization | Step-up; publication bound; not expired | Single-use id (5 minutes, session-bound); journal entry `ExportDownloadAuthorized` |
| Consume download authorization | Unused, unexpired, same session | Consumed time; journal entry `ExportDownloadStarted` |
| Revoke (cancel, invalidate) | Requester, or the business workload identity (revoke-only) | Revocation; journal entry |

A hostile BusinessDb therefore cannot extend a job's scope, change its record list, reset a download authorization, or forge publication: every one of them is Authority-held (DR-2, DR-13). Real passkey step-up depends on PRD-1.

### 3.5 Submission and durable processing (OD-C12-1 option A, recommended)

- **The job is durable** (PostgreSQL state, ciphertext parts, idempotent steps). **Generation runs only inside the requesting user's own authenticated requests**, so every content decision is the user's own.
- **Export runner:** an app-shell runner, like the upload manager, issues bounded `POST /exports/{id}/advance` calls on the `file-transfer` lane while any tab of the session is open; SPA navigation does not stop it.
- **Submission:**
  1. Insert the job row (`Admitted`) under the idempotency key. A replay returns the same job id, so a retry never reaches a different Authority authorization.
  2. In one transaction with a per-user advisory lock, check the 3-open-jobs limit.
  3. Call Resolve.
  4. Store the Authority's resolved list as `export_job_records`, a hint re-checked against the record-set digest.
- **One advance step:**
  1. Take a **lease** (`job_lease_owner_text`, `job_lease_expires_on`, committed in a short transaction, so no transaction spans Authority or storage I/O; DR-22).
  2. Run the Authority Check.
  3. Process at most 25 records, 64 MiB or 10 s.
  4. Write a pending part-attempt row (object key) **before** upload (DR-10).
  5. Encrypt and upload.
  6. Commit the part and progress.

  A document larger than one step spans several parts as chunked entries (DR-16).
- **Crash safety:** an uncommitted attempt is deleted by the sweeper using its row. The next step regenerates the part with a fresh data key. A committed part is never regenerated.
- **Another session:** an advance step from a session other than the current binding gets `409 EXPORT_RESUME_REQUIRED`; it never invalidates the job. The page offers "Resume here" (step-up), which rebinds.
- **Paused:** when no session advances the job, it shows "Paused — open EnterpriseForms to continue". This is displayed, not stored. Logout, session expiry and tenant switch end the authorization's session binding (PB-08). Resuming needs Resolve in the new session with step-up, and the scope digest **and** the record-set digest must be unchanged; otherwise the job is `Invalidated`.
- **Deadline:** generation must finish within 24 hours (engineering default).

**Rejected alternative:** synchronous generate-on-download. It cannot verify before release, publish checksums, expire or be tracked on PG-026, as PB-13 requires.

### 3.6 Lifecycle, progress, cancellation, retry and failure

States: `Admitted → Generating → Publishing → Ready`. Terminal states: `Cancelled`, `Failed`, `Invalidated` and `Expired`.
- A database transition trigger permits only forward transitions.
- `Failed → Generating` is allowed through retry only.
- Business state is a hint: every step and download also runs the Authority Check.

| Event | Behaviour |
|---|---|
| Progress | Processed and total records, documents, parts; totals are the caller's own authorized set |
| Cancel (`POST /exports/{id}/cancel`, If-Match) | Requester; any non-terminal state or `Ready`. The Authority revokes the authorization. An in-flight step ends at its next check; the sweeper purges |
| Transient failure (Authority or storage unavailable, 5xx) | The step fails retryably (`lastErrorCode`) and the runner backs off `min(300, 10·2^n)` s. After 5 consecutive failures the job is `Failed` |
| Retry (`POST /exports/{id}/retry`, If-Match) | `Failed` with a retryable code only; continues from the last committed part |
| Integrity failure, scope change, content change, access loss | Terminal `Failed` or `Invalidated` (§4); no retry |
| Multiple tabs or devices | The lease serializes them; steps are idempotent by part sequence |
| Limits | At most 3 non-terminal jobs per user and organization, checked under a per-user advisory lock |

### 3.7 Artifact encryption and storage

- **Key purpose `EncryptionKeyPurpose.ExportArtifact` ("export-artifact"):**
  - document and export keys are distinct, so neither can unwrap the other's data keys;
  - Vault Transit `{prefix}-{org}-export-artifact` serves Development/Test only;
  - production custody depends on **PRD-3**, so no new deployment secret is created.
- **Per-part key:** each part attempt has a fresh random 256-bit data key, wrapped by the key provider and stored on the part row. A regenerated part never reuses a key.
- **Segments:** the envelope v2 construction (HKDF-derived segment keys with key commitment; DR-20) over 1 MiB segments, with an export AAD domain:
  - `"EnterpriseForms/ExportPart/v1"`;
  - organization id;
  - export job id;
  - part sequence and **part attempt id** (C12-DR2-7);
  - a final-part flag;
  - segment index;
  - a final-segment flag.

  This binding prevents reordering, truncation, cross-job substitution and substitution of document ciphertext. Document envelopes and vectors stay unchanged.
- **Part plaintext:** framed entries (name, length, bytes, SHA-256 **trailer**; DR-16), so bytes stream without buffering. Document bytes stream from `DecryptVerifiedAsync` into the part cipher; nothing touches disk.
- **Storage:** `StorageArea.Exports`, container `exports`, opaque keys `{org}/{exportJobId}/{partSequence}-{partAttemptId}`. The area is private, with no direct URL or SAS.
- **Purge:** deletes the blobs **and nulls `wrapped_data_key_bytes`** (crypto-erasure of the data keys, DR-11), so a soft-deleted blob version or replica stays undecryptable. The PB-10 register row before staging records blob soft-delete, versioning and replica disposition for the `exports` container.

### 3.8 Publication, manifest and integrity

**`Publishing`** is stepwise and idempotent (DR-16), with a persisted cursor:
1. **Each publication step** re-verifies at most 50 included records at their **exported committed operation ids**:
   - batch `VerifyRecordProjectionsAsync` for records without exported documents;
   - per-record `VerifyRecordProjection` for records with documents, plus `DocumentStreamAdmission` for each exported version (DR-7).
2. **Any `HEAD_CHANGED`, lost item or `DOCUMENT_VERSION_CHANGED`** makes the job `Invalidated`, reason `CONTENT_CHANGED` or `AUTHORIZATION_CHANGED` (DR-1). A snapshot whose records moved on is never published. The cost is liveness only: the user re-exports.
3. **Final step:**
   1. Write `manifest.json` as the last part.
   2. Bind publication at the Authority (manifest digest; record-set digest unchanged).
   3. Store the manifest digest on the job and in `EXPORT_GENERATED`.
   4. Set the state to `Ready`, with `expiresOn` = now + 24 hours (engineering default; organization retention policy is Phase C16).
4. **A crash** resumes at the cursor.

**Manifest (JSON):**
- schema version;
- export job id;
- organization id;
- intent and format;
- UTC creation time;
- requesting user id;
- Authority export authorization id;
- record-set digest;
- authorization revision at publication;
- value conventions and time zone;
- identity mapping requirements (PB-13): user, team and organization identifiers are organization-local Authority ids, so a re-import into another organization needs an explicit identity mapping (Phase C13);
- per record, the included item identities (field definition ids with group occurrence ids, attachment id and version), never values, so the Authority can validate them;
- the included fields (id, layout label, data type, classification);
- per record:
  - form definition and version;
  - content revision and committed operation id;
  - authorized child links;
  - **the accepted Merkle root and leaf count, only when the projection is complete** (a full reader). They are omitted for partial projections, because they would reveal the number of hidden items (§3.8.1);
- documents (attachment id, version, content type, byte length, SHA-256);
- per-entry SHA-256 and length;
- `lossy`.

**Integrity proof:**
- Server-side, every part is AEAD-authenticated. The manifest digest is **Authority-held**, so a BusinessDb or blob forgery is detected.
- The manifest carries an **asymmetric Authority signature** (OD-C12-4 C, §3.8.1) that any recipient can verify.
- The user can also compare the downloaded `manifest.json` with the digest shown on PG-026, and every entry with the manifest.

#### 3.8.1 Manifest signature (OD-C12-4 C, C-209)

**Requirement** (ADR-PB-013: "All output … has a signed/verified manifest"; "Signed Merkle manifests apply to … exported record relationships/files"; PB-13 standard: "document … eventual integrity proof independently of self-signed metadata"):
- the manifest is signed by a key the business runtime does not hold;
- a recipient can verify it from the file alone plus a trusted public key.

**Reused infrastructure.** The Authority's approved ES256 seal signing for indexed search (C-120/C-152; `ISearchSealSigner` providers):
- `LocalSearchSealSigner`: an in-process P-256 key, Development/Testing only;
- `VaultTransitSearchSealSigner`: a non-exportable Vault `ecdsa-p256` key, Docker stacks only, refused in staging and production;
- `ManagedHsmSearchSealSigner`: managed identity, no secret;
- `UnavailableSearchSealSigner`;
- `SearchSealVerifier`: pinned public keys.

No new cryptographic framework, algorithm or custody mechanism is introduced.

**Extension:**
- **Purpose separation, enforced rather than configured** (C12-DR2-4):
  - a distinct `ExportManifestSealOptions` type (section `Exports:ManifestSeal`) with **no default key name**;
  - distinct `ExportManifestSigner`, `ExportManifestSigningGate` and `ExportManifestVerifier` types, wrapping the same provider classes;
  - nothing unkeyed is shared with the search seal registration, and the HTTP client name is separate;
  - startup refuses an export key name equal to the search key name, and any export pin whose SPKI equals a search pin;
  - an architecture test confirms the export service cannot resolve the search gate or verifier;
  - the domain strings also differ (`DynamicForms/SearchEntrySeal/v1` against `EnterpriseForms/ExportManifestSeal/v1`).
- **Providers** (C12-DR2-5):
  - Development/Testing: `LocalDevelopment` or `VaultTransit` only;
  - **every other environment: `Unavailable`**, whatever is configured, until PRD-3 validates the Managed HSM signer for this purpose. Exports therefore fail closed at publication there.
- **Algorithm and format:** ES256 (ECDSA P-256, SHA-256), IEEE P1363 fixed 64-byte signatures, as the search seal providers produce and check them.
- **Signed statement:** canonical UTF-8 JSON, produced by one Authority serializer: fixed property order, no insignificant whitespace, lower-case hex, canonical lower-case UUIDs, UTC instants with millisecond precision. **Verifiers check only the signed bytes**; they reject duplicate keys and unknown properties. Its properties:
  - `domain` = `"EnterpriseForms/ExportManifestSeal/v1"`;
  - `organizationId`, `exportJobId`, `exportAuthorizationId`, `requestedByUserId`;
  - `recordSetDigest`: SHA-256 over the sorted, newline-joined `formRecordId:formDefinitionId:committedOperationId` lines, so a recipient can recompute it from `manifest.json`;
  - `manifestSha256` (computed by the Authority from the bytes it received);
  - `contentSha256`: SHA-256 of the delivered CSV bytes, for CSV only (C12-DR2-8);
  - `artifactPartsDigest`: SHA-256 over the ordered `(partSequence, partAttemptId, ciphertextSha256)` list;
  - `intent`, `format`, `publishedOn`;
  - `signingKeyName`, `signingKeyVersion`.
- **What the Authority checks before signing** (Bind publication; C12-DR2-1). Bind requires the user assertion and the current session binding. The Authority receives `manifest.json` itself (bounded: at most 500 records and 1,000 documents) and checks, against its own facts:
  1. its authorization row: same user, organization and job; not revoked or expired; scope digest unchanged;
  2. the manifest's record ids, form ids and committed operation ids equal its record set;
  3. the listed Merkle roots and leaf counts equal its accepted heads, and appear only for complete projections;
  4. the child links equal exactly the parent edges from in-scope records to resolved children: none missing, none extra;
  5. every listed item identity (field and occurrence, attachment version) is in the user's currently authorized readable or downloadable items, from the authority-complete leaf index. The head commit is the authorization anchor:
     - current items are checked against the head's leaves;
     - **retained document versions** (full readers only) are checked against the earlier accepted commits and leaves of the same record (`record_manifest_commits`, the source `GetContentHistoryAsync` uses);
     - a leaf accepted before C10 WP8 without an attachment version number cannot be confirmed, so the version is refused and the job fails closed;
  6. every included field's classification equals the Authority-held classification;
  7. the manifest's own ids and value conventions are consistent.

  Only then does it compose and sign the statement. Content hashes of values and document bytes are computed by the business runtime, which is trusted at Level 2 (BusinessDb is not). The Authority attests everything it can check from its own state. There is no sign-arbitrary-bytes endpoint (`CRYPTOGRAPHIC_SIGNING_AUTHORITY.md`).
- **Bind once per job** (C12-DR2-6). The Authority stores the statement, the signature, the part list and the manifest digest on its row. A retry after a crash with identical inputs returns the stored result; different inputs refuse and invalidate the job.
- **Delivery** (C12-DR2-8): the archive gets `manifest.signature.json`, **assembled at download from the Authority-held statement and signature**. It contains:
  - the statement bytes (base64);
  - a parsed copy, marked non-authoritative;
  - `algorithm: "ES256"`;
  - key name and version, which must equal the statement's;
  - the signature.

  It lies outside the parts digest it describes. CSV downloads are bare files, so the same document comes from `GET /exports/{id}/manifest-signature` and is shown on PG-026, and the recipient checks `contentSha256` against the CSV.
- **Trusted public keys** (C12-DR2-10):
  - `GET /api/v1/exports/signing-keys` returns the configured pins: key name, version, SPKI DER base64, SHA-256 fingerprint and validity window (`notBefore`/`notAfter`, applied to `publishedOn`);
  - pins come from Authority configuration, never from BusinessDb;
  - because that endpoint is served by the platform, **the fingerprints are also published with release evidence and operator documentation** (PB-12). Development/Test records the synthetic key's fingerprint in the stack documentation. A recipient trusts a fingerprint obtained that way.
- **Rotation and compromise:**
  - new signatures use the configured signing version;
  - a pin stays valid for verifying statements whose `publishedOn` lies inside its window, so history keeps verifying;
  - on compromise, the pin's `notAfter` is set to the compromise instant, and Ready jobs signed after it are invalidated.

  A signature means "authorized and published at `publishedOn`", not "currently authorized".
- **Verification by a recipient (offline):**
  1. Verify the signature over the statement bytes with the pinned key for (name, version), inside its window.
  2. Check the domain.
  3. Check `organizationId` and `exportJobId` equal both the expected organization and the values in `manifest.json` (the key is per environment, so the organization must be checked; C12-DR2-9). PG-026 shows the organization id beside the fingerprint.
  4. Check `manifestSha256` against `manifest.json` (or `contentSha256` against the CSV).
  5. Recompute `recordSetDigest`.
  6. Check every entry hash against the manifest.
- **Verification by the server** (at every download admission): the same checks, plus the job, authorization and part list against the Authority row. Any failure refuses the download, invalidates the job and records a security incident (PB13-16).
- **Replay and substitution:**
  - another job's, organization's or authorization's manifest or signature fails the bound ids;
  - bind once per job prevents a second signed manifest for the same job;
  - a swapped `manifest.json`, CSV or part set fails its digest;
  - an uncommitted part attempt fails `artifactPartsDigest` and the AAD.
- **Merkle:** roots and leaf counts are included, and checked by the Authority, for complete projections, as ADR-PB-013 "signed Merkle manifests" asks. Partial projections omit them, because they would reveal hidden item counts (an interpretation of the ADR for partial projections).
- **What the signature does not do:** it does not replace authorization or completeness checks, which still run at publication and download, and it does not make a revoked export retrievable.
- **Custody:** Development/Test uses an isolated synthetic key, through the local provider or a Vault Transit `ecdsa-p256` key added to the Docker bootstrap beside `search-entry-seal-v1`. **Production provisioning and custody are PRD-3.**

### 3.9 Authorized download, expiry and notifications

**Download:**
1. `POST /exports/{id}/download-authorizations` (step-up) returns a single-use Authority authorization id (5 minutes, session-bound).
2. Browser-native `GET /exports/{id}/content?downloadAuthorizationId=…`, following the document pattern outside the coordinator. The id is useless without the session cookie and is consumed once. Exposure in proxy access logs is a recorded residual; staging logging must strip the query string (PRD-4).
3. **Admission:**
   1. Consume the authorization at the Authority.
   2. Session valid.
   3. Authority Check.
   4. **Authentication pass:** decrypt and verify every part and entry hash, then parse the **authenticated** manifest (DR-2), before the first byte (PB13-16; bounded by the 2 GiB plaintext limit).
   5. Its digest must equal the Authority-held publication digest, and its record list must match the Authority record-set digest.
   6. **Full re-verification of the manifest's records and document versions** at their exported operation ids, as in publishing. Any loss or change invalidates the job.
4. **Streaming:** through `RecheckedDownloadStream`, 5 s interval. Every recheck covers (DR-9):
   - the session;
   - the Authority Check (not revoked or cancelled, before `scopeExpiresOn`, `export_records`);
   - job state `Ready` and not expired;
   - the authorization revision.

   If the revision is newer than at admission, the stream pauses for a full re-verification. The stream is **aborted at `scopeExpiresOn`** even without a revision change, which covers natural share expiry before `ExpireShare` converges (DR-8). Per-segment AEAD verification catches storage tampering between passes.
5. **Tamper:** at either pass the download is aborted, the job `Invalidated`, and **a security incident recorded** (PB13-16 "investigate"; DR-19).
6. **Headers:** `Content-Disposition: attachment` with a server-generated name `export-{yyyyMMdd-HHmm}-{8 hex}.zip` or `….lossy.csv`; `X-Content-Type-Options: nosniff`; `Cache-Control: no-store`.

Downloads may be repeated until expiry, each with a new step-up authorization and audit (PB13-17).

**Expiry and retention:** a Worker sweeper runs as a service identity and deletes only by rows. It handles:
- `Ready` past `expiresOn` → `Expired`, with the Authority authorization revoked;
- terminal jobs: blob deletion and key erasure (§3.7);
- uncommitted part attempts older than 1 hour.

Job metadata rows stay; their retention and purge belong to Phase C16.

**Notifications (I-4):**
- kinds `ExportReady` and `ExportInvalidated`, with a new single-target column `target_export_job_id`;
- the CHECK constraints are extended;
- no scope, form or record names are stored;
- PG-009 renders "Your export is ready" or "Your export is no longer available", linking to PG-026.

### 3.10 Audit

**Business `AuditEvents`** (catalog entries; no values, file names or predicates):
- `EXPORT_REQUESTED`
- `EXPORT_REFUSED`: reason code, scope digest and the requested ids exactly as supplied (DR-14). Non-enumeration constrains the response, not the audit; the requester supplied the ids.
- `EXPORT_RECORD_INCLUDED`: one per exported record (target `FormRecordId`), with exported attachment-version ids in metadata.
- `EXPORT_GENERATED`: counts and manifest digest.
- `EXPORT_INVALIDATED`: reason code.
- `EXPORT_CANCELLED`
- `EXPORT_FAILED`
- `EXPORT_DOWNLOAD_STARTED`
- `EXPORT_DOWNLOADED`: server stream completion only, never proof that the client saved the file.
- `EXPORT_DOWNLOAD_FAILED`
- `EXPORT_EXPIRED`: `ActorType` Service.

**Independent evidence that survives a hostile BusinessDb** (§4T.1): the Authority journal entries of §3.4 (scope digest, record-set digest, manifest digest, download authorizations) and the `UpdateRecordExporters` command.

### 3.11 Output security

- **CSV (RFC 4180):**
  - every field is quoted;
  - output is UTF-8 with a BOM;
  - line endings are CRLF.
- **Formula neutralization:** any string-typed cell (text, option label) starting with `=`, `+`, `-`, `@`, tab, CR or LF, or their full-width forms, is prefixed with `'`. Typed numbers and dates that we serialize are not prefixed.
- **Archive entry names:** built from ids. Document file names are sanitized:
  - no separators, `..`, control characters or reserved device names;
  - at most 120 characters;
  - zip-slip safe.

  Original names appear only inside the encrypted artifact and the user's own download.
- **Outside the artifact:** job rows, audit, notifications and logs carry ids, counts, codes and digests only.

### 3.12 Feature ownership

| Element | Owner |
|---|---|
| Four business tables; `/api/v1/exports`, `/api/v1/me/export-jobs`; the export runner; PG-068 | `Exports` (`apps/web/src/features/exports`) |
| PG-026 (export job cards plus the existing upload jobs from `/api/v1/my-upload-jobs`) | `Jobs` (`features/jobs`) |
| `record_exporter`, `UpdateRecordExporters`, the export-authorization service and `export_authorizations` | Authority |
| "Record exporters" card, `PUT /form-definitions/{id}/record-exporters` | `Search`, beside `FieldSearchersCard` |
| `AuthorizedLayout` public port | `FormRecords` |
| Two notification kinds | `Notifications` |

## 4. Revocation and G10

| Moment | What changes | Behaviour |
|---|---|---|
| After submission, before processing | Share revoked or expired, team removal, `export_records` revoked, session ended | Each advance step runs the Authority Check, then re-reads each record under the user's current context. A loss makes the job `Invalidated` (`AUTHORIZATION_CHANGED`) and its parts are purged. A new session must re-resolve with step-up, and an unchanged record set is required |
| During scope resolution | Revision moves | The Authority resolves at one consistent revision or fails `503 AUTHORIZATION_STATE_CHANGED` (retryable); no job proceeds on a partial set |
| During generation | Any of the above, or the Authority unavailable | Each record read is a fresh Authority decision. A loss invalidates the job. Authority unavailable: the step fails retryably, with no fallback and no skipped records |
| Between generation and publication | Access lost, or the record or document changed | Stepwise publication re-verifies every included record at its exported operation id. `HEAD_CHANGED`, a lost item or a replaced document invalidates the job. A stale or moved-on snapshot is never published (PB-13) |
| After publication, before download | Any of the above, natural share expiry, job expiry | Download admission re-verifies the Authority-bound manifest set. A change or loss invalidates the job; past `scopeExpiresOn` or `expiresOn` it is refused (`410 EXPORT_EXPIRED`) |
| During download | Any of the above, logout, session revocation, tenant switch, cancellation, invalidation from another tab | The 5 s recheck (session, Authority Check, job state, revision, `scopeExpiresOn`) aborts the stream. **Release window:** at most one interval plus one full re-verification, and never past `scopeExpiresOn`. **Bytes already sent, or buffered in proxies or the client, are not recalled** |
| Cancellation during a step | User cancels | The Authority revokes at once; the in-flight step fails its next check and its part is never committed |

Measured in-transit plaintext through nginx and Azure ingress remains PRD-4 (as for documents, C10 §10.11).

## 5. Schema and API

**Business tables** (UUIDv7, multiword snake_case, tenant-safe composite FKs, runtime grants SELECT/INSERT/UPDATE with no DELETE; RLS is PRD-5; all rows are hints):
- **`export_jobs`:**
  - identity and request: `export_job_id`, `tenant_id`, `requested_by_user_id`, `export_intent_name`, `export_format_name`, `export_scope_kind_name`, `scope_form_definition_id`;
  - selection: `selected_field_definition_ids` (jsonb or null for all readable), `documents_included`, `related_records_included`, `presentation_iana_time_zone_id`;
  - request binding: `scope_digest_hex`, `record_set_digest_hex`, `idempotency_key_text`, `request_digest_hex`;
  - authorization: `authority_export_authorization_id`;
  - state: `export_job_state`, `job_revision_number`, `job_lease_owner_text`, `job_lease_expires_on`;
  - progress: `total_record_count`, `processed_record_count`, `publication_cursor_number`, `committed_part_count`, `artifact_plaintext_bytes`;
  - outcome: `manifest_sha256_hex`, `last_error_code`, `consecutive_failure_count`, `invalidation_reason_code`;
  - times: `created_on`, `generation_deadline_on`, `scope_expires_on`, `ready_on`, `expires_on`, `terminal_on`;
  - unique `(tenant_id, requested_by_user_id, idempotency_key_text)`.
- **`export_job_records`:** `export_job_record_id`, `tenant_id`, `export_job_id`, `form_record_id`, `record_sequence_number`, `exported_committed_operation_id`, `exported_content_revision`, `export_job_part_id`.
- **`export_job_parts`:** `export_job_part_id`, `tenant_id`, `export_job_id`, `part_sequence_number`, `part_attempt_id`, `storage_object_key`, `wrapped_data_key_bytes` (nulled on purge), `encryption_key_reference`, `ciphertext_byte_length`, `plaintext_sha256_hex`, `ciphertext_sha256_hex`, `part_committed_on`, `part_purged_on`; unique committed `(export_job_id, part_sequence_number)`.
- **`user_notifications.target_export_job_id`**; the kind CHECK is extended.

**Authority table** `export_authorizations`, plus a child table for download authorizations (Authority migration owner, the same naming rules, journal entries in `AuditJournal`). Its contents are listed in §3.4.

**Endpoints** (`/api/v1`, generated OpenAPI and client, RFC 9457):
- `POST /exports/preview`;
- `POST /exports` (Idempotency-Key; step-up) → `202` with a `Location` header;
- `GET /me/export-jobs` (keyset, own jobs only);
- `GET /exports/{id}` (ETag). Another user's id, another organization's id and an absent id get the same `404 EXPORT_NOT_FOUND`;
- `POST /exports/{id}/advance`;
- `POST /exports/{id}/cancel` and `POST /exports/{id}/retry` (If-Match);
- `POST /exports/{id}/download-authorizations` (step-up);
- `GET /exports/{id}/content`;
- `PUT /form-definitions/{id}/record-exporters` (`administer_security`, step-up);
- `GET /exports/{id}/manifest-signature` and `GET /exports/signing-keys` (§3.8.1).

**Errors:**
- `EXPORT_INTENT_NOT_AVAILABLE`, `EXPORT_FORMAT_NOT_AVAILABLE`, `EXPORT_PERMISSION_REQUIRED` (403);
- `EXPORT_SCOPE_NOT_AVAILABLE` (404, single answer);
- `EXPORT_SCOPE_TOO_LARGE` (422), `EXPORT_LIMIT_REACHED` (429);
- `EXPORT_NOT_FOUND` (404);
- `EXPORT_NOT_READY`, `EXPORT_INVALIDATED` (409), `EXPORT_EXPIRED` (410);
- `EXPORT_DOWNLOAD_AUTHORIZATION_INVALID` (403);
- the existing `STEP_UP_REQUIRED`, `PB08_STEP_UP_NOT_AVAILABLE`, `AUTHORIZATION_STATE_CHANGED`, `INTEGRITY_VERIFICATION_FAILED`, `IDEMPOTENCY_KEY_REQUIRED` and `PRECONDITION_FAILED`.

**Pages:**
- **PG-068 `/app/exports/new`:** preview, picker with classification, options, notice, submit with step-up, then hand over to PG-026.
- **PG-026 `/app/jobs`:** one independently refreshable card per export (state, progress, paused notice, expiry, digest, cancel, retry, download), plus upload jobs. The PG-010 route is unchanged.
- **Entry points:** "Export results" on PG-015 (passes the verified result ids) and "Export this record" on PG-016.

## 6. Acceptance criteria

- **AC-C12-01:** Without `export_records` on every exported form, child forms included, the request is refused. An Organization Owner, System Administrator or Designer without record read gets nothing beyond their projection, and the unavailable intents are refused (PB13-12).
- **AC-C12-02:** A field-scoped share yields exactly the shared fields and documents. Hidden fields never appear in headers, the manifest, counts or the picker. A discoverable record with no readable item contributes its header only (PB13-13).
- **AC-C12-03:**
  - A `JsonArchive` contains, for the authorized projection, the authorized layouts, Authority-resolved child records and links, and documents with their admitted versions.
  - The manifest and the entry hashes verify (PB13-14). The archive reflects the authorized projection, not tenant migration fidelity.
- **AC-C12-04:** Revocation, expiry and content change at each moment in §4 invalidate the job or abort the download as stated, with nothing published or retrievable (PB13-15, G10).
- **AC-C12-05:** A tampered, reordered, truncated or substituted part, a manifest mismatch, or a manifest digest different from the Authority-held one refuses the download before the first byte, or aborts between passes. Each case records a security incident (PB13-16).
- **AC-C12-06:** An expired job, a reused or foreign download authorization, another session's authorization, another user's job and another organization's job are all refused (PB13-17).
- **AC-C12-07:** Artifacts exist only as ciphertext under `export-artifact` in the configured storage. Purge deletes the blobs and erases the wrapped keys. No plaintext reaches logs, telemetry, audit, notifications, job rows or disk (PB13-18 for Development/Test; the staging region proof is PB-10).
- **AC-C12-08:** One inaccessible id gives the same refusal whatever the cause, and the permission refusal is never reached before discoverability. An over-limit scope creates no job.
- **AC-C12-09:** Step-up is required for submission, resume in a new session, download authorization and `UpdateRecordExporters`. Export authorization never advances the organization authorization revision. Contributor writes stay off.
- **AC-C12-10:** Concurrent advance steps, cancellation during a step, a crash between upload and commit, retry after a transient failure, duplicate submission, and a crash during publication each give exactly one consistent outcome. No key is reused, and no uncommitted attempt survives a sweep.
- **AC-C12-11:**
  - CSV neutralizes every formula prefix in string cells.
  - Typed numbers stay numeric.
  - Values are invariant, with the time zone in date-time headers.
  - File names are server-generated and entry names zip-slip safe.
- **AC-C12-12:** The §3.10 audit events are present with no values or file names. The Authority journal holds the scope, record-set and manifest digests and the download authorizations.
- **AC-C12-13:**
  - PG-068 and PG-026 have per-card refresh, keyboard and screen-reader states, classification badges, and no stale cross-tenant data (PB13-27).
  - axe WCAG 2.2 AA passes at 320, 768 and 1440 px and at 200% and 400% zoom.
  - Manual NVDA/VoiceOver is outstanding (Phase C19).
- **AC-C12-14:** An export accepts no value predicates, and the Authority journals it as an export, not a search (ADR-PB-004).
- **AC-C12-15 (hostile BusinessDb; ADR-PB-013 item 4):** none of the following changes what is exported or released:
  - deleting, adding or remapping `export_job_records`, links, attachment versions or `form_definition_id`;
  - resetting download-authorization or state columns;
  - swapping `requested_by_user_id`.

  Each case is refused or invalidated.

- **AC-C12-17 (OD-C12-3):** `UpdateRecordExporters` refuses self-grant and team subjects; an Organization Owner changing team membership cannot confer export.
- **AC-C12-16 (OD-C12-4 C):**
  - Every published export carries an ES256 Authority signature over the canonical statement, verifiable with the pinned public key alone.
  - A modified manifest, CSV or part set, a substituted part attempt, a signature from another job or organization, a search-seal key signature, an unpinned or out-of-window key version, and a manifest claim the Authority cannot confirm (record set, head, root, link or item identity) are each rejected.
  - A repeated bind returns the same signature.
  - Old pinned key versions keep verifying after rotation.

## 7. Interpretations recorded (not owner decisions; the owner may overrule)

- **I-1 "Encrypted output" (ADR-PB-013, §25 "controlled encrypted download")** means the stored artifact is ciphertext-only and delivery is an authorized, re-checked server stream over TLS. The downloaded file is plaintext on the user's device (the §4C.4 precedent). A user-held decryption key is not designed.
- **I-2 "Date localization" (PG-068):** invariant values, with a chosen IANA time zone for date-time values recorded in the output. Locale presentation presets are not offered in C12.
- **I-3 CSV content:** one form, no documents, related records or repeating-group values, marked lossy.
- **I-4 Export notifications:** `ExportReady` and `ExportInvalidated`, because C11 §13 placed export notices in C12. They can be dropped without affecting anything else.

## 8. Technical defaults (C12-D; engineering defaults, not owner decisions)

- **Size bounds:**
  - at most 500 records per job (the approved `FieldSearch` eligible bound);
  - at most 1,000 documents;
  - at most 2 GiB of artifact plaintext;
  - at most 3 open jobs per user.
- **Steps:**
  - an advance step processes at most 25 records, 64 MiB or 10 s;
  - a publication step verifies at most 50 records.
- **Retries:** 5 consecutive transient failures make a job `Failed`.
- **Lifetimes:**
  - generation deadline 24 hours;
  - `Ready` lifetime 24 hours;
  - download authorization 5 minutes, single use;
  - recheck interval 5 s;
  - uncommitted-attempt sweep after 1 hour.
- **Format details:** 1 MiB segments, fresh data key per part attempt; ZIP with stored entries.
- **PB-09:** all bounds are configuration values validated at startup; staging benchmarks replace them.

## 9. Owner decisions

| Id | Requirement or ambiguity | Options | Recommendation | Security implications | Implementation implications (actual Claude Code time) |
|---|---|---|---|---|---|
| **OD-C12-1** | PB-13 and PG-026 call for durable background jobs, but no Worker can make a user's authorization decision (§1 fact 1), and PB-08 forbids storing user tokens | **A.** Durable job state with session-driven generation (§3.5): generation advances only through the user's own requests while a tab is open, and pauses otherwise. **B.** An Authority on-behalf-of delegation: the §3.4 authorization additionally lets a new export Worker workload identity ask the Authority to evaluate the *user's* current rights within the authorization, without the user's assertion. **C.** Synchronous generate-on-download (rejected: conflicts with PB-13) | **A** for C12; B recorded as a later option if unattended exports are needed | A adds no trust contract: every content decision is the user's own, and a compromised Worker gains nothing. B gives a service identity the ability to read, within the authorization, whatever the user can, until revocation or expiry. It needs its own adversarial tests, a separate Azure identity and PRD-7 review. A's liveness limit: an export does not progress while all tabs are closed (as for uploads, PB-07) | A: baseline. B: about +1.5–2.5 h implementation and +1 h review and Stage B |
| **OD-C12-2** | PB-13 defines three intents; `FullTenantAuthorized` and `MigrationPackage` need "independent data-governance approval", which does not exist | **A.** C12 delivers `AuthorizedProjection` only (JSON archive plus CSV). `FullTenantAuthorized`, `MigrationPackage`, record histories, and form definitions and drafts are deferred to Phase C13 (re-import) and C17 (offboarding). **B.** All three intents in C12, with a new data-governance approval workflow | **A** | A keeps every export bounded by the caller's own authorization. **The PB-13 production gate ("authorized full-fidelity portable export") stays open until the deferred intents exist.** B adds two-person governance approval and tenant-wide decryption, the highest-risk part of PB-13 | A: baseline. B: about +3–5 h, and pulls PRD-3 forward |
| **OD-C12-3** | PG-068 requires "explicit export permission"; none exists. Separation of duties for granting it is not specified | **A.** Per-form `record_exporter`, granted by `administer_security` with step-up; **a self-grant, or a grant to a team the actor belongs to, is refused** (G25 precedent). **A′.** As A, but self-grant permitted (as for `field_searcher` today). **B.** An organization-wide `data_exporter` system role via `GrantSystemRole`. **C.** Read plus step-up only | **A** | A scopes the permission to forms ("selected record scope") and prevents an administrator who can also read records from enabling their own bulk export alone. A′ allows that. B is broader. C contradicts PG-068 | A: baseline. A′: about −10 min. B: about −0.5 h. C: about −1 h, but non-compliant |
| **OD-C12-4** | ADR-PB-013: "All output … has a signed/verified manifest"; "Signed Merkle manifests apply to … exported record relationships/files". A recipient-verifiable signature needs a signing key (PRD-3 custody); Merkle roots of partial projections would disclose hidden item counts | **A.** "Verified manifest" means the **Authority-held manifest digest**. It is bound at publication and checked at every download (§3.8, §3.9), shown on PG-026 for the user to compare, and recorded in the Authority journal. Per-record accepted Merkle roots are included for complete projections only. A recipient-verifiable signature is deferred to Phase C13 (re-import), which also needs it, under PRD-3. **B.** In C12, add an Authority-held export-manifest MAC under a new `IIntegrityMacProvider` purpose (Vault Transit in Development/Test; HSM is PRD-3). The platform can verify it on re-import; a third party cannot. **C.** An asymmetric signature, verifiable by any recipient, with a new key and custody (PRD-3) | **A** | A is tamper-evident for every server path and for the user, through the Authority digest, but a recipient holding only the file cannot prove its origin. B lets the platform verify a package on re-import, but adds a new MAC purpose. C needs production key custody that does not yet exist. In every option, partial projections omit Merkle roots | A: baseline. B: about +1–1.5 h. C: about +2–3 h plus PRD-3 |

**Dispositions (C-209, 2026-11-28; refined by the second AI review, §14.1):**
- **OD-C12-1: option A approved.** Session-driven generation; no Authority on-behalf-of delegation for the Worker.
  - The UI states that processing pauses when all tabs are closed.
  - Resumption is idempotent, and the lease (§3.5) prevents competing steps.
  - A paused job keeps every expiry, cancellation and revocation rule: deadlines run while paused, and cancellation, revocation and the sweeper act on paused jobs.
- **OD-C12-2: option A approved.** `AuthorizedProjection` only, with the full-fidelity `JsonArchive` and the explicitly lossy CSV. `FullTenantAuthorized` and `MigrationPackage` stay assigned to Phases C13 and C17 with their requirements unchanged; the complete PB-13 production gate remains open.
- **OD-C12-3: option A approved.** A per-form permission granted only by Security Administrators, enforced in the Authority:
  - forms are resolved from Authority facts;
  - read does not confer export;
  - **direct and indirect self-grant, including through teams, is prohibited**: C12 grants to users only, so membership cannot confer export, and the Authority refuses a self-grant (§3.4).
- **OD-C12-4: option C approved (direction).** Asymmetric manifest signatures (§3.8.1).
  - The approved ES256 Authority seal signing is reused, under a separate key purpose.
  - The Authority-held manifest evidence is retained.
  - The signature does not replace authorization or completeness checks.
  - Development/Test keys are isolated; production custody remains PRD-3.
  - Assessment: the approved infrastructure satisfies the requirement in Development/Test without a new owner-level cryptographic or custody decision.

Everything else is an interpretation (§7) or an engineering default (§8).

## 10. Implementation work packages (one consolidated implementation PR)

One branch, one PR. Order: WP1 → WP2 → WP3, with WP4 last. No package needs a separate merge.

| WP | Deliverables | Reuses | Changes | Depends on | Acceptance | Estimated actual time |
|---|---|---|---|---|---|---|
| **C12-WP1 Authority export authorization and permission** | `record_exporter` and `export_records`; `UpdateRecordExporters` (step-up; user subjects only; self-grant refusal); the export-authorization service (resolve, check, bind and **sign** (§3.8.1: a separate `Exports:ManifestSeal` instance of the ES256 seal providers, the canonical statement, the signing-keys endpoint), issue, consume, revoke; journal entries; `export_authorizations` and download-authorization tables and migration); business client methods; endpoint and "Record exporters" card; Authority contract tests, including no revision change | `field_searcher` planner and card; catalogue evidence pattern; `HumanCommandStepUpGate`; leaf index and parent edges; `AuditJournal` | Schema relation; one command kind; one Authority service and table | OD-C12-3, OD-C12-4 | AC-C12-01, 06 (Authority part), 08, 09, 12 (Authority part), 14, 16, 17 | 70–100 min |
| **C12-WP2 Export jobs and generation** | Business tables (migration, grants, transition trigger); preview and submission; lease-based advance steps; part cipher (`ExportArtifact`, AAD domain, envelope v2 core); `StorageArea.Exports`; JSON archive and CSV writers; stepwise publication; cancel and retry; audit actions; `AuthorizedLayout` public port | `VerifiedRecordReader`, `VerifyRecordProjection(s)Async`, `GetContentHistoryAsync`, `DocumentStreamAdmission`, key and storage providers, `AuditRecorder` | New feature `Exports`; one key purpose; one storage area | WP1, OD-C12-1, OD-C12-2 | AC-C12-02, 03, 04 (generation and publication), 07, 10, 11, 12, 15 (generation) | 90–130 min |
| **C12-WP3 Download, expiry and notifications** | Download authorization and consumption; authentication pass, manifest signature and binding check; full re-verification; recheck delegate with `scopeExpiresOn`; tamper incidents; Worker sweeper (row-driven, key erasure); two notification kinds | CONS-23 classes; `SearchSealVerifier` pattern (pinned keys); security-incident recorder; `NotificationWriter` | Notification CHECK and column | WP2 | AC-C12-04 (download), 05, 06, 15 (download) | 45–70 min |
| **C12-WP4 Pages and runner** | PG-068 (preview, classification badges), PG-026, app-shell runner, PG-015 and PG-016 entry points; OpenAPI and client regeneration; Playwright `c12-pages.spec.ts`; register rows; implementation record; manifests; focused Stage B classes prepared, not run | Upload-manager pattern, TanStack sections, coordinator lanes, e2e harness | — | WP2, WP3 | AC-C12-13 | 45–75 min |

**Estimated total C12 implementation, actual Claude Code time** (calibrated to C11's 70 min actual):
- best 4.5 h, expected 6.5 h, worst 10.5 h, including OD-C12-4 C;
- the worst case allows two review-correction cycles, mostly in the Authority service and publication;
- excludes CI waiting time (about 10–15 min per push) and the focused Stage B below.

**Option deltas** (§9):
- OD-C12-1 B: +1.5–2.5 h;
- OD-C12-2 B: +3–5 h;
- OD-C12-4 C (approved): +0.5–1 h, because it reuses the approved seal signers.

## 11. Required targeted verification (in the implementation assignment)

- **Unit and contract tests:**
  - AAD binding, key commitment, no key reuse on part regeneration, and every tamper class;
  - CSV neutralization and the numeric rule;
  - the entry-name sanitizer;
  - the scope and record-set digests;
  - the single answer across all causes, and check order;
  - the state machine and its trigger;
  - idempotent submission;
  - lease races;
  - cancellation during a step;
  - crash during publication;
  - download authorization single use, expiry, session, foreign user and foreign organization;
  - audit catalog and redaction;
  - runtime grants;
  - naming;
  - endpoint ownership;
  - OpenAPI drift.
- **Authority contract tests:**
  - scope resolution ignores BusinessDb links and form ids;
  - child forms need `export_records`;
  - the G25 rule;
  - step-up refusal;
  - no authorization-revision change for any export-authorization call;
  - journal contents.
- **The full .NET CI-equivalent gate**, and frontend lint, typecheck, unit tests and build.
- **AI technical review:** fresh-context Claude Code subagents, never described as independent human review (A-24).

## 12. Eventual focused Stage B (release-testing authorization, C-131; fresh isolated stack)

- **`C12ExportAuthorizationTests`:**
  - no `export_records`, and child forms without it;
  - Organization Owner without read;
  - partial share projection exactness and header-only records;
  - an explicit list containing one inaccessible id;
  - children reachable only by Authority parent edges;
  - step-up refusal;
  - unavailable intents;
  - another organization's job;
  - the G25 self-grant rule.
- **`C12ExportRevocationTests` (G10):**
  - revocation, team removal and share expiry before processing, during generation, between generation and publication, after publication, and during download, with BusinessDb and blob inspection;
  - natural share expiry during a download (`scopeExpiresOn`);
  - content change after generation;
  - logout during a download;
  - an Authority outage mid-job.
- **`C12ExportArtifactTests`:**
  - raw blob bytes are ciphertext;
  - part tampering, reordering and truncation, with an incident recorded;
  - wrong-purpose key;
  - manifest round trip and Authority digest;
  - expiry and replay;
  - purge with key erasure;
  - crash and sweep with the real Worker.
- **`C12ExportHostileDatabaseTests`** (AC-C12-15): record-list, link, version, form-id, authorization-column and requester tampering.
- **`C12ExportFailureRecoveryTests`:** two sessions advancing; cancel during a step; injected storage failure and retry; crash during publication.
- **Playwright `c12-pages.spec.ts`.**
- **Regression classes:** `C10ShareLifecycleTests`, `DocumentTests` (CONS-23), `C11NotificationTests`, `FieldSearchExecutionTests` (no revision churn from exports).
- **Estimated:** 2–3 h including stack setup; worst case 4 h with one correction cycle.

## 13. Production and later-milestone dependencies (unchanged by C12)

- **PRD-1:** real passkey step-up for submission, resume, download and `UpdateRecordExporters`.
- **PRD-3:** production custody of the `export-artifact` key and of the `export-manifest-seal-v1` signing key (Managed HSM); no production key is provisioned by C12.
- **PRD-4:**
  - in-transit plaintext after revocation, through nginx and Azure ingress;
  - query-string stripping in access logs;
  - export throughput at PB-09 volume (100K records per organization exceeds the 500 bound).
- **PRD-5:** RLS for the new business tables.
- **PRD-7:** independent review of §3.3, §3.4, §4 and OD-C12-1.
- **PB-10:** a residency register row for the `exports` container (soft-delete, versioning, replicas) before staging.
- **Phase C13:** re-import of `JsonArchive` (verifying the §3.8.1 signature) and `MigrationPackage`.
- **Phase C16:** retention and purge of job metadata, and organization expiry policy.
- **Phase C17:** `FullTenantAuthorized` with data-governance approval, and the offboarding export receipt.
- **Phase C19:** manual NVDA/VoiceOver.
- **C10 and C11:** formal acceptance and every recorded obligation remain open and unaffected. That includes the C11 pending-approval liveness residuals (including an indefinitely pending approval), manual NVDA/VoiceOver, product and independent human review, PRD-1/4/5/7, C16 retention and purge, and the stale C10 browser assertion in `accused-workflow.spec.ts`.

**Not designed here:**
- audit-log export (PG-054's "export permitted audit subset" belongs to the audit milestones);
- scheduled or e-mailed exports;
- external destinations;
- imports.

## 14. Focused AI design review (C-208; one Claude Code subagent with fresh, read-only context; not independent human review)

The reviewer checked the design against the code and found 23 items. All are corrected in the sections above; none needed an owner decision beyond the §9 additions.

| Id | Severity | Finding | Disposition |
|---|---|---|---|
| C12-DR-1 | Blocking | Re-verification requires the expected head, so content edits after generation could not "not count" | Fixed: a head or document-version change invalidates the job (`CONTENT_CHANGED`), with a liveness cost only (§3.8, §4) |
| C12-DR-2 | Blocking | The download re-verification set came from forgeable `export_job_records` | Fixed: authentication pass first, re-verification from the authenticated manifest, compared with Authority-held manifest and record-set digests (§3.4, §3.9) |
| C12-DR-3 | Blocking | Children and retained versions came from BusinessDb projections (silent omission) | Fixed: children from Authority parent edges and discover; versions from Authority-verified content history; a quarantined child fails the job (§3.3) |
| C12-DR-4 | Blocking | `export_records` checked on untrusted form ids, before discoverability (an oracle) | Fixed: Authority-bound forms; discoverability first (§3.3) |
| C12-DR-5 | Should-fix | Child forms exported without `export_records` | Fixed: required on every exported form |
| C12-DR-6 | Should-fix | Every command bumps the authorization revision (R-1 was certain) | Fixed: export authorization is an Authority evidence service, not a command, and changes no revision (§3.4) |
| C12-DR-7 | Should-fix | The batch verification API has no `DownloadableItems` | Fixed: per-record verification for records with documents (§3.8) |
| C12-DR-8 | Should-fix | Natural share expiry is not covered by revision checks | Fixed: `scopeExpiresOn` bound (§3.3, §3.9) |
| C12-DR-9 | Should-fix | Rechecks omitted job state | Fixed (§3.9) |
| C12-DR-10 | Should-fix | Storage has no list operation, so orphans cannot be found | Fixed: pending attempt rows before upload (§3.5) |
| C12-DR-11 | Should-fix | Purged parts kept their wrapped keys | Fixed: key erasure on purge; PB-10 disposition (§3.7) |
| C12-DR-12 | Should-fix | "Readable" was undefined for share recipients | Fixed: inclusion rule (§3.3) |
| C12-DR-13 | Should-fix | Single-use and session binding held only in BusinessDb | Fixed: Authority-held and consumed (§3.4) |
| C12-DR-14 | Should-fix | Refusals and document ids were missing from the audit; no independent evidence | Fixed (§3.10) |
| C12-DR-15 | Should-fix | The picker came after the digest that binds the selection | Fixed: preview call (§3.2) |
| C12-DR-16 | Should-fix | Publication was one unbounded request; document and step size conflicted; the hash sat before the bytes | Fixed: stepwise publication, chunked entries, hash trailer |
| C12-DR-17 | Should-fix | The ADR-PB-013 signed-manifest requirement was weakened without a decision; self-grant; classification display | Raised as OD-C12-4 and OD-C12-3 (G25); classification badges added |
| C12-DR-18 | Should-fix | Reusing the search catalogue would journal an export as a search | Fixed: no catalogue reuse; the Authority journals export entries |
| C12-DR-19 | Should-fix | Tampering did not "investigate", and there were no hostile-database tests | Fixed: security incident; AC-C12-15; Stage B class |
| C12-DR-20 | Nit | Use the envelope v2 key-commitment construction | Adopted |
| C12-DR-21 | Nit | `AuthorizedLayout` crossed a feature boundary; the per-version layout was undefined | Public port; union of readable fields |
| C12-DR-22 | Nit | Long transactions, job-limit race, idempotent job id, query-string id, cross-organization test | Lease, per-user lock, id fixed before the Authority call, residual recorded, test added |
| C12-DR-23 | Nit | "Mirrors" `field_searcher` was inexact | Now "stricter than" |

The reviewer judged OD-C12-1…3 genuine and fairly presented, and found no unapproved feature.

### 14.1 Second focused AI design review (C-209; amended design; Claude Code subagent with fresh, read-only context; not independent human review)

| Id | Severity | Finding | Disposition |
|---|---|---|---|
| C12-DR2-1 | Blocking | The Authority signed a business-supplied digest of a manifest it never saw (unchecked claims) | Fixed: Bind receives the manifest and validates record set, heads, roots, links and item identities against Authority facts before signing (§3.8.1) |
| C12-DR2-2 | Blocking | An Organization Owner could confer export by adding a member to a team that holds `record_exporter` | Fixed: user subjects only in C12; team grants deferred (§3.4) |
| C12-DR2-3 | Should-fix | Provenance semantics for team paths were undefined | Moot after DR2-2 (no team tuples); single evaluator plus architecture test |
| C12-DR2-4 | Should-fix | Key separation held only by configuration defaults | Fixed: distinct types with no default, startup refusal of shared names or keys, architecture test |
| C12-DR2-5 | Should-fix | An unvalidated HSM signer could be activated before PRD-3 | Fixed: `Unavailable` outside Development/Testing |
| C12-DR2-6 | Should-fix | Bind-once deadlocked on a crash; resume could allow two signed manifests | Fixed: once per job, idempotent retry, stored statement and signature |
| C12-DR2-7 | Should-fix | Uncommitted part attempts were AAD-valid; the ciphertext hash was missing | Fixed: attempt id in AAD and parts digest; `ciphertext_sha256_hex` |
| C12-DR2-8 | Should-fix | Signature placement was undefined; CSV was unverifiable | Fixed: signature assembled at download; `contentSha256`; endpoint listed |
| C12-DR2-9 | Should-fix | The per-environment key lets another tenant's export verify | Fixed: recipient checks organization and job; organization shown on PG-026 |
| C12-DR2-10 | Should-fix | Pin distribution, rotation and compromise were unspecified | Fixed: published fingerprints, validity windows, compromise procedure, signature meaning |
| C12-DR2-11 | Should-fix | Cross-session advances and later-session downloads broke on the session binding | Fixed: `EXPORT_RESUME_REQUIRED`, atomic rebind, download-session binding |
| C12-DR2-12 | Should-fix | The parsed statement copy could diverge; envelope fields did not have to match | Fixed: bytes-only verification, strict parsing, matching envelope |
| C12-DR2-R1 | Blocking (re-check) | Retained document versions could not be checked against the head alone, so full-reader document exports could never publish | Fixed: earlier accepted commits of the same record; pre-WP8 null versions fail closed; classifications and exact child-link sets also checked (check 4–6) |
| C12-DR2-13…15 | Nits | Bind requirements; revoke-only service; wording; nested teams | Fixed or moot |
| (PB-13) | — | Manifest omitted "identity mapping requirements" | Added to the manifest |

No blocking finding remains. No new owner decision is needed: restricting `record_exporter` to users narrows the engineering default and stays within OD-C12-3.

## 15. Implementation record (C-210; Development/Test only; not accepted)

**Branch:** `c12/export-center` from `main` `d8db7021`; one consolidated implementation PR, **not merged**. All commits are signed.

| Package | Commits | Content |
|---|---|---|
| C12-WP1 Authority | `718bf4e9`, fix `77e442d2` | `record_exporter`/`export_records`; `UpdateRecordExporters` (users only, step-up, `EXPORT_SELF_GRANT_REFUSED`); export-authorization service (Resolve, Check, Bind with checks 1–7 and ES256 signing, download authorization issue/consume, revoke, signing keys) with `export_authorizations` and download-authorization tables; journal kinds; business port; `PUT …/record-exporters`. `77e442d2` fixes a WP1 defect found during WP2: Bind check 4 now expects exactly the Authority-resolved children |
| C12-WP2/WP3 business | `eb41ebfa`, Stage B `004bc59a` | `Exports` feature: `export_jobs`, `export_job_records`, `export_job_parts`, notification target; forward-only trigger; endpoints of §5; session-driven generation with leases; `export-artifact` part cipher (envelope v2 core, export AAD); JSON archive and CSV writers; stepwise publication and Bind; download with authentication pass, signature and statement verification and CONS-23 rechecks; Worker sweeper; notifications; audit |
| C12-WP4 frontend | `03224acc` | PG-068, PG-026, app-shell export runner (per-job Web Lock, server lease authoritative), PG-015/PG-016 entry points, PG-009 notifications, Record exporters card, timeline kinds, ESLint boundary fixes, prepared `e2e/c12-pages.spec.ts` |
| Review fixes | `ae2f6344`, `f4f5a6d5`, `acf06da5`, `6ee4d4ab`, `529db6de` | §15.2 |
| CodeQL remediation | `99517cb1` | PR #94 CodeQL alerts #10 (`cs/user-controlled-bypass`: the Authority Check purpose came from the request body) and #9 (`js/incomplete-sanitization`, a test regex) fixed by code change, not dismissed (C-168 precedent): one Authority route per check purpose with a server-determined purpose and no purpose on the wire; the test matches by substring |

### 15.1 Signing reuse (OD-C12-4 C)

The approved Authority ES256 seal providers (C-120/C-152) are reused through a separate options type and key purpose
(`Exports:ManifestSeal`, key `export-manifest-seal-v1`, no default name), its own signer, gate and verifier, and a separate
Vault HTTP client. Startup is refused when the export key name or a pin is shared with the search seal. Only Development and
Testing configure a provider (local or Vault Transit); every other environment is `Unavailable`, Managed HSM included. The
gate signs only the canonical serialization of an export statement. The synthetic Development/Test key fingerprint is recorded
in `docs/dynamic-forms/export-manifest-seal-format.md`. No production key was provisioned; production custody stays PRD-3.

### 15.2 Fresh-context AI implementation reviews (Claude Code subagents; not independent human review)

**Backend and Authority review** (commits `718bf4e9`…`004bc59a`): 2 blocking, 4 material and 8 minor findings, plus one
gap found by WP4. All were confirmed against the code and fixed in `ae2f6344`, `f4f5a6d5` and `acf06da5`:

| # | Severity | Finding | Fix |
|---|---|---|---|
| R1 | Blocking | Five export output sources matched the `artifacts/` ignore rule and were in no commit | Folder renamed `ArtifactFormat/`; new CI unittest `scripts/ci/test_ignored_sources.py` fails on git-ignored sources |
| R2 | Blocking | Retained document versions invalidated every publication | One shared retained-version derivation for publication and download; tests through the real `VerifiedExportRecordSource` |
| R3 | Material | Values could be omitted under a "Complete" claim | Bind requires listed items to equal the readable projection (`ITEMS_INCOMPLETE`, `DOCUMENTS_INCOMPLETE`); missing field definitions fail closed |
| R4 | Material | Refused submissions locked users out of the open-job limit | Only authorized jobs and Admitted jobs under 2 min count; step-up and session refusals fail the job at once |
| R5 | Material | Retained fields failed "all readable fields" after generation | Classification from the latest published version containing the field; unclassifiable fields left out of the picker and refused at submission (`EXPORT_FIELD_NOT_EXPORTABLE`) |
| R6 | Material | Long steps could outlive the lease; concurrent final steps | Lease renewal during steps; every commit conditional on lease owner and job revision |
| R7–R14 | Minor | Selection versus documents and layouts; shortened share expiry; narrowing during generation; signature document after 24 h; gate byte binding; independent pins outside Development/Testing; unclassified 500s and preview counts; expiry hint columns | Each fixed with a test (`readable_projection_digest` → `EXPORT_SCOPE_CHANGED`; Check lowers `ScopeExpiresOn`; `PublishedRead` purpose; canonical-bytes gate; startup fingerprint requirement; classified failures; immutable hints) |
| R15 | Gap | Record exporters could not be listed | `GET /api/v1/form-definitions/{id}/record-exporters` (Security Administrators only) and card list |

**Frontend review** (commit `03224acc`): 4 material and 9 minor findings, all confirmed and fixed in `529db6de`: refused
downloads no longer navigate the SPA (`download` attribute, no reusable link); a runner stopped by a transport timeout backs
off instead of stopping, and a stopped job shows "Stopped in this tab" with "Continue here" rather than "Paused"; field
choices survive option changes; "Export this record" passes the record id in history state, bound to the organization, not
in the URL; inline signing keys; error text for all export codes; idempotency key reset on reuse; 429 limit not retried;
live-region, alert and checkbox-description fixes; focus after Cancel and Resume; organization-bound cursors; forms error
state; step-in-progress backoff; deeper ESLint boundary patterns and app-shell-only runner import.

**Fail-without-fix evidence:** for the backend, only R2 and R6 were demonstrated by reverting the fix; the other tests are
inferred from the code to fail without it. For the frontend, 23 new tests were shown to fail against the pre-fix sources.

### 15.3 Verification (final CI-equivalent checkpoint)

On `529db6de` (Windows, Release; the same steps as `ci.yml`). After the CodeQL remediation `99517cb1`, the .NET gate was rerun: PASS, total 4,145, executed and passed 3,922, failed 0, authorized skips 223; `npm run check` 738 passed; no published OpenAPI drift (the internal Authority contract changed as intended). Results on `529db6de`:

- solution build: 0 warnings, 0 errors; Stage A security and Stage B test projects build with 0 errors (compile only);
- OpenAPI regenerated from compiled endpoints: no drift (`git diff --exit-code -- contracts/openapi`);
- `run_dotnet_tests.py`: **PASS**, total 4,140, executed 3,917, passed 3,917, failed 0, authorized skips 223 (Authority 2,269 + 211 skips; Contract 1,313 + 12 skips; Architecture 239; Integrity 73; PlatformConsole 23);
- CI Python self-tests (`test_test_results`, `test_stage_b_groups`, `test_ignored_sources`): 48 OK; no git-ignored source files;
- `npm run check`: lint, typecheck, 91 files / 738 tests passed, build OK;
- `validate-specifications.py --strict`: pass after manifest regeneration.

Not executed: focused Stage B (`C12ExportAuthorizationTests`, `C12ExportRevocationTests`, `C12ExportArtifactTests`,
`C12ExportHostileDatabaseTests`, `C12ExportFailureRecoveryTests`; registered in `stage-b-groups.json`; compile only) and
Playwright `c12-pages.spec.ts` (typechecks only). Nothing ran against a real PostgreSQL, Authority, Azurite or Vault, so the
migrations' triggers and runtime grants are tested as SQL and source text only.

### 15.4 Open obligations and residuals

- **Execution:** focused Stage B (release authorization, C-131); Playwright axe at 320/768/1440 px and 200%/400% zoom;
  manual NVDA/VoiceOver (Phase C19).
- **Production (unchanged):** PRD-3 custody of `export-manifest-seal-v1`; PRD-1 passkey step-up; PB-10 Canadian region
  proof for the `exports` container; PB-12 publication of seal fingerprints with release evidence; the PB-13 production gate
  stays open; `FullTenantAuthorized` and `MigrationPackage` remain with Phases C13/C17, unchanged.
- **Residuals:** bytes already sent cannot be recalled; the download authorization id travels in the query string (§3.9);
  an `InvalidOperationException` from the signed-schema encoder is not classified as an integrity incident (to avoid false
  incidents on database faults); the scope expiry is lowered by any earlier-expiring share of the user (conservative); the
  chosen time zone is validated at submission, not preview; the PG-010 Upload Center still shows raw upload codes; the lease
  renewal and 2-minute admission window are constants.
- **Acceptance:** C12 formal Development/Test acceptance is pending; C10 and C11 formal acceptance remain pending.

## 16. Focused verification (C-211; owner release-testing authorization; Development/Test only; not accepted)

The owner authorized one coordinated focused C12 Stage B execution, in scope only, on a fresh isolated stack: the
`enterpriseforms-sectest` compose project, recreated with `down -v` and `up --build --wait` from the candidate. No persistent
Development, Test, Staging or Production resource was used, and no production key was provisioned.

### 16.1 Pre-verification

- **Candidate:** PR #94 head `7eb5c74f`; every commit signed.
- **Decisions:** the WP-0 and OD-C12-1…4 are as approved (C-209).
- **CI and review:** hosted CI and CodeQL green; every AI review disposition is recorded in §15.2 with nothing blocking unresolved.
- **Governance:** A-24 is effective.
- **Scope:** only C12.

Coverage check: the five prepared classes (17 tests) did not cover the whole WP-0 §12 list or the owner's verification list.
The missing tests were added to those classes and to a new class, `C12ExportFormatAndAuditTests`, registered in
`stage-b-groups.json` (commit `61045424`).

### 16.2 Stage B results (run ids `20261129-…`; evidence under `artifacts/test-runs/<run id>/`)

| Class | First run (as prepared, `7eb5c74f`) | Final passing run | Commit | Result |
|---|---|---|---|---|
| `C12ExportAuthorizationTests` | 025936-932cca4c 4/4 | 040800-43a9af48 | `f347f5cc` + tests | 10/10 |
| `C12ExportRevocationTests` | 030026-0bd65313 4/4 | 042123-4e3ae147 | `61045424` | 17/17 |
| `C12ExportArtifactTests` | 030054-095b70ce 2/3 | 035548-a6ea45f1 | `f347f5cc` + tests | 14/14 |
| `C12ExportHostileDatabaseTests` | 030153-adbadb74 3/6 | 035339-f99ec95c | `f347f5cc` + tests | 14/14 |
| `C12ExportFailureRecoveryTests` | 030233-80bbcac5 2/3 | 040151-a099744e | `f347f5cc` + tests | 6/6 |
| `C12ExportFormatAndAuditTests` (new) | — | 035224-9f63f4f7 | `f347f5cc` + tests | 5/5 |

Every final run uses images built from `f347f5cc`. Its test sources differ
from `61045424` only in doc comments. **Total: 66/66 passed, 0 skipped.**

Intermediate runs on the way to the final ones: 030940-92aeec4b, 031026-23875c81, 031128-ac395d39, 031504-8682bb01,
031608-6be68ab9, 033132-4ca96efd, 033251-39520277, 033444-3ecb137a, 033827-142f6302 and 034445-0d9294c9. They are superseded
by the final runs above.

**Regression classes** (all on `61045424`, all passed, all from WP-0 §12 or from code that C12 touched):

| Run | Class | Passed | Why run |
|---|---|---|---|
| 040934-95190eb3 | `FieldSearchExecutionTests` (`-ExcludeBenchmarks`) | 14/14 | WP-0 §12 |
| 041359-891700f5 | `C10ShareLifecycleTests` | 9/9 | WP-0 §12 |
| 041913-2bdc9bd8 | `DocumentTests` (CONS-23) | 3/3 | WP-0 §12 |
| 041948-e00d1ed0 | `C11NotificationTests` | 4/4 | WP-0 §12 |
| 042022-8da77e63 | `SharingTests` | 2/2 | `AuthorizedLayout` moved behind the FormRecords port |
| 042044-9a14eab2 | `FieldSearchApprovalTests` | 5/5 | `FieldSearchPolicyHandlers` refactored |
| 042842-9c6a676b | `C10DownloadRecheckTests` | 5/5 | blob read path changed by the storage fix |
| 043114-8143c54c | `DocumentEncryptionAuditTests` | 5/5 | `EncryptionKeyPurpose.All` gained `ExportArtifact` |

Neither the full Stage B nor any Stage B group was run.

### 16.3 Defects found and fixed

| # | Defect (found by) | Root cause | Fix (commit) | Proof |
|---|---|---|---|---|
| V1 | Product: a storage outage answered 500 instead of a retryable 503 (run 030233-80bbcac5) | After the Azure SDK exhausts its retries it throws an `AggregateException` of `RequestFailedException`s. The provider mapped only a single `RequestFailedException` | `AzureBlobFileStorageProvider` maps that aggregate to `IOException` in open, upload and delete (`f9dc265a`) | `C12ExportFailureRecoveryTests.AStorageOutageFailsTheStepRetryablyAndTheJobCompletesAfterRecovery` (031128-ac395d39) |
| V2 | Product: losing read access was treated as an integrity failure and raised false security incidents (run 031608-6be68ab9) | Every batch `VerifyRecordProjections` failure other than `HEAD_CHANGED` was counted as integrity evidence. The Authority answers `RECORD_UNAVAILABLE` when the caller can no longer read the record, and `AWAITING_ARCHIVE` while a checkpoint awaits its receipt | `RECORD_UNAVAILABLE` → authorization change (Invalidated, no incident); `AWAITING_ARCHIVE` → transient; the preview answers 503 for both; every other code is still integrity with an incident (`f347f5cc`; contract test `2f37a2eb`) | `C12ReviewFixTests.ABatchRecordUnavailableIsAnAuthorizationChangeWithoutAnIncidentAndAwaitingArchiveIsTransient` fails before the fix and passes after; Stage B revocation-before-publication and notification tests assert `AUTHORIZATION_CHANGED` and zero incidents |
| T1…T7 | Test defects | Harness and assertion errors, listed below | Fixed in the tests (`61045424`, `6274f454`) | Final runs above |

The test defects:
- Hostile writes were refused by the business guard trigger. The attacker now disables the trigger first, as a DBA can.
- A record_exporter revoked during a download does not stop a new download authorization being issued; the next download's admission refuses it (§3.4). The assertion was corrected.
- A Decimal field used the wrong control name.
- Free text is encrypted by default, so the deleted-value test now targets `field_encrypted_values`.
- An owner's export has no scope expiry, so the runtime-role tests use a Reader whose share expires.
- Azurite is now paused before the step starts.
- The Playwright readiness check waited on an aria-label rather than on visible text.

### 16.4 G10 server-side cutoff observations

Test setup:
- The document is 12 MiB and the artifact plaintext is 12,585,624 B.
- The client reads at about 420 KiB/s inside the Docker network.
- The configured CONS-23 recheck interval is 5 s.
- "Server abort" is the server's own `EXPORT_DOWNLOAD_FAILED` audit instant minus the moment the revoking action was accepted.

Run 042123-4e3ae147:

| Case | Bytes at action | Bytes received in total | Server abort | Reason |
|---|---|---|---|---|
| Sign-out / session revoked | 656,565 | 9,830,406 | 4.39 s | `SESSION_INVALID` |
| `record_exporter` revoked | 656,565 | 10,354,694 | 4.76 s | `EXPORT_PERMISSION_REQUIRED` |
| Team removal | 980,149 | 8,323,078 | 2.70 s | `REVERIFICATION_FAILED` |
| Share revoked | 984,245 | 7,929,862 | 1.66 s | `REVERIFICATION_FAILED` |
| Cancelled from another tab | 722,101 | 8,192,006 | 3.45 s | `EXPORT_AUTHORIZATION_REVOKED` |
| Natural share expiry (from the expiry instant) | 918,709 | 12,058,630 | 5.14 s | `SCOPE_EXPIRED` |

What the cutoffs show:
- The server always stopped within about one recheck interval; the earlier run at `f347f5cc` measured 2.5–5.5 s.
- About 7–11 MB still reached the client after the action, from socket buffers in transit. In the natural-expiry case that was
  almost the whole artifact.
- **Bytes already sent or buffered are not recalled.** This is the PRD-4 in-transit residual; it must be measured through web
  nginx and Azure ingress in staging (PRD-4, PB-09).
- Every aborted stream recorded `EXPORT_DOWNLOAD_FAILED` and no `EXPORT_DOWNLOADED`.

The revocation, expiry, content-change and Authority-outage cases at the other stages all ended without bytes released: before
generation, during generation, between generation and publication, and between publication and download. An invalidated
artifact could not be downloaded afterwards.

### 16.5 Real database enforcement (executed, not SQL-text assertions)

- **Business runtime role `business_api_runtime`** (not a superuser):
  - `DELETE` on `export_jobs`, `export_job_records` and `export_job_parts` is denied.
  - Ungranted columns are denied: `requested_by_user_id`, `export_job_records.form_record_id` and the part ciphertext digest.
  - On granted columns, the real triggers refuse with:
    - `EXPORT_JOB_AUTHORIZATION_IMMUTABLE`
    - `EXPORT_JOB_EXPIRY_IMMUTABLE` (`expires_on`, `scope_expires_on`)
    - `EXPORT_JOB_TRANSITION_REFUSED` (Ready→Generating, Cancelled→Ready)
    - `EXPORT_JOB_REVISION_LOWERED`
    - `EXPORT_JOB_TERMINAL`
    - `EXPORT_JOB_PART_TRANSITION_REFUSED` (committed part, wrapped-key rewrite)
    - `EXPORT_JOB_RECORD_IMMUTABLE`
- **Authority runtime role `authority_runtime`** (not a superuser):
  - `DELETE` on `export_authorizations` and `export_download_authorizations` is denied.
  - The manifest digest and artifact expiry are bound once.
  - The record-set digest is immutable.
  - The scope expiry can only move earlier.
  - A consumed download authorization is immutable.
  - A revocation is final.

### 16.6 Artifacts, cryptography and processing (executed)

- **Raw storage:**
  - Raw blobs are ciphertext.
  - Known plaintext values and file names were not found in any blob.
- **Integrity checks, each refused before the first byte and recorded as an incident:**
  - reordered parts, truncated parts and a tampered part;
  - a substituted manifest from another job;
  - a statement replayed across jobs or across organizations;
  - a key substituted from a document version or from another job.
- **Download authorization:**
  - a second use is refused;
  - use from another session is refused;
  - an expired job answers 410;
  - a job that is not Ready is refused.
- **Recipient verification:** using `GET /exports/signing-keys` pins, ES256 verified and the statement checked against the
  manifest and parts.
- **Purge:** the real Worker purged an invalidated export, so blobs are gone and wrapped keys are NULL.
- **Crash sweep:** for a crash between upload and commit, `part_created_on` was backdated through superuser SQL, because the 1 h
  age is not configurable on the stack. The real Worker removed the uncommitted attempt, and the regenerated part used a fresh
  attempt and key.
- **Hostile BusinessDb (AC-C12-15):** remapping links or forms, tampering with document versions, resetting authorization
  columns, swapping the requester and deleting a value row under a "complete" claim all fail closed. Nothing extra was released.
- **Processing:**
  - The open-job limit answers 429 for the 4th job.
  - Of two concurrent advances, one gets `EXPORT_STEP_IN_PROGRESS`.
  - A long step renewed its lease (+47 s).
  - Submission is idempotent.
  - A crash during publication followed by a rerun gave exactly one manifest equal to the Authority's.
- **Formats and audit:**
  - The JSON archive keeps full fidelity: layouts, children and links, document versions, and entry hashes equal to the
    manifest.
  - The CSV carries the lossy marker, quotes every field and uses a BOM and CRLF. Formula injection is neutralized for `=`,
    `+`, `-`, `@`, tab, CR and the full-width variants. Numbers stay numeric.
  - Field and document selection is honoured.
  - `EXPORT_*` audit events carry no values or file names.
  - The ExportReady and ExportInvalidated notifications reach only the requester. Another user of the same organization cannot
    see the job.

**Covered only in part or by a substitute:**
- The crash was injected before the Authority bind. A crash between the Authority bind and business `Ready` was not reproduced
  deterministically.
- Re-wrapping a part under another purpose in Vault was not done; key substitution was tested instead.
- The natural share expiry was moved by the AuthorityDb administrator, as the C10 tests do. A shortened expiry through the API
  is tested separately.
- Not tested: a tenant switch during a download, and a remap of `form_records.form_definition_id` (the
  `export_job_records.form_definition_id` remap is covered).

### 16.7 Download authorization identifier (§3.9) disposition

**Finding:** the identifier is a non-authorizing, opaque, single-use reference, not a bearer credential. The Authority binds
it to:
- the requesting user;
- the authenticated session id and the session digest;
- the job;
- a lifetime of 300 s, with step-up required at issue.

It is consumed once (`ExportAuthorizationService.Downloads.cs`). The content route authenticates the session cookie and
consumes the reference before the first byte (`ExportDownloadHandlers.cs`). Use from another session, a second use, an expired
reference and another user's reference were all refused in Stage B.

Exposure: `Referrer-Policy: no-referrer` (`SecurityHeadersMiddleware`, `nginx.web.conf`). A value left in browser history or a
proxy log is single-use and session-bound.

**Decision:** no code change; no new authentication mechanism (per the assignment).

**Staging obligation (PB-10, PRD-4):** verify how the web ingress and the Azure Container Apps access logs handle query strings,
and their retention.

### 16.8 Accessibility (automated only)

- **C12 pages:** `e2e/c12-pages.spec.ts` ran on the sectest stack (API 5180, dedicated Vite on 5199): **6/6 passed** at
  `6274f454`.
  - axe WCAG 2.0/2.1/2.2 A and AA on PG-068 (one record, no scope) and PG-026, at 320, 768 and 1440 px and at a 1280 px window
    zoomed to 200% and 400%, with no horizontal scrolling;
  - keyboard operation of PG-068;
  - per-card refresh on PG-026.
- **Entry-point regressions:** `c11-pages.spec.ts` (PG-009 and PG-016), `c10-sharing-pages.spec.ts` and
  `field-search-approval.spec.ts`: **19/19 passed**.
- **Pre-existing failures in specs that C12 did not change:**
  - `records-workspace.spec.ts`: the setup creates a share without the development step-up that C10 made mandatory.
  - `accused-workflow.spec.ts`: it waits for text that C10 (PR #88) removed.
  - `pb14-accessibility.spec.ts`: after an Accused record was seeded, records, record, uploads and dashboard passed. The run
    then exceeded its 600 s budget in the dev-only component gallery, which C12 did not change.

  Those three specs are stale since C10. They are recorded here, not corrected (out of C12 scope).
- **Status, cancellation and failure presentation:** covered by vitest (`ExportJobCard.test.tsx`, `JobsPage.test.tsx`), not by
  axe on live failure states.
- **Manual NVDA and VoiceOver review:** outstanding (Phase C19). No manual verification is claimed.

### 16.9 Fresh-context AI review of the material corrections (Claude Code subagent; not independent human review)

Scope: `f9dc265a`, `f347f5cc` and `2f37a2eb`. **No blocking finding.**

**Confirmed:**
- `RECORD_UNAVAILABLE` arises only from Authority-held state (the resource or head is not Active, or SpiceDB denies read and
  discover), before any HMAC or Merkle check.
- The record ids sent for verification are bound to the Authority record-set digest at publication and to the sealed manifest
  at download. So a hostile BusinessDb writer cannot manufacture the code or suppress an incident for tampering, which the
  Authority still quarantines and journals.
- A signed manifest is never produced for an incomplete set.
- `AWAITING_ARCHIVE` retries are bounded: 5 consecutive failures, the lease released, and Authority expiry.

Residual findings, recorded and not fixed (no new owner decision needed):
- **Minor:** an `AWAITING_ARCHIVE` result aborts a batch before later integrity results in it are recorded on the business side.
  The Authority still records them.
- **Minor:** `RECORD_UNAVAILABLE` also covers a resource that is not Active or has no head. The Authority could answer a
  distinct code.
- **Minor:** the aggregate mapping is not applied to staged chunk uploads, the container probe or lazy stream reads. These give
  an unclassified 500, which still fails closed.
- **Material, pre-existing and outside C12:** a deleted committed document or export-part blob (404) is treated as a retryable
  outage rather than as a missing-object integrity quarantine (G14 §4R). It fails closed; nothing is released. It is a
  Documents-wide behaviour (C10/C11 code), so it is listed as a follow-up, not changed here.

### 16.10 Final verification checkpoint

Final CI-equivalent checkpoint at `6274f454` (the code of the merge candidate; later commits are documentation only):

| Check | Result |
|---|---|
| Restore and Release build | passed, 0 errors |
| OpenAPI drift | none |
| Security and Stage B project builds | passed |
| Python CI unittests (incl. `test_ignored_sources.py`) | 48 passed |
| .NET tests | 4,146 total, 3,923 executed and passed, 0 failed, 223 authorized skips (Authority 2,273; contract 1,315; architecture 239; integrity 73; platform console 23) |
| Frontend `npm run check` | 91 files, 738 tests passed; lint, typecheck and build passed |
| Git-ignored sources | none |

Superseded: the C-210 checkpoint of §15.3 (at `529db6de`) and every intermediate Stage B run listed in §16.2.

### 16.11 Residuals and obligations (additions to §15.4)

- PRD-4: in-transit bytes after revocation, measured above on the local stack only.
- §16.7 staging log review.
- The §16.9 follow-ups.
- The three stale pre-C12 Playwright specs.
- The partial coverage in §16.6.
- Manual NVDA and VoiceOver (C19).
- Every §15.4 production obligation unchanged: PRD-1, PRD-3, PRD-4, PRD-5, PRD-7, PB-10, PB-12, the PB-13 gate and export
  types, and C16 retention.

## 17. Integration record (C-212, under C-211; not acceptance)

PR #94 was squash-merged into `main` as `997efaa6`, pinned to the verified head `00d0b1be`, after every C-211 condition was
checked:

| Condition | Evidence |
|---|---|
| Focused Stage B passes with real services | §16.2: 66/66 C12, 47/47 regression; real Authority, SpiceDB, Vault Transit, Azurite and PostgreSQL |
| Authorization, encryption and database enforcement verified | §16.5, §16.6 |
| G10, and signed-manifest integrity and completeness | §16.4, §16.6 |
| Accessibility (automated) | §16.8: `c12-pages.spec.ts` 6/6; manual review outstanding (C19), not claimed |
| No unresolved blocking defect; material corrections AI-reviewed | §16.3, §16.9 |
| Hosted CI and CodeQL at the head | ci 46250272880, level3-script 46250272883, CodeQL 46250269833 passed; 0 open code-scanning alerts on the PR |
| Signatures | all 19 PR commits GitHub-verified; squash commit GitHub-verified |
| A-24 | `main` verifier: 17 PASS, 0 FAIL, 7 DEFERRED |
| Only C12 scope; no finding needing an owner decision | §16.1, §16.9 |

**After the merge:**
- The integrated tree is identical to the head tree (`e9fe231f`).
- The signed archive tag is `archive/c12-final-head-00d0b1be`.
- Post-merge runs: ci 46251331910 and CodeQL Push on main 46251331543 passed; 0 open code-scanning alerts on main.

**C12 status:** Functional implementation complete. Code integrated into main. Independent AI technical review complete. Focused Stage B evidence recorded within its tested scope. Formal acceptance pending. Production readiness not approved.

**Obligations preserved:**
- C10 and C11 formal acceptance, and their obligations.
- PRD-1, PRD-3, PRD-4, PRD-5 and PRD-7.
- PB-10, including the §16.7 staging log review, and PB-12.
- PB-13: the production gate, and the `FullTenantAuthorized` and `MigrationPackage` export types (C13/C17).
- C16 retention.
- Manual NVDA and VoiceOver review (C19).
- The §16.9 follow-ups and the three stale pre-C12 Playwright specs (§16.8).

No requirement is marked complete by this record.

## 18. Outstanding-evidence reconciliation (C-213; 2026-11-29; does not rewrite §16 or §17)

This section reconciles the items left open by the focused verification (§16.6, §16.8, §16.9, §16.11). It classifies each
item against:
- the mandatory Stage B list of §12;
- the owner's verification list of C-211, §2 and §5;
- the conditions of the conditional merge (§17).

The historical records in §16 and §17 stand as written. Where an item shows that a condition was met only in part, this
section records the discrepancy and the action that closes it.

**Categories:**
- **D:** confirmed product defect.
- **M:** mandatory Development/Test verification that is missing or only partly executed. It is **not passed**.
- **L:** accepted limitation of the approved design.
- **S:** staging-only evidence requirement.
- **P:** production prerequisite.

| # | Item | Category | Against the merge conditions | Closure criterion | Owner (milestone) |
|---|---|---|---|---|---|
| R1 | Crash between the Authority manifest bind and the job becoming `Ready` | **M** (part of the mandatory §12 item "crash during publication"; only the crash before the bind was executed) | **Discrepancy.** §17 recorded "Focused Stage B passes", but one mandatory sub-case was not executed | A Stage B test that stops the business API after the Authority `BindPublication` commits and before the business `Ready` transition. A rerun must give exactly one publication whose manifest equals the Authority digest, with no second Bind and no `PUBLICATION_CONFLICT` invalidation. Passing run id recorded | C12 verification follow-up checkpoint **C12-VF1** (needs owner authorization: Stage B and test-only changes) |
| R2 | Wrong-purpose key: re-wrapping a part's data key under another purpose's Vault key was not done | **M**, partly executed. The mandatory §12 "wrong-purpose key" was exercised by substituting a document-purpose wrapped key and key reference, and another job's key; both were refused. The variant where the key is wrapped under another purpose's key with a reference that matches was not executed | **Discrepancy (minor):** recorded as partial in §16.6 | A Stage B test that wraps a part's data key under the `document` (or `search-seal`) Transit key and rewrites its reference. Download and publication refuse it before the first byte, and an incident is recorded | **C12-VF1** |
| R3 | Tenant switch during an active download | **M**. The owner's §2 list asked for "session changes" during download. Sign-out and use from another session were executed; an organization switch (PB-08: a switch cancels queued work and invalidates scoped grants) was not | **Discrepancy (minor):** the session-change category was only partly covered | A Stage B test in which a member of two organizations switches organization mid-stream. The stream aborts within one recheck interval (`SESSION_INVALID` or equivalent), and a new download authorization for the first organization's job is refused from the new context | **C12-VF1** |
| R4 | Live-state axe for export status, cancellation and failure | **M** (owner §5: "status, cancellation and failure presentation"). Covered by vitest only | **Discrepancy:** §17 recorded "Accessibility (automated) passes" on the executed spec, which did not include those states | `c12-pages.spec.ts` extended with live `Generating`/`Paused`, `Cancelled`, `Failed` and `Invalidated` cards and the cancellation dialog. axe passes at the five widths and zooms, and focus returns after cancel. Executed on a disposable stack | **C12-VF1** (Playwright on a disposable stack) |
| R5 | About 7–11 MB reached the client after revocation (socket buffers in transit; the server stopped within one recheck interval) | **L** (the approved design: delivered bytes cannot be recalled, WP-0 §3.9 and §15.4) + **S** | Consistent: no condition promised recall | Measure through web nginx and Azure ingress with production-like buffers. Record bytes after the action against the PB-09 target. If the owner later wants a smaller window, that is a design change (send-buffer or chunk pacing), not a defect | PRD-4 / PB-09 (staging) |
| R6 | Query-string logging of the download authorization id at the ingress and in Container Apps | **S** + **P**. Dev/Test facts: `nginx.web.conf` has no `access_log` override, so the stock nginx image's default format, which records the request line with its query string, applies. This is inferred from configuration, not observed: the sectest stack has no web container. The API logs saved from the C-211 stack contain no identifier values; the 32 matches are the parameter name in stack traces. The id is single-use, session-bound and consumed before the first byte, so a logged value cannot be replayed (§16.7) | Consistent (§16.7 disposition) | Staging review of ingress and Container Apps access-log content and retention under PB-10. Before production, either access logs omit the query string for `/api/v1/exports/*/content` or the retention is approved | PB-10 / PRD-4 (staging), production gate |
| R7 | A missing committed document or export-part blob (404) is treated as a retryable outage instead of a G14 missing-object quarantine | **D**: pre-existing, shared Documents code (C10/C11), found by the C-211 AI review. Fails closed; nothing is released | Not a C12 merge condition (pre-existing, outside the diff), but a confirmed defect against G14 §4R | Map `BlobNotFound` on committed reads (Documents and Exports) to a distinct missing-object result → integrity incident and record/export quarantine, not retry. Contract tests, plus a Stage B test that deletes a committed blob | Narrow defect checkpoint **DOC-MO1** (reopens shared Documents code: needs owner authorization). **Must land before C13 implementation relies on the document pipeline** (C13 WP-0 dependency) |
| R8 | Three older browser specs fail: `records-workspace` (share created without the step-up C10 made mandatory), `accused-workflow` (waits for text C10 removed), `pb14-accessibility` (needs an Accused record; exceeds its budget in the gallery) | **M** (regression coverage). These are test defects, not product defects; they date from C10. They left the PG-015 "Export results" entry point without a passing browser test | **Discrepancy (minor):** owner §5 "entry-point regressions" was met for PG-009/PG-016, not for PG-015 | The three specs corrected (test-only), and their seeding made self-contained. They pass on a disposable stack, with the PG-015 "Export results" path exercised | **C12-VF1** (test-only) |
| R9 | Manual NVDA and VoiceOver | **M** under PB-14 for a broad UI rollout; explicitly outstanding in C-211 (not a merge condition) | Consistent | Manual screen-reader review of PG-068 and PG-026 (with C10/C11 pages) recorded by a human reviewer. No AI substitute | Phase C19 (existing) |

**Summary:**
- **Discrepancies:** four items were mandatory verification that §17's merge table recorded as met but that were executed only in part (R1, R2, R3, R4). R8 is a minor regression-coverage gap. None of them is described here as passed.
- **No security failure:** every executed case failed closed, and no contrary result exists.
- **C12 formal acceptance:** blocked until **C12-VF1** passes. The DOC-MO1 fix is a prerequisite for C13 implementation; R5 and R6 remain staging and production evidence.
- **Next step:** C12-VF1 and DOC-MO1 need separate owner authorization (Stage B, Playwright and shared-code changes). They are not started by this assignment.

## 19. DOC-MO1 — missing committed objects (C-216; owner authorization of 2026-11-29; closes §18 R7 in Development/Test)

**Defect (R7).** A committed document ciphertext version or export part that blob storage confirms missing (404 `BlobNotFound`) was
handled like any storage error: a retryable outage (exports) or an unclassified 500 (document download). G14 (CLAUDE.md §4R item 3)
requires missing accepted bytes to be treated as an integrity failure, never substituted.

**Correction** (shared Documents and Exports code; no new quarantine mechanism, enum value or table):
- `IFileStorageProvider.OpenReadAsync` raises `StoredObjectMissingException` (deliberately not an `IOException`) for `BlobNotFound`
  on the committed areas (`Documents`, `Exports`). Staging reads, a missing container, timeouts, 5xx and 403 stay fail-closed
  `IOException`s.
- **Document download:** authorization, share scope and downloadability are evaluated first (an unauthorized caller learns nothing).
  A confirmed missing version is refused with `423 DOCUMENT_CONTENT_MISSING` (not retryable), no other version is substituted, the
  existing `ConfirmedIntegrityMismatch` incident is recorded (deduplicated per record) and `DOCUMENT_DOWNLOAD_FAILED` is audited. A
  transient outage is now a classified `503 STORAGE_UNAVAILABLE` instead of a 500.
- **Export generation:** a missing exported document version fails the job as an integrity failure (not retryable) with a
  record-keyed incident.
- **Export publication and download:** a missing part takes the existing tamper path (incident, invalidation, Authority revocation),
  **unless** the job's own lifecycle explains it (no longer `Ready`/`Publishing`, expired or past its generation deadline, or a part
  marked purged): then the answer is 410/409 or an aborted stream with no incident (AI review finding 1; the sweeper commits the
  terminal state before it deletes, so a legitimate purge is always recognized).

**Verification (Development/Test):**
- Contract tests: `DocMo1MissingObjectTests` 9/9 (provider classification, export generation and download, transient outages, the
  purge race); the full contract suite 1,327 passed, 12 skipped, 0 failed.
- Focused Stage B on a fresh isolated sectest stack (real Azurite, Authority, SpiceDB, Vault Transit, PostgreSQL), run `20261129-114721-4aefb6af`:
  `DocMo1MissingObjectStageBTests` 4/4 (a committed blob deleted through Azurite: 423, one deduplicated incident counted twice,
  audit; transient outage 503 without an incident and success after recovery; a C10 shared document downloads, then is refused when
  its bytes are deleted; C12 export with documents, a deleted part invalidates, a deleted document fails the job); regressions
  `DocumentEncryptionAuditTests` 5/5, `DocumentTests` 3/3, `C10DownloadRecheckTests` 5/5, `C12ExportArtifactTests` 14/14.
- Rerun at the final head (`ff997133`, after the review fix) on a rebuilt stack: `DocMo1MissingObjectStageBTests` 4/4 (run
  `20261129-120537-a3cd2a10`), `C12ExportArtifactTests` 14/14 (`20261129-120735-1a544a02`), `C12ExportRevocationTests` 17/17
  (`20261129-122045-eb675ef3`). The first run of `C12ExportRevocationTests` (`20261129-121330-a9c6e61a`) had **one failure**,
  `NaturalShareExpiryDuringADownloadAbortsTheStreamAtTheExpiryInstant` ("no EXPORT_DOWNLOAD_FAILED audit event" read right after
  the client saw the stream end); that path (a share-expiry recheck interruption) is not touched by DOC-MO1 and the immediate rerun
  passed. It is recorded as a timing-sensitive assertion, not as passed on first execution.
- Fresh-context AI review (a Claude Code subagent, not an independent human review): no blocking finding; 3 material, 9 minor.
  Corrected: the purge race (1), an unconditional Stage B assertion, a mojibake comment and the port documentation (4).
  Confirmed by execution: the SDK/Azurite classification (3) — the Stage B 423 assertions pass on Azurite.

**Residuals (recorded, not corrected):**
- **No Authority record quarantine.** The business API has no command to quarantine a record at the Authority, and introducing one
  was excluded. The G14 response here is the refusal plus the integrity incident for the operator's separately approved G14
  remediation (recovery control plane); the record's other content stays readable and the document is still listed.
- A deletion or overwrite **after** a stream was opened (documents and parts above the 4 MiB read buffer) aborts the stream but is
  not classified as missing bytes (unchanged behaviour).
- A missing **container** on a committed area is a retryable outage without an incident (configuration fault vs a storage-level
  writer cannot be told apart here).
- The pre-existing `DOCUMENT_DOWNLOADED` audit event is written before streaming, so a refused download also leaves it.

## 20. C12-VF1 — verification follow-up (C-217; owner authorization of 2026-11-29; test-only; NOT complete)

Executed on a fresh isolated `enterpriseforms-sectest` stack built from integrated product code `main` `e24f9d9d` (C12 as merged at
`997efaa6`, unchanged since), with real Authority, SpiceDB, Vault Transit, Azurite and PostgreSQL. No product code changed; the §16 and
§17 records stand as written.

| # | Closure criterion (§18) | Result | Evidence |
|---|---|---|---|
| R1 | Crash after the Authority bind, before `Ready` | **Passed.** A test-only superuser trigger held the business `Ready` UPDATE after `BindPublication` committed; the API was killed. After restart: `Ready`, the same `published_on` and statement signature, one `ExportPublished` journal entry, no revocation, no `PUBLICATION_CONFLICT`, one manifest part, manifest digest = Authority digest, download verified. The first run (`20261129-122902-f546fb7f`) failed because publication spans more than one step; the test was corrected to keep advancing until the bind | Stage B `C12VerificationFollowUpTests` 6/6, run `20261129-125233-11d8c271` |
| R2 | A part key wrapped under another purpose's key, with a matching reference | **Passed** for the sectest business key infrastructure, which is the local development keyring (compose `Encryption__KeyProvider: LocalDevelopment`; Vault Transit for business keys is only the optional `compose.encryption-vault.yaml` overlay, not executed). Four variants: re-wrapped under `document` with a `document` reference, under `document` with the original reference, under `field-value` — each refused before the first byte with invalidation, incident and Authority revocation — and a control re-wrapped under `export-artifact` itself, which downloads (proving the test's key mirror is exact) | same run |
| R3 | Organization switch during a download | **Not executable as written.** The product has no organization switch: MO-2 ("Organization switching… no switcher now", C8 onboarding §MO) and MO-4/MO-5 (one identity in two organizations) are not built. Executed instead: a download authorization used from the same person's assertion naming another organization is refused with no byte and the job stays usable in its own organization (passed, same run); sign-out and another session during a stream were already shown in C-211. **Owner decision required** (§20.1) | same run |
| R4 | Live-state axe of export status, cancellation and failure | **Passed.** `c12-pages.spec.ts`: PG-026 Paused (resume required), Invalidated and Failed cards, the cancellation dialog (axe at the five widths and zooms, focus back on "Cancel export" after "Keep it", on the card heading after cancelling) and the Cancelled card. Failed is produced by a hostile superuser delete of value rows through the stack's attacker-SQL container (no API path leads to `Failed`); a retryable Failed card is not covered | Playwright 17/17 (c12-pages and pb14 together, run ended 13:18:36 EST) |
| R8 | Three stale specs corrected; PG-015 "Export results" exercised | **Partly passed.** `accused-workflow.spec.ts` 2/2, `pb14-accessibility.spec.ts` 8/8 (self-contained; sign-out at a desktop size, see F1), `field-search-execution.spec.ts` including the new PG-015 "Export results" test, passed. `records-workspace.spec.ts`: setup and two tests pass; **"Concurrent saves never overwrite silently" fails** on finding F2 (below). That assertion had not run since C10 because the spec failed at setup | Playwright runs ended 12:50:14 and 13:10:29 EST |

**Findings (test-only authorization: recorded, not corrected; separate correction authorization requested):**
- **F1 — account menu unreachable at 400% zoom.** At 320×256 CSS px the account dropdown (`AppShellLayout`, `menuContentClass`) has no
  maximum height or scroll, so its lower items, including "Sign out", lie outside the viewport and cannot be reached with a pointer
  (WCAG 2.2 1.4.10 reflow). Keyboard arrows still move to them. Suggested correction: bound the menu content by Radix's available
  height with vertical scrolling, plus a test at 320×256.
- **F2 — stale record overview after the editor learned a newer revision.** The other user saved revision 4; the editor showed it
  ("Their saved value") and the user took their value; returning to the record overview showed revision 3 with the old value for at
  least 60 s, until a manual refresh. Either a cache-invalidation defect (the edit path does not invalidate the overview query when it
  learns of a newer revision) or a caching change accepted since C4 that makes the expectation stale. **Owner decision:** treat as a
  defect (narrow correction) or accept and update the spec.

### 20.1 Status

**C12-VF1 is not complete:** R3 cannot pass without an organization switch, and R8 has one failing assertion pending F2. C12 formal
acceptance remains blocked by C12-VF1. Required owner decisions: (1) R3 — accept the executed substitute and move the mid-stream switch
case to MO-2's own verification, or keep it blocking until MO-2 exists; (2) F2 — defect or accepted behaviour; (3) authorization of a
narrow F1 correction. R5 and R6 remain staging and production evidence (§18).

### 20.2 Owner decisions and corrections (C-219; owner decisions of 2026-11-29; not acceptance)

- **R3 (organization switch during a download).** The owner approved the substitute **within its tested scope only**: the use of a
  download authorization from the same person's assertion naming another organization was tested and refused (Stage B
  `C12VerificationFollowUpTests`, runs `20261129-125233-11d8c271` and `20261129-192737-25a1ff85`). **An actual organization switch during an
  active download was not tested**, because the product does not implement organization switching. The original scenario is **not**
  recorded as executed. The real switching test is transferred to MO-2 as a mandatory acceptance criterion
  (`PHASE_C8_ORGANIZATION_ONBOARDING_OWNER_RECOVERY.md` MO-2): MO-2 is not accepted without verifying that a switch invalidates or terminates
  an active export download.
- **F1 corrected** (`cba6424a`, review corrections `b23ff073`). The shared menu content (`packages/ui` `menuContentClass`) is bounded by
  Radix's measured available height and scrolls; focus, arrow keys, roles and Escape are unchanged; padding leaves room for the global
  focus outline. Verified: `pb14-accessibility.spec.ts` signs out at 320×256 in every scan test and a new test reaches every account menu
  action at 320×256 by pointer and keyboard, with an axe scan of the open menu scoped to the menu (a modal Radix menu marks the rest of the
  page `aria-hidden`; axe's `aria-hidden-focus` accepts that for dialogs only — the closed page is scanned by the same tests).
- **F2 corrected** (`ae182c4b`, review corrections `b23ff073`). Root cause: after a conflicting save or a reapply/discard reload the
  editor refreshed only its own projection; the overview's cached projection stayed fresh for 15 s with no focus refetch. Now the
  editor marks the other record reads stale (overview, list, history, the record's activity, related-list summaries) when it learns a
  newer revision — on a conflict, on a reload, or when its own load is already newer — and drops its projection when it closes. Unsaved
  values and the If-Match base are untouched; no polling. Verified with two authenticated users and real revisions:
  `records-workspace.spec.ts` "Concurrent saves never overwrite silently" passes (the remaining R8 assertion).
- **Runs** (fresh isolated sectest stack, `ae182c4b`/`b23ff073`): Stage B `C12VerificationFollowUpTests` 6/6 `20261129-192737-25a1ff85`
  (R1, R2 and the R3 substitute re-executed); Playwright at `ae182c4b`: 43 passed, 1 failed (the unscoped open-menu axe scan,
  `aria-hidden-focus`, corrected), 2 not run (serial); Playwright at `b23ff073`: pb14, records-workspace, navigation-header,
  action-icons, people-administration **35/35 passed**; c12-pages and designer-ux passed at `ae182c4b`. vitest 744/744 (one earlier run under
  machine load had 3 timing failures in `PeopleDirectoryPage.test.tsx`, 22/22 alone; recorded).
- **AI review** (fresh-context Claude Code subagent, not independent human review): no blocking; 1 material (the open-menu axe scan, a
  false positive, corrected) and 6 minor (the editor's own newer load, the cached edit base, activity and related summaries, outline
  clipping, horizontal overflow, test strength — corrected except test strength, which the live run covers). Out of scope, pre-existing,
  for the owner: a failed reload refetch is not distinguished from a successful one (`EditRecordPage` `loadLatest`; safe by If-Match), and
  a 403/404 revocation in the editor does not remove cached record reads (a cached overview can render for up to 15 s; CLAUDE.md requires
  revocation to invalidate cached projections).
- **R4** unchanged (passed, §20). The retryable `Failed` card remains uncovered; a decision on adding it via a controlled outage is
  requested with the C13 verification report.

**Status:** every C12-VF1 closure criterion that can be executed is met (R1, R2, R4, R8; R3 within its approved substitute scope, with
the switching test transferred to MO-2). R5 and R6 remain staging and production evidence (§18). C12 formal acceptance remains pending.

### 20.3 R4 retryable Failed card (owner decision 2026-11-30, C-223; prepared, verification run pending)

**Owner decision (2026-11-30):** the hostile-SQL verification is accepted **within its actual tested scope** for the integrity-failure
card (§20 R4: `Failed` with `INTEGRITY_VERIFICATION_FAILED`, not retryable). A controlled-outage test is authorized to reach the
**retryable** `Failed` card through legitimate application behaviour and to verify its Retry control, status, keyboard accessibility and
axe requirements. Production behaviour is not modified to make a test state reachable.

**Prepared (test-only; no product code, configuration or default changed):** `src/frontend/e2e/c12-retryable-failure.spec.ts`.
- **State reached through the product's own behaviour.** A whole-form export of 26 records commits its first part in one healthy step
  (step bound 25 records); the isolated stack's Azurite container is stopped (the Stage B mechanism of `C12ExportFailureRecoveryTests` and
  `DocMo1MissingObjectStageBTests`; its blobs live in the container's writable layer and survive the stop). The person's session then
  requests steps (`POST /exports/{id}/advance`, the runner's own endpoint): four `503 STORAGE_UNAVAILABLE`, then the fifth consecutive
  transient failure (`Exports:MaximumConsecutiveFailures`, production default 5, not overridden in `compose.security-test.yaml`) answers
  `503 EXPORT_NOT_RETRYABLE` and leaves the job `Failed` with `lastErrorCode = STORAGE_UNAVAILABLE` and `retryable = true`, with no record
  processed and no part committed during the outage. The test issues the steps directly because the server has no backoff of its own;
  the browser runner's backoff (10 + 20 + 40 + 80 s, §3.6) would only lengthen the run.
- **Storage restored** in a `finally` block and again in `afterEach` (start, then wait until the blob endpoint listens), so a failing or
  timed-out run never leaves the shared isolated stack without storage. The container is touched only after the isolation global setup
  verified the run's origin and only when its compose labels name the `enterpriseforms-sectest` stack's `azurite` service.
- **PG-026 checks:** the Failed card shows `Failed`, "Encrypted storage was unavailable. You can retry the export." and a Retry control;
  the polite status reads "JSON archive export: Failed"; Retry is reachable with Tab from the card's Refresh control; axe (WCAG 2.0/2.1/2.2
  A and AA) with no horizontal scrolling at 320, 768 and 1440 px and at 640 and 320 px (200% and 400% zoom of 1280 px). Retry is operated
  with Enter: the response is `Generating` with the processed-record count kept (continues from the last committed part), focus moves to
  the card heading (the ExportJobCard contract: the Retry control is gone), this tab's runner completes the job to `Ready to download` (all
  26 records, at least two committed parts), and the Ready card is scanned with axe at 1440 px.
- **Verified before the run:** TypeScript compile (`tsc --noEmit`, strict base configuration) and ESLint of the spec; `playwright test --list`
  lists its two tests. **Not yet executed** against the stack; no result is claimed. Expected run time about 4–7 minutes (setup with 26
  records about 1–2 minutes; outage five steps of about 5–10 s each, bounded by the storage SDK's retries; axe at five sizes; completion
  after Retry).

- **Executed (2026-11-30, Development/Test, branch head `47b99138`):** on a fresh isolated `enterpriseforms-sectest` stack built from
  this branch (brought up by `C12ExportArtifactTests` `-Fresh`, run `20261130-090653-c7c30948`, 14/14 passed), `playwright test
  e2e/c12-retryable-failure.spec.ts --project=chromium-desktop`: **2 passed** (setup 20.5 s; outage, axe at the five sizes, keyboard Retry
  and completion to Ready 4.4 min; total 4.9 min). The Azurite container was running again after the run. No retry, no flake.

R4 for the retryable Failed card is **verified in Development/Test (automated; manual NVDA/VoiceOver stays in C19)**; C12 formal
acceptance remains pending.
