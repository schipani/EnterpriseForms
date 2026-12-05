# BL-DOCSEC-01 Document Security Levels: Secured, Protected and Sealed — Architecture Proposal

**Status: proposed (C-248), revised under owner direction (C-249); final architecture and implementation not authorized.** This
document responds to the owner assignments of 2026-12-05: "Document Security Levels: Secured, Protected and Sealed" and "BL-DOCSEC-01
Architecture Review and Owner Decision Refinement". It is a design only: no production code, migration, Authority state,
malware-scanning requirement, `CLAUDE.md` text or environment changed.

**Owner direction incorporated (C-249).** The owner approved directions for OD-DS-1…5 and OD-DS-7…13 for incorporation into this design,
asked for OD-DS-6 (Sealed replacement versions) to be investigated rather than approved, and did not approve the earlier OD-DS-14
departure from `CLAUDE.md` §4C.5. Final architecture approval and implementation authorization remain pending. §14 is the updated
decision matrix.

**Reviews.** The first draft had one focused AI technical review and one targeted AI re-review (§13.1, §13.2). This revision had one
further fresh, read-only AI review of the complete revised architecture, with a targeted re-review of the material corrections (§13.3).
These are AI reviews, **not** an independent human cryptographic or security assessment, attestation or certification. Independent
human cryptographic review of the Sealed format and its client implementation is a production prerequisite (§15).

The feature must be addressed before C19 integrated functional acceptance; C19 has not started.

## 1. Backlog and specification reconciliation

| Source | What it says | Reconciliation |
|---|---|---|
| GitHub issue #47 (OPEN, "[Deferred] Large-file uploads with Secure, Protected PIN and irreversibly Sealed modes") | Three modes (Secure, Protected PIN, Sealed browser-side encryption); PIN with memory-hard KDF, throttling, lockout, privileged journaled reset; Sealed never recoverable, never downgraded; explicit threat-model decision on scanning; very large media and resumable streaming | **This is the formal registration.** No duplicate item is created. The owner direction of 2026-12-05 supersedes it where they differ: the names become **Secured / Protected / Sealed**, and the item moves from "deferred late-product" to **before C19**. The issue's "very large media (video)" part is **not** in the 2026-12-05 direction: the existing 500 MiB limit stays (§10.1), and very large media remains on #47 as a separate later item (OD-DS-12) |
| GitHub issue #46 (OPEN, deferred research: browser-to-service E2EE) | Client-held-key end-to-end encryption research, trusted code delivery | Related, not duplicated. Sealed is a narrow, per-document, passphrase-based client layer; it is not #46's session-key E2EE. §8 adopts #46's qualification that malicious delivered code defeats client encryption |
| CLAUDE.md §4A, §4C.1, §4C.4 | Quarantine and malware scanning; download **only after clean/Ready**; "No design setting can disable … malware scanning"; fail closed when scanning is unavailable | Secured and Protected keep all of this unchanged. **Sealed conflicts with all three clauses.** The owner approved the concept of a narrow Sealed exception (OD-DS-1); the exact amendment text is in §9.3 and awaits approval. Nothing in `CLAUDE.md` is changed by this proposal |
| CLAUDE.md §4C.5, C15 (C-239, C-241) | Record-level passphrase challenge, Authority-held, Argon2id, session-bound unlocks | Reused as a **pattern and shared hasher**, never as the same state. The document PIN has its own rows, throttle scopes, unlock evidence and credential revision (§5). Document unlocks follow §4C.5's invalidation rule exactly, as C15 record unlocks do (§5.10, OD-DS-14) |
| CLAUDE.md §2.4 classification; ADR-PB-004 | Public/Internal/Confidential/Restricted; documents Confidential by default | Unchanged and independent: a document has a classification (from its field) **and** a security level |
| CLAUDE.md §4L/§4O, G03; E3-M2b-2 | Signed rows, Authority-accepted manifests, attachment leaves; signed schema chosen from the envelope version (invariants S-1/S-2/S-10) | Unchanged. The level is **not** added to the signed version row (that would break S-1); it is Authority-held state checked at Commit (§11) |
| PB-07 | No sensitive bytes or secrets persisted in the browser | Binding for Sealed; it shapes the download design (§7.6) |
| Repository backlog, roadmap, C19 register | No entry for document security levels | The roadmap gains one row placing BL-DOCSEC-01 before C19 (`FORWARD_ROADMAP_PROPOSAL.md`) |

**Conflicts found:**
1. Sealed conflicts with mandatory server-side scanning (§9, OD-DS-1; concept approved, amendment text pending).
2. Sealed bypasses the field content-type allow-list (§9.4, OD-DS-13; limited to fields that explicitly allow Sealed).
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
  - The web app CSP is `default-src 'self'; script-src 'self'; ... connect-src 'self'` (`infrastructure/docker/nginx.web.conf:10`). It is declared at server level, but the `location /` and `location /assets/` blocks
    each set their own `add_header`, and nginx then inherits none of the server-level headers. **The HTML shell and the assets are
    therefore served today without the CSP, `X-Frame-Options` or `nosniff`.** This pre-existing hardening gap was found by the AI review
    (§13.3). It is reported to the owner as a separate hardening item, because it affects every page today; this proposal changes
    nothing now. Sealed cannot be enabled until it is fixed, so the fix is also a DS-3 prerequisite (§7.1).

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
| R9 | Hardened one-way PIN verifier, throttling, revision binding, step-up, audit | P | C15 hasher/throttle reusable; PIN-protection key and real step-up missing | §5.4, §5.9 |
| R10 | PIN change/removal invalidates unlocks and applicable sessions | O | — | §5.6, §5.10 |
| R11 | No PIN in logs/telemetry/URLs/audit/errors | P | C15 practice | §5.7 |
| R12 | Secured↔Protected transitions with owner authorization, step-up, revision, audit | O | — | §6 |
| R13 | Sealed: client-side encryption before any byte is sent; server layer still applied | O | No client crypto | §7 |
| R14 | Sealed passphrase/derived keys never leave the browser or persist; no escrow/recovery | O | — | §7.2, §8 |
| R15 | Sealed download: server layer removed, client decrypts and authenticates; no partial output | O | Native link download | §7.6 |
| R16 | Sealed immutable: no change/reset, no conversion either way | O | — | §6, §11 |
| R17 | Sealed replacement policy without passphrase drift | O | — | §7.7 (recommended: immutable content), OD-DS-6 open |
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
    DL[Download / export / restore]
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
- **Cut-over.** Upload sessions and import jobs opened before the intent rule is enabled have no intent and would be refused at
  Commit. Deployment therefore stops new Begins, lets open sessions commit or expire (24 h session lifetime) and open import jobs
  finish or be cancelled, then enables the rule. No grandfathering path exists, because a hostile database could claim one.

## 5. Protected documents

### 5.1 Authority state (AuthorityDb only)

| Table | Purpose | Key columns (descriptive multiword names) |
|---|---|---|
| `document_attachment_intents` | Authority-allocated identity for a document being created or replaced (§11.1) | `document_attachment_intent_id`, `organization_id`, `form_record_id`, `field_definition_id`, `file_attachment_id` (allocated by the Authority, unique), `upload_session_reference`, `intended_document_security_level`, `intent_creator_user_id`, `declared_content_size_bytes`, `intent_token_digest` (SHA-256 of the client-held token), `bound_content_sha256` (§5.2 step 4), pending PIN verifier fields (Protected), `bound_pin_credential_revision` (replacement), `intent_state` (`Open`, `Consumed`, `Abandoned`), `intent_expires_on` |
| `document_security_registrations` | One row per Protected or Sealed document | `document_security_registration_id`, `organization_id`, `form_record_id`, `file_attachment_id` (unique per organization), `document_security_level` (`Protected`, `Sealed`; immutable once `Sealed`), `pin_protection_lineage_id` (copied to any restored copy, §5.4), `sealed_envelope_sha256` (Sealed: the one accepted envelope, §7.7), `pin_secret_verifier`, `pin_hash_salt`, `pin_hash_parameters_version`, `pin_protection_key_version`, `pin_credential_revision` (monotonic, never reused), `pin_protection_state` (`Active`, `PinResetRequired`, `Removed` — `Removed` keeps the tombstone revision), `registration_revision`, idempotency key and digest |
| `document_access_unlocks` | Session-bound PIN unlock evidence (§5.10) | `document_access_unlock_id`, `organization_id`, `file_attachment_id`, `authority_user_id`, `authenticated_session_id` (FK to Authority sessions), `unlock_authorization_revision`, `unlock_pin_credential_revision`, `unlock_registration_revision`, `unlock_recovery_epoch`, `unlock_expires_on` (default 15 min; 5, 15 or 30, as C15), `unlock_revoked_on`, `unlock_revocation_reason` |
| `document_pin_attempts` | Durable throttle counters (§5.4) | scopes `UserDocumentWindow`, `UserDocumentConsecutive`, `UserOrganizationWindow`, `UserOrganizationVerifyRequests`, `DocumentAllUsersAlert`; per-document scopes keyed by `pin_protection_lineage_id`, not attachment id; window start, failure count, lockout until, `user_document_blocked_on` |

### 5.2 Initial upload as Protected

1. The user chooses **Protected** and enters PIN and Confirm PIN. Confirmation is checked in the browser only.
2. The PIN travels once, in the JSON body of `POST /upload-sessions`; never in a URL or header.
3. Begin asks the Authority for an intent (`RegisterDocumentIntent`). The Authority:
   - checks Edit authorization and, if approved under OD-DS-13b, that the field allows Protected documents (§9.4);
   - applies the PIN rules (§5.4) and the creation quotas (§5.4);
   - computes the protected verifier with `K_pin` (§5.9);
   - **allocates the `file_attachment_id`**;
   - stores an `Open` intent with the pending verifier.

      The Authority also returns an **intent token** (random, 256-bit) that goes to the client and is never stored in BusinessDb. It
   records the creating user and the declared size on the intent. The business session stores the allocated id; the processing worker
   uses it instead of allocating its own (`DocumentProcessingService.cs:231`).
4. **Content binding.** While uploading, the client computes the SHA-256 of the exact bytes it sends (the file, or the Sealed
   envelope) with an audited incremental implementation in the coordinator worker (`@noble/hashes`; WebCrypto has no incremental
   SHA-256). When the last chunk is acknowledged, still in the tab, it calls `BindDocumentIntentContent` with the intent token and
   that digest. The Authority checks the token and records the digest on the intent; the token is then no longer needed.
5. At Commit, the Authority finds the new leaf's id in the intents and checks that the intent's content is bound, that the
   committing actor created the intent, that the candidate's `plaintext_size_bytes` equals the declared size and that its
   `plaintext_sha256` equals the bound digest (§11.2). Because the binding is Authority-held, a session completed before the tab
   closed can still be committed later by its creator. A session whose content was never bound cannot: if the tab closes after the
   last chunk but before binding, the user uploads again (a resumed session would have to re-read and re-hash the whole file). **In the same transaction**
   that accepts the leaf, it:
   - creates the `Active` registration;
   - marks the intent `Consumed`;
   - journals `DocumentProtectionEstablished` (§5.8).

   A new leaf whose id has no `Open` intent is refused. A Protected intent is never silently consumed as Secured, so no committed
   state exists in which the new document is unprotected.
6. Intents end in one of two ways:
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

### 5.4 PIN rules, verifier and abuse resistance (OD-DS-3, direction approved)

**Format.** Digits only, 6 to 12 digits. Rejected, each with its own explanatory message:
- all digits the same (`000000`);
- an ascending or descending run (`123456`, `987654`), including runs that wrap (`890123`);
- a repeated short pattern (`121212`, `123123`);
- date-shaped values, checked for 6 and 8 digits only: DDMMYY, MMDDYY and YYMMDD, and DDMMYYYY, MMDDYYYY and YYYYMMDD with years
  1900–2099;
- a built-in blocklist of the most frequent 6- and 8-digit PINs.

**Date-shaped rejection: usability and security.**
- **Why.** Published studies of human-chosen PINs report dates, especially birth dates, among the most common choices, and find
  small blocklists effective (for example Wang et al., *Understanding Human-chosen PINs*, ASIA CCS 2017; Markert et al., *This PIN Can
  Be Easily Guessed*, IEEE S&P 2020). A date is also often known to colleagues or discoverable, which matters here because the
  guessers are authorized users of the same organization.
- **Cost.** The three 6-digit date shapes cover roughly 100 000 of the 10⁶ six-digit values (about 10 %, because their valid sets
  overlap). The 8-digit shapes cover about 0.2 % of 10⁸. Every rejected PIN still leaves a large space, and the message says why it
  was refused ("This PIN looks like a date") and offers **Generate PIN**.
- **Not checked:** dates inside longer PINs and other lengths. Doing so would reject many random PINs and add little.

**Generate PIN.** The browser draws 8 uniformly random digits with `crypto.getRandomValues` and rejection sampling (no modulo bias),
and draws again in the rare case the result breaks a rule above. The generated PIN is shown once in a masked field with a reveal
control, then sent at Begin like a typed PIN. EnterpriseForms does not store or display it later.

**Verifier.**
- `pin_secret_verifier = HMAC-SHA-256(K_pin[v], Argon2id(pin, salt, params))`.
- Argon2id uses the C15 implementation and parameter set 1 (64 MiB, 3 iterations, parallelism 1, 16-byte random salt).
- `K_pin` is a server-held PIN-protection key (§5.9). Only the Authority's internal PIN service can use it; no endpoint accepts
  arbitrary input, so there is no signing oracle (§4P).
- A stolen AuthorityDb, journal archive or backup alone does **not** allow offline PIN guessing: computing a candidate verifier
  needs `K_pin`, which never leaves the key provider. If an attacker holds **both** the verifier rows and the ability to use
  `K_pin`, offline guessing of a 6- to 12-digit PIN is feasible and fast; this is stated as a limitation, not prevented (§17).

**Verification.**
- Runs only after the permission check (§5.5). A caller with neither Download nor Replace on the document gets 404, and the PIN is
  never evaluated (C15 SIM-31 pattern).
- Comparison is constant time; PIN bytes are zeroed after hashing (best effort in .NET).

**Throttling.** Counters are durable in AuthorityDb. The attempt is reserved, and counted as a failure, **before** Argon2id runs, in
one atomic statement (`INSERT … ON CONFLICT … DO UPDATE … RETURNING`) that also returns the current lockout state. A second short
transaction converts the reserved failure into a success (clearing the consecutive count). A crash between the two leaves the attempt counted as a failure (fail closed). Every Authority
instance uses the same rows, so limits hold across instances.

| Scope | Limit | Consequence | Affects |
|---|---|---|---|
| User and document, window | 5 failures in 15 min | 15 min lockout | That user, that document |
| User and document, consecutive | 10 consecutive failures; only a success or an owner re-admission resets the count, never time | Blocked until an owner re-admits the user. A PIN change does not lift the block | That user, that document |
| User across the organization | 30 failures in 1 h | 1 h lockout of PIN verification | That user, all documents |
| Document, all users | 20 failures in 24 h from at least 3 distinct users | **Alert only**: owners notified (at most once per document per 24 h) and a security event recorded. **No lockout** | Nobody is locked out |

**Lockout cannot deny other authorized users.** The previous draft put the whole document into `PinResetRequired` after 40 failures
from 3 users, which let a few authorized users deny everyone. That rule is removed. Every lockout above affects only the user who
failed. An owner is subject to their own counters, but owner PIN management needs no PIN (§5.6), so owners can always recover.
`PinResetRequired` now arises only from recovery and key events (§5.8, §5.9) or an import (§10.3), never from guessing.

**Guess budget.** Each authorized user gets at most 10 guesses per document between owner re-admissions, however the attempts are
paced. The document's total exposure is therefore at most 10 guesses for each user the owner has given Download or Replace, plus 10
more for each re-admission the owner grants. A user with no permission on the document gets no guesses (404 before evaluation).
Human-chosen PINs are skewed even after the blocklist, so a targeted guess list may still hit within 10 attempts for a poorly chosen
PIN; a generated 8-digit PIN gives about 10 in 10⁸ per user.

**Counters follow the protection, not the attachment id.** A restore of a removed document creates a new attachment id
(`RestoreDocumentPlanner`, "Readded", fresh identity) and copies the verifier (§10.4). Counters and blocks are therefore keyed by a
`pin_protection_lineage_id` that the copy inherits, so deleting and restoring a Protected document cannot reset anyone's guess
budget. In addition, restoring a removed Protected document requires the restoring user's document unlock or record ownership.

**Re-admission.** `ReadmitDocumentPinUser` (owner, step-up, journaled, §5.6) resets that user's counters for that document and
notifies the user. Re-admission never reveals the PIN or the number of failures.

**Recovery of counters.** A user block is journaled and survives restore (§5.8). Counters below a block are not journaled; a disaster
recovery cutover can reset them, giving a user at most 9 extra guesses per recovery event. This is recorded as a limitation.

**Hashing-cost abuse.** Begin-with-PIN and owner PIN commands each cost one Argon2id plus one key-provider call. Limits: 20 verifier
creations per user per hour and 200 per organization per hour. The existing Argon2id concurrency limiter, with its bounded wait
(`HashingWaitMilliseconds`), applies to creations and verifications. A request refused by the limiter returns 503
`DOCUMENT_PIN_SERVICE_BUSY` and its reserved attempt is released, so load cannot lock a user out.
- **Verification requests are rate-limited whether they succeed or fail**, reusing the C15 per-user and per-organization
  verify-request limiter (`RecordChallengeLimits.VerifyRequestsPerMinute`).
- The Argon2id limiter is process-wide and shared with C15 and across organizations, so DS-2a adds a **per-organization share** of it.
  One organization's load can then make only its own verifications wait, not another organization's.
- Residual: an authorized user can still cause `DOCUMENT_PIN_SERVICE_BUSY` for colleagues in the same organization within these
  limits; nobody is locked out by it.

**Responses.**
- One generic 403 `DOCUMENT_PIN_FAILED`.
- 429 `DOCUMENT_PIN_LOCKED` with Retry-After; its message says that repeated failures will block access to the document.
- 403 `DOCUMENT_PIN_USER_BLOCKED` ("ask a record owner to restore your access").
- 409 `DOCUMENT_PIN_RESET_REQUIRED`.
- 503 `DOCUMENT_PIN_SERVICE_UNAVAILABLE` or `DOCUMENT_PIN_SERVICE_BUSY`.
- Remaining attempts are never disclosed.

### 5.5 One content-release decision for every path

A new Authority decision, `AuthorizeDocumentContentRelease(organization, record, attachment, version, purpose, evidence)`, is called
before any document content leaves the server. It evaluates, in order, within one snapshot of the organization's authorization state:

1. tenant and live session (or the purpose's bound evidence);
2. existing permission (Download, share `CanDownload`, historic-version rule);
3. record challenge (C15 gate, unchanged);
4. document level:
   - **Secured** passes;
   - **Protected** applies the purpose rule below and the unlock validity predicate (§5.10);
   - **Sealed** passes, but the content is released **only in its client-encrypted form** (§7.6).

| Purpose | Called from | Protected rule |
|---|---|---|
| `InteractiveDownload` | `DocumentHandlers.DownloadAsync` (current and historical) | A document unlock valid under §5.10 for the same user and session |
| `StreamRecheck` | `DocumentStreamAdmission` (every ≤ 5 s) | The unlock that admitted the stream is still valid under §5.10, **including its expiry**. This matches the C15 record gate, which `VerifyRecordCoreAsync` (`authority/.../Content/ContentService.cs:1372`) already applies to every fresh verified read, and therefore to every stream recheck today |
| `ExportCreation`, `ExportGeneration`, `ExportDownload` | Export creation, `ExportRecordSource.OpenDocumentAsync`, export download | **Withheld** in the recommended design (OD-DS-11, §10.3): ordinary exports never include Protected content, so these purposes refuse Protected documents and the export lists them. `ExportDownloadHandlers` checks the export, not individual documents, so generation records the included document ids with their levels and registration revisions **in the export's authenticated
manifest**, whose digest the Authority already holds (`ExportDownloadHandlers.cs:28-32`), never only in BusinessDb job rows. At
download, the Authority re-evaluates them through the release decision with purpose `ExportDownload`: if any included document has since become Protected, or its registration changed, the download is refused (`EXPORT_DOCUMENT_SECURITY_CHANGED`) and the export must be recreated. The alternative inclusion rules are in §10.3 |
| `GovernancePackage` | C17 FullTenantAuthorized, MigrationPackage and offboarding generation | Withheld and listed by default; inclusion only under the separate governance rules of §10.3 |

**Level changes during a release.** Every recheck evaluates the document's **current** level and registration revision. A document
that became Protected after a stream began fails the recheck (no unlock exists), and the stream stops.

A PIN unlock is **additional** to authorization. It is ignored unless every earlier gate passes, and it never confers Discover, Read,
Download or Replace.

**Enforcement test.** The existing `DecryptionCallSiteTests` architecture test is extended:
- each of the three decryption call sites must take a `ContentReleaseDecision` (release paths) or be registered as server-internal;
- restore is the only server-internal path, and it cannot write to a response or export sink.

### 5.6 PIN management (owners; OD-DS-5, direction approved)

**Who.** A **current** owner of the record as the Authority sees it at the command's revision: the owner user, or an active member of
the owning team. Not Managers, Contributors, share recipients or the uploader as such. A former owner loses this right at the
revision that transferred ownership.

**Each command requires:**
- fresh step-up (PB-08; until then only the synthetic development step-up, C15-D-05);
- the caller's own record unlock, if the record has an active challenge; the document PIN is **not** required, because owners are
  the recovery path for a forgotten PIN;
- `If-Match` on `registration_revision` (revision fencing); a stale revision returns 412 and nothing changes;
- an idempotency key, bound to the canonical request digest.

**Commands** are new `SecurityCommandKind`s, journaled with full semantic bodies and advancing the organization authorization revision:
- `ProtectDocument` (Secured → Protected, new PIN);
- `ChangeDocumentPin` (also used to leave `PinResetRequired`);
- `UnprotectDocument` (Protected → Secured);
- `ReadmitDocumentPinUser` (lifts one user's block).

**Effects of a PIN change or removal:**
- `pin_credential_revision` increments (never reused), and `registration_revision` increments;
- every unlock of the document becomes invalid at once (§5.10); the command also marks them revoked, with the reason, in the same
  transaction;
- the window and consecutive throttle counters of the document reset, but **per-user blocks stay** (a block is lifted only by
  re-admission);
- open replacement intents bound to the old credential revision fail at Commit;
- active streams stop at their next recheck (≤ 5 s).

**Policies preserved.** Owner commands never remove or weaken:
- the record challenge and its Required or Concealed policy;
- an organization or form minimum document level, if one is approved under OD-DS-13 (§9.4): `UnprotectDocument` is then refused with
  409 `DOCUMENT_SECURITY_MINIMUM` where the minimum is Protected;
- a Sealed registration: `ProtectDocument` and `UnprotectDocument` are refused for Sealed documents.

**No re-encryption.** The PIN is not a key; changing it touches only Authority rows.

**Audit and notification.** Each command produces the canonical audit event from the journal (actor, document, command, outcome,
correlation id; never the PIN). The uploader, the other owners and, for re-admission, the re-admitted user receive an in-app
notification that never contains the PIN.

### 5.7 Secret hygiene

- PINs travel only in JSON request bodies over the existing same-origin TLS channel, through the API to the Authority.
- They are never logged: request bodies are not logged today, and DS-2 adds a test that keeps it so for the PIN routes.
- They never appear in URLs, query strings, headers, problem details, audit metadata, journal bodies, notifications or telemetry.
- An IX-28-style log scan searches every service log from the test run for the test PINs.

### 5.8 Recovery and anti-rollback

Owner PIN commands, `DocumentProtectionEstablished` (written by Commit), transitions to `PinResetRequired` and per-user blocks are
**security-journal events** with full semantic bodies, replayed by G14 recovery. Bodies include the protected verifier, salt and
parameter and key versions, never the PIN. Unlike C15 challenges (C15-D-06), restoring an older AuthorityDb therefore cannot:
- revive a removed PIN or an older PIN;
- undo a protection, a reset requirement or a user block.

Unlock rows and counters below a block are not journaled; the recovery epoch discards unlocks (§5.10). If a journal body cannot be
recovered, the document enters `PinResetRequired`: it fails closed and stays Protected.

**DS-1 design question (OD-DS-4 follow-up):** whether a replayable journal event may exist without advancing the organization
authorization revision.
- **Recommended:** `DocumentProtectionEstablished` is a replayable, non-revision-advancing event kind. It creates protection for a new
  document and removes no one's access, so advancing the revision would end every record and document unlock in the organization
  on each Protected upload for no security benefit.
- **Per-user block events** (§5.4) and verifier re-computation events (§5.9) are also replayable and non-revision-advancing.
- **This is a precondition for DS-1**, not an option. If these events advanced the revision, any uploader of Protected documents (up
  to 20 per hour), or any user failing PINs into a block, could end every record and document unlock in the organization and stop
  every challenged or Protected stream. Non-advancing journaled kinds already exist (`ImportAuthorized`, `ExportAuthorized`, the
  language entitlement). DS-1 must confirm that G14 recovery **replays** such kinds into state, rather than only projecting them to
  audit, and extend replay where it does not.
- Transitions to `PinResetRequired` (recovery or key events) advance the revision; the PIN cannot be used then anyway.
- Owner commands always advance the revision (§5.6).

### 5.9 PIN-protection key `K_pin` (OD-DS-4, direction approved)

| Aspect | Design |
|---|---|
| Purpose | Turns a stored PIN verifier into a value that cannot be tested offline without the key provider. It encrypts nothing and protects no document content |
| Isolation | New non-exportable key purpose `DocumentPinVerifier`, **one key per organization**, separate from the integrity HMAC, Document, ExportArtifact and record-challenge keys (§4P purpose separation). Used only through `IIntegrityMacProvider`-style HMAC inside the Authority's PIN service; the business API, the business database and operators have no route to it, and no endpoint MACs caller-chosen bytes |
| Environments | Unit tests: `LocalHmacProvider` with per-test random keys. Docker Development/Test: Vault Transit HMAC key `{prefix}-{org}-document-pin-verifier` (not a hardened HSM; its dev root token never leaves Docker). Production: Azure Managed HSM `oct-HSM` HS256, Sign/Verify only for the Authority's signing identity; provisioning by the separate key-administration identity. **Production dependency:** PRD-3 Managed HSM, which is not provisioned yet |
| Rotation | Each verifier records `pin_protection_key_version`. A new version becomes current for new verifiers. A successful verification under an older version re-computes the verifier under the current one, because only then is the Argon2id output available. The re-computation is journaled as a replayable, non-revision-advancing event, so G14 replay does not revert it, and key-version reference counts are derived from the journal state. Older versions stay usable for verification while any verifier references them; the Authority reports how many verifiers remain on each version. A version is retired only when none remain or after the owners of the remaining documents reset their PINs |
| Backup and recovery | Covered by the G14 key inventory and the Managed HSM security-domain and full-backup ceremony (§4R item 7); verifiers are replayed from the journal with their key versions. Recovery must restore every key version that a replayed verifier references |
| Unavailability | PIN verification and PIN-setting commands fail closed with 503 `DOCUMENT_PIN_SERVICE_UNAVAILABLE`; nothing falls back to an unprotected verifier, and Protected content is not released. Secured and Sealed documents are unaffected |
| Loss of a key version | Verifiers under it can never verify again. Affected documents enter `PinResetRequired` (journaled); owners set new PINs. Content is unaffected, because the PIN is not an encryption key |
| Compromise: database only | AuthorityDb, journal archive or backup copied without key-provider access: no offline guessing (the purpose of the key) |
| Compromise: key use only | An attacker able to invoke the key but without verifier rows learns nothing about PINs |
| Compromise: both | Offline guessing is feasible and fast for 6–12 digits. Response: rotate to a new key version, put every document whose verifier used the compromised version into `PinResetRequired`, and have owners set new PINs. This is not claimed to be prevented |
| Malicious Authority runtime | Can bypass PIN checks entirely (it is the enforcement point), as it can bypass any Authority control; outside the Level 2 threat model (§4M) |

### 5.10 Unlock invalidation: dependency and revision model (OD-DS-14, resolved without a departure)

The owner did not approve the earlier proposal to leave document unlocks unbound from the organization authorization revision.
This design therefore **follows `CLAUDE.md` §4C.5 and the C15 record-unlock rule exactly**, and adds the document's own revisions.
No `CLAUDE.md` amendment is needed.

**What an unlock is bound to.**

| Dependency | Field on the unlock | Changes that end the unlock |
|---|---|---|
| Organization authorization state | `unlock_authorization_revision` | **Any** accepted security command, because each one advances the revision: record ownership transfer, share creation, change, delegation or revocation, team membership and team changes, role and user changes, record challenge set, rotation, disablement or policy change, organization security policy (including the Sealed policy), and every document owner command |
| Session | `authenticated_session_id` | Sign-out, administrative session revocation, session replacement, session expiry, organization switch |
| Document credential | `unlock_pin_credential_revision` | `ChangeDocumentPin`, `UnprotectDocument`, entry into `PinResetRequired` |
| Document registration | `unlock_registration_revision` | Any change of level or protection state |
| Recovery | `unlock_recovery_epoch` | A disaster-recovery cutover |
| Time | `unlock_expires_on` | Default 15 minutes; the C15 lifetimes 5, 15 or 30 minutes apply |

Some events, such as a share expiring at its set time or a session expiring, change nothing in the journal. They are still enforced,
because step 2 of the release decision evaluates permissions live on every release and every recheck.

**Validity predicate**, evaluated by the Authority inside the same state snapshot as the permission check:

```text
unlock.organization = request.organization
and unlock.user = caller and unlock.session = caller's live session
and unlock.unlock_authorization_revision = state.authorization_revision
and unlock.unlock_pin_credential_revision = registration.pin_credential_revision
and unlock.unlock_registration_revision = registration.registration_revision
and registration.pin_protection_state = Active
and unlock.unlock_recovery_epoch = current recovery epoch
and now < unlock.unlock_expires_on and unlock.unlock_revoked_on is null
```

**Concurrent changes.** A security command and a release decision are ordered by the authorization revision. If the decision's
snapshot is at revision R and the command commits R + 1, the decision either sees R (release admitted; the next recheck, at most 5 s
later, sees R + 1 and stops any stream) or sees R + 1 (release refused). This is the same bound as every existing revocation (CONS-23).
Owner commands also mark the unlocks revoked in the command's own transaction, so a reader at R + 1 sees a revocation reason.

**Active streams.** A stream recheck applies the whole predicate, including expiry, as C15 does for record unlocks today. A Protected
download therefore stops if it outlasts the unlock or if any security command is accepted during it, and the user must restart it with
the PIN. At the default 15-minute lifetime, a 500 MiB download needs a sustained rate of about 0.6 MB/s. This is a usability cost
accepted to keep the existing rule; §14 lists the narrower alternative.

**Stale authorization evidence.** Business-side revisions and ZedTokens are never trusted. The Authority uses its own revision, and the
existing stream admission refuses a revision that goes backwards.

**Restored databases.** Unlocks are not journaled. A recovery cutover changes the epoch and discards all unlocks. An AuthorityDb
restored to an older revision is not reopened until G14 replay has brought it to the latest accepted revision (§4R), so no unlock
issued before the restore can match.

**Authority unavailable.** No release is admitted, and an active stream stops with `AUTHORITY_UNAVAILABLE` (existing behaviour).

**Narrower alternative, not recommended now (U2).** "Unrelated" organization changes, such as a share on another record or a role
change of another user in an unrelated team, could in principle leave an unlock valid. The Authority would inspect the journal
entries between the unlock's revision and the current one and end the unlock only if one touches its record, its user, a team in the
user's memberships, or organization policy. Equivalent protection would need:
- an affected-scope declaration for every `SecurityCommandKind`, enforced by an architecture test, with "invalidate everything" as
  the default for any unclassified kind;
- correct handling of team-derived access and delegation chains, where a change to one team or delegator can change another user's
  access indirectly;
- the same change applied to C15 record unlocks, so the two rules stay consistent.

Any misclassification would silently keep an unlock alive, and the benefit is convenience only. It is therefore listed as a possible
later optimization requiring explicit owner approval and its own review, not proposed.

## 6. Document security transition matrix

| From \ To | Secured | Protected | Sealed |
|---|---|---|---|
| **(new upload)** | Default; any user with upload rights | Any user with upload rights, where the field allows Protected (§9.4); sets PIN + confirm | Any user with upload rights, where the **organization Sealed policy is enabled** and the **field allows Sealed** (OD-DS-1, OD-DS-13); passphrase + confirm + acknowledgements |
| **Secured** | — | Owner, step-up, record unlock if challenged; new PIN; `ProtectDocument`; journaled | **Forbidden.** No server-side conversion. Download, then upload as a new Sealed document |
| **Protected** | Owner, step-up, record unlock if challenged; current PIN not required (OD-DS-5); `UnprotectDocument`; journaled; refused if a minimum level applies (§9.4) | Change PIN: owner, step-up; `ChangeDocumentPin` | **Forbidden** (as above) |
| **Sealed** | **Forbidden** | **Forbidden** | No passphrase change, reset or recovery. **No replacement version** in the recommended design (OD-DS-6 option B, §7.7): new content is a new Sealed document |

**Replacement and restore never change a level.** The Authority's Commit rules (§11.2) refuse:
- any replacement intent or new version for a Sealed document (option B);
- a Sealed version for a non-Sealed document;
- any `ProtectDocument` or `UnprotectDocument` on a Sealed registration.

**Organization and form requirements still apply.** The record challenge and its Required or Concealed policies are evaluated
independently, and no document transition removes them.

## 7. Sealed documents: cryptographic format and client design

### 7.1 Algorithms, dependency and WebAssembly policy (OD-DS-2, direction approved subject to technical review)

| Choice | Design |
|---|---|
| Passphrase KDF | **Argon2id** v1.3, m = 64 MiB, t = 3, p = 1. RFC 9106's second recommended option uses p = 4; p = 1 is used because browser WebAssembly here runs single-threaded, which gives the same memory and pass cost per guess and matches the C15 server hasher. Implemented with `hash-wasm` (MIT): pinned exact version, lockfile integrity hash, vendored into the build, dependency review under PB-11 and known-answer tests against the RFC 9106 vectors. `hash-wasm` embeds its WebAssembly as base64 and compiles it with `WebAssembly.compile`; it makes no network request |
| Key schedule | HKDF-SHA-256 (WebCrypto) |
| Content | AES-256-GCM (WebCrypto); random 256-bit DEK |
| Key commitment | HMAC-SHA-256 (WebCrypto) |
| No fallback | PBKDF2 is **not** used. Where Argon2id cannot run, Sealed is unavailable on that browser, so offline-guessing resistance never depends on the uploader's browser |

Native Argon2 in WebCrypto is not yet available across target browsers. The format carries a KDF identifier, so a native implementation
can replace the WebAssembly one later without a format change. No custom primitive is used.

**WebAssembly security policy: what is needed and what the browsers actually enforce.** The web app's document CSP is
`default-src 'self'; script-src 'self'; ... connect-src 'self'` (`nginx.web.conf:10`). It does not allow WebAssembly compilation, **but
it is not actually delivered today** (§2): the per-location `add_header` directives suppress it. **Prerequisite (DS-3):** every
security header is repeated in every `location` block, and an automated test checks the headers on `/`, a deep SPA route, `/assets/*`
and the worker file, and checks that the worker file carries **only** its own CSP (two CSP headers would both apply and block
WebAssembly). Without that fix the two-sided probe below correctly disables Sealed in every browser.

1. **What is needed.** WebAssembly compilation needs `'wasm-unsafe-eval'` in the `script-src` (or `default-src`) that applies to the
   compiling global. It does not allow JavaScript `eval`. `connect-src` plays no part in compiling embedded bytes.
2. **Where it is granted.** Only on the sealing worker, by an nginx `location =` block that matches the **one exact hashed file name**
   produced by the build (generated into the nginx configuration at build time) and sets on that response only:
   `default-src 'none'; script-src 'self' 'wasm-unsafe-eval'; connect-src 'none'; frame-ancestors 'none'`, with `X-Frame-Options:
   DENY` and `X-Content-Type-Options: nosniff`, plus `Cache-Control: no-store` and `Vary: Sec-Fetch-Dest` so that no cached copy can be reused for a
   navigation. The block **refuses any request whose `Sec-Fetch-Dest` is not `worker`**, so the file
   cannot be loaded as a document in a frame or a pop-up, which would otherwise give injected script a same-origin realm whose policy
   allows WebAssembly. The document CSP is unchanged. A pattern match is not used, because a pattern that also matched other
   same-origin content would give that content the same capability.
3. **Why this isolates it, per specification.** Under the HTML standard a dedicated worker loaded from an http(s) URL takes its CSP from
   its own response. A `blob:` or `data:` worker inherits the creating document's policy, so injected script cannot create a
   WebAssembly-capable worker that way.
4. **What browsers enforce, as researched (to be confirmed by test in DS-3):**

   | Engine | Worker uses its own response CSP | `'wasm-unsafe-eval'` | Result |
   |---|---|---|---|
   | Chromium (Edge, Chrome, Android) | Since 97 (chromestatus 5715844005888000) | Since 97 | Isolated |
   | Firefox | Since 50 (Bugzilla 959388) | Since 102 | Isolated from 102. **Before 102, Firefox did not apply CSP to WebAssembly at all** (Bugzilla 1740263): compilation would work everywhere, so the document policy would not be enforced either |
   | Safari / WebKit (macOS, iOS) | Since Safari 10 (WebKit bug 153157) | Since 16 | Isolated from 16; earlier versions fail closed |

   Behaviour in Firefox and Safari workers is from specifications and bug trackers and has **not** been tested here.
5. **Supported-browser floor.** Sealed is offered only on Chromium ≥ 97, Firefox ≥ 102 and Safari ≥ 16.4 (the first Safari that sends
   `Sec-Fetch-Dest`; browsers send it only to HTTPS or localhost origins, so Sealed requires HTTPS), and only after a runtime
   probe passes: the sealing worker must compile a tiny module, **and** the document must fail to compile it. If either check gives the
   wrong answer, Sealed is disabled on that browser with an explanation. The second check means that a browser that does not enforce CSP
   on WebAssembly is treated as unsupported rather than trusted.
6. **Worker construction.** The sealing worker is built as one self-contained classic script with no static imports. Module workers'
   static imports are governed by the document's policy, and Firefox deviates there. It accepts only structured messages (commands,
   file handles, bytes); it never evaluates or imports anything named in a message. Creation failure is detected both as a constructor
   exception and as an asynchronous `error` event (Chrome 139+ reports CSP blocks asynchronously).

**Honest value of the isolation.** It is modest defence in depth, not a strong boundary. Script injected into the document can still
start the sealing worker and send it messages, but can only run the shipped code; it cannot obtain a WebAssembly-capable document
realm, because the worker file is refused outside a worker context. More importantly, such script could read the
passphrase from the input field anyway (§8). The benefit is that the document keeps its strict policy, and the capability exists only
where it is used.

### 7.2 Keys and secrets

The design below assumes the recommended OD-DS-6 option B: a Sealed document has exactly **one** immutable envelope (§7.7).

**Derivation.**
- `K_pass = Argon2id(NFC(passphrase) as UTF-8, salt, params)`, 32 bytes. `salt` is 32 random bytes per envelope.
- `KEK = HKDF-SHA-256(K_pass, salt = empty, info = "EFSEAL1/kek")` and `K_commit = HKDF-SHA-256(K_pass, info = "EFSEAL1/commit")`.
  - Both are imported as non-extractable WebCrypto keys.
  - The `K_pass` bytes are overwritten immediately after import.
- `DEK` is 32 random bytes from `crypto.getRandomValues`, generated in the worker. It is wrapped once with AES-256-GCM under `KEK`
  (96-bit random nonce, AAD = the header core).

**Where secrets exist.** The passphrase is typed into a main-thread input. It is read once from an uncontrolled field and converted to
bytes. The field is cleared, and the bytes are transferred (not copied) to the sealing worker.

**What never happens to them.** The passphrase, `K_pass`, `KEK`, `K_commit` and `DEK` are never:
- sent to the server or logged;
- stored in Local or Session Storage, IndexedDB, OPFS, the Cache API or the Credential Management API;
- put in URLs or given to telemetry;
- escrowed or recoverable by EnterpriseForms or its administrators.

**What the server stores** is only non-secret data: the salt, the KDF parameters, the wrapped DEK, the commitment and the framing. All
of it is inside the client envelope, which the server cannot decrypt. Together they allow offline guessing of the passphrase at the
Argon2id cost per guess; that is why the passphrase rules of §7.4 exist.

### 7.3 Envelope format `EFSEAL` version 1 (all integers big-endian)

| Field | Size | Notes |
|---|---|---|
| Magic `EFSEAL` + format version `0x0001` | 8 | Reader accepts only known versions |
| Header length | 4 | Exactly the v1 length; anything else rejected |
| KDF identifier + parameters (memory KiB, iterations, parallelism) | 13 | Reader and writer accept **only** Argon2id `(65536, 3, 1)`. Any other identifier or value is rejected, which blocks downgrades and resource-exhaustion values set by a malicious uploader. PBKDF2 is not part of v1 (§7.1) |
| Salt | 32 | Random per envelope |
| Record size | 4 | 1 MiB of plaintext per content record (fixed in v1) |
| Content length | 8 | Bytes of the original file. The reader, and the server's structural validator, check that it equals the sum of the content records' lengths |
| Wrapped DEK (nonce 12 + ciphertext 32 + tag 16) | 60 | AES-GCM under KEK, AAD = all preceding header bytes ("header core") |
| Key commitment | 32 | HMAC-SHA-256(K_commit, header core ‖ wrapped DEK) |
| Records | (1 + n) × (4 + len + 16) | `[u32 ciphertext length][ciphertext][tag]` |

**Records.**
- **Record 0 is the metadata record**, padded to **exactly 4 096 bytes** of plaintext: the original file name, content type,
  last-modified time and sealing time as JSON, followed by zero padding. Names that do not fit are refused at sealing with a clear
  message. The fixed size hides the name's length (OD-DS-7).
- Records 1…n hold the file. An **empty file** has n = 0, and record 0 carries the final flag.
- Every content record except the last is exactly 1 MiB; the last is 1 byte to 1 MiB. Bytes after the final record, or a length that
  breaks these rules, cause rejection.

**Nonces.** The record nonce is 32 zero bits ‖ 64-bit record index. This is safe because the DEK is random and used for exactly one
envelope, and each index is encrypted with exactly one plaintext (enforced on retry, §7.5). The wrap uses a separate key (`KEK`) with
a random nonce, so the two nonce spaces cannot collide.

**Record AAD** is SHA-256(full header) ‖ u64 record index ‖ u8 final flag (1 only on the last record) ‖ u32 plaintext length of the
record.

**Length.** The envelope length follows exactly from the file length: header 161 bytes, record 0 is 4 116 bytes, and each content
record adds 20 bytes to its plaintext. The client declares it at Begin, and the server's structural validator checks it (§9.2).

**Threats and controls:**

| Threat | Control |
|---|---|
| Record substitution, reordering, duplication within an envelope | Record index in nonce and AAD; header digest in AAD; reader requires consecutive indices |
| Splicing records from another envelope | Each envelope has its own DEK and header digest; records authenticate only under their own header |
| Truncation / incomplete reconstruction | Final flag in AAD; content-length sum; trailing-byte rejection; success reported only after the final record authenticates |
| Metadata tampering (salt, parameters, wrapped DEK) | KEK derivation changes → commitment fails; header core is the wrap AAD |
| Encryption downgrade / resource exhaustion | Single allowlisted parameter set; writer emits only the current version |
| Nonce reuse | Fresh random DEK per envelope; per-record ciphertext digests prevent re-encrypting different plaintext under an index (§7.5) |
| Incorrect passphrase | Commitment check fails before any record is decrypted → "incorrect passphrase"; no output produced |
| Partitioning-oracle style attacks on GCM | Explicit key commitment; the decryption outcome is local and never reported to the server |
| Substitution of a whole envelope (another document sealed with the same passphrase) by a **compromised server** | **Not prevented by the client format.** Sealed provides confidentiality, not document binding, against a compromised server. The client shows the authenticated original name and sealing time so a user can notice. Against storage-level tampering by anyone short of a compromised business runtime, the server layer (tenant, record, attachment and version AAD, §2) and the Authority's accepted fingerprint and `sealed_envelope_sha256` detect substitution |
| Cross-tenant substitution | Server layer and Authority evidence. The envelope deliberately carries no organization, record or attachment identifier, so exported and migrated envelopes stay decryptable (§10.3) |

### 7.4 Passphrase rules (OD-DS-8 and OD-DS-10, directions approved)

**Rules, all checked locally in the browser.**
- At least 15 Unicode code points after NFC normalization, at most 256. This is a **baseline, not a guarantee of entropy**.
- Not only whitespace, not a single repeated character.
- Refused if it appears in the common-password lists bundled with the strength estimator, in English or French.
- **Local strength estimate:** `zxcvbn-ts` (MIT; core, common, English and French dictionaries), lazy-loaded only in the Sealed
  dialogue. Recommended minimum: an estimated 10¹⁰ guesses or more (score 4). The dialogue shows the estimate as a plain-language
  strength indicator with the estimator's suggestions.
- Nothing about the passphrase is transmitted: no external breach or strength service is called, and the estimator's dictionaries
  are bundled, hashed assets served from the same origin.

**Generated passphrases are encouraged.** A **Generate passphrase** button produces 6 words drawn uniformly with
`crypto.getRandomValues` from a reviewed 7 776-word list (the EFF large list for English; a reviewed French list of the same size, with
a compatible licence, for fr-CA users), separated by hyphens: about 77 bits. The dialogue recommends generated passphrases and
saving them in a password manager.

**Rationale.** The envelope is an offline-guessing target for anyone who obtains stored content, an export or a migration package.
Argon2id makes each guess cost about 64 MiB of memory and three passes, but cannot rescue a guessable passphrase. Strength must come
from the passphrase.

**Password managers (OD-DS-10).** Users may store the passphrase in their own password manager:
- the sealing dialogue's fields use `autocomplete="new-password"`, and the opening dialogue uses `autocomplete="current-password"`,
  so managers offer to save and fill them;
- EnterpriseForms itself never persists, retrieves, synchronizes or recovers a passphrase. It does not call
  `navigator.credentials.store()`, and no application-managed credential storage is introduced.

### 7.5 Upload (client): bounded memory, cancellation, retry, resume

**Before reading.** The client checks the size limit (§10.1) and offers the field's type rules as advice (the server cannot check the
inner type, §9.4). It then requests the upload session.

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
- A session whose content was bound (§5.2 step 4) before the tab closed holds a finished envelope. It can still be committed; no keys
  or token are needed.

**What the upload request carries.** The Begin request's `originalFileName` carries the user's **display name**, never the real file
name, and the content type is always `application/vnd.enterpriseforms.sealed` (§7.8).

### 7.6 Download (client): authenticate before presenting (OD-DS-9, provisionally approved)

**Order of operations:**
1. The user chooses **Download**, acknowledges the not-scanned warning (§9) and, where supported, picks the save location **before**
   typing the passphrase, so the user-gesture requirement is met.
2. The client requests the download. The release decision and its audit run on the server first (§5.5). The server removes its own
   layer and streams the client envelope as `application/octet-stream`, through a new streaming-response path in the coordinator
   worker (DS-4b), not a native link.
3. The worker reads the 161-byte header from the start of the stream, derives the keys and checks the commitment **before decrypting
   or producing anything**. A wrong passphrase aborts the stream at this point.
4. The worker unwraps the DEK, then authenticates and decrypts records in order.

**Output mode is chosen by capability, not browser name:**

| Mode | Detected by | Behaviour | Size limit |
|---|---|---|---|
| **Stream to disk** | `window.showSaveFilePicker` exists, the picker returns a handle, and `createWritable()` yields a stream with `abort()` | Writes go to a temporary file, which the browser moves to the chosen name only on `close()`. On any failure the client calls `abort()` and nothing is committed to that name. Memory stays bounded. Today: Chromium on desktop. Chromium on Android exposes the picker since 132 but had a reported defect creating new files; Android is placed in this mode only after DS-4b tests confirm it | 500 MiB (the upload limit) |
| **Assemble in memory** | Stream-to-disk not available | Decrypted records are accumulated and offered as a file only after the final record authenticates. Peak memory can reach about twice the file size, and the browser may spill large Blobs to its own temporary files | 256 MiB, or 64 MiB on a touch-first device (`navigator.userAgentData.mobile` where available, otherwise `(pointer: coarse)` and a small screen) |

No reliable cross-browser API reports available memory (`navigator.deviceMemory` and `performance.memory` are Chromium-only and coarse),
so the in-memory caps are policy values, not measurements. Staging plaintext in the Origin Private File System is rejected: a crash
would leave plaintext in application-controlled browser storage (PB-07).

**Restrictions shown before upload and before download.**
- The download dialogue states the mode and, for the in-memory mode, the cap, before the passphrase is entered. Above the cap it
  explains that the document can be opened only in a browser that can save directly to disk (currently Microsoft Edge or Google
  Chrome on a computer), and offers nothing else.
- **Cross-device warning at upload:** when a Sealed file is larger than 64 MiB, the upload dialogue warns that phones and tablets may
  not be able to open it; above 256 MiB, it warns that only a desktop browser able to save directly to disk can open it.

**Never truncate, never present partial output.**
- In-memory mode: an allocation failure (`RangeError`) or any authentication failure aborts, discards the accumulated records, and
  reports "document failed verification" or "not enough memory to open this document"; nothing is offered for saving.
- Stream-to-disk mode: failures call `abort()`. Limitation: if the browser or computer crashes mid-download, the browser's temporary
  file (Chromium names it `.crswap`) holding authenticated **partial** plaintext can remain in that folder. The dialogue states this.
- Failures are not reported to the server; a new non-sensitive client event endpoint is not proposed.

**"Open a sealed file" tool.** A local page in the Documents feature decrypts an `.efseal` file chosen from disk (from an export or
migration package) with the same worker and the same modes, without any server request.

### 7.7 Replacement versions of Sealed documents (OD-DS-6): feasibility assessment

**Owner requirement.** An existing Sealed document's passphrase can never change. The earlier option A relied on the legitimate
browser checking the passphrase before re-sealing; the owner judged that insufficient against a modified client. This section
assesses what can be enforced.

**Four different properties.** They are not equivalent and are never presented as such:

| # | Property | Meaning |
|---|---|---|
| P1 | Proof of possession | Whoever adds a version demonstrably holds the document's passphrase, or a key derived from it |
| P2 | Proof of decryptability | The new ciphertext actually decrypts, under the document's key, to a well-formed file |
| P3 | Legitimate-client guarantee | Genuine EnterpriseForms code, used honestly, re-seals with the same passphrase |
| P4 | Hostile-client guarantee | Even a modified client cannot add a version that is not sealed under the original passphrase |

**Mechanisms examined.**
1. **Client-side check only (earlier option A).** Gives P3. Gives neither P1 nor P4: a modified client used by anyone with Replace
   permission can upload anything.
2. **Attested key continuity (option A′).** At creation, the client derives a signing key pair from the passphrase (for example
   Argon2id with a per-document salt, then HKDF to an ECDSA P-256 private scalar) and registers the **public** key with the
   Authority's intent. Every later version must carry a signature, verified by the Authority at Commit, over the document lineage,
   the version ordinal, the previous accepted envelope's SHA-256 and the new envelope's SHA-256. This is a standard
   proof-of-possession and hash-chain construction. Against a hostile client it gives **proof of possession of the registered key**: someone without it
   cannot add a version, and versions cannot be forked or reordered. That equals P1 only if the original uploader registered a key
   genuinely derived from the envelope's passphrase; a hostile original uploader can register an unrelated key. It does **not** give P2: a passphrase holder can sign an envelope sealed
   under another key, or random bytes. Readers detect this when opening, but it is not prevented.
3. **Server-checkable key commitment.** If every version carried the same commitment value, the server could compare it, but a
   modified client can copy the commitment without knowing the key. This adds nothing over mechanism 2.
4. **Proof of correct encryption (P2 against a hostile client).** This needs verifiable encryption: a zero-knowledge proof that the
   whole ciphertext is AES-GCM encryption of some plaintext under a key derived from the registered secret. Such proofs exist in
   research, but none is a reviewed, practical primitive for 500 MiB files in a browser. It would be disproportionate and would add
   new cryptographic attack surface. **Not feasible.**
5. **Escrow, server-side checks with the key, or storing a verifier the server can test.** Each would transmit, store or escrow key
   material, or give the server an online oracle for the passphrase. **Excluded** by the owner's constraints and the trust model.

**What option A′ would cost.** A second derivation path and an audited P-256 dependency in the browser, ECDSA verification and
attestation storage in the Authority, journal and replay of attestations, carrying attestations through exports and migration, and a
version ordinal and hash chain in the Authority. The registered public key is an offline-guessing target at the same Argon2id cost as
the envelope's commitment, so it adds no new class of exposure, but it does place one in AuthorityDb and the journal. Estimated
additional effort: 4 / 6 / 10 h.

**Assessment.** Against a hostile client, the full immutable-passphrase guarantee (P4) **cannot** be enforced without proof of correct
encryption, which is not feasible. Option A′ narrows the gap to "only passphrase holders can add versions, and a holder who misbehaves
produces a version that fails to open". Option B removes the question.

**Recommendation: option B. Sealed document content is immutable.**
- A Sealed document has exactly one envelope. Its registration records `sealed_envelope_sha256`.
- **Rule enforced by the Authority:** every version of a Sealed registration must have `plaintext_sha256 = sealed_envelope_sha256`,
  level Sealed and verdict `NotScannable`, and no client upload intent may target an existing Sealed document. The client content is
  therefore immutable against any client, so P4 holds: the passphrase can never change because the content can never change.
- Server-internal versions that keep the same envelope remain possible, for example a server-layer re-key after a Document-key
  compromise (the server's wrapped key is a Content-class column, `ContentDeltaRules.cs:566-570`, so a re-key is a new version
  number, `AttachmentVersionRules.cs:76-79`).
- New content means a **new Sealed document**. The user can then delete the old one; nothing links them, and the UI says so.
- There is no sealed-header endpoint, no replacement concurrency, and no Replace action on Sealed rows.
- A share recipient's Replace permission does not apply to Sealed documents.
- If replacement is wanted later, option A′ can be introduced as format version 2 for new documents. Version 1 documents stay
  immutable.

**Nothing in this section is approved.** Sealed replacement versions are not implemented under either option until the owner decides
OD-DS-6.

### 7.8 File-name and metadata confidentiality (OD-DS-7, direction approved)

**Sealed inside the envelope:** the original file name, content type, last-modified time and sealing time (record 0, fixed 4 096 bytes).

**Display name.** The upload dialogue asks for a display name, prefilled with a neutral suggestion ("Sealed document 2026-12-05"), not
the file name. The user may type any name and is told it is visible to the service. It is an ordinary, server-visible field, set at
upload. Renaming after upload is **not** available: no document rename path exists today. If one is added later, it would be a
server-internal metadata version that keeps the envelope digest, as above.

**Where the real file name could leak, and the control for each:**

| Path | Control |
|---|---|
| Begin request (`originalFileName`) and the business column | Carries the display name only (§7.5) |
| HTTP headers and chunk requests | Chunks are opaque bytes with no name headers (`uploadManager.ts`); the download `Content-Disposition` uses the display name with the `.efseal` suffix |
| Storage object names | Already server-generated and opaque (§4A) |
| Logs, diagnostics and telemetry | The real name never reaches the server or the coordinator worker; a DS-4 test seals a file with a marker name and scans requests and service logs for it |
| Browser storage | Nothing is persisted (PB-07); the upload manager keeps session data in memory only |
| Save dialogue (`showSaveFilePicker` `suggestedName`) | Local to the browser; never sent |
| Export and migration archives | Use the display name for the archive entry (`{display name}.efseal`) |

**What the server still sees:** the display name, the envelope size (from which the content size can be computed to the byte), the
upload, deletion and download times, the uploader and the people who download, the field and record, the fixed sealed content type,
and that the document is Sealed and not scanned.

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
- timing, uploader and the people who download it;
- the display name, which the user chooses and is told is visible (§7.8).

The file-name length is hidden by the fixed-size metadata record. Content padding is not proposed for v1.

**Controls applied:**
- CSP `script-src 'self'` with no third-party scripts (unchanged). `'wasm-unsafe-eval'` and `connect-src 'none'` apply only to the
  exact sealing-worker file, subject to browser conformance and a runtime probe (§7.1).
- No CDN. Hashed, immutable assets served from the same origin.
- Build integrity through PB-11 signed digests and attestations.
- The sealing code is isolated in its own worker module.
- Passphrase fields are uncontrolled inputs, cleared after reading, and kept out of form state, error reports and telemetry.
- No service worker is introduced.
- Protected responses keep `Cache-Control: no-store`.

**Memory erasure.** JavaScript cannot guarantee erasure of strings or garbage-collected buffers. Overwriting is best effort and stated
as such.

**Password managers.** The application never stores the passphrase; a user's own password manager may (OD-DS-10, §7.4).

## 9. Malware scanning and quarantine (OD-DS-1 and OD-DS-13)

### 9.1 Owner direction and options considered

**Today:**
- every version must scan **Clean** before Commit (`UploadSessionHandlers.cs:337`);
- an unavailable scanner holds the job, failing closed;
- restore refuses non-Clean sources (`RestoredDocumentWriter.cs:46-49`);
- Begin enforces the field's content-type allow-list (`UploadSessionHandlers.cs:82`).

The server cannot inspect Sealed plaintext, and plaintext must never be sent for scanning. The options considered were:
- **A.** Disallow Sealed while scanning is mandatory.
- **B.** An organization opt-in with a distinct `NotScannable` status.
- **C.** Client-side scanning: rejected, because it is unverifiable and self-reported.
- **D.** A managed-device requirement: a possible later strengthening, needing PB-08.
- **E.** Scanning the ciphertext: rejected, because ciphertext is random and the result would be meaningless.

**The owner approved the concept of option B** with these conditions, all incorporated below:
- Sealed is disabled by default;
- the organization **and** the field must both permit it;
- Secured and Protected are unchanged;
- Sealed documents show an explicit "Not scanned — client-side encrypted" status and are never shown as Clean;
- warnings appear at upload and download;
- disabling Sealed never alters existing Sealed documents;
- policy changes are recorded and audited;
- the `CLAUDE.md` amendments are narrow.

### 9.2 Rules

- **Two independent permissions, both Authority-enforced.**
  - The organization **Sealed policy** is Authority-held, default **Disabled**, and changed only by an Organization Owner with
    step-up through the journaled `UpdateSealedDocumentPolicy` command.
  - The field permission `allowSealedDocuments` is set by the designer in the published layout and is **registered with the
    Authority**: it is part of the field entry in `PublishedFormVersion.FieldManifestJson` written by `RegisterPublishedFormVersion`
    (`authority/.../FieldSearch/FieldSearchEntities.cs`), so a hostile business database cannot flip it.
  - The Authority holds registered publications but not the business VersionBehavior or record version pointers, so it cannot trust
    a version named by the business side. `RegisterDocumentIntent` for a Sealed upload therefore requires the organization policy to
    be enabled **and** the field entry of the form's **latest registered publication** to allow Sealed, and, if the request names a
    version, that version's entry too. While a publication of the form is pending registration, Sealed intents are refused.
  - Commit re-checks the organization policy and the latest registered field entry, and refuses while a publication is pending.
    The Authority already tracks pending publications (`FindPendingFormVersionPublicationAsync`, `FORM_PUBLICATION_PENDING`), and C13
    imports already refuse on them (`ImportRules.cs:120`).
  - A registered manifest entry without `allowSealedDocuments` (every version published before this feature) means false.
- **Structural validation replaces scanning, for Sealed only.** The processing worker validates the EFSEAL framing (§7.3): magic,
  version, header length, allowlisted KDF parameters, record lengths, record count consistent with the content length, final-record
  framing and no trailing bytes. It cannot check the inner authentication tags, because it has no key. On success the verdict is
  **`NotScannable`**. On failure the version is rejected, as a failed scan is today. An unavailable validator holds the job (fail
  closed). The server's own encryption, AAD binding, signing and Authority acceptance apply unchanged.
- **The Authority's verdict rule at Commit (§11.2):** a Sealed version must carry `NotScannable`; every other version must carry
  `Clean`. `NotScannable` is never accepted for a Secured or Protected document, and `Clean` is never recorded for a Sealed one.
- **Display.** Sealed rows carry a "Not scanned — encrypted on the uploader's computer" badge. Upload shows "EnterpriseForms cannot
  scan this document for malware". Every download requires acknowledging "Not scanned by EnterpriseForms — scan it with your
  organization's security software before opening". This is a client rule the server cannot enforce; the download request carries
  an acknowledgement flag, which is recorded in the audit event. Export and migration manifests mark Sealed entries `NotScannable`.
- **Disabling the organization policy:**
  - It refuses everything that would introduce **new** Sealed content: new uploads, imports and migration imports. (Replacement
    versions do not exist under OD-DS-6 option B; under option A′ they would also be refused while disabled, because a replacement is
    new unscanned content.)
  - It never alters, re-labels, hides or deletes existing Sealed documents. They stay downloadable with the warning, deletable,
    restorable and exportable.
  - A restore that reinstates already-accepted Sealed content stays allowed while disabled, because it introduces no new content. The
    Authority checks that the restored envelope's SHA-256 equals the source registration's `sealed_envelope_sha256`.
  - Turning the field permission off in a later form version has the same effect for that field.
- **Audit.** `UpdateSealedDocumentPolicy` produces the canonical audit event (actor, previous and new state, step-up, correlation id).
  A change of `allowSealedDocuments` is part of the form version's semantic publish diff (`FORM_VERSION_PUBLISHED`, §4D) and of its
  `RegisterPublishedFormVersion` journal event.

### 9.3 Exact proposed `CLAUDE.md` amendments (not applied; owner approval required)

The amendments are confined to Sealed versions. Each adds an exception sentence and leaves the existing text unchanged.

**§4A, Security paragraph.** After "Quarantine new content, run asynchronous malware scanning through an injectable
`IFileMalwareScanner`, and permit download/use **only after clean/Ready status**." insert:

> **Sealed-document exception (BL-DOCSEC-01, owner decision OD-DS-1).** A Sealed document version, encrypted in the user's browser
> before upload, cannot be scanned by the server. New Sealed content is accepted only when the organization's Authority-held Sealed
> policy is enabled **and** the latest registered version of the File field permits Sealed documents; an authorized restore of Sealed
> content the organization already accepted, verified by its envelope digest, remains possible after the policy is disabled. It passes structural envelope validation in place of a scan, carries the
> verdict `NotScannable` (never `Clean`), and is released only in client-encrypted form with an explicit not-scanned warning. The
> server never requests or receives Sealed plaintext. Every other document version remains subject to every scanning, quarantine
> and fail-closed rule in this section.

In the Frontend paragraph, after "Do not treat a successful transfer as an accepted attachment until scanning is complete." add:
"For a Sealed version, until structural validation is complete."

**§4C.1, last paragraph.** After "No design setting can disable TLS, storage encryption, malware scanning, auditing, auth, RLS, or
tenant isolation." add:

> The only exception is the Sealed-document exception of Section 4A. An Organization Owner's Authority-held, step-up-authorized and
> journaled Sealed policy, together with a field's explicit permission, admits client-encrypted Sealed versions recorded as not
> scanned. It never disables or weakens scanning for any other document.

**§4C.4, Upload paragraph.** After "Fail closed when scanning or KMS is unavailable." add:

> For a Sealed version (Section 4A exception), the server receives only client ciphertext. It performs structural envelope validation
> in place of scanning, records `NotScannable`, applies its own envelope encryption as for every other version, and fails closed
> when validation or the KMS is unavailable.

**§4C.4, Download paragraph.** After "validate tenant and record authorization, challenge unlock, field restrictions and `Ready` scan
state" add: "(for a Sealed version, the `NotScannable` state; the client shows a not-scanned warning that the user must acknowledge,
and the request records that acknowledgement for audit)".

Unchanged: the §4A required tests ("malware or scanner outage fail-closed"), and every scanning rule for Secured and Protected
documents.

### 9.4 Form Designer document-security settings (OD-DS-13)

**Approved direction:** an explicit per-File-field permission for Sealed documents, with the organization policy as the upper bound.
The setting is `allowSealedDocuments` (default false), part of the versioned layout, published and registered with the Authority as in
§9.2. Existing form versions have no such entry, so they mean false. Publishing, versioning, restore-to-new-version and audit follow
the existing rules (§5): a changed setting is a new published version, never an in-place edit.

**Proposed further options (not approved; for owner decision OD-DS-13b):**

| Option | Meaning | Enforcement | Notes |
|---|---|---|---|
| `allowProtectedDocuments` (default true) | The field may refuse Protected documents, for example where everyone must be able to open documents without a PIN | Authority at `RegisterDocumentIntent` and `ProtectDocument` | Existing Protected documents on the field are unaffected |
| `minimumDocumentSecurityLevel` (`Secured` default, `Protected`, `Sealed`) | New uploads on the field must be at least this level | Authority at `RegisterDocumentIntent`; `UnprotectDocument` refused where the minimum is Protected (§5.6) | `Sealed` as a minimum requires the organization Sealed policy; publishing such a field is refused while the policy is disabled. A form-level minimum would be a default for its File fields |

**Existing field checks, for Sealed uploads.**
- **Content-type allow-list** (`UploadSessionHandlers.cs:82`): cannot be checked, because the server sees only ciphertext. Begin
  accepts the sealed type only on fields that allow Sealed, and shows the allow-list to the uploader as advice. The restriction to
  such fields limits the gap.
- **Field maximum size** (`MaxFileSizeBytes`): applied to the content length declared at Begin and verified from the framing by the
  structural validator (§10.1), not to the envelope length.
- **Restore planner:** its `Clean` check and allow-list check accept a Sealed source only under the digest rule of §9.2.

## 10. Impact assessment across existing functionality

### 10.1 Upload, storage and size (OD-DS-12, direction approved)

**The 500 MiB limit applies to the original file content, for every level.** 500 MiB = 524 288 000 bytes, as today.
- Secured and Protected: the uploaded bytes are the file, so nothing changes.
- Sealed: the original file may be up to 524 288 000 bytes. The client envelope adds a fixed, computable overhead: 161 bytes of header,
  4 116 bytes for the metadata record and 20 bytes per content record, which is 14 277 bytes at the maximum size. The upload session for
  a Sealed document therefore accepts an envelope of up to 524 302 277 bytes.
  - The structural validator checks the envelope length against the exact formula.
  - It also checks that the content length is at most 524 288 000. Because AES-GCM ciphertext has the same length as its plaintext,
    the server can verify the original size from the framing without decrypting.
- The server's own envelope adds its existing overhead on top for every level, as today.
- The user always sees "500 MiB". The very-large-media part of issue #47 stays deferred on #47.

| Area | Secured | Protected | Sealed |
|---|---|---|---|
| New upload / chunks / assembly / resume | Authority intent allocates the id; otherwise unchanged | PIN at Begin; pending protection on the intent (§5.2) | Client-encrypted bytes; in-tab resume with ciphertext digests; completed sessions survive tab closure (§7.5) |
| Scan / quarantine | Unchanged | Unchanged | Structural validation; `NotScannable` (§9.2) |
| Content-type sniffing (`DocumentProcessingService.cs:208`) | Unchanged | Unchanged | Skipped. Detected type `application/vnd.enterpriseforms.sealed`; field allow-list advisory (§9.4) |
| Size check (`:261`) | Unchanged | Unchanged | Envelope length against the exact formula; content length ≤ 500 MiB |
| `plaintext_sha256` (signed) | Unchanged | Unchanged | Hash of the client envelope (the server's "plaintext"); also recorded as `sealed_envelope_sha256` |
| Signed schema / envelope | Unchanged | Unchanged | Unchanged (server envelope v1, schema 1) |
| Accepted version / Commit | New rule: new leaves need an intent; verdict must be Clean | Same | Registration must be Sealed; verdict `NotScannable`; no later version (§7.7) |

### 10.2 Access and sharing

The following are unchanged and evaluated **before** the level:
- owners and team owners;
- direct and delegated shares, and document-only shares (`ShareDocumentBinding`);
- Contributor replacement rights;
- revocation, expiry and active-download rechecks.

**Protected.** Each person needs the PIN, communicated out of band; owners too. Recipients with **Replace but not Download** may verify
the PIN in order to replace (§5.3); the unlock grants only actions they already hold.

**Sealed.** Recipients need the passphrase from the uploader. There is no replacement (§7.7).

**Common rules.**
- Historical versions of a Protected document use the document's one PIN.
- The record challenge applies first, independently.
- Unauthorized users see neither the document nor its level. The verified projection returns the level only alongside an authorized
  attachment.

### 10.3 Document processing, import and export (OD-DS-11)

**Previews, thumbnails, OCR, content indexing, metadata extraction.** Not implemented (§2). Any future one must call the release
decision with its own purpose. Sealed is excluded by construction, because the server holds only ciphertext.

**What existing exports do (investigated).**
- A C12 export is a ZIP of **decrypted** documents and record data.
- It is generated by the worker and encrypted at rest under the `ExportArtifact` key.
- It is downloadable **only by its requester** (`ExportDownloadHandlers.cs:308,363`) until it expires.
- At download it is streamed as plaintext, and the requester keeps an unrevocable plaintext copy.
- C17 governance exports and migration packages (`C17_MIGRATION_PACKAGE_FORMAT.md` §3) contain `documents/…` entries **in plaintext**
  inside a signed archive. Anyone who holds the archive can read them.

**The five kinds of outflow are distinguished:**

| Kind | What it produces | Protected documents (recommended) | Sealed documents |
|---|---|---|---|
| Ordinary authorized export (C12) | Decrypted copies for the requester | **Withheld, always**, and listed as `DOCUMENT_PIN_REQUIRED`. The export is labelled partial, never full fidelity | Included as `.efseal` envelopes (server layer removed, still client-encrypted), marked `Sealed` and `NotScannable` |
| Full-tenant governance export (C17 FullTenantAuthorized) | Decrypted copies for a governance purpose | Withheld and listed by default; inclusion only under the governance option below | Included as envelopes |
| Security-preserving migration package (C17 MigrationPackage) | Content plus security metadata for import elsewhere | The **level is retained** in the manifest even when the content is withheld. Content only under the governance option below | Included as envelopes, with level `Sealed` and the envelope SHA-256 |
| Offboarding export (PB-13) | The organization's portable copy before disposal | As governance export. The offboarding receipt lists withheld Protected documents, so the export is honestly not full fidelity unless owners first remove PINs (journaled) or the governance option is approved | Included as envelopes |
| Backup and restoration (G14) | Encrypted platform backups | Not an outflow: content stays under server keys, the registration is journaled, nothing is decrypted | Same; envelopes stay client-encrypted |

**Why ordinary exports should not include unlocked Protected documents.** The earlier draft proposed including a Protected document
when the requester held an unlock at export creation. Investigation shows this is a poor fit:
- **It stretches the unlock.** A 15-minute unlock would be turned into a decrypted copy that stays downloadable for the export's
  lifetime, with no further PIN entry.
- **It does not fit the unlock rule.** Under §5.10 such an export would become undownloadable after any security command in the
  organization, so it would usually fail. Relaxing that would be the departure the owner did not approve.
- **It hides a second release.** The export ZIP mixes Protected content with everything else, so the requester gets no per-document
  acknowledgement that they are taking an unrevocable plaintext copy.

The user's path is the individual Protected download, which already enforces the PIN, the unlock rule and the stream rechecks. An
ordinary export therefore never becomes an alternative access path. If the owner nevertheless wants inclusion, the alternative
(OD-DS-11b) is:
- a per-export choice;
- a fresh PIN entry for each included document at creation;
- inclusion rechecked against §5.10 at generation and at download, with any change refusing the download;
- an explicit acknowledgement that the export creates a decrypted copy that cannot be recalled.

**Governance option for Protected content (OD-DS-11c, not recommended by default).** A PIN is an access-control challenge enforced by
the platform. It is **not** encryption and cannot travel with the content: the verifier is bound to a non-exportable organization key
(§5.9), and exporting a verifier together with a usable key would allow offline guessing. Including Protected content in a
governance export or migration package therefore means anyone holding the package can read it without the PIN. If the owner approves
this option, inclusion requires:
- an explicit `includeProtectedDocuments` scope on the data-governance grant, with the existing independent approval and step-up;
- an acknowledgement of that consequence;
- marking each document `Protected` in the manifest.

At the destination, each such document is imported as **Protected in `PinResetRequired`**, so nobody can open it until a destination
owner sets a new PIN; it is never Secured at any point. A future alternative is to encrypt Protected content to a key of the destination
organization's Authority, so that only the destination platform can open it. That needs a cross-organization key exchange design and is
not proposed now.

**Sealed in migration: tenant-bound metadata and cross-tenant movement without decryption.**
- The client envelope deliberately contains no organization, record or attachment identifier (§7.3), so it remains valid in any
  organization.
- The tenant-bound parts are the **server layer** (its AAD binds tenant, record, attachment and version) and the Authority's accepted
  leaf. Export removes the server layer with the source organization's key. The destination re-applies its own server layer, with
  new identifiers, at import. Neither side decrypts the client layer.
- **Integrity across the move:** the archive's signed manifest (C12 ES256 statement) records each envelope's SHA-256, level and
  `NotScannable` status. At import, the destination verifies the manifest signature and each envelope's digest. It then registers the
  document through a Sealed intent (level read from the verified manifest, never from business job state) and records the digest as
  `sealed_envelope_sha256`. The destination organization's policy and the field permission must allow Sealed, otherwise the item
  fails visibly.
- **Limitation:** the client format cannot prove that an envelope belongs to a particular document (§7.3). Provenance across
  organizations rests on the signed manifest, which is evidence of the source platform's state, not a client-side guarantee.

**Full-fidelity claims.** An export, package or offboarding receipt that withholds any document, or omits its security metadata, is
never labelled full fidelity, and every withheld item is listed with its reason.

**C13 imports (JsonArchive with documents) and C17 migration import.** Sealed entries import as Sealed, as above. Under the recommended
OD-DS-11, Protected content never appears in archives. Under OD-DS-11c it imports as Protected in `PinResetRequired`: the first
version's intent registers the document, and later versions use intents bound to the import job's operation id, accepted without an
unlock only for a registration created by the same job and still in `PinResetRequired`.

**Manifest sealing and verification (C12/C17).** Unchanged; envelope bytes are hashed like any document part.

### 10.4 Retention, restore, recovery and keys

**Legal holds, retention, deletion, purge.** Unchanged. Record purge and offboarding disposal also delete the document's Authority
registration, intents, unlocks and attempts, journaled with the purge.

**Record and document restore (C16).** The server re-keys only its own layer.
- **Sealed:** a Sealed document has one envelope (§7.7), so there is no "earlier version" to make current. Restoring a deleted Sealed
  document, or restoring it into a new attachment, copies the envelope unchanged. The Authority accepts `NotScannable` only for a
  Sealed registration and only when the envelope's SHA-256 equals the source registration's `sealed_envelope_sha256` (§9.2).
- **Protected, restore into the same attachment** (a new current version from an older one, `RestoredDocumentWriter`) registers a
  replacement intent like any replacement. The restoring user must hold a valid document unlock, so an older version can never be
  made current without the PIN. The registration is kept.
- **Restore that creates a new attachment** goes through an Authority intent (`RestoredDocumentWriter` asks for the id instead of
  generating it). The intent copies the source registration: Sealed with the same envelope digest, or Protected with the same
  verifier, its `pin_protection_lineage_id` and a new credential revision. Restoring a removed Protected document requires the
  restoring user's document unlock or record ownership (§5.4).
- A restore can never produce a Secured copy of a Protected or Sealed document.

**DR and journal replay (G14).**
- Protected: §5.8 and §5.9.
- Sealed: content recovers like any content. Its registration is journaled with the Commit event, and no server key can decrypt it.

**Key rotation.**
- Server Document-key rotation or a re-key after compromise re-wraps server DEKs as a new server-internal version and leaves client
  envelopes untouched; for Sealed documents the Authority checks that the envelope digest is unchanged (§7.7).
- PIN-protection key rotation follows §5.9.
- Sealed keys cannot be rotated: the content and passphrase are immutable.

**Offboarding.** Documents are listed as in §10.3; disposal is as today.

## 11. Authority and integrity design

### 11.1 Authority-allocated attachment identity

`RegisterDocumentIntent` is called by every path that creates an attachment version:
- interactive Begin;
- import and migration Begin;
- restore, into a new attachment or as a new version of the same attachment.

Other writers of attachment rows (`UpdateFormRecordHandler`, `SharedFieldWriteBuilder`, `RecordLifecycleHandler`,
`FieldProtectionMigrationService`) only carry existing accepted rows unchanged and need no intent.

At intent time the Authority checks:
- Edit or share-Replace authorization;
- for a Sealed level, the organization policy and the field's registered `allowSealedDocuments` entry (§9.2);
- any approved field minimum (§9.4);
- for a replacement of a Protected document, a valid document unlock (§5.3);
- for any replacement or changed version of a Sealed document: refusal (§7.7).

It returns the `file_attachment_id` (a new Authority-allocated id, or the existing id for a Protected or Secured replacement) and a
256-bit intent token that goes only to the client. It records the creator, the declared size, the intended level and any pending
verifier. When the upload's last chunk is acknowledged, the client binds the content digest with the token (§5.2 step 4). For imports
and migration, the digest comes from the verified, signed archive manifest. **For C16 restores**, which have no client and no
manifest, `RegisterDocumentIntent` names the source attachment version; the Authority reads back that version's row, verifies it
against the source's accepted fingerprint, and binds the source's `plaintext_sha256` to the intent. A restore re-encrypts the same
plaintext under the server layer, so the restored candidate must carry the same digest.

The business side stores the id on its session, and processing uses that id (`DocumentProcessingService.cs:231` changes from
`CreateVersion7()` to the session's allocated id). If a hostile database replaces the session's id with a random one, the Commit is
refused, because no intent exists for it. If it swaps the ids, produced-version pointers or staged objects (`StagingObjectKey`,
`UploadSessionHandlers.cs:116`) of two open intents, the Commit is refused, because each candidate's `plaintext_sha256` no longer
equals the digest bound to its intent.

### 11.2 Commit rules (extend `AttachmentVersionRules` / `ContentService` Commit)

For every attachment leaf in a candidate that is new, or whose version changed:

1. **Intent.** A new attachment id requires an `Open` intent for that organization, record and field. A changed version of an
   existing attachment requires a replacement intent for that attachment, bound to the previous accepted version number. In both
   cases the intent's content must be bound (§5.2 step 4) or, for import and migration, the job's operation id presented with the
   manifest digest. The committing actor must be the intent's creator, the candidate's `plaintext_size_bytes` must equal the declared
   size, and its `plaintext_sha256` must equal the bound digest. The one exception is a server-internal version that keeps the same
   `plaintext_sha256` (a server-layer re-key); it needs no intent but is still subject to rules 2 and 3. For it, the Authority reads
   back the **current accepted** version's row, verifies it against the accepted fingerprint (the Authority keeps only version number
   and fingerprint per leaf, `ContentService.cs:1741-1760`), and requires that only server-layer columns differ: `wrapped_data_key`,
   `encryption_key_reference`, `encryption_nonce_prefix`, `ciphertext_sha256`, `ciphertext_size_bytes`, `storage_object_key` and
   `storage_provider_name`. Any other difference (file name, content type, uploader, scan columns, plaintext digest or size) needs
   an intent.
2. **Level.** The level is taken from the registration (existing attachment) or the intent (new attachment), never from the
   candidate. Every version of a Sealed registration must have `plaintext_sha256 = sealed_envelope_sha256`, and no upload intent may
   target an existing Sealed document (§7.7). A non-Sealed document never accepts a Sealed version.
3. **Scan verdict.** The Authority reads the candidate row's signed `scan_verdict` Content column:
   - Sealed requires `NotScannable` and, for new content, the organization Sealed policy and the field's latest registered entry
     both allowing Sealed at Commit (an authorized restore or re-key of already-accepted content is exempt, §9.2);
   - every other level requires `Clean`.

   DS-1 confirms that the column is a pinned Content column, or adds it to the pinned shapes. The existing share-replacement `Clean`
   checks (`ShareDocumentReplacement.cs:63`, `ContentDeltaRules.cs:329`) stay as they are, because Sealed documents are never replaced.
4. **Sealed digest.** For a new Sealed attachment, the candidate's `plaintext_sha256` becomes the registration's
   `sealed_envelope_sha256`.
5. **Protected revision.** For a Protected replacement, the intent's bound credential revision must still be current and the
   protection `Active`. An intent with no revision (created while the document was Secured) is refused if the document is now
   Protected.
6. **Consumption.** On acceptance the Authority creates or keeps the registration, consumes the intent and journals the event (§5.8),
   all in the Commit transaction.

### 11.3 What a hostile business database can no longer do

| Attack | Why it fails |
|---|---|
| Change Sealed to Secured, or the reverse | Level exists only in AuthorityDb; Commit rules refuse a mismatched verdict or level |
| Flip an upload session's requested level | The Authority intent holds the level. Flipping Secured→Sealed skips scanning but fails Commit (verdict ≠ Clean). Flipping Sealed→Secured scans the ciphertext but fails Commit (verdict ≠ NotScannable) |
| Enable Sealed on a field, or steer the upload to an older form version that allowed it | The field permission is read from the Authority's registered field manifest, using the latest registered publication (§9.2), not from business layout rows or version pointers |
| Create a document under an unregistered id to escape protection | Commit refuses new leaves without an intent |
| Swap allocated ids, produced-version pointers or staged objects between two open uploads (one Protected, one Secured) | The digest bound to each intent no longer matches the candidate's `plaintext_sha256` |
| Add a version to a Sealed document, or substitute its content | No upload intent may target a Sealed document, and every version must keep `sealed_envelope_sha256` |
| Reset a user's guess budget by deleting and restoring a Protected document | Counters are keyed by the inherited protection lineage, and the restore needs an unlock or ownership (§5.4) |
| Substitute a different envelope on restore | The restored envelope's digest must equal `sealed_envelope_sha256` |
| Flip an archive's level flag in job state before import | The level is read from the verified archive manifest (§10.3) |
| Remove a PIN requirement | Protection exists only in AuthorityDb; business rows are not consulted |
| Replace verifier evidence or restore an obsolete PIN revision | Verifier and revision are Authority-held, journaled and replayed; unlocks and intents bind the revision |
| Keep an unlock alive across a security change | Unlocks bind the Authority's own authorization, credential and registration revisions and recovery epoch (§5.10) |
| Rebind encrypted chunks to another document | Server AAD binds tenant/record/attachment/version; client records bind to their header |
| Mark an unscanned **Secured/Protected** upload Clean | **Not newly prevented.** The verdict is business-runtime evidence; it is now checked by the Authority, but it is not attested by the scanner. Residual risk recorded |
| Bypass access restrictions | Every release path calls the single Authority decision (§5.5), under the honest-runtime assumption (§8) |

### 11.4 Minimum Authority additions

**New:**
- four tables and one organization policy column;
- `SecurityCommandKind`s `ProtectDocument`, `ChangeDocumentPin`, `UnprotectDocument`, `ReadmitDocumentPinUser` and
  `UpdateSealedDocumentPolicy`;
- `RegisterDocumentIntent`, `BindDocumentIntentContent`, `AbandonDocumentIntent`, `AuthorizeDocumentContentRelease` and the PIN
  verify/unlock endpoints;
- the `DocumentPinVerifier` key purpose;
- the field-manifest entry `allowSealedDocuments` (and the OD-DS-13b settings, if approved);
- Commit rules and the projection field for the level.

**Reused unchanged:** the journal, idempotency, revision fencing, projection barrier, recovery epoch, step-up gate, session binding, the
Argon2id hasher and its concurrency limiter.

**Not added:** a second journal, a new signing endpoint, a signed-schema change or a competing authorization path.

## 12. User interface (shared components only)

All controls come from `src/frontend/packages/ui` (§4Z): `RadioGroup`, `TextInput`, `Switch`, `Badge`, `Button`, the dialogue and
surface components, and the existing step-up confirmation pattern. No native controls are styled directly. Where a needed capability is
missing, such as a masked field with a reveal control, the shared `TextInput` is extended rather than worked around.

**Upload** (`DocumentCollection.tsx`, drop zone). A "Document security" radio group offers the levels the organization and field
allow. On **Replace** the level is fixed and shown, not chosen; a Protected replacement asks for the current PIN.
- **Secured** (default): "Encrypted storage. No extra code needed."
- **Protected**: "Requires a PIN to upload new versions and to download. Record owners can change the PIN."
  - PIN and Confirm PIN fields (`type="password"`, `inputmode="numeric"`, `autocomplete="off"`), as in the C15 dialogues.
  - A **Generate PIN** button; the generated PIN is shown masked with a reveal control.
  - Rule messages name the reason, for example "This PIN looks like a date".
- **Sealed**: "Encrypted on your computer before upload."
  - A display-name field, prefilled with a neutral suggestion and labelled as visible to the service (§7.8).
  - Passphrase and Confirm passphrase fields (`autocomplete="new-password"`), the strength indicator and a **Generate passphrase**
    button.
  - Required acknowledgements: *"Your passphrase cannot be recovered, reset or changed. If you lose it, EnterpriseForms cannot recover
    your document."* and *"EnterpriseForms cannot scan this document for malware."*
  - Statements that a sealed document cannot be replaced (upload a new one instead), and, for large files, the cross-device warning
    (§7.6).
  - When the organization or the field does not allow Sealed, or the browser fails the capability probe (§7.1), the option is disabled
    with its reason.

**Document rows and history.**
- A level badge; Sealed rows also show "Not scanned — encrypted on the uploader's computer" and, after a successful open, the
  authenticated sealing time.
- Actions in the existing row menu:
  - **Download**: a PIN dialogue for Protected; for Sealed, the scan acknowledgement, save location and passphrase dialogue, with the
    output mode and any size limit stated first.
  - **Replace**, not offered for Sealed rows.
  - For owners only: **Add PIN protection**, **Change PIN**, **Remove PIN protection** and **Restore a user's PIN access**, each with
    the step-up confirmation.
  - There is **no** Change passphrase and **no** Convert to Sealed action.
- Blocked users see "Your access to this document's PIN entry is blocked. Ask a record owner to restore it."

**Exports.** The job card and manifest summary show withheld Protected documents and Sealed envelopes, by count and reason, and say
when an export is not full fidelity.

**Organization → Data Protection.** A "Sealed documents" policy `Switch`: owner-only, step-up, default off, with the scanning
consequence stated and a note that turning it off keeps existing Sealed documents.

**Form Designer.** The File field gains "Allow Sealed documents" (and the OD-DS-13b settings, if approved). Each is disabled with an
explanation while the organization policy is off.

**Language and accessibility.**
- New keys `documents.security.*` in en-CA and fr-CA, with identical keys and parameters (C-229/C-233).
- French terms: *Sécurisé*, *Protégé*, *Scellé*, *NIP*, *phrase de passe*, *Non analysé — chiffré sur l'ordinateur de l'expéditeur*.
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
one not resolved, and it found ten new issues, all addressed in that revision.

After the owner's decision refinement (C-249), a third fresh, read-only reviewer reviewed the complete revised architecture, followed
by a targeted re-review of the material corrections (§13.3). Some earlier dispositions in §13.1 and §13.2 are superseded by the
revision; for example, Sealed replacement versions and the document-wide lockout no longer exist. **These are AI technical reviews,
not an independent human cryptographic or security assessment.**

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
| N3 | Material | Guessing just under the lockout threshold (≈ 384 per day) | Fixed: cumulative per-user cap; odds restated (§5.4). The document daily cap was later replaced by an alert-only rule (§13.3) |
| N4 | Material | The Authority already enforces `Clean` on share replacement (`ShareDocumentReplacement.cs:63`, `ContentDeltaRules.cs:329`) | Confirmed and fixed: §2 and §9 corrected; both sites change to the level rule in DS-1 |
| N5 | Material | Silent PBKDF2 fallback without a stronger floor | Fixed: no fallback; Sealed unavailable where Argon2id cannot run (§7.1) |
| Row 12 remainder | Material | Not binding document unlocks to the authorization revision departs from CLAUDE.md §4C.5 | Owner decision OD-DS-14 |
| N6 | Minor | Secured → Protected during a stream or export | Fixed: rechecks evaluate the current level; intents without a revision refused (§5.5, §11.2) |
| N7 | Minor | Envelope length also depends on metadata | Fixed (§7.3) |
| N8 | Minor | Who abandons intents | Fixed: explicit call plus Authority backstop; verifier purge (§5.2) |
| N9 | Minor | Import level read from job state in BusinessDb | Fixed: read from the verified archive manifest (§10.3) |
| N10 | Minor | Status overstated | Fixed (status line, §13) |

### 13.3 Third review (complete revised architecture) and targeted re-review

After the owner's direction (C-249) was incorporated, a fresh, read-only AI reviewer examined the complete revised design against the
repository. It reported **no Blocking, 6 Material and 9 Minor** findings. Every Material finding was confirmed against the code before
it was fixed.

| # | Severity | Finding (summary) | Disposition |
|---|---|---|---|
| 1 | Material | The web app's CSP is not delivered: per-location `add_header` in `nginx.web.conf` suppresses the server-level headers on `/` and `/assets/` (pre-existing) | Confirmed. Reported as a separate hardening item; fix made a DS-3 prerequisite with a header test (§2, §7.1, §17) |
| 2 | Minor | The worker file could be opened in a frame or pop-up, giving a WebAssembly-capable document realm | `Sec-Fetch-Dest: worker` required, `frame-ancestors 'none'`, Safari 16.4 floor (§7.1) |
| 3 | Material | Delete and restore ("Readded") of a Protected document resets guess counters, keyed by attachment id | Confirmed (`RestoreDocumentPlanner.cs`). Counters keyed by an inherited protection lineage; restore needs an unlock or ownership (§5.4, §10.4) |
| 4 | Material | Sealed "no changed version" conflicts with Content-class server-layer columns; claimed rename path does not exist | Confirmed (`ContentDeltaRules.cs:566-570`, `AttachmentVersionRules.cs:76-79`). Rule restated as envelope-digest immutability; rename removed (§7.7, §7.8, §11.2) |
| 5 | Material | Which form version governs a Sealed upload was undefined; a hostile database could steer it to an older version | Confirmed. Latest registered publication (and any named version), refusal while pending, re-check at Commit (§9.2) |
| 6 | Material | Revision-advancing protection or block events would let ordinary users end every unlock in the organization | Non-advancing replayable events made a DS-1 precondition (§5.8) |
| 7 | Minor | The in-memory intent token made "commit after the tab closes" impossible | Replaced by an Authority-held content-digest binding (§5.2 step 4) |
| 8 | Minor | Staged objects of two open intents could be swapped | Commit compares the candidate's `plaintext_sha256` with the bound digest (§11.1–11.3) |
| 9 | Minor | The commitment cannot be checked before downloading | Header-first streaming after the release decision (§7.6) |
| 10 | Minor | Amendment text contradicted restore-while-disabled; acknowledgement unverifiable; Begin checks unspecified for Sealed | Amendment restated; acknowledgement recorded as a request flag; size and allow-list rules for Sealed (§9.2–9.4) |
| 11 | Minor | Successful verifications unthrottled; Argon2id limiter shared across organizations | C15 verify-request limiter reused; per-organization share (§5.4) |
| 12 | Minor | Verifier re-computation not journaled | Journaled as non-advancing (§5.9) |
| 13 | Minor | Option A′ proves possession of the registered key, not P1; no decryptability at creation | Restated (§7.7, §17) |
| 14 | Minor | Export download did not re-check document levels | Recorded in the authenticated manifest; Authority re-evaluates (§5.5) |
| 15 | Minor | Sessions open at cut-over would be refused | Drain procedure (§4.3) |

**Targeted re-review** of the corrections. All eight items reviewed were resolved or nearly so. It found one new Material defect and
several Minor gaps, all addressed:
- **Material: C16 restores had no source for the bound digest.** The Authority now binds the source version's verified
  `plaintext_sha256` (§11.1).
- **Minor:**
  - `no-store` and `Vary: Sec-Fetch-Dest` on the worker file, and a check that it carries only its own CSP;
  - the server-layer column list and comparison point for same-digest versions (§11.2);
  - the pending-publication re-check at Commit and the "absent means false" rule (§9.2);
  - existing non-advancing journal kinds, with replay to be confirmed in DS-1 (§5.8);
  - the export list held in the authenticated manifest (§5.5);
  - the tab-closure limitation for unbound sessions (§5.2).

**Not re-reviewed again:** these last minor wording and rule corrections. **These are AI reviews, not independent human cryptographic
or security assurance.**

## 14. Owner decision matrix

Status: **Direction approved** means the owner approved the direction for incorporation on 2026-12-05 (C-249). Final architecture
approval and implementation authorization are still pending for all of them. **Open** means a decision is still needed.

| ID | Subject | Status | Incorporated design | Still to decide |
|---|---|---|---|---|
| OD-DS-1 | Malware scanning for Sealed | Direction approved (concept) | Option B: organization **and** field permission, default off; structural validation; `NotScannable`, never Clean; warnings; disabling keeps existing documents and refuses only new content (§9.1–9.2) | Approval of the exact `CLAUDE.md` §4A, §4C.1 and §4C.4 amendments (§9.3) |
| OD-DS-2 | Browser key derivation | Direction approved, subject to technical review | Argon2id via pinned `hash-wasm`; `'wasm-unsafe-eval'` only on the exact sealing-worker file; supported-browser floor and two-sided runtime probe; no PBKDF2 fallback (§7.1) | Technical review in DS-3 confirms worker CSP behaviour by test on each engine; the nginx header fix is a prerequisite (§7.1) |
| OD-DS-3 | PIN format and throttling | Direction approved | 6–12 digits, weak, date-shaped and common PINs rejected, Generate PIN; throttling locks out only the failing user; no guessing-triggered document lockout (§5.4) | — |
| OD-DS-4 | Server-held PIN-protection key | Direction approved | Per-organization `DocumentPinVerifier` key purpose; rotation, backup, unavailability and compromise handling (§5.9) | Production dependency on PRD-3 Managed HSM; whether `DocumentProtectionEstablished` may be non-revision-advancing (§5.8, DS-1) |
| OD-DS-5 | Owner PIN management without the old PIN | Direction approved | Current owners, step-up, record unlock if challenged, revision fencing, idempotency, journal, audit, unlock invalidation, policies preserved (§5.6) | — |
| OD-DS-6 | Sealed replacement versions | **Open** | Feasibility assessed (§7.7): full guarantee against a hostile client is not feasible; attested key continuity (A′) gives proof of possession only | Choose **B** (recommended: immutable Sealed content, new document for new content) or A′ (replacement with signed key continuity, format version 2, +4/6/10 h) |
| OD-DS-7 | File-name confidentiality | Direction approved | Name and metadata sealed in a fixed-size record; neutral, editable display name; leak paths controlled; visible metadata listed (§7.8) | — |
| OD-DS-8 | Passphrase strength | Direction approved | 15-code-point baseline, common-password refusal, local `zxcvbn-ts` estimate, generated 6-word passphrases encouraged; nothing transmitted (§7.4) | Confirm the recommended strength floor (estimated ≥ 10¹⁰ guesses) |
| OD-DS-9 | Browser download limits | Provisionally approved | Capability-detected modes; 500 MiB streaming, 256 MiB / 64 MiB in memory; limits shown before upload and download; no truncation or partial output (§7.6) | Android stream-to-disk after testing |
| OD-DS-10 | Password managers | Direction approved | Standard autocomplete attributes; no application credential storage (§7.4) | — |
| OD-DS-11 | Exports and migration | Direction approved (exclusion of locked Protected documents) | All five outflow kinds distinguished; ordinary exports withhold every Protected document; governance and migration retain the level and withhold content by default; Sealed stays client-encrypted; cross-tenant handling without decryption; no false full-fidelity claims (§10.3) | **OD-DS-11b** (unlocked Protected documents in ordinary exports; recommended: no). **OD-DS-11c** (Protected content in governance exports and migration packages, readable by package holders; recommended: not by default) |
| OD-DS-12 | Upload size | Direction approved | 500 MiB of original content for every level; Sealed envelope overhead accounted for and verified structurally (§10.1) | — |
| OD-DS-13 | Form Designer | Direction approved (`allowSealedDocuments`) | Per-field permission registered with the Authority; the organization policy is the upper bound (§9.4) | **OD-DS-13b**: `allowProtectedDocuments` and `minimumDocumentSecurityLevel` (proposed, not approved) |
| OD-DS-14 | Unlock invalidation | Resolved: departure **not** approved | Unlocks bound like C15 to the authorization revision, plus session, credential and registration revisions, recovery epoch and expiry, including mid-stream (§5.10); no `CLAUDE.md` departure | Optional later: the scope-classified alternative U2, only with explicit approval and its own review |

**Remaining owner decisions:** OD-DS-6, the §9.3 amendment text, OD-DS-8 floor confirmation, OD-DS-11b, OD-DS-11c and OD-DS-13b, plus
final architecture approval and implementation authorization. **Separate item for the owner:** the pre-existing nginx header gap (§2,
§13.3 #1) affects every page today and is recommended as an independent hardening fix, whatever is decided here.

## 15. Implementation work packages (not authorized)

**Basis.** Estimates are actual wall-clock, recalibrated on recent observed speed: recent architecture assignments ran several times
faster than estimated, and C15–C18 and BL-UX-02 implementation ran close to the lower half of their estimates. Implementation still
needs targeted tests, hostile-database tests and reviews, which are not removed. The streamlined strategy is kept: targeted runs per
package, no repeated full local runs (C-238), and focused Stage B only with owner release authorization (C-131). Two lanes at most.

**Model assignment.** Opus High for anything that decides security: Authority state, Commit rules, release decisions, unlock
invalidation, PIN verification and throttling, cryptographic format and its tests, and reviews. Sonnet High for bounded integration
and UI work on contracts already fixed by an Opus package.

**Protected and Sealed are separated.** The Protected track (DS-1, DS-2a, DS-2b) can be delivered, tested and accepted on its own.
The Sealed track (DS-3, DS-4a, DS-4b) needs OD-DS-1 (with the §9.3 amendments) and OD-DS-6 decided first.

| Package | Content | Model | Depends on | Estimate (best / expected / worst) |
|---|---|---|---|---|
| **DS-1 Foundations** | Authority intent and registration tables; `RegisterDocumentIntent` / `BindDocumentIntentContent` / `AbandonDocumentIntent` with Authority-allocated ids on every path; client incremental SHA-256 and content-digest binding, creator and size binding; cut-over procedure; Commit rules (intent, level, verdict, Sealed digest); `NotScannable` vocabulary; `AuthorizeDocumentContentRelease` wired into download, stream recheck and export paths; level in the verified projection; field-manifest entry; extended `DecryptionCallSiteTests`; hostile-database tests; a targeted AI re-review of §5.10 and §11 against the code | Opus High | Final approval | 2.5 / 4 / 7 h |
| **DS-2a Protected core (Authority)** | PIN rules, verifier, `DocumentPinVerifier` key purpose (local and Vault providers), throttling and re-admission, unlocks and the §5.10 predicate, owner commands, journal and replay, export withholding, restore carry-over, purge clean-up; tests for throttling, invalidation, replay after restore and PIN log scan | Opus High | DS-1 | 2.5 / 4 / 7 h |
| **DS-2b Protected API and UI** | Business endpoints, upload Begin/Commit with PIN, PIN and owner dialogues, row badges and menus, export job display, en-CA/fr-CA text, Vitest and one Playwright flow | Sonnet High | DS-2a contracts | 1.5 / 2.5 / 4.5 h |
| **DS-3 Sealing library** | `packages/sealed-crypto` writer and reader in a self-contained worker; Argon2id known-answer tests (RFC 9106); shared JSON format vectors with a .NET structural validator; the tamper suite; the prerequisite nginx fix (security headers repeated in every location, with a header test); exact-file worker CSP with `Sec-Fetch-Dest: worker` enforcement and the two-sided capability probe tested on Chromium, Firefox and WebKit (Playwright engines); generators and strength estimator; dependency review | Opus High | OD-DS-1, OD-DS-2, OD-DS-6 decided | 2.5 / 4 / 7 h |
| **DS-4a Sealed server integration** | Organization policy command, field permission enforcement, structural validation and `NotScannable` in processing, Commit and restore rules, export, migration and import pass-through with manifest digests | Opus High | DS-1, DS-3 | 2 / 3 / 5.5 h |
| **DS-4b Sealed client integration** | Upload manager sealing path; coordinator streaming download with capability-detected modes and caps; "Open a sealed file"; dialogues, display name, badges, en-CA/fr-CA; network-capture and browser-storage proof; marker-name leak scan | Sonnet High, with the security tests reviewed in DS-5 | DS-3, DS-4a | 2.5 / 4 / 7 h |
| **DS-5 Close-out** | Focused AI review of the implementation with targeted re-review; records (decision log, C19 register entries); PR | Opus High | All | 1.5 / 2.5 / 4 h |

**Totals.** Lane effort 15 / 24 / 42 h; elapsed with two lanes about **9 / 14 / 24 h** (critical path DS-1 → DS-2a → DS-2b in one lane, DS-3 → DS-4a →
DS-4b in the other, then DS-5). Protected track alone (DS-1, DS-2a, DS-2b and its share of DS-5): **7.5 / 12 / 21 h**. Under OD-DS-6 option A′, add 4 / 6 / 10 h to the Sealed track.

**Sequence.** DS-1 → (DS-2a → DS-2b) in one lane, and DS-3 in the other lane once its decisions are made → DS-4a → DS-4b → DS-5.

**Production dependencies (outside these packages).**
- PRD-3 Azure Managed HSM for the `DocumentPinVerifier` key.
- PB-08 real FIDO2 step-up for owner commands and the Sealed policy (synthetic step-up only until then, C15-D-05).
- PB-11 dependency and supply-chain review of `hash-wasm`, `zxcvbn-ts` and the word lists, and signed build provenance for the
  sealing worker.
- A G14 recovery drill covering registrations, user blocks and key versions.

**Mandatory external assurance before production.**
- **Independent human cryptographic review** of the EFSEAL format, key schedule, nonce handling and the client implementation (Sealed).
- Independent security review of the Authority changes, as for every Level 2 change (PB-12).
- AI reviews do not satisfy either.

## 16. Verification strategy

**Mandatory in the work packages (not deferred):**
- **Cryptography (DS-3):**
  - Argon2id RFC 9106 known-answer tests;
  - EFSEAL vectors shared by TypeScript and .NET;
  - tamper cases: substitution, reordering, duplication, truncation, trailing bytes, header and parameter tampering, non-allowlisted
    parameters;
  - nonce uniqueness, the retry digest, wrong passphrase and cross-envelope splicing;
  - the fixed metadata-record size.
- **Headers and WebAssembly policy (DS-3):** the declared security headers are present on `/`, a deep SPA route, `/assets/*` and the
  worker file; on Chromium, Firefox and WebKit engines the worker compiles and the document does not; a browser that compiles in the
  document is refused; the worker file is refused when not fetched as a worker; the permissive header applies only to that file.
- **No transmission (DS-4b):**
  - Playwright intercepts every request over a full Sealed upload and download with marker content and a marker file name;
  - it then inspects Local and Session Storage, IndexedDB, OPFS, the Cache API and the service logs.
- **PINs (DS-2a):**
  - creation, verification, rules (including date shapes) and the generator;
  - the four throttle scopes, re-admission, and that one user's failures never lock out another user;
  - owner and non-owner commands, revision fencing and idempotency.
- **Unlock invalidation (DS-2a):**
  - each dependency in §5.10 ends an unlock (ownership transfer, share change and revocation, team membership change, user
    deactivation, record challenge change, organization policy change, session sign-out, PIN change, protection change, recovery epoch,
    expiry);
  - an active stream stops within the recheck bound after each;
  - a concurrent command and release give one of the two ordered outcomes;
  - Authority unavailability stops releases.
- **Transitions:** Secured↔Protected, and every forbidden Sealed transition, including any replacement attempt, at both the API and
  the Authority.
- **Hostile business database (§11.3):** each row of the table, including swapped staged objects between two open intents and a
  delete-and-restore cycle of a Protected document that must not reset any guess budget.
- **Paths:**
  - exports withhold Protected documents and include Sealed envelopes, with honest fidelity labels;
  - a migration round trip of Sealed envelopes into another organization (digest verified, policy enforced);
  - same-attachment restore of a Protected document without an unlock (refused);
  - Sealed restore with a matching digest (accepted) and a different digest (refused);
  - the Sealed policy disabled with existing documents.
- **Scanning policy:** never `Clean` for Sealed, never `NotScannable` for anything else; scanner outage still fails closed for Secured
  and Protected.
- **Secrets:** a log scan for PINs and for marker passphrases and file names.

Runs are targeted per work package, with no repeated full local runs (C-238).

**Deferred to C19** (`C19_DEFERRED_VERIFICATION_REGISTER.md`; entries are added when implemented):
- the full real-device browser matrix: Safari and Firefox in-memory caps, mobile, Android stream-to-disk;
- 500 MiB Sealed streaming on real hardware;
- NVDA/VoiceOver on the new dialogues; 320 px and 200 %/400 % zoom;
- real Managed HSM key and Azure key provider; real FIDO2 step-up (PB-08);
- a G14 recovery drill including document registrations;
- full Stage B;
- Argon2id performance on low-end devices.

## 17. Remaining security risks and limitations

1. Sealed confidentiality depends on genuine client code. A compromised server, build or hosting can deliver code that captures
   passphrases (§8).
2. Against a compromised server, Sealed gives confidentiality only: no freshness and no document binding in the client format (§7.3).
3. Sealed content is not malware-scanned by EnterpriseForms; recipients rely on their own endpoint protection. Field content-type rules
   are advisory for Sealed (§9).
4. Sealed passphrase strength is checked only in the uploader's browser; a modified client can seal under a weak passphrase. A weak
   passphrase is open to offline guessing by anyone holding the envelope, including export and migration recipients.
5. A lost Sealed passphrase means permanent loss; no recovery exists, by design.
6. JavaScript memory cannot be reliably erased. A crash during a stream-to-disk download can leave a partial temporary file.
7. Nothing proves at creation that a Sealed envelope decrypts at all: a modified client can upload a well-framed envelope that no
   passphrase opens (no P2 at creation). If replacement versions are later adopted (OD-DS-6 option A′), only possession of the
   registered key is enforced, and a hostile original uploader can register an unrelated key (§7.7).
8. The service sees the exact size of Sealed content and other metadata listed in §7.8.
9. Protected and Secured are server-enforced; a compromised business runtime or Authority runtime can bypass a PIN (§8, §5.9).
10. Theft of both the verifier rows and use of the PIN-protection key allows fast offline PIN guessing (§5.9). Before PRD-3, the key is
    in Vault Transit or the local provider, not Managed HSM. Before PB-08, step-up is synthetic.
11. Human-chosen PINs remain guessable within the allowance (10 per authorized user per document between re-admissions) if poorly
    chosen; a disaster-recovery cutover can reset counters below a block (§5.4).
12. Scan verdicts for Secured and Protected remain business-runtime evidence, not scanner-attested (existing residual risk).
13. Downloaded plaintext and exported copies cannot be recalled. PIN changes stop only future releases and in-progress streams
    (within 5 s).
14. WebAssembly isolation to the sealing worker rests on browser conformance, verified by a runtime probe and tests, not on a guarantee
    (§7.1).
15. The pre-existing nginx header gap (§2) means the web app's declared CSP is not delivered today; Sealed cannot be enabled until it is
    fixed.
16. These designs have had AI reviews only (§13). Independent human cryptographic and security assessment remains a production
    requirement.
