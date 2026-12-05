# BL-DOCSEC-01 Document Security Levels: Secured, Protected and Sealed — Architecture Proposal

**Status: proposed (C-248); not approved; no implementation authorized.** This document responds to the owner assignment of
2026-12-05 ("Document Security Levels: Secured, Protected and Sealed"). It is a design and requirements reconciliation only: no
production code, migration, Authority state, malware-scanning requirement or environment changed. The design was checked by one
focused AI technical review (4 blocking, 13 material findings) and one targeted AI re-review of the revision (no blocking, 7 material
findings). This revision addresses all of them but has not itself been re-reviewed (§13). These are AI reviews, **not** an independent
human security assessment, attestation or certification. Owner decisions OD-DS-1…14 (§14) are open. The feature must be
addressed before C19 integrated functional acceptance; C19 has not started.

## 1. Backlog and specification reconciliation

| Source | What it says | Reconciliation |
|---|---|---|
| GitHub issue #47 (OPEN, "[Deferred] Large-file uploads with Secure, Protected PIN and irreversibly Sealed modes") | Three modes (Secure, Protected PIN, Sealed browser-side encryption); PIN with memory-hard KDF, throttling, lockout, privileged journaled reset; Sealed never recoverable, never downgraded; explicit threat-model decision on scanning; very large media and resumable streaming | **This is the formal registration.** No duplicate item is created. The owner direction of 2026-12-05 supersedes it where they differ: the names become **Secured / Protected / Sealed**, and the item moves from "deferred late-product" to **before C19**. The issue's "very large media (video)" part is **not** in the 2026-12-05 direction: the existing 500 MiB limit stays (§10.1), and very large media remains on #47 as a separate later item (OD-DS-12) |
| GitHub issue #46 (OPEN, deferred research: browser-to-service E2EE) | Client-held-key end-to-end encryption research, trusted code delivery | Related, not duplicated. Sealed is a narrow, per-document, passphrase-based client layer; it is not #46's session-key E2EE. §8 adopts #46's qualification that malicious delivered code defeats client encryption |
| CLAUDE.md §4A, §4C.1, §4C.4 | Quarantine and malware scanning; download **only after clean/Ready**; "No design setting can disable … malware scanning"; fail closed when scanning is unavailable | Secured and Protected keep all of this unchanged. **Sealed conflicts with all three clauses**, and only owner decision OD-DS-1 can resolve that (§9). Nothing is changed by this proposal |
| CLAUDE.md §4C.5, C15 (C-239, C-241) | Record-level passphrase challenge, Authority-held, Argon2id, session-bound unlocks | Reused as a **pattern and shared hasher**, never as the same state. The document PIN has its own rows, throttle scopes, unlock evidence and credential revision (§5) |
| CLAUDE.md §2.4 classification; ADR-PB-004 | Public/Internal/Confidential/Restricted; documents Confidential by default | Unchanged and independent: a document has a classification (from its field) **and** a security level |
| CLAUDE.md §4L/§4O, G03; E3-M2b-2 | Signed rows, Authority-accepted manifests, attachment leaves; signed schema chosen from the envelope version (invariants S-1/S-2/S-10) | Unchanged. The level is **not** added to the signed version row (that would break S-1); it is Authority-held state checked at Commit (§11) |
| PB-07 | No sensitive bytes or secrets persisted in the browser | Binding for Sealed; it shapes the download design (§7.6) |
| Repository backlog, roadmap, C19 register | No entry for document security levels | The roadmap gains one row placing BL-DOCSEC-01 before C19 (`FORWARD_ROADMAP_PROPOSAL.md`) |

**Conflicts found:**
1. Sealed conflicts with mandatory server-side scanning (§9, OD-DS-1).
2. Sealed bypasses the field content-type allow-list (§9, OD-DS-13).
3. #47's large-media scope differs from the current direction (OD-DS-12).
4. C15 deliberately excludes numeric PINs (`RecordChallengeSecretRules.cs:6`). The document PIN is a new secret type with its own rules (§5.4), so C15 stays unchanged.

No conflict was found with the classification model, sharing, retention or legal holds.

## 2. Current implementation (facts, with repository references)

Paths are relative to `src/`; line numbers were checked on `main` `6a1eb88a` and re-checked by the review (§13).

- **Upload pipeline.** Endpoints `backend/EnterpriseForms.Api/Features/Documents/DocumentEndpoints.cs:20-60` (begin, chunk, status,
  complete, commit, cancel). Limits `Application/Features/Documents/UploadSessions/UploadSessionHandlers.cs:17-22`: 4 MiB chunks,
  500 MiB maximum, 24 h session. Every chunk re-checks the Authority (`:150`); a server bitmap gives resume (`:175-186`). Commit
  requires `ScanVerdict == Clean` (`:337`) and version = accepted + 1 (`:355`). The Authority itself enforces `Clean` only for
  share-recipient replacements (`authority/.../Content/ShareDocumentReplacement.cs:63`, `ContentDeltaRules.cs:329`). It builds the whole record
  candidate, **leaving out the replaced version** (`:374`), and commits it through Authority Prepare/Commit (`:378`).
- **Processing** (`Application/Features/Documents/Processing/DocumentProcessingService.cs:157`): scans the **plaintext** staging object
  (`:161-163`) and sniffs magic bytes (`:208`). It then **allocates the attachment id itself** for a new document
  (`attachmentId = Guid.CreateVersion7()`, `:231`), assigns the version number, encrypts, uploads and checks the declared size
  (`:261`). Scanner port `IFileMalwareScanner` (`DocumentPorts.cs:57`), ClamAV over zINSTREAM.
- **Server encryption** (`Infrastructure/Features/Documents/AesGcmFileEncryptionService.cs`): writes envelope v1 only, AES-256-GCM,
  1 MiB segments, random 32-byte DEK per version wrapped by the organization `Document` key. Segment AAD binds envelope version, tenant,
  record, attachment, version number, segment index and final flag (`:237-248`). Decryption dispatches on (signed schema, envelope):
  (1,1) and (2,2) only (`:198-216`). The signed schema is chosen from the envelope version
  (`Application/Features/FormRecords/Integrity/BusinessSignedSchemas.cs:208-237`).
- **Version rows** (`Infrastructure/Features/Documents/DocumentEntityConfigurations.cs:53-92`) are HMAC-signed. Their Content-class
  columns (`authority/AuthorizationAuthority.Application/Features/Content/ContentDeltaRules.cs:562-594`) form the attachment
  fingerprint the Authority accepts (`.../Content/AttachmentVersionRules.cs:90-117`). At Commit the Authority keeps only the version
  number and fingerprint per attachment leaf (`ContentService.cs:1741-1760`). **No per-attachment protection or security-level state
  exists** anywhere.
- **Content-release paths** — the only three document decryption call sites:
  - (a) `DocumentHandlers.DownloadAsync` (`Application/Features/Documents/Documents/DocumentHandlers.cs:86`, decrypting at `:157`) for
    current and historical versions. It is rechecked while streaming by `DocumentStreamRecheck.cs` / `DocumentStreamAdmission`, at most
    every 5 s; admission tolerates a forward-moving authorization revision and refuses a regression (`:92-100`).
  - (b) Export generation `ExportRecordSource.OpenDocumentAsync` (`Application/Features/Exports/Generation/ExportRecordSource.cs:315-344`,
    decrypting at `:335`). Its ZIP is later streamed as plaintext by `ExportDownloadHandlers.cs:72-233`, which checks the export
    authorization but not individual documents.
  - (c) Restore `RestoredDocumentWriter` (`Application/Features/FormRecords/History/RestoredDocumentWriter.cs:142`). It decrypts
    server-side without releasing content, **refuses any source that is not Clean** (`:46-49`), and copies the scan verdict
    (`:117-120`).
  - Import and migration (C13, C17) re-upload archive documents through `BeginAsync` (`ImportExecutionService.cs:1613-1660`,
    `MigrationImportService.cs:877-901`).
  - **There is no preview, thumbnail, OCR or document content indexing**: search derivation skips attachments
    (`authority/.../SearchIndex/SearchPostingDerivation.cs:170`).
- **Record challenge (C15).**
  - State is Authority-held in `record_access_challenges`, `record_access_unlocks` and `record_challenge_attempts`
    (`authority/.../Persistence/Configurations/RecordChallengeConfigurations.cs`).
  - Hashing is Argon2id 64 MiB / 3 / 1 with a 16-byte salt and **no pepper** (`authority/.../Signing/Argon2idChallengeSecretHasher.cs:11,19-22`; deferred C15-D-04).
  - Limits are 5 failures per user and record per 15 min and 20 per record per hour, with a 15 min lockout (`RecordChallengeService.cs:43-47`).
  - Unlocks are bound to user, session, policy version and authorization revision (`RecordChallengeGate.cs:402-429`). `DocumentItem` reads and downloads already pass this gate.
  - Challenge state is **not** replayed from the security journal (C15-D-06).
  - Real FIDO2 step-up is **not** implemented; only the synthetic development step-up works (`HumanCommandStepUpGate.cs:42-82`, C15-D-05).
- **Frontend.**
  - The upload UI is `apps/web/src/features/documents/components/DocumentCollection.tsx:72-153,256`.
  - Chunks are read with `file.slice` / `arrayBuffer` on the main thread and transferred to the coordinator Web Worker (`packages/upload-manager/src/uploadManager.ts:55-65,256-259`; `packages/work-queue/src/coordinator.ts:88-89`). The coordinator has no streaming-response path.
  - Downloads are a native `<a download>` link (`DocumentCollection.tsx:239`).
  - **No WebCrypto (`crypto.subtle`), service worker or client-side encryption exists.**
  - The web app CSP is `default-src 'self'; script-src 'self'; ... connect-src 'self'` (`infrastructure/docker/nginx.web.conf:10`). WebAssembly compilation is not permitted.

## 3. Requirements coverage matrix

Status: **I** implemented, **P** partially implemented, **O** outstanding.

| # | Requirement (owner direction 2026-12-05) | Status | Evidence / gap | Design |
|---|---|---|---|---|
| R1 | Security level independent of classification | O | No level exists | §4, §11 |
| R2 | Existing encryption, Authority authorization, permissions, tenant isolation, integrity, versions, sharing, revocation/expiry, audit/journal, retention/legal holds preserved | I (for today's single level) | §2 | §4, §10 |
| R3 | PIN/passphrase never independently grants access | I (C15 pattern) | C15 gate runs after permission check | §5.5 |
| R4 | Secured default; existing documents Secured; no rewrite | P | All documents are effectively "Secured" | §4.3 |
| R5 | Protected: PIN + confirm on first upload | O | — | §5.2 |
| R6 | Protected: current PIN for replacement | O | — | §5.3 |
| R7 | Protected: PIN on every content path | O | Two release paths (§2 a, b) | §5.5, §10 |
| R8 | Owners change PIN without re-encryption | O | — | §5.6 |
| R9 | Hardened one-way PIN verifier, throttling, revision binding, step-up, audit | P | C15 hasher/throttle reusable; pepper and real step-up missing | §5.4 |
| R10 | PIN change/removal invalidates unlocks and applicable sessions | O | — | §5.6 |
| R11 | No PIN in logs/telemetry/URLs/audit/errors | P | C15 practice | §5.7 |
| R12 | Secured↔Protected transitions with owner authorization, step-up, revision, audit | O | — | §6 |
| R13 | Sealed: client-side encryption before any byte is sent; server layer still applied | O | No client crypto | §7 |
| R14 | Sealed passphrase/derived keys never leave the browser or persist; no escrow/recovery | O | — | §7.2, §8 |
| R15 | Sealed download: server layer removed, client decrypts and authenticates; no partial output | O | Native link download | §7.6 |
| R16 | Sealed immutable: no change/reset, no conversion either way | O | — | §6, §11 |
| R17 | Sealed replacement policy without passphrase drift | O | — | §7.7, OD-DS-6 |
| R18 | Versioned client format; AES-256-GCM; strong KDF; tamper/replay/truncation/downgrade resistance | O | — | §7.3–7.5 |
| R19 | Bounded memory, streaming, cancellation, retry, resume | P | Upload streaming exists; no client crypto, no streamed download | §7.5, §7.6 |
| R20 | Honest client trust model | O | — | §8 |
| R21 | Malware scanning conflict resolved by explicit owner decision | O | — | §9, OD-DS-1 |
| R22 | Every affected path assessed; Sealed plaintext never processed server-side | O | — | §10 |
| R23 | Exports/imports/migration do not bypass PIN; Sealed exported only in client-encrypted form; no silent omission | O | Export emits plaintext (§2 b) | §10.3 |
| R24 | Recovery does not weaken levels or revive obsolete PINs | O | C15 state not journal-replayed | §5.8, §10.4 |
| R25 | Authority-trusted level and credential revision; hostile business DB cannot downgrade | O | — | §11 |
| R26 | UI with shared components, en-CA/fr-CA, dark mode, keyboard, responsive | O | — | §12 |

## 4. Proposed architecture

### 4.1 Principles

1. **One Authority-held security registration per non-Secured document** holds both mechanisms:
   - **Protected** is an **access** requirement on a document (all its versions), mutable by owners.
   - **Sealed** is an immutable **content property** fixed when the document is created.

   Absence of a registration means **Secured**. The level is never read from BusinessDb.
2. **The Authority allocates every new attachment identity** (§11.1), so a document cannot come into existence without the Authority
   knowing its intended level. This closes the downgrade window that a business-allocated id would leave.
3. **A single Authority content-release decision** (§5.5) evaluates the level for every release path, after every existing gate.
4. **Reuse first.**
   - **Reused unchanged:** upload sessions and chunk transport, the coordinator Web Worker, server envelope encryption (no signed-schema
     change), Authority Prepare/Commit and fingerprints, `ShareDocumentBinding`, stream rechecks, retention and legal holds, the security
     journal and G14 replay, the step-up gate, session binding, the C15 Argon2id hasher and its attempt-counter pattern.
   - **Extended:** the scan-verdict vocabulary, Commit rules, the verified projection, restore, export and import.
   - **New:** registration and intent state, PIN service and key purpose, client sealing library and format, UI.
5. Levels are **mutually exclusive per document**: `Secured | Protected | Sealed`.

### 4.2 Component overview

```mermaid
flowchart LR
  subgraph Browser
    UI[DocumentCollection / dialogues]
    SW[Sealing worker\npackages/sealed-crypto\nArgon2id WASM + WebCrypto]
    CQ[Coordinator worker\nupload / streamed download]
  end
  subgraph Business[Business API + Worker]
    US[Upload sessions]
    DP[Document processing\nscan or structural check]
    DL[Download / export / restore / sealed header]
  end
  subgraph Authority[Authorization Authority]
    AI[Attachment intents\nAuthority-allocated ids]
    REG[Document security registrations\nlevel, PIN verifier, credential revision]
    CR[Content release decision]
    CM[Commit rules\nlevel + verdict]
    J[Security journal + G14 replay]
  end
  HSM[(Key provider: DocumentPinVerifier purpose)]
  UI --> SW --> CQ --> US --> DP
  US --> AI
  DL --> CR --> REG
  US --> CM --> REG
  REG --> HSM
  REG --> J
```

### 4.3 Existing documents and migration

- **No re-encryption, re-signing or rewrite.** Existing documents have no registration and therefore are **Secured**. Their accepted
  leaves and fingerprints are untouched. The signed version schema and envelope-to-schema mapping (S-1) are unchanged.
- **Authority migration:** new tables `document_attachment_intents`, `document_security_registrations`, `document_access_unlocks`,
  `document_pin_attempts`, and an organization Sealed-policy column. All are empty or default at creation.
- **Business migration** (additive, no backfill): `upload_sessions.requested_document_security_level` and
  `upload_sessions.authority_allocated_attachment_id`. Both are hints; the Authority intent is authoritative.
- **Commit rule for new leaves (§11.2):** every **new** attachment id in a candidate must have an Authority intent. Leaves accepted
  before the feature are not "new" and need none.

## 5. Protected documents

### 5.1 Authority state (AuthorityDb only)

| Table | Purpose | Key columns (descriptive multiword names) |
|---|---|---|
| `document_attachment_intents` | Authority-allocated identity for a document being created (§11.1) | `document_attachment_intent_id`, `organization_id`, `form_record_id`, `field_definition_id`, `file_attachment_id` (allocated by the Authority, unique), `upload_session_reference`, `intended_document_security_level`, pending PIN verifier fields (Protected), `sealed_lineage_identifier` (Sealed), `intent_state` (`Open`, `Consumed`, `Abandoned`), `intent_expires_on` |
| `document_security_registrations` | One row per Protected or Sealed document | `document_security_registration_id`, `organization_id`, `form_record_id`, `file_attachment_id` (unique per organization), `document_security_level` (`Protected`, `Sealed`; immutable once `Sealed`), `sealed_lineage_identifier`, `pin_secret_verifier`, `pin_hash_salt`, `pin_hash_parameters_version`, `pin_pepper_key_version`, `pin_credential_revision` (monotonic, never reused), `pin_protection_state` (`Active`, `PinResetRequired`, `Removed` — `Removed` keeps the tombstone revision), `registration_revision`, idempotency key and digest |
| `document_access_unlocks` | Session-bound PIN unlock evidence | `document_access_unlock_id`, `organization_id`, `file_attachment_id`, `authority_user_id`, `authenticated_session_id` (FK to Authority sessions), `pin_credential_revision`, `unlock_expires_on` (5 min, CHECK ≤ 15 min), `unlock_revoked_on`, `unlock_revocation_reason` |
| `document_pin_attempts` | Durable throttle counters | scopes `UserDocument`, `DocumentDistinctUsers`, `UserOrganization`; window start, failure count, lockout until, `user_lockout_escalation_count` |

### 5.2 Initial upload as Protected

1. The user chooses **Protected** and enters PIN and Confirm PIN. Confirmation is checked in the browser only.
2. The PIN travels once, in the JSON body of `POST /upload-sessions`; never in a URL or header.
3. Begin asks the Authority for an intent (`RegisterDocumentIntent`). The Authority:
   - checks Edit authorization;
   - applies the PIN rules (§5.4) and the creation quotas (§5.4);
   - computes the peppered verifier;
   - **allocates the `file_attachment_id`**;
   - stores an `Open` intent with the pending verifier.

      The Authority also returns an **intent token** (random, 256-bit) that goes to the client and is never stored in BusinessDb. It
   records the creating user and the declared size on the intent. The business session stores the allocated id; the processing worker
   uses it instead of allocating its own (`DocumentProcessingService.cs:231`).
4. At Commit, the client presents the intent token. The Authority finds the new leaf's id in the intents and checks the token,
   that the committing actor created the intent, and that the candidate's `plaintext_size_bytes` equals the declared size (§11.2). **In the same transaction** that accepts the leaf, it:
   - creates the `Active` registration;
   - marks the intent `Consumed`;
   - journals `DocumentProtectionEstablished` (§5.8).

   A new leaf whose id has no `Open` intent is refused. A Protected intent is never silently consumed as Secured, so no committed
   state exists in which the new document is unprotected.
5. Intents end in one of two ways:
   - the business side calls `AbandonDocumentIntent` when the session is cancelled or fails terminally (a hostile database can only
     cause denial of service through this call);
   - the Authority's own backstop abandons any intent 48 h after its session lifetime ends.

   Abandoning an intent purges its pending verifier. A completed session can still commit within that window; `CommitAsync` does not
   check expiry today.

### 5.3 Replacement of a Protected document

- **Begin.** `POST /upload-sessions` with `replacesFileAttachmentId` for a Protected document requires a **valid document unlock**
  (§5.5), in addition to today's Edit or share-Replace authorization. Each replacement gets its own intent and token, bound to the existing attachment id. The
  Authority records the `pin_credential_revision` on it; a replacement intent created while the document was Secured records none,
  and its Commit is refused if the document has become Protected since.
- **Commit.** Commit is refused with `DOCUMENT_PIN_CHANGED` if the document's credential revision or protection state changed after
  Begin. The client must re-verify and restart.
- **Chunks.** Chunks keep today's per-chunk authorization check. They do not need a live unlock (a long upload may outlast a 5-minute
  unlock), but Begin and Commit bind the revision.
- **Who may replace.** A recipient whose share allows **Replace but not Download** may verify the PIN and replace a Protected document;
  PIN verification is admitted for callers holding Download **or** Replace on that document. The resulting unlock grants only the
  actions the caller's permission already allows.
- The PIN does not change on replacement; all versions share the document's PIN.

### 5.4 PIN rules, verifier and abuse resistance

**Format (OD-DS-3).** Recommended: digits only, 6–12 digits. Rejected:
- all-same digits;
- ascending or descending runs;
- date-shaped values (DDMMYY, MMDDYY, YYMMDD, DDMMYYYY, YYYYMMDD);
- a short built-in list of the most common PINs.

A **Generate PIN** button offers a random 8-digit PIN. The alternative is an alphanumeric PIN of 6–64 characters.

**Verifier.**
- `pin_secret_verifier = HMAC-SHA-256(K_pepper[v], Argon2id(pin, salt, params))`.
- Argon2id uses the C15 implementation and parameter set 1 (64 MiB, 3 iterations, parallelism 1, 16-byte random salt).
- `K_pepper` is a **new non-exportable key purpose, `DocumentPinVerifier`**, in the Authority's key provider: Vault Transit HMAC in
  Docker, Azure Managed HSM in production. Only the Authority's internal PIN service can use it; no endpoint accepts arbitrary input,
  so there is no signing oracle (§4P).
- **Why the pepper is essential:** a 6-digit PIN has 10⁶ values. Argon2id alone would let anyone who copies AuthorityDb (or its
  replayable journal archive) test them all in hours. With the pepper, guessing needs the key provider, i.e. the throttled online path.
- **Pepper rotation:** verifiers record `pin_pepper_key_version`. A successful verification under an older version re-computes the
  verifier with the current one. Retired versions stay verify-only while any verifier uses them.

**Verification.**
- Runs only after the permission check (§5.5). A caller with neither Download nor Replace gets 404, and the PIN is never evaluated
  (C15 SIM-31 pattern).
- Comparison is constant time; PIN bytes are zeroed after hashing.

**Throttling** is durable in AuthorityDb, so it holds across instances. The attempt is counted **before** Argon2id runs.

| Scope | Limit | Consequence |
|---|---|---|
| User and document | 5 failures in 15 min | 15 min lockout for that user |
| User and document, cumulative | 10 failures in 24 h, or 10 failures since the user's last success | **Blocks that user** for that document until an owner re-admits them (step-up). A PIN change does not lift a block |
| Document, all users | 40 failures in 24 h, from at least 3 distinct users | Document enters `PinResetRequired`: nobody can unlock until an owner sets a new PIN |
| User across the organization | 30 failures in 1 h | 1 h lockout |

- Owners are notified through the existing notification feature, which names the users locked out (actor ids are already in audit).
- One authorized but malicious user can therefore lock out **only themselves**. Forcing `PinResetRequired` needs several distinct
  accounts.
- **Realistic odds:** each user gets at most 10 guesses per document before an owner must re-admit them, however the attempts are
  paced; the document as a whole gets at most 40 per day. Human-chosen PINs are skewed even after the blocklist, so a targeted guess
  list may hit within those attempts for a poorly chosen PIN. A generated 8-digit PIN gives about 10 in 10⁸ per user.

**Creation quotas.** Begin-with-PIN and the owner PIN commands each cost one Argon2id plus one key-provider call. Limits:
- 20 verifier creations per user per hour and 200 per organization per hour;
- the existing Argon2id concurrency limiter, with its bounded wait (`HashingWaitMilliseconds`), applies to creations as well as
  verifications.

**Responses.**
- One generic 403 `DOCUMENT_PIN_FAILED`.
- 429 `DOCUMENT_PIN_LOCKED` with Retry-After.
- 403 `DOCUMENT_PIN_USER_BLOCKED`.
- 409 `DOCUMENT_PIN_RESET_REQUIRED`.
- Remaining attempts are never disclosed.

### 5.5 One content-release decision for every path

A new Authority decision, `AuthorizeDocumentContentRelease(organization, record, attachment, version, purpose, evidence)`, is called
before any document content leaves the server. It evaluates, in order:

1. tenant and live session (or the purpose's bound evidence);
2. existing permission (Download, share `CanDownload`, historic-version rule);
3. record challenge (C15 gate, unchanged);
4. document level:
   - **Secured** passes;
   - **Protected** applies the purpose rule below;
   - **Sealed** passes, but the content is released **only in its client-encrypted form** (§7.6).

| Purpose | Called from | Protected rule |
|---|---|---|
| `InteractiveDownload` | `DocumentHandlers.DownloadAsync` (current and historical) | Unlock for the same user and session, same `pin_credential_revision`, not expired, not revoked, protection `Active` |
| `StreamRecheck` | `DocumentStreamAdmission` (every ≤ 5 s) | Credential revision unchanged and protection still `Active`. Unlock expiry is **not** applied mid-stream, and the authorization revision may move forward, as today. A PIN change, removal or reset therefore stops an active stream within the recheck bound; a long download does not |
| `SealedHeader` | New `GET .../documents/{a}/sealed-header` (§7.7) | Not applicable (Sealed only); requires Download on the version |
| `ExportCreation` | Export creation (interactive) | Unlock as for `InteractiveDownload`; the export records the `pin_credential_revision` per included Protected document |
| `ExportGeneration` | `ExportRecordSource.OpenDocumentAsync` (worker; no session) | Bound credential revision recorded at creation still current and protection `Active` |
| `ExportDownload` | Export download start and rechecks | As `ExportGeneration`, for every included Protected document. If any changed, the download is refused with `EXPORT_DOCUMENT_PIN_CHANGED` and the export must be recreated |

**Level changes during a release.** Every recheck evaluates the document's **current** level. A document that became Protected after
a stream, export or export download began has no bound credential revision; the stream stops, the export generation withholds it and
lists it, and the export download is refused.

Document unlocks are **not** bound to the organization authorization revision, unlike C15 record unlocks (OD-DS-14). The existing permission
check already reflects every authorization change, so other security commands in the organization do not end document unlocks.
This departs from CLAUDE.md §4C.5, which invalidates unlocks on ownership, sharing and team changes; it needs owner approval
(OD-DS-14). The alternative binds them like C15, at the cost of more PIN re-entry.

**Enforcement test.** The existing `DecryptionCallSiteTests` architecture test is extended:
- each of the three decryption call sites must take a `ContentReleaseDecision` (release paths) or be registered as server-internal;
- restore is the only server-internal path, and it cannot write to a response or export sink;
- a fourth call site, the sealed-header read, is added as a release path.

A PIN unlock is **additional** to authorization. It is ignored unless every earlier gate passes, and it never confers Discover, Read,
Download or Replace.

### 5.6 PIN management (owners)

**Who.** A current owner of the record: the owner user, or an active member of the owning team. Not Managers, Contributors or the
uploader as such. Each action requires:
- fresh step-up (PB-08; until then only the synthetic development step-up, C15-D-05);
- the caller's record unlock, if the record has an active challenge.

**Commands** are new `SecurityCommandKind`s: journaled, idempotent, and revision-checked with `If-Match` on `registration_revision`.
- `ProtectDocument` (Secured → Protected, new PIN).
- `ChangeDocumentPin` (also used to leave `PinResetRequired`).
- `UnprotectDocument` (Protected → Secured).
- `ReadmitDocumentPinUser` (lifts a per-user block).

The current PIN is **not** required for these, because owners are the recovery path for a forgotten PIN (OD-DS-5). Each PIN change:
- increments `pin_credential_revision`;
- revokes all document unlocks;
- resets the throttle counters;
- causes open replacement intents for that document to fail at Commit;
- stops active streams at the next recheck;
- invalidates ready exports that include the document (§5.5).

**No re-encryption.** The PIN is not a key; changing it touches only Authority rows.

**Notification.** The uploader and the other owners receive an in-app notification of a PIN change or removal. It never contains the
PIN.

### 5.7 Secret hygiene

- PINs travel only in JSON request bodies over the existing same-origin TLS channel, through the API to the Authority.
- They are never logged: request bodies are not logged today, and DS-2 adds a test that keeps it so for the PIN routes.
- They never appear in URLs, query strings, headers, problem details, audit metadata, journal bodies, notifications or telemetry.
- An IX-28-style log scan searches every service log from the test run for the test PINs.

### 5.8 Recovery and anti-rollback

Owner PIN commands, `DocumentProtectionEstablished` (written by Commit), the `PinResetRequired` transition and per-user blocks are
**security-journal events** with full semantic bodies, replayed by G14 recovery. Bodies include the peppered verifier, salt and
parameter/pepper versions, never the PIN. Unlike C15 challenges (C15-D-06), restoring an older AuthorityDb therefore cannot:
- revive a removed PIN or an older PIN;
- undo a protection, a reset requirement or a user block.

Unlock rows and short-window attempt counters are not journaled; the recovery epoch discards them. If a journal body cannot be
recovered, the document enters `PinResetRequired`: it fails closed and stays Protected.

**DS-2 design question (OD-DS-4):** whether a replayable journal event may exist without advancing the organization authorization
revision.
- **If not:** these events advance it. Document unlocks are unaffected (§5.5), but C15 record unlocks end (C15-D-08). Protected
  uploads then cost record-unlock churn.
- **Recommended:** a replayable, non-revision-advancing event kind for `DocumentProtectionEstablished`; owner commands advance the
  revision.

## 6. Document security transition matrix

| From \ To | Secured | Protected | Sealed |
|---|---|---|---|
| **(new upload)** | Default; any user with upload rights | Any user with upload rights; sets PIN + confirm | Any user with upload rights, **organization Sealed policy enabled** and **field allows Sealed** (OD-DS-1, OD-DS-13); passphrase + confirm + acknowledgement |
| **Secured** | — | Owner, step-up, record unlock if challenged; new PIN; `ProtectDocument`; journaled | **Forbidden.** No server-side conversion. Download, then upload as a new Sealed document |
| **Protected** | Owner, step-up, record unlock if challenged; current PIN not required (OD-DS-5); `UnprotectDocument`; journaled | Change PIN: owner, step-up; `ChangeDocumentPin` | **Forbidden** (as above) |
| **Sealed** | **Forbidden** | **Forbidden** | No passphrase change, reset or recovery; replacement only under OD-DS-6 with the same passphrase |

**Replacement and restore never change a level.** The Authority's Commit rules (§11.2) refuse:
- a Sealed version for a non-Sealed document;
- a non-Sealed version for a Sealed document;
- any `ProtectDocument` or `UnprotectDocument` on a Sealed registration.

**Organization and form requirements still apply.** The record challenge and its Required/Concealed policies are evaluated
independently, and no document transition removes them. An organization minimum document level (for example, "Protected or stronger
for this form") fits the same decision point but is not proposed now.

## 7. Sealed documents: cryptographic format and client design

### 7.1 Algorithms and dependency (OD-DS-2)

| Choice | Recommendation | Alternative |
|---|---|---|
| Passphrase KDF | **Argon2id** v1.3, m = 64 MiB, t = 3, p = 1. RFC 9106's second recommended option uses p = 4; p = 1 is used because browser WebAssembly here runs single-threaded, which gives the same memory and pass cost per guess and matches the C15 server hasher. Implemented by a pinned, vendored WebAssembly build (`hash-wasm`, MIT; exact version and hash recorded; dependency review under PB-11) | **PBKDF2-HMAC-SHA-256, 600 000 iterations**: browser-native WebCrypto, no dependency, no CSP change. Not memory-hard, so far cheaper per guess on GPUs; it needs a stronger passphrase floor |
| Key schedule | HKDF-SHA-256 (WebCrypto) from the KDF output to a key-encryption key and a key-commitment key | — |
| Content | AES-256-GCM (WebCrypto); random 256-bit content key (DEK) per version | — |
| CSP impact | Argon2id needs `'wasm-unsafe-eval'`. It is granted **only** to the sealing worker script, by a CSP header on that one asset path that also sets `connect-src 'none'`. The document CSP is unchanged. Browser support for worker-delivered CSP, Safari in particular, is verified in DS-3. Where Argon2id cannot run, **Sealed is unavailable** on that browser; there is no silent PBKDF2 fallback, so offline-guessing resistance never depends on the uploader's browser | PBKDF2: none |

Native Argon2 in WebCrypto is not yet available across target browsers. The format carries a KDF identifier, so a native
implementation can replace the WebAssembly one without a format change. No custom primitive is used.

### 7.2 Keys and secrets

**Derivation.**
- `K_pass = Argon2id(NFC(passphrase) as UTF-8, salt_v, params)`, 32 bytes. `salt_v` is 32 random bytes **per version**.
- `KEK = HKDF(K_pass, info = "EFSEAL1/kek")` and `K_commit = HKDF(K_pass, info = "EFSEAL1/commit")`.
  - Both are imported as non-extractable WebCrypto keys.
  - The `K_pass` bytes are overwritten immediately after import.
- `DEK` is 32 random bytes per version, generated in the worker. It is wrapped once with AES-GCM under `KEK` (96-bit random nonce,
  AAD = the header core).
- A fresh salt per version means every version has an independent KEK and DEK.

**Where secrets exist.** The passphrase is typed into a main-thread input. It is read once from an uncontrolled field and converted to
bytes. The field is cleared, and the bytes are transferred (not copied) to the sealing worker.

**What never happens to them.** The passphrase, `K_pass`, `KEK`, `K_commit` and `DEK` are never:
- sent to the server or logged;
- stored in Local or Session Storage, IndexedDB, OPFS or the Cache API;
- put in URLs or given to telemetry;
- escrowed.

**What the server stores** is only non-secret metadata: salt, KDF parameters, the wrapped DEK, the commitment and the framing. All of
it is inside the client envelope, which the server cannot decrypt.

### 7.3 Envelope format `EFSEAL` version 1 (all integers big-endian)

| Field | Size | Notes |
|---|---|---|
| Magic `EFSEAL` + format version `0x0001` | 8 | Reader accepts only known versions |
| Header length | 4 | Exactly the v1 length; anything else rejected |
| KDF identifier + parameters (memory KiB, iterations, parallelism) | 13 | Reader accepts **only exact allowlisted parameter sets**: Argon2id `(65536, 3, 1)`, PBKDF2 `(600000)`. This blocks both downgrades and resource-exhaustion values set by a malicious uploader |
| Salt | 32 | Fresh per version |
| Sealed lineage identifier | 16 | Random at the document's first version; constant across its versions; informational (shown to the user) |
| Sealing ordinal | 4 | 1 for the first sealed version, +1 per client replacement; informational |
| Record size | 4 | 1 MiB of plaintext per record (fixed in v1) |
| Content length | 8 | Bytes of the original file, excluding the metadata record. Reader checks the sum |
| Wrapped DEK (nonce 12 + ciphertext 32 + tag 16) | 60 | AES-GCM under KEK, AAD = all preceding header bytes ("header core") |
| Key commitment | 32 | HMAC-SHA-256(K_commit, header core ‖ wrapped DEK) |
| Records | 1 + n × (4 + len + 16) | `[u32 ciphertext length][ciphertext][tag]` |

**Records.**
- **Record 0 is the metadata record:** the original file name, content type, last-modified time and the time of sealing (JSON,
  ≤ 4 KiB). The server therefore does not learn the real file name (OD-DS-7 covers the visible display name), and the user sees an
  authenticated "sealed on" time.
- Records 1…n hold the file. An **empty file** has n = 0, and record 0 carries the final flag.
- **Bytes after the final record** cause rejection. So does a record whose length disagrees with the record size: every record except
  the last content record must be exactly 1 MiB.

**Nonces.** The record nonce is 32 zero bits ‖ 64-bit record index. This is safe because the DEK is unique per version and each index
is encrypted with exactly one plaintext (enforced on retry, §7.5).

**Record AAD** is SHA-256(full header) ‖ u64 record index ‖ u8 final flag (1 only on the last record) ‖ u32 plaintext length of the
record.

**Length.** The client builds the metadata record before Begin. The envelope length then follows exactly from it and from the file
length, so the client declares it at Begin and the server checks it.

**Threats and controls:**

| Threat | Control |
|---|---|
| Record substitution, reordering, duplication within an envelope | Record index in nonce and AAD; header digest in AAD; reader requires consecutive indices |
| Splicing records from another version or document | Each version has its own DEK and header digest; records authenticate only under their own header |
| Truncation / incomplete reconstruction | Final flag in AAD; content-length sum; trailing-byte rejection; success reported only after the final record authenticates |
| Metadata tampering (salt, parameters, wrapped DEK) | KEK derivation changes → commitment fails; header core is the wrap AAD |
| Encryption downgrade / resource exhaustion | Exact parameter allowlist; writer emits only the current version |
| Nonce reuse | Fresh DEK per version; per-record ciphertext digests prevent re-encrypting different plaintext under an index (§7.5) |
| Incorrect passphrase | Commitment check fails before any record is decrypted → "incorrect passphrase"; no output produced |
| Partitioning-oracle style attacks on GCM | Explicit key commitment; decryption outcome is local and never reported to the server |
| Substitution of a whole envelope (an older version, or another document sealed with the same passphrase) by a **compromised server** | **Not prevented.** Sealed provides confidentiality, not freshness or document binding against a compromised server. The client shows the authenticated original name, sealed-on time, lineage and ordinal so a user can notice. Against storage-level tampering, the server layer (tenant/record/attachment/version AAD, §2) and Authority fingerprints still detect substitution |
| Cross-tenant substitution | Server layer and Authority evidence. The envelope deliberately carries no organization identifier, so exported and migrated envelopes stay decryptable (§10.3) |

### 7.4 Passphrase rules (OD-DS-8)

**Recommended:**
- 15 to 256 Unicode code points after NFC normalization;
- not only whitespace;
- rejected if it appears in a bundled list of the 10 000 most common passwords, or is a single repeated character;
- a live strength hint, with no complexity classes imposed.

**Rationale:** the envelope is an offline-guessing target for anyone who obtains stored content, exports or migration packages (the
threat Sealed addresses). Strength must therefore come from the passphrase and the KDF cost.

**Alternative:** add a `zxcvbn-ts` score ≥ 3 check (about 400 KB extra dependency).

### 7.5 Upload (client): bounded memory, cancellation, retry, resume

**Before reading.** The client checks the field's type and size limits against the inner file (advisory; §9). It then requests the
upload session.

**Streaming.**
- The sealing worker reads the `File` in 1 MiB slices and encrypts each.
- The encrypted bytes go to the existing upload manager, which transports them in 4 MiB chunks over the envelope byte stream. Record
  and transport boundaries are independent.
- Peak memory is a few MiB, whatever the file size.

**In-tab retry and resume.** For the life of the upload the worker keeps:
- the DEK and header;
- a SHA-256 digest of every record's ciphertext, about 16 KB for 500 MiB.

When a transport chunk is retried, its records are re-encrypted from the same `File` slices. Each digest must match. A mismatch means
the file changed on disk, and the upload is aborted before any byte is sent; otherwise the same index could carry different
plaintext. The browser's `NotReadableError` for a file changed after selection is a second, independent signal.

**Cancellation** discards keys and digests.

**After the tab closes:**
- An **open** Sealed session cannot resume: the keys are gone, and resuming under a fresh DEK would mix envelopes. It is cancelled,
  and the user starts again with a new salt and DEK. The UI says so, consistent with PB-07.
- A session already **completed** before the tab closed holds a finished envelope. It can still be committed; no keys are needed.

**Size limit.** The 500 MiB limit applies to the envelope.

### 7.6 Download (client): authenticate before presenting

**Order of operations:**
1. The user chooses **Download** and, on Chromium-based browsers, picks the save location (`showSaveFilePicker`) **before** typing
   the passphrase, so the user-gesture requirement is met.
2. The sealing worker derives the keys.
3. The server removes its own layer on the normal authorized path (§5.5) and streams the client envelope as
   `application/octet-stream`. This uses a new streaming-response path in the coordinator worker (DS-4), not a native link.
4. The worker checks the commitment, unwraps the DEK, then authenticates and decrypts records in order.

**Output:**
- **Chromium-based browsers (Edge, Chrome):** `FileSystemWritableFileStream`.
  - Writes go to a temporary `.crswap` file beside the target, which replaces the target only on `close()`.
  - On any failure the client calls `abort()`, and nothing is committed to the chosen name.
  - Memory stays bounded at any size.
  - Limitation: if the browser or computer crashes mid-download, an orphaned swap file holding authenticated **partial** plaintext can
    remain in that folder. This is stated in the dialogue.
- **Firefox and Safari** (no save-file picker): decrypted records are accumulated and offered as a file only after the final record
  authenticates.
  - Capped at **256 MiB** on desktop and **64 MiB** on mobile (OD-DS-9). Above the cap the dialogue says to use Edge or Chrome on a
    computer.
  - Peak memory can reach about twice the file size.
  - Browsers may spill large Blobs to their own temporary files.
  - Staging plaintext in the Origin Private File System is rejected: a crash would leave plaintext in application-controlled browser
    storage (PB-07).

**Failures.** A wrong passphrase fails at the commitment check before any byte is produced. Tampering mid-file aborts and discards the
output; the client reports "document failed verification" and keeps no plaintext under the target name. Reporting such failures to
the server would need a new non-sensitive event endpoint, which is not proposed.

**"Open a sealed file" tool.** A local page in the Documents feature decrypts an `.efseal` file chosen from disk (from an export or
migration package) with the same worker, without any server request.

### 7.7 Replacement of Sealed documents (OD-DS-6)

**Recommended (option A): replacement is allowed, and the same passphrase is required.**
1. The client fetches the current accepted version's header with `GET .../documents/{a}/sealed-header`, a release path with purpose
   `SealedHeader`. The header carries the same offline-guessing material as the full envelope, so it requires **Download** permission.
   A recipient with Replace but not Download **cannot** replace a Sealed document (§10.2).
2. The user enters the passphrase. The client verifies it by checking the commitment and unwrapping the current DEK. On failure the
   replacement stops locally.
3. The new version gets:
   - a fresh salt and DEK;
   - the same lineage identifier;
   - ordinal = current ordinal + 1.
4. At Commit the Authority enforces two rules:
   - the version is Sealed because the registration is Sealed;
   - today's "accepted version + 1" compare-and-set.

   The loser of a concurrent replacement fails at Commit and must restart against the new current version. The Authority does **not**
   check lineage or ordinal: both are supplied by the client, so a check would add no assurance. They stay informational.

**Limit stated plainly.** The server cannot verify that the same passphrase was used; by design it never sees it. The client enforces
it. A modified client could upload a version under another passphrase. That is equivalent to an authorized user uploading unusable
content and is detectable only on decryption. Historical versions remain decryptable with the original passphrase.

**Option B:** Sealed documents cannot be replaced; the user uploads a new document instead.

## 8. Client trust model and limitations

**Assumptions.** The Level 2 threat model (§4M) assumes a hostile business **database** credential with an honest business runtime.
The levels differ under a compromised business **runtime**:
- Secured and Protected are server-enforced. A compromised business runtime holds the server Document key and could bypass a PIN, as it
  could bypass any server control.
- Sealed is the only level whose confidentiality survives a compromised business runtime, server keys, Authority or key provider.

**Sealed protects against** disclosure of content from compromise of stored server-side data and keys: BusinessDb, blob storage,
backups, the server Document key, the Authority, the key provider, exports and migration packages. This holds **provided the
passphrase is strong and secret** and the client code that sealed and opens the document was genuine.

**Sealed does not protect against:**
- a compromised user computer;
- malicious browser extensions;
- a compromised browser runtime;
- malicious or modified application JavaScript, including JavaScript delivered by a compromised EnterpriseForms server, build pipeline
  or hosting. The service delivers the code that handles the passphrase, so whoever can change that code can capture passphrases at
  their next use.

Sealed is therefore **not** described as zero-knowledge or end-to-end encryption. The wording used is "encrypted on your computer
before upload; EnterpriseForms cannot recover it". Against a compromised server it gives confidentiality only, not freshness or
document binding (§7.3).

**Sealed does not hide:**
- the document's existence and exact size, to the byte (the header carries the content length);
- the file-name length (through the metadata record's length);
- version count, timing and uploader;
- the display name, if the user keeps the file name (OD-DS-7).

Padding is not proposed for v1.

**Controls applied:**
- CSP `script-src 'self'` with no third-party scripts (unchanged). `'wasm-unsafe-eval'` and `connect-src 'none'` apply only to the
  sealing worker asset.
- No CDN. Hashed, immutable assets served from the same origin.
- Build integrity through PB-11 signed digests and attestations.
- The sealing code is isolated in its own worker module.
- Passphrase fields are uncontrolled inputs, cleared after reading, and kept out of form state, error reports and telemetry.
- No service worker is introduced.
- Protected responses keep `Cache-Control: no-store`.

**Memory erasure.** JavaScript cannot guarantee erasure of strings or garbage-collected buffers. Overwriting is best effort and stated
as such.

**Password managers.** The application never stores the passphrase; a user's own password manager may (OD-DS-10). Allowing
`autocomplete="new-password"` is recommended, because loss is permanent and a manager reduces it.

## 9. Malware scanning and quarantine — options and recommendation (OD-DS-1 and OD-DS-13, mandatory owner decisions)

**Today:**
- every version must scan **Clean** before Commit (`UploadSessionHandlers.cs:337`);
- an unavailable scanner holds the job, failing closed;
- restore refuses non-Clean sources (`RestoredDocumentWriter.cs:46-49`);
- Begin enforces the field's content-type allow-list (`UploadSessionHandlers.cs:82`).

The server cannot inspect Sealed plaintext, and plaintext must never be sent for scanning. Any option that permits Sealed requires the
owner to amend **CLAUDE.md §4A** (download only after clean/Ready), **§4C.1** ("No design setting can disable … malware scanning") and
**§4C.4** (scan before encrypt; fail closed) for Sealed versions only.

| Option | Security guarantee | Residual risk | Independently verifiable? | Weakens quarantine? | Implications |
|---|---|---|---|---|---|
| **A. Disallow Sealed** while server scanning is mandatory | Unchanged: every document scanned | None new; Sealed unavailable | Yes | No | Sealed is never usable until the policy changes |
| **B. Organization opt-in with a distinct `NotScannable` status** (recommended) | Secured and Protected unchanged. Sealed is allowed only when an Organization Owner enables it: step-up, journaled, Authority-held, default **Disabled**. Sealed versions carry verdict `NotScannable`, **never** `Clean`. Structural validation of the envelope replaces the scan; the quarantine/commit flow is otherwise unchanged | Malware inside Sealed documents reaches recipients who decrypt locally | The status and its causes are verifiable; the absence of malware is not | Yes, through a documented, owner-approved exception class for Sealed only | Amends §4A/§4C.1/§4C.4 as above; UI warnings; export manifests flag `NotScannable` |
| C. Client-side scanning | None verifiable: the browser has no reviewed scanning engine, and the result is self-reported | As B, plus a false sense of assurance | No | Would, if presented as scanning | Rejected: cannot be represented as equivalent to server scanning |
| D. Require a managed (compliant) device | Entra Conditional Access "require compliant device" on the Sealed authentication context proves the device is managed and, by organization policy, runs endpoint protection | Endpoint protection may not inspect the specific file; depends on PB-08 real step-up | Partly (provider-attested device state) | No; it adds a control | Optional strengthening of B later; requires PB-08 |
| E. Scan the client ciphertext | Nothing (ciphertext is random) | — | — | Would misreport | Rejected |

**Recommendation: B, with D as a later optional strengthening.** Rules under B:
- The **Authority** rejects:
  - a Sealed version whose verdict is not `NotScannable`;
  - a non-Sealed version whose verdict is not `Clean`.

    This extends the Authority's existing `Clean` checks (share replacement only today) to every Commit, with the level-dependent rule
  (§11.2). Both existing sites, `ShareDocumentReplacement.cs:63` and `ContentDeltaRules.cs:329`, change to that rule, so a share
  recipient with Download and Replace can replace a Sealed document.
- Restore accepts a `NotScannable` source only when the registration is Sealed (the check at `:46-49` is changed accordingly).
- Every Sealed download shows "Not scanned by EnterpriseForms — scan it with your organization's security software before opening",
  and the user must acknowledge it.
- The document list shows a "Not scanned" badge.
- Disabling the policy blocks new Sealed uploads and Sealed replacements; existing Sealed documents stay available.
- Nothing is reported as scanned that was not scanned.

**Field content-type allow-list (OD-DS-13).** The server cannot see a Sealed file's real type, so the field allow-list becomes advisory
for Sealed uploads. **Recommended:** Sealed is offered only on File fields whose published layout enables a new versioned setting,
`allowSealedDocuments` (default false, designer-controlled). This limits the bypass to fields explicitly chosen for it. The
alternative is to accept the bypass on every field once the organization enables Sealed.

## 10. Impact assessment across existing functionality

### 10.1 Upload and storage

| Area | Secured | Protected | Sealed |
|---|---|---|---|
| New upload / chunks / assembly / resume | Authority intent allocates the id; otherwise unchanged | PIN at Begin; pending protection on the intent (§5.2) | Client-encrypted bytes; in-tab resume with ciphertext digests; completed sessions survive tab closure (§7.5) |
| Scan / quarantine | Unchanged | Unchanged | Structural envelope validation; `NotScannable` (OD-DS-1) |
| Content-type sniffing (`DocumentProcessingService.cs:208`) | Unchanged | Unchanged | Skipped. Detected type `application/vnd.enterpriseforms.sealed`; field allow-list advisory (OD-DS-13) |
| Size check (`:261`) | Unchanged | Unchanged | Applied to the envelope; the header's content length must match the framing |
| `plaintext_sha256` (signed) | Unchanged | Unchanged | Hash of the client envelope (the server's "plaintext"); integrity evidence intact |
| Signed schema / envelope | Unchanged | Unchanged | Unchanged (server envelope v1, schema 1) |
| Accepted version / Commit | New rule: new leaves need an intent; verdict must be Clean | Same | Registration must be Sealed; verdict `NotScannable` |

### 10.2 Access and sharing

The following are unchanged and evaluated **before** the level:
- owners and team owners;
- direct and delegated shares, and document-only shares (`ShareDocumentBinding`);
- Contributor replacement rights;
- revocation, expiry and active-download rechecks.

**Protected.** Each person needs the PIN, communicated out of band; owners too. Recipients with **Replace but not Download** may verify
the PIN in order to replace (§5.3).

**Sealed.** Recipients need the passphrase from the uploader. Replacement requires Download (§7.7).

**Common rules.**
- Historical versions follow the same rules: one PIN per document, and every Sealed version decrypts with the same passphrase.
- The record challenge applies first, independently.
- Unauthorized users see neither the document nor its level. The verified projection returns the level only alongside an authorized
  attachment.

### 10.3 Document processing, import and export

**Previews, thumbnails, OCR, content indexing, metadata extraction.** Not implemented (§2). Any future one must call the release
decision with its own purpose. Sealed is excluded by construction, because the server holds only ciphertext.

**C12 record exports and projection archives.**
- **Protected** documents are **withheld and listed** in the manifest as `DOCUMENT_PIN_REQUIRED`, unless the requester holds a valid
  document unlock when the export is **created** (OD-DS-11). An included document's credential revision is bound into the export and
  rechecked at generation and at download (§5.5).
- **Sealed** documents are exported as their client envelopes (`.efseal`, server layer removed, then the export's own encryption
  applied), flagged `Sealed` and `NotScannable` in the manifest.
- Nothing is silently omitted, and a partially restricted export is never labelled full fidelity.

**C17 FullTenantAuthorized and MigrationPackage.** The same rules apply.
- The governance basis does **not** satisfy a PIN. Protected documents are withheld and listed, so before offboarding, owners either
  remove PINs (journaled) or accept that those documents are listed as not exported.
- Sealed envelopes are included and remain decryptable by passphrase holders through the "Open a sealed file" tool.

**C13 imports (JsonArchive with documents) and C17 migration import.**
- An archive entry flagged Sealed is imported **as Sealed** through the normal pipeline:
  - a Sealed intent;
  - structural validation and `NotScannable`;
  - the target organization policy and field setting must allow it, otherwise the item fails visibly.

  Partial version sets are fine, because ordinal and lineage are informational.
- Under OD-DS-11 A, Protected documents never appear in archives.
- Under OD-DS-11 B, the first imported version's intent registers the document as Protected in `PinResetRequired`. Later versions
  use replacement intents bound to the import job's operation id; the Authority accepts them without an unlock only for a
  registration created by the same job and still in `PinResetRequired`. An owner then sets a PIN. The level is read from the
  archive manifest, whose seal is verified when each intent is requested, never from job state in BusinessDb.
  Imported Protected documents are never Secured at any point.

**Manifest sealing and verification (C12/C17).** Unchanged; envelope bytes are hashed like any document part.

### 10.4 Retention, restore, recovery and keys

**Legal holds, retention, deletion, purge.** Unchanged. Record purge and offboarding disposal also delete the document's Authority
registration, intents, unlocks and attempts (journaled with the purge).

**Record and document restore (C16).** The server re-keys only its own layer.
- **Sealed:** the client envelope bytes are copied unchanged. The source check accepts `NotScannable` only for a Sealed registration.
- **Restore into the same attachment** (a new current version, `RestoredDocumentWriter`) registers a replacement intent like any
  replacement. For a Protected document the restoring user must hold a valid document unlock, so an older version can never be made
  current without the PIN. The registration is kept.
- **Restore that creates a new attachment** goes through an Authority intent (`RestoredDocumentWriter` asks for the id instead of
  generating it). The intent copies the source registration:
  - Sealed with the same lineage, or
  - Protected with the same verifier and a new credential revision.

  A restore can never produce a Secured copy of a Protected or Sealed document.

**DR and journal replay (G14).**
- Protected: §5.8.
- Sealed: content recovers like any content. Its registration is journaled with the Commit event, and no server key can decrypt it.

**Key rotation.**
- Server Document-key rotation re-wraps server DEKs and leaves client envelopes untouched.
- PIN pepper rotation follows §5.4.
- Sealed keys cannot be rotated: the passphrase is immutable, and a new format version would need a new upload.

**Offboarding.** Documents are listed as in §10.3; disposal is as today.

## 11. Authority and integrity design

### 11.1 Authority-allocated attachment identity

`RegisterDocumentIntent` is called by every path that creates an attachment version:
- interactive Begin;
- import and migration Begin;
- restore, into a new attachment or as a new version of the same attachment.

Other writers of attachment rows (`UpdateFormRecordHandler`, `SharedFieldWriteBuilder`, `RecordLifecycleHandler`,
`FieldProtectionMigrationService`) only carry existing accepted rows unchanged and need no intent.

It returns the `file_attachment_id`: a new Authority-allocated id, or the existing id for a replacement. It records the intended level
together with any pending verifier or Sealed lineage.

The business side stores the id on its session, and processing uses that id (`DocumentProcessingService.cs:231` changes from
`CreateVersion7()` to the session's allocated id). If a hostile database replaces the session's id with a random one, the Commit is
refused, because no intent exists for it. If it swaps the ids or produced-version pointers of two open intents, the Commit is refused,
because the token the client presents belongs to the other intent.

### 11.2 Commit rules (extend `AttachmentVersionRules` / `ContentService` Commit)

For every attachment leaf in a candidate that is new, or whose version changed:

1. **Intent.** A new attachment id requires an `Open` intent for that organization, record and field. A changed version of an
   existing attachment requires a replacement intent for that attachment, bound to the previous accepted version number. In both
   cases the Commit must present the intent's token (interactive) or the job's operation id (import, migration), the committing actor
   must be the intent's creator, and the candidate's `plaintext_size_bytes` must equal the size declared on the intent.
2. **Level.** The level is taken from the registration (existing attachment) or the intent (new attachment), never from the
   candidate. A Sealed registration accepts only Sealed intents and vice versa (immutability).
3. **Scan verdict.** The Authority reads the candidate row's signed `scan_verdict` Content column:
   - Sealed requires `NotScannable` and the organization Sealed policy enabled at Commit;
   - all other levels require `Clean`.

   DS-1 confirms that the column is a pinned Content column, or adds it to the pinned shapes.
4. **Protected revision.** For a Protected replacement, the intent's `pin_credential_revision` must still be current and the protection
   `Active`. An intent with no revision (created while the document was Secured) is refused if the document is now Protected.
5. **Consumption.** On acceptance: create or keep the registration, consume the intent, journal (§5.8). All of this happens in the
   Commit transaction.

### 11.3 What a hostile business database can no longer do

| Attack | Why it fails |
|---|---|
| Change Sealed to Secured, or the reverse | Level exists only in AuthorityDb; Commit rules refuse a mismatched verdict or level |
| Flip an upload session's requested level | The Authority intent holds the level. Flipping Secured→Sealed skips scanning but fails Commit (verdict ≠ Clean). Flipping Sealed→Secured scans the ciphertext but fails Commit (verdict ≠ NotScannable) |
| Create a document under an unregistered id to escape protection | Commit refuses new leaves without an intent |
| Swap allocated ids or produced-version pointers between two open uploads (one Protected, one Secured) | The intent token presented at Commit, the creator binding and the declared size no longer match |
| Flip an archive's level flag in job state before import | The level is read from the verified archive manifest (§10.3) |
| Remove a PIN requirement | Protection exists only in AuthorityDb; business rows are not consulted |
| Replace verifier evidence or restore an obsolete PIN revision | Verifier and revision are Authority-held, journaled and replayed; unlocks and intents bind the revision |
| Rebind encrypted chunks to another document | Server AAD binds tenant/record/attachment/version; client records bind to their header |
| Mark an unscanned **Secured/Protected** upload Clean | **Not newly prevented.** The verdict is business-runtime evidence; it is now checked by the Authority, but it is not attested by the scanner. Residual risk recorded |
| Bypass access restrictions | Every release path calls the single Authority decision (§5.5), under the honest-runtime assumption (§8) |

### 11.4 Minimum Authority additions

**New:**
- four tables and one organization policy column;
- `SecurityCommandKind`s `ProtectDocument`, `ChangeDocumentPin`, `UnprotectDocument`, `ReadmitDocumentPinUser` and
  `UpdateSealedDocumentPolicy`;
- `RegisterDocumentIntent`, `AuthorizeDocumentContentRelease` and the PIN verify/unlock endpoints;
- the `DocumentPinVerifier` key purpose;
- Commit rules and the projection field for the level.

**Reused unchanged:** the journal, idempotency, revision fencing, projection barrier, recovery epoch, step-up gate, session binding, the
Argon2id hasher and its concurrency limiter.

**Not added:** a second journal, a new signing endpoint, a signed-schema change or a competing authorization path.

## 12. User interface (shared components only)

**Upload** (`DocumentCollection.tsx`, drop zone and Replace). A "Document security" radio group (shared `RadioGroup`) offers:
- **Secured** (default): "Encrypted storage. No extra code needed."
- **Protected**: "Requires a PIN to upload new versions and to download. Record owners can change the PIN."
  - PIN and Confirm PIN fields: shared `TextInput`, `type="password"`, numeric `inputmode`, as in the C15 dialogues.
  - A Generate PIN button.
- **Sealed**: "Encrypted on your computer before upload."
  - Passphrase and Confirm passphrase fields, with the strength hint.
  - The warning *"Your passphrase cannot be recovered, reset or changed. If you lose it, EnterpriseForms cannot recover your
    document."*, with a required acknowledgement checkbox.
  - The text "Not scanned by EnterpriseForms".
  - When the organization or the field does not allow Sealed, the option is disabled with its reason.
  - Replace on a Sealed document goes straight to the passphrase check.

**Document rows and history.**
- A level badge (shared `Badge`); Sealed documents also show a "Not scanned" badge and the sealed-on time and version ordinal after a
  successful open.
- Actions in the existing row menu:
  - **Download** (PIN dialogue for Protected; save location, passphrase dialogue and scan acknowledgement for Sealed) and **Replace**.
  - For owners only: **Add PIN protection**, **Change PIN**, **Remove PIN protection** and **Readmit user**, with the existing step-up
    confirmation pattern.
  - There is **no** Change passphrase and **no** Convert to Sealed action.

**Exports.** The job card and manifest summary show withheld Protected documents and Sealed envelopes, by count and reason.

**Organization → Data Protection.** A "Sealed documents" policy switch (shared `Switch`): owner-only, step-up, with the scanning
consequence stated.

**Form Designer.** The File field gains an "Allow Sealed documents" setting, if OD-DS-13 is approved.

**Language and accessibility.**
- New keys `documents.security.*` in en-CA and fr-CA, with identical keys and parameters (C-229/C-233).
- French terms: *Sécurisé*, *Protégé*, *Scellé*, *NIP*, *phrase de passe*.
- French warning: « Votre phrase de passe ne peut pas être récupérée, réinitialisée ni modifiée. Si vous la perdez, EnterpriseForms
  ne pourra pas récupérer votre document. »
- Dark mode through tokens, full keyboard operation, errors announced with `aria-live`, and 320/768/1440 px layouts.

No unrelated page is changed.

## 13. Focused AI technical review

One fresh, read-only AI reviewer examined the first draft against the repository. Its remit covered:
- cryptographic design, trust boundaries and PIN brute-force resistance;
- Authority integrity, downgrade and version replacement;
- alternate content paths, scanning policy and import/export bypasses;
- recovery and migration.

It reported 4 Blocking, 13 Material and 9 Minor findings. All Blocking findings were confirmed against the code before being fixed.

A second fresh reviewer then re-reviewed the revision, rows 1–17 only (§13.2). It judged nine rows resolved, seven partly resolved and
one not resolved, and it found ten new issues. This revision addresses all of them; it has **not** been re-reviewed again. A further
targeted re-review is recommended before approval or as part of DS-1. **These are AI technical reviews, not an independent human
security assessment.**

### 13.1 Findings and dispositions

| # | Severity | Finding (summary) | Disposition |
|---|---|---|---|
| 1 | Blocking | The Authority keeps only version number + fingerprint per leaf, and the replaced version is not in the candidate (`UploadSessionHandlers.cs:374`), so sealing rules could not be checked at Commit | Fixed: Authority-held registrations and intents carry the level (§5.1, §11.2); DS-1 now includes an Authority migration |
| 2 | Blocking | "Schema 3" would break S-1 (schema follows envelope; `BusinessSignedSchemas.cs:208-237`); existing rows are schema 1, not 2 | Fixed: no signed-schema change; §2 and §4.3 corrected |
| 3 | Blocking | Pending protection had no trusted binding to the committed attachment; the business worker allocates the id | Fixed: Authority allocates every new attachment id; Commit refuses new leaves without an intent (§11.1) |
| 4 | Blocking | Sealed restore and partial-chain import contradicted the chain rule; restore refuses non-Clean (`RestoredDocumentWriter.cs:46-49`) | Fixed: chain removed from Authority rules (ordinal and lineage informational); restore accepts `NotScannable` for Sealed only; restore into a new attachment uses an intent (§10.4) |
| 5 | Material | Retry could re-encrypt changed plaintext under the same nonce | Fixed: per-record ciphertext digests; mismatch aborts (§7.5) |
| 6 | Material | Whole-envelope substitution and rollback by a compromised server are not prevented | Fixed in text: confidentiality only, with authenticated metadata shown (§7.3, §8) |
| 7 | Material | Size disclosure understated | Fixed: exact size and name length disclosed (§8) |
| 8 | Material | No upper bound on KDF parameters; RFC 9106 parameter wording | Fixed: exact allowlist; wording corrected (§7.1, §7.3) |
| 9 | Material | "Keeps no plaintext" overstated (`.crswap`, Blob spill, user gesture) | Fixed: picker before KDF; limitations stated; mobile cap (§7.6) |
| 10 | Material | One user could force `PinResetRequired`; odds optimistic | Fixed: per-user escalation; distinct-user document scope; date-pattern rejection; Generate PIN; realistic odds (§5.4) |
| 11 | Material | Argon2id/HSM abuse through verifier creation | Fixed: creation quotas and the concurrency limiter (§5.4) |
| 12 | Material | Unlock binding conflicted with streaming, exports and revision churn | Fixed: per-purpose rules; document unlocks not bound to the authorization revision; OD-DS-4 for journal events (§5.5, §5.8) |
| 13 | Material | Scanning reconciliation incomplete (§4C.1, §4C.4); allow-list bypass | Fixed: clauses listed; OD-DS-13 field opt-in (§9) |
| 14 | Material | Replace-without-Download recipients could not replace | Fixed: allowed for Protected, explicitly not for Sealed (§5.3, §7.7) |
| 15 | Material | Multi-version Protected import would stall | Fixed: protection applied at the last version (§10.3) |
| 16 | Material | Bypass claim assumes an honest business runtime | Fixed: assumption stated (§8, §11.3) |
| 17 | Material | Export download after a PIN change unspecified | Fixed: `ExportDownload` recheck (§5.5) |
| 18–19 | Minor | Wrong line and source references | Fixed (§2) |
| 20 | Minor | Passphrase is typed on the main thread | Fixed (§7.2) |
| 21 | Minor | Worker network isolation by convention only | Fixed: worker CSP `connect-src 'none'`; Safari check (§7.1) |
| 22 | Minor | Format edge cases | Fixed: empty file, trailing bytes, content length definition (§7.3) |
| 23 | Minor | Completed Sealed sessions need not be cancelled | Fixed (§7.5) |
| 24 | Minor | Pending sweep at 24 h breaks late commits | Fixed: sweep follows session state (§5.2) |
| 25 | Minor | Lockout state rolled back by restore | Fixed: `PinResetRequired` and user blocks journaled (§5.8) |
| 26 | Minor | Streamed download is a new coordinator capability | Fixed: accounted for in DS-4 (§7.6, §15) |

### 13.2 Targeted re-review findings and dispositions

| # | Severity | Finding (summary) | Disposition |
|---|---|---|---|
| Rows 3, 4, 10, 12, 13, 14 | — | Partly resolved | Completed by N1, N2, N3, N6 and OD-DS-14, N4 below |
| Row 15 | — | Not resolved for OD-DS-11 B (replacement intents cannot raise a level; undefined exemption) | Fixed: protection registered at the first imported version; later versions use job-bound intents (§10.3) |
| N1 | Material | A hostile DB could swap ids between two open intents | Fixed: intent token, creator binding, declared size (§5.2, §11.2, §11.3) |
| N2 | Material | Restore into the same attachment had no intent (would break C16) or would bypass the PIN | Fixed: replacement intent plus document unlock for Protected (§10.4, §11.1) |
| N3 | Material | Guessing just under the lockout threshold (≈ 384 per day) | Fixed: cumulative per-user cap and document daily cap; odds restated (§5.4) |
| N4 | Material | The Authority already enforces `Clean` on share replacement (`ShareDocumentReplacement.cs:63`, `ContentDeltaRules.cs:329`) | Confirmed and fixed: §2 and §9 corrected; both sites change to the level rule in DS-1 |
| N5 | Material | Silent PBKDF2 fallback without a stronger floor | Fixed: no fallback; Sealed unavailable where Argon2id cannot run (§7.1) |
| Row 12 remainder | Material | Not binding document unlocks to the authorization revision departs from CLAUDE.md §4C.5 | Owner decision OD-DS-14 |
| N6 | Minor | Secured → Protected during a stream or export | Fixed: rechecks evaluate the current level; intents without a revision refused (§5.5, §11.2) |
| N7 | Minor | Envelope length also depends on metadata | Fixed (§7.3) |
| N8 | Minor | Who abandons intents | Fixed: explicit call plus Authority backstop; verifier purge (§5.2) |
| N9 | Minor | Import level read from job state in BusinessDb | Fixed: read from the verified archive manifest (§10.3) |
| N10 | Minor | Status overstated | Fixed (status line, §13) |

## 14. Outstanding owner decisions

| ID | Decision | Recommendation |
|---|---|---|
| OD-DS-1 | Malware-scanning policy for Sealed (§9) | **B**: organization opt-in, default Disabled, `NotScannable`, never Clean, download acknowledgement. Amend CLAUDE.md §4A, §4C.1 and §4C.4 for Sealed only; D later |
| OD-DS-2 | Client KDF | **Argon2id** (64 MiB, t = 3, p = 1) via pinned `hash-wasm`, with `'wasm-unsafe-eval'` on the sealing worker only; Sealed unavailable where it cannot run. Alternative: PBKDF2-SHA-256 600 000 everywhere, with a higher passphrase floor (at least 20 code points) |
| OD-DS-3 | PIN format | Digits only, 6–12; weak, date-shaped and common PINs rejected; Generate PIN offered. Alternative: alphanumeric 6–64 |
| OD-DS-4 | Pepper and journal | Key-provider pepper required for document PINs (production blocker until the PRD-3 key provider). Replayable journal events; `DocumentProtectionEstablished` as a non-revision-advancing kind if the journal allows it. Recommend also scheduling C15-D-04/-06 for record challenges |
| OD-DS-5 | Owner PIN change or removal without the current PIN | Yes (owners are the recovery path), with step-up, record unlock, journal and notification |
| OD-DS-6 | Sealed replacement | **A**: allowed, same passphrase verified client-side; Download permission required. B: no replacement |
| OD-DS-7 | Sealed file name | Real name sealed inside the envelope. A visible display name defaults to the file name and may be edited before upload (stated as not sealed) |
| OD-DS-8 | Passphrase floor | 15 or more code points, 10 000-entry blocklist, strength hint; alternative adds `zxcvbn-ts` |
| OD-DS-9 | Sealed downloads outside Chromium | In memory, authenticated before saving; capped at 256 MiB on desktop and 64 MiB on mobile; above that, Edge or Chrome required |
| OD-DS-10 | Password managers for the Sealed passphrase | Allow (`autocomplete="new-password"`) |
| OD-DS-11 | Protected documents in exports and migration | **A**: withheld and listed unless unlocked at export creation (interactive exports); governance exports withhold. B: governance exports include them under step-up; imported as Protected in `PinResetRequired` from the first version |
| OD-DS-12 | Issue #47's very large media scope | Keep the 500 MiB limit; very large media stays on #47 as a later item |
| OD-DS-13 | Sealed and field content-type restrictions | Sealed only on File fields with the new `allowSealedDocuments` layout setting (default false) |
| OD-DS-14 | Binding of document unlocks | **Not** bound to the organization authorization revision (bound to user, session and credential revision; permissions rechecked every time). This departs from CLAUDE.md §4C.5's invalidation on ownership, sharing and team changes. Alternative: bind like C15 |

## 15. Implementation work packages (not authorized)

Estimates are actual wall-clock for one orchestrator with at most two concurrent lanes, calibrated on C15–C18 and BL-UX-02. Totals:
**18.5 / 30 / 50 h** of lane effort, about **12 / 19 / 32 h** elapsed with two lanes. DS-2 (Protected) and DS-3 (sealing library)
are independent and can run as the two parallel lanes; DS-4 starts after both.

### DS-1 Foundations

- **Content:**
  - Authority intent and registration tables;
  - `RegisterDocumentIntent`, with Authority-allocated ids on every path (Begin, import, migration, restore);
  - Commit rules: intent, level, verdict (Clean moved into the Authority);
    - the `NotScannable` verdict, with the existing Authority `Clean` checks (`ShareDocumentReplacement.cs:63`,
    `ContentDeltaRules.cs:329`) changed to the level-dependent rule;
  - intent tokens, creator and declared-size binding, `AbandonDocumentIntent` and the Authority expiry backstop;
  - `AuthorizeDocumentContentRelease` wired into download, stream recheck, export creation, generation and download;
  - the level in the verified projection;
  - the extended `DecryptionCallSiteTests`.
- **Reuses / extends / new:** extends Commit, the release paths, processing and the restore writer.
- **Security dependencies:** none new.
- **Database / Authority:** Authority migration; business additive migration.
- **Targeted verification:**
  - contract tests of the decision and of the Commit rules;
    - hostile-DB tests: an unregistered id, a flipped session level, a forged verdict, swapped intents;
  - the architecture test;
  - regression of existing uploads, downloads, exports and restores.
- **Estimate (best / expected / worst):** 3 h / 5 h / 9 h.
- **Acceptance:** Secured behaviour unchanged for users; every release path goes through one decision; every new attachment id is
  Authority-allocated.

### DS-2 Protected

- **Content:**
  - PIN service: pepper purpose, rules, throttle, quotas;
  - owner commands, journal and replay;
  - unlocks and purpose rules;
  - business endpoints;
  - upload Begin and Commit;
  - export withholding and binding;
  - restore carry-over and purge clean-up;
  - UI and en/fr text.
- **Reuses / extends / new:** reuses the C15 hasher, attempt pattern, step-up gate and journal.
- **Security dependencies:** key-provider HMAC purpose; step-up (synthetic in Development).
- **Database / Authority:** Authority migration (unlocks, attempts).
- **Targeted verification:**
  - throttle, escalation and lockout tests;
  - revision invalidation of unlocks, streams, replacement and exports;
  - hostile-DB and replay-after-restore tests;
  - a log scan for PINs;
  - Vitest and one Playwright flow.
- **Estimate (best / expected / worst):** 4.5 h / 7.5 h / 12 h.
- **Acceptance:** §5 behaviour; no path releases Protected content without the PIN.

### DS-3 Sealing library

- **Content:**
  - `packages/sealed-crypto` writer and reader in a worker;
  - Argon2id WASM;
  - format test vectors (JSON) shared with a .NET structural parser;
  - worker-scoped CSP, with a Safari check.
- **Reuses / extends / new:** new.
- **Security dependencies:** dependency review (PB-11).
- **Database / Authority:** none.
- **Targeted verification:**
  - known-answer vectors;
  - the §7.3 tamper suite and the parameter allowlist;
  - wrong passphrase;
  - the digest-on-retry check;
  - a memory-bound test.
- **Estimate (best / expected / worst):** 3.5 h / 5.5 h / 9 h.
- **Acceptance:** vectors pass in TypeScript and .NET; every tamper case fails closed.

### DS-4 Sealed integration

- **Content:**
  - organization policy and field setting (OD-DS-13);
  - the upload manager's sealing path;
  - structural validation and `NotScannable`;
  - the sealed-header endpoint;
  - the coordinator's streaming download (FS Access, and capped memory);
  - replacement;
  - export, import and restore pass-through;
  - the "Open a sealed file" tool;
  - UI and en/fr text.
- **Reuses / extends / new:** reuses upload sessions and the export and import pipelines; extends the coordinator.
- **Security dependencies:** DS-1 and DS-3; OD-DS-1 approved.
- **Database / Authority:** Authority policy column and command; layout setting.
- **Targeted verification:**
  - network-capture proof: no plaintext, passphrase or key bytes in any request, and no browser-storage writes;
  - replacement concurrency;
  - an export and import round trip;
  - restore;
  - 500 MiB streaming on Edge.
- **Estimate (best / expected / worst):** 5.5 h / 9 h / 15 h.
- **Acceptance:** §7, §9 and §10 behaviour; nothing reported as scanned.

### DS-5 Close-out

- **Content:** a focused AI review of the implementation with targeted re-review; records (decision log, register, C19 entries); PR.
- **Targeted verification:** hosted CI and CodeQL; focused Stage B classes only with owner release authorization (C-131).
- **Estimate (best / expected / worst):** 2 h / 3 h / 5 h.
- **Acceptance:** gates green; owner review package.

## 16. Verification strategy

**Mandatory in the work packages (not deferred):**
- **Cryptography:** known-answer and tamper vectors covering substitution, reordering, duplication, truncation, trailing bytes, header
  and parameter tampering, parameter-allowlist refusal, nonce uniqueness, the retry digest, wrong passphrase, and cross-version and
  cross-document splicing.
- **No transmission:** proof that the passphrase, derived keys and plaintext are never sent. Playwright intercepts requests over a full
  Sealed upload and download with marker content, then inspects Local and Session Storage, IndexedDB, OPFS and the Cache API.
- **PINs:**
  - creation, verification, throttling, escalation, lockout and `PinResetRequired`;
  - owner and non-owner PIN changes;
  - revision invalidation of unlocks, active streams, replacement intents and ready exports.
- **Transitions:** Secured↔Protected, and every forbidden Sealed transition, at both the API and the Authority.
- **Hostile business database (§11.3):**
  - an unregistered attachment id;
  - swapped intents or produced-version pointers;
  - a flipped archive level flag;
  - a flipped session level;
  - a forged verdict;
  - removal of the business-side hints;
  - Authority replay after restore.
- **Paths:** export withholding and Sealed pass-through; a Secured → Protected change during a stream and an export; restore
  carry-over, same-attachment restore of a Protected document without an unlock (refused), and Sealed restore; Sealed replacement
  by a share recipient; import of Sealed and Protected documents.
- **Throttling:** guessing paced just under the lockout threshold reaches the cumulative block.
- **Policy:** scanning-policy enforcement (never `Clean` for Sealed); field allow-list behaviour.
- **Secrets:** a log scan for PINs.

Runs are targeted per work package, with no repeated full local runs (C-238).

**Deferred to C19** (`C19_DEFERRED_VERIFICATION_REGISTER.md`; entries are added when implemented):
- the full browser matrix: Firefox and Safari fallback and caps, mobile, and worker CSP;
- 500 MiB Sealed streaming on real hardware;
- NVDA/VoiceOver on the new dialogues;
- 320 px and 200 %/400 % zoom;
- real Managed HSM pepper and Azure key provider;
- real FIDO2 step-up (PB-08);
- a G14 recovery drill including document registrations;
- full Stage B;
- Argon2id performance on low-end devices.

## 17. Remaining security risks and limitations

1. Sealed confidentiality depends on genuine client code; a compromised server or build can capture passphrases (§8).
2. Against a compromised server, Sealed gives confidentiality only: no freshness and no document binding (§7.3).
3. Sealed content is not malware-scanned by EnterpriseForms under OD-DS-1 B; recipients rely on endpoint protection. Field type
   restrictions are advisory for Sealed (OD-DS-13).
4. Sealed passphrase strength cannot be verified by the server. A weak passphrase is open to offline guessing by anyone holding the
   envelope, including export and migration recipients.
5. A lost Sealed passphrase means permanent loss; no recovery exists, by design.
6. JavaScript memory cannot be reliably erased. A crash during a Chromium download can leave a partial `.crswap` file.
7. The server cannot verify that Sealed replacements reuse the passphrase (§7.7).
8. Exact size and file-name length of Sealed documents are visible to the service.
9. Protected and Secured are server-enforced; a compromised business runtime can bypass a PIN (§8).
10. Before PRD-3, the PIN pepper uses the Docker Vault Transit or local provider, not Managed HSM. Before PB-08, step-up is synthetic.
11. Scan verdicts for Secured and Protected remain business-runtime evidence, not scanner-attested (existing residual risk).
12. Downloaded plaintext cannot be recalled. PIN changes stop only future releases and in-progress streams (within 5 s).
13. Human-chosen PINs remain guessable within the allowance (10 per user per document, 40 per document per day) if poorly
    chosen (§5.4).
14. This proposal has had one AI technical review and one targeted AI re-review; the final revision has not been re-reviewed.
    Independent human security assessment remains a production-readiness requirement.
