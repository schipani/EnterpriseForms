# G21 — Signed Form Metadata: Design

**Status (2026-12-02): Design corrected after a fresh-context AI review (2026-12-02) and a targeted AI re-review (2026-12-02; §13);
owner-delegated design disposition (C-234): approved as a design; not independent; not implemented; G21 remains OPEN; independent review
PRD-7 outstanding.**

| Item | State |
|---|---|
| Document | **Design for independent review.** Design and documentation only. It is not an implementation, not a contract amendment and not an authorization to implement |
| Authorization | Phase C14 WP6 (`PHASE_C14_WP0_LOCALIZATION_PROPOSAL.md` §3.9, §10, §12; decision C-227); roadmap **RM-3 (approved)**: "G21: design in Phase C14, independent review in PRD-7"; **OD-C14-10 A** (translations do not join the Authority's `PublishedFieldEntry` in C14; G21 read verification is the remedy). Correction round: owner assignment of 2026-12-02 §7 (correct confirmed material design deficiencies within the approved scope; owner-delegated disposition, decision C-234) |
| Implementation | **None.** No code, migration, configuration, test or data change. Nothing in this document is built or verified |
| G21 | **OPEN.** Published labels, translations, form names, option catalogue text, option-list content and relationship labels are **not verified at read time**. This document does not close G21 and makes no claim that the gap is closed |
| Review | Prepared by the implementing assistant (C14 lane L-G21), corrected by the implementing assistant (lane L-G21-FIX) after one fresh-context **AI** design review (§13: 3 Blocking, 7 Material, 10 Minor findings). **Neither is an independent review.** The independent review is PRD-7 |
| Baseline | `main` `919b6394` (C14 integrated, closeout). Every file:line in this document was re-verified against that tree on 2026-12-02. Layout schema versions 1, 2 and 3 are on `main` |

**Identifiers introduced** (prefix `G21-`, unused in the repository at the time of writing): metadata tiers G21-TA..G21-TD; verification
points G21-VP-01..G21-VP-16; threat cases G21-T-01..G21-T-40; tests G21-TS-01..G21-TS-58; recovery tests G21-DR-01..G21-DR-06 (proposed
G14 plan entries); residual risks G21-R-01..G21-R-10; open decisions G21-OD-01..G21-OD-14; pre-existing findings G21-F-01..G21-F-02.

---

## 0. Summary

Form metadata decides what a stored value **means** to the person reading it: the label beside a value, the text of a chosen option, the
name of the form, the title of a related list. Today all of it is read from business PostgreSQL (BusinessDb) without integrity
verification. A hostile BusinessDb administrator — the Level 2 adversary (CLAUDE.md §4K, §4M) — can change that meaning for every record
without writing a single record row, and can add or reactivate a selectable option that an authorized user then submits and the Authority
signs.

What already exists: since Phase C7 M2 the Authority records each newly published version's SHA-256 layout digest and a per-field entry
(type, classification, protection, source label, option snapshot), and search uses only those Authority-held facts. Since C-188 the
Authority also records the business version id of each publication. C13 imports compare the business layout digest with the Authority's.
**Record reads, record writes, exports, history, sharing dialogs, designer reads and every list that shows a form name do not.**

This design closes the gap in four tiers, each anchored in the Authority rather than in BusinessDb:

- **G21-TA — published versions (immutable).** Every business read that uses a published layout hashes the stored canonical bytes and
  compares the digest with the Authority-registered digest for that exact version id. The comparison covers labels, help text, option
  snapshots and every translation in all ten form languages, because they are all inside the layout. The form's version pointer
  (`current_form_version_id`) is checked against the Authority's latest registered publication. The canonical layout bytes are archived by
  the Authority at publication so they can be replayed after a restore. Mismatch fails closed.
- **G21-TB — form identity metadata (mutable).** Form name, description, name source language, `form_definition_translations`, lifecycle
  status and version behaviour form one canonical **identity section**.
- **G21-TC — form catalogue metadata (mutable).** Field definitions, option catalogue rows, repeating-group definitions and relationship
  definitions form further sections of the same per-form manifest.
- **G21-TD — designer working state and organization option lists (mutable).** The form draft and the organization's C2 option lists
  (`option_lists`, `option_list_items`) have their own Authority-held heads, because both feed published or registered state.

For every mutable tier the protocol is **Authority-first** (CROSS_SYSTEM_CONSISTENCY_PROTOCOL.md §3): the business verifies the current rows
against the Authority head **before** any change, sends the small canonical section bodies (never bare digests) in a typed, authorized,
revision-checked command, stages the candidate rows invisibly, and the Authority's compare-and-set advance of the head is the **only commit
point**. The Authority computes the digests, checks the permission matching each changed column and the protection facts it holds, issues
the §4L.1 `RowSignature` HMAC tags for the changed rows, and journals the bodies for replay. After a crash the outcome is read from the
Authority journal and head, never inferred from BusinessDb.

Translations never enter the Authority's `PublishedFieldEntry` (OD-C14-10 A): search approvals keep comparing ids and source-language
labels, so a translation-only publish registers a new layout digest without invalidating any approval.

The enforcement mode is read from the Authority on every verification (an unknown mode is `Enforced`). Organizations created after G21
ships start `Enforced`; organizations that predate G21 move Off → ReportOnly → Enforced after a dual-approved baseline attestation. Until
that sequence completes in an organization and the tests in §9 pass, nothing in this document protects anything.

---

## 1. Scope and normative sources

In scope: published layouts (`form_versions.layout_json`, and the new `canonical_layout_text`) including C14 schema v3 translations and
option snapshots; the version pointer and version behaviour; form names and descriptions and their translations (`form_definitions`,
`form_definition_translations`); field definitions; the option catalogue (`field_options`); repeating-group definitions; relationship
definitions and their display names; form drafts (`form_drafts`); the organization's C2 option lists (`option_lists`, `option_list_items`);
the signed catalogue structure that C14b needs for §4G organization catalogues (§4.10).

Out of scope here: record content (G03, already Authority-anchored); authorization graph (G02); search completeness (G06); confidentiality
of plaintext metadata against a BusinessDb reader (metadata is designer-authored presentation text and is readable by a database reader;
this design protects integrity only; see §2.2 for the confidentiality dependency that does exist).

Normative sources:
- **CLAUDE.md §4L** (keyed integrity, canonical encoding, verification on every security-relevant read, fail closed, no silent re-signing,
  anti-rollback, coverage inventory §4L.1 and §11 #82); **§4M** (business database never authoritative; Authority-anchored state);
  **§4N** (Authority-first commit, fail-closed pending states, status queried rather than assumed); **§4O** ("Form-version metadata and
  authorization graph are independently integrity-protected in their respective registries"); **§4R** (no rollback through restore;
  replayable bodies); **§4T.6** (retain per-row HMAC plus the anchored manifest; a manifest-only scheme needs separate proof and independent
  review); **§4F/§4G** (translations, frozen per version; organization catalogues).
- `trust_authority/CROSS_SYSTEM_CONSISTENCY_PROTOCOL.md` §1 (A5 idempotency and status query, A6 stale proposals) and §3 (immutable
  candidate, Authority CAS as the visibility commit point, cleanup only after checking Authority status).
- `trust_authority/COORDINATED_DISASTER_RECOVERY.md` §1 (zero accepted security-state rollback; hashes alone are insufficient) and §3
  (replayable semantic bodies; quarantine when bodies or bytes are missing).
- **SECURITY_GAP_ASSESSMENT.md** G21 row (P1; production Level 2 blocker; "Design review of an Authority-anchored signed form-version/option
  snapshot … validated on every write and read; or explicit independent risk acceptance. No unreviewed fix."); **docs/PHASE_C5_STATUS.md**
  §11.4 (U11 assessment, severity Medium).
- **PHASE_C14_WP0_LOCALIZATION_PROPOSAL.md** §1, §3.4 (layout v3, NFC, pinned encoder, digest), §3.5 (form-name translations, unsigned),
  §3.9 (G21 obligation), §4, §12, §13.
- **PHASE_C14B_WP0_ORGANIZATION_CATALOGUES_PROPOSAL.md** §3.1 (build-verified global catalogues), §3.3 (C2 option lists as the §4F list
  catalogue), §3.7 (organization-catalogue heads; adopts this document's §4.3.3).
- **FORWARD_ROADMAP_PROPOSAL.md** RM-3; rows C14, C14b, PRD-7.
- `docs/dynamic-forms/row-integrity-format.md` (`DynamicForms/RowHmac/v1` framing and typed encoding, reused in §4.3.2 and §4.3.7).

---

## 2. Current state (stated precisely, `main` `919b6394`)

### 2.1 What the Authority holds today

| Authority record | Since | Content | Used by |
|---|---|---|---|
| `PublishedFormVersion` (`FieldSearchEntities.cs:8`) | C7 M2 (C-67) | organization, form id, version **number**, `LayoutDigest` (SHA-256), `LayoutDigestScheme` = `layout-digest/v1`, field manifest (per field: id, data type, classification, protection mode, source label ≤ 300, option snapshot ids and source labels ≤ 300, repeating flag), layout title snapshot | search approvals and capabilities (`CommandPlanner.FieldSearch.cs`), import approval (`ImportRules.cs:117-118`) |
| `FormVersionPublication` (`FieldSearchEntities.cs:131`) | C-188 (2026-11-24) | the same, plus **`BusinessFormVersionId`** and state Pending/Registered/Abandoned | publication barrier, recovery, import approval and execution (`ImportRules.cs:111-125`) |
| Record header leaf (row-integrity `form_records` schema 2/3) | Stage A | signed `form_definition_id` and `created_form_version_id` of each record | record verification |

The digest is computed only by the business runtime: SHA-256 over the UTF-8 bytes of `FormLayoutCodec.Serialize(FormLayoutCodec.Parse(
storedLayoutJson))` (`FormDesignerHandlers.AuthorityRegistration.cs:76-91`; the same function in `ImportCatalog.cs:96-97`). The column is
`jsonb`, so the stored text is re-canonicalized before hashing. The Authority never sees the layout bytes; it stores the digest it is given
together with the field manifest the business built from the same layout. At publication the Authority does cross-check the manifest's
protection modes against its own `FieldProtectionRequirement` facts and the field-to-form bindings (`CommandPlanner.FieldSearch.cs:141-176`,
protection cross-check at `:164-166`, D-H7 binding at `:226`).

The one-step `RegisterPublishedFormVersion` command (`CommandPlanner.cs:189`, `CommandPlanner.FieldSearch.cs:22-30`) is still accepted by
the Authority. It registers a version by number without `BusinessFormVersionId` and without prepare/resolve. The business runtime no longer
submits it (only the enum member remains, `IAuthorizationAuthorityClient.cs:59`), but the Authority path is open (§4.11.2).

### 2.2 The read-time gap

- **Published layouts are not re-checked on read.** `VerifiedRecordReader.cs:190-221` selects the view and edit versions by version
  behaviour and parses `version.LayoutJson` from BusinessDb (`:221`) for every record surface (view, edit, history, restore, lifecycle,
  documents, upload sessions) without comparing it with the registered digest. The same holds for `CreateFormRecordHandler.cs:180` (new
  records), `ExportGenerationService.cs:582,605` and `ExportJobHandlers.cs:327` (exports), the designer's version comparison
  (`FormDesignerHandlers.VersionComparison.cs:79,104,156,160`) and restore-to-draft (`FormDesignerHandlers.cs:1371-1401`). The only business
  paths that compare the digest with the Authority are C-188 publication recovery and C13 imports.
- **Record responses are re-serialized, designer responses are not.** The complete-record response is built with
  `FormLayoutCodec.SerializePresentation(layout)` (`GetFormRecordHandler.cs:107`), which writes the parsed model without `sourceDigest`
  values (`FormLayout.cs:302-306`). Designer reads still return the raw stored text: the current version through `ToVersion`
  (`FormDesignerHandlers.cs:112`, `:1659`) and the draft as stored (`:113`).
- **The parser is lenient.** It ignores unknown properties and applies defaults for absent ones (for example `FormLayout.cs:176-212`,
  `:578-579`), so many stored texts map to one parsed model and one re-serialization. This is harmless only while every consumer uses the
  parsed model; the correction is to hash stored canonical bytes directly (§4.2.2).
- **Version selection is unverified.** Latest and Hybrid behaviour select `form_definitions.current_form_version_id`; Historical uses the
  signed `created_form_version_id`. The pointer and `form_definitions.version_behavior` are unsigned, so a database administrator can make a
  record render or validate against another (older or newer) version of the same form.
- **Labels from the relational catalogue are unverified.** Record and history responses carry `FieldDisplayName`, `FieldDescription`,
  `FieldClassification` and `OptionDisplayText` from `field_definitions` / `field_options` (`GetFormRecordHandler.cs:87-90`,
  `RecordHistoryHandler.cs:143-145`, `RestorePlanner.cs:169`), which the web client uses as fallbacks in history, sharing and option display
  (`historyModel.ts:84`, `EditShareDialog.tsx:56`, `packages/form-renderer/src/options.ts:113,119`). Exports fall back to them too
  (`ExportRecordSource.cs:169,180`).
- **Option membership on write is unverified.** `CandidateBuilder` validates option keys and availability against the `field_options` rows
  (`CandidateBuilder.cs:533-580`, held-unavailable checks `:733-744`, defaults and ordering `:793-803`; OPT-4G1). A database administrator
  can insert or reactivate an option; an authorized user can then select it and the Authority signs the authorized write (U11).
- **Option lists are unverified templates.** The organization's C2 option lists (`OptionList`, `OptionListItem`, `FormDraft.cs:61-113`) are
  copied into a field's `field_options` on binding and on an explicit sync (`FormDesignerHandlers.cs:1187`); a tampered list item is copied
  in by a legitimate designer action.
- **Form names, descriptions and their translations are unsigned.** `form_definitions.form_definition_name` / `form_definition_description`
  are read on many surfaces (record lists `ListRecordsHandler.cs:68`, `RecordListIndexedEngine.cs:113`, dashboard
  `DashboardSectionHandlers.cs:174`, notifications, sharing and access requests through `FormNameLocalization`, audit explorer
  `AuditExplorerHandlers.cs:248`, security overview `SecurityOverviewHandler.cs:115`, related forms `ChildRecordHandlers.cs:39`,
  `IRecordDisplayDirectory.cs:32`). C14 adds `form_definition_translations` with the same status: **unsigned, no manifest, no Authority
  digest** (C14 design §3.5).
- **Relationship display names are unsigned** (`form_relationship_definitions.relationship_display_name`, returned by
  `GetFormRecordHandler.cs:110`; also snapshotted into published layouts by `SnapshotLabels`, `FormDesignerHandlers.cs:1617`).
- **Drafts are unsigned.** A draft (`form_drafts`) is published as the next registered version; a rewrite of the draft before publication
  becomes authentic published state.
- **Versions not covered by registration.** Versions published before C7 M2 have no Authority record. Versions published between C7 M2 and
  C-188 are registered by **number** only, without the business version id.

Consequence (unchanged from U11, extended by C14): a BusinessDb administrator can relabel a field, an option or a form in any language, swap
translations, replay an older text or point a form at another of its versions, and every reader sees the altered meaning. No access is
granted and search and sharing stay Authority-decided. It is an integrity-of-meaning gap, severity Medium, a production Level 2 blocker
(C5 §11.4).

**Confidentiality dependency (stated, not assumed).** The statement "no confidentiality impact" holds only because of two existing
mechanisms, which G21 depends on and must not weaken:
1. **Amendment A1:** every non-File field created `ApplicationEncrypted` registers a `FieldProtectionRequirement` with the Authority at
   creation (`FormDesignerHandlers.cs:341-349`).
2. **The Authority's protection barrier:** a content candidate whose items contradict an active requirement or release is refused
   (`ContentService.cs:1784-1805`).

The business write path encrypts according to the **unsigned** `field_definitions.field_protection_mode` (`FieldValueCodec.cs:118`). A
tampered `Standard` mode on a required-encrypted field therefore produces a plaintext candidate that the barrier refuses (availability, not
confidentiality). A field created `Standard` and tampered to `ApplicationEncrypted` produces ciphertext the Authority does not require
(harmless). File-field protection does not depend on that column at all: document versions are always encrypted
(`DocumentProcessingService.cs:240-248`; "Documents are always encrypted and never released", `FormDesignerHandlers.cs:341-342`). Under
G21 the `fields` section additionally verifies `field_protection_mode` before every write (G21-VP-05), and the Authority refuses a `fields`
body that contradicts an active requirement (§4.3.3).

### 2.3 Trust assumptions

- The Level 2 adversary controls BusinessDb (read and write, including the business schema owner) but not the Authority, its database, its
  journal and archive, its signing keys or the business runtime process (§4M).
- After this correction the Authority computes every metadata section digest from the bodies it receives and archives the canonical layout
  bytes it registers. A compromised business runtime can still submit a false body or false layout for an action its caller is authorized
  to perform, and can skip verification. That is outside the Level 2 threat model (G21-R-01), but every registered body and layout is now
  journaled or archived by the Authority as evidence.

---

## 3. What must be integrity-protected

| Metadata | Where it lives | Mutability | Tier | Anchor |
|---|---|---|---|---|
| Published layout: title, sections, field labels, help text, placeholders, validation rules, conditional rules, dependencies, defaults, grid placement, protection snapshot, related-list labels | `form_versions.canonical_layout_text` (new, §4.2.2) | immutable | G21-TA | registered layout digest; canonical bytes archived |
| Option snapshots in a published layout (ids, keys, labels, order, active flag) | inside the layout | immutable | G21-TA | registered layout digest |
| Layout v3 translations in all ten languages (`titleTranslations`, section/field/related-list `translations`, option snapshot `translations`, `sourceLanguage`) | inside the layout | immutable | G21-TA | registered layout digest |
| Version identity: version id, form id, version number, schema version | `form_versions` columns | immutable | G21-TA | `FormVersionPublication` (id, number, digest) and `RowSignature` |
| Current version pointer | `form_definitions.current_form_version_id` | changes on publish | G21-TA | latest Registered `FormVersionPublication` |
| Form name, description, name source language, lifecycle status, version behaviour, name-translations revision | `form_definitions` | mutable | G21-TB | identity section digest and `RowSignature` |
| Form-name translations (active rows: language, name, description) | `form_definition_translations` | mutable (soft removal) | G21-TB | identity section digest and `RowSignature` |
| Field definitions: key, display name, description, data type, classification, protection mode, option selection mode, option list id, group, lifecycle | `field_definitions` | mutable | G21-TC | fields section digest and `RowSignature` |
| Option catalogue: id, field, key, display text, sort order, active flag, option list item id | `field_options` | mutable | G21-TC | options section digest and `RowSignature` |
| Repeating-group definitions: key, lifecycle | `group_definitions` | mutable | G21-TC | groups section digest and `RowSignature` |
| Relationship definitions hosted by the form: key, display name, child form id, minimum/maximum, lifecycle | `form_relationship_definitions` | mutable | G21-TC | relationships section digest and `RowSignature` |
| Form draft: canonical draft layout, based-on version, draft revision | `form_drafts` (`canonical_draft_layout_text`, new) | mutable | G21-TD | Authority draft head (§4.9) and `RowSignature` |
| Organization option lists: list name, description, lifecycle; items (id, key, display text, sort order, active flag) | `option_lists`, `option_list_items` | mutable | G21-TD | Authority option-list head per list (§4.12) and `RowSignature` |
| Organization catalogues and option-availability policies (§4G), list dependencies, organization defaults | C14b tables | mutable | C14b | per catalogue head (C14b §3.7; §4.10 here) |
| Global reference catalogues (regions, countries, divisions, time zones, languages, presets, global lists) | C14b global tables | release-only | C14b | digests compiled into the signed build (C14b §3.1; §4.10 here) |

Not covered: `sourceDigest` values (designer metadata inside the layout; covered incidentally by the layout digest once published, and by
the draft head while in a draft).

---

## 4. Design

### 4.1 Principles

1. **The Authority is the anchor, not BusinessDb.** No verification compares business rows with digests or signatures stored only in
   BusinessDb.
2. **Verify before use and before change.** Metadata is verified before it is rendered, projected, used to validate a write, exported,
   compared, or used as the basis of a metadata change. A surface never falls back to unverified metadata.
3. **Authority-first changes; the outcome comes from the Authority.** The Authority's head CAS is the only commit point of a metadata change.
   Recovery reads the Authority's status of the operation; it never infers a commit outcome from what BusinessDb rows look like (CONS A5).
4. **Fail closed, never repair.** A mismatch denies the operation (or withholds the text on a list surface), reports a security incident to
   an independent intake, and is never resolved by recomputing and re-registering the current BusinessDb state (§4L.6).
5. **Bodies, not bare digests.** Mutable-tier commands carry small canonical section bodies; the Authority computes digests, checks
   permissions per changed column and its own protection facts, and journals the bodies. Layout bytes are archived by the Authority.
6. **Ids, not text, carry meaning for security.** Nothing in this design makes a label an identifier. Search approvals keep binding to ids
   and source-language labels already held by the Authority (OD-C14-10 A).
7. **Reuse.** Tier A reuses `layout-digest/v1` and the C-188 publication registration. The mutable tiers reuse the CONS §3 candidate shape
   already adopted by C14b §3.7, the RowHmac v1 framing, the Authority journal and its independent archive (`ISecurityEventArchive`), and
   the existing incident triage store as a projection.
8. **No signing oracle.** The Authority issues a `RowSignature` only inside a typed metadata command, over canonical bytes it encodes itself
   from the validated body, for rows that command changes. There is no "register this digest" or "sign these bytes" endpoint.

### 4.2 G21-TA — published versions

#### 4.2.1 Registration

Publishing keeps the C-188 prepare/resolve registration with these G21 changes:

- The prepare request carries the **canonical layout bytes** (§4.2.2), the layout schema version, and the field manifest. The Authority
  computes the SHA-256 digest itself (it no longer trusts a business-computed digest), appends the bytes create-only to its independent
  archive (`ISecurityEventArchive`, stream `form-layouts`, keyed by organization and an Authority-assigned layout sequence) **before** the
  prepare commits, and stores digest, byte length, schema version and archive receipt with the publication. The journal row holds the
  digest and receipt, not the bytes.
- The Authority issues the `RowSignature` of the `form_versions` row (§4.3.7) from the prepared values.
- The prepare names the **Authority draft head revision** it publishes from (§4.9); the Authority refuses the prepare if the draft head has
  advanced.
- The prepare carries the expected **form metadata revision**; the Authority refuses it if the head has advanced (the snapshot of catalogue
  labels in the layout was built from the verified sections of that revision).
- The field manifest remains business-derived from the layout (the Authority does not parse layouts; G21-OD-10 remainder). The existing
  protection and binding cross-checks stay.

Translations and option-snapshot translations are inside the canonical bytes and therefore inside the digest; they are **not** added to the
field manifest (OD-C14-10 A, §4.5).

**Open item B1-C191 (under verification).** The implemented C-188/C-191 publication resolution decides `Abandoned` from the business
coordinator's observation that the staged version is absent from BusinessDb, attested with a dedicated key
(`FormPublicationAbandonmentAttestor.cs:7-16`). The attestation certifies what the coordinator observed in BusinessDb; whether a hostile
BusinessDb administrator can steer that observation is being verified separately by the orchestrator. G21 requires that a publication's
outcome, like every metadata change in §4.3.3, is decided from the Authority's journal only. If the verification confirms the exposure, the
publication protocol must be brought to the §4.3.3 shape (the Authority's commit of the publication as the only commit point; the business
finalizes from the committed operation) **before** G21-TA may be reported as enforced. Recorded for PRD-7 as pre-existing finding
G21-F-02; no code is changed by this document.

#### 4.2.2 Canonical serialization and stored canonical bytes

`layout-digest/v1` is SHA-256 over the UTF-8 bytes of the canonical serialization of a layout model. The canonical serialization contains
only ASCII (every non-ASCII code point is escaped), so its UTF-8 bytes equal its characters.

- **Stored canonical bytes are mandatory** (G21-OD-04 resolved). `form_versions.canonical_layout_text` (`text`, NOT NULL after backfill)
  holds the exact canonical bytes registered at publication. Verification hashes these bytes directly; it never parses and re-serializes
  the `jsonb` column. The `jsonb` column stays for existing SQL use and is never used for display, validation or verification once G21 is
  enforced (G21-TS-35 source scan). Backfill for existing versions happens only inside the baseline ceremony (§6), and only with bytes whose
  digest equals the registered digest or that are attested.
- **Frozen encoder, not the runtime default.** Today the codec sets `Encoder = JavaScriptEncoder.Default` (`FormLayout.cs:137`): a runtime
  instance whose behaviour a .NET upgrade may change. G21 replaces it with a repository-owned encoder (`LayoutDigestV1Encoder`) whose
  escaping table is written down in `docs/dynamic-forms/layout-digest-format.md`: which code points are escaped, the `\uXXXX` form and hex
  digit case, the two-character escapes, and surrogate pairs. The table is derived from, and vector-tested against, the bytes .NET 10's
  `JavaScriptEncoder.Default` produces today, so every registered digest stays valid; after that it no longer depends on the runtime.
  G21-TS-01 then proves equality with recorded historical bytes rather than merely detecting a change.
- **Fixed point at publication.** Before registration the publish path checks `Serialize(Parse(bytes)) == bytes` for the canonical bytes it
  is about to register, so the registered bytes and the model every consumer parses from them correspond one to one.
- **Strict parsing of stored canonical bytes (new obligation).** The reader for `canonical_layout_text` refuses unknown properties, duplicate
  keys, invalid ids and out-of-range values instead of ignoring or defaulting them (today's parser is lenient, §2.2). Canonical bytes contain
  only properties the serializer writes, so strictness changes nothing for genuine versions; a regression test over every stored v1, v2 and
  v3 layout in each environment (G21-TS-02, run as part of the §6 inventory) must pass before strictness is enabled, so byte stability is not
  broken. Designer input keeps its own validating parser (`ParseInput`).
- **Deterministic maps.** Translation maps and option-translation maps serialize with ordinal-sorted keys (C14 §3.4).
- **Unicode.** Every text is NFC before it is stored (C14 §3.4). The strict reader **refuses** stored text that is not NFC or contains
  bidirectional controls or disallowed format characters rather than normalizing it, so a canonically equivalent substitution is a refusal.
  The digest is computed over the stored bytes exactly; verification never normalizes.
- **Size caps (G21-OD-07 resolved, reconciled).** The existing input limit stays: at most 1,000,000 characters of layout JSON
  (`FormLayout.cs:169`). Canonical escaping expands every non-ASCII UTF-16 code unit to six bytes, so a 1,000,000-character input can
  produce up to about 6,000,000 canonical bytes. The binding cap is therefore stated on canonical bytes: **at most 6,291,456 bytes (6 MiB)
  of canonical layout**, checked at draft save and at publication (`LAYOUT_TOO_LARGE`). The Authority enforces the same cap on the bytes it
  receives. Versions already registered are never truncated or refused retroactively; their registered byte length bounds verification. The
  §7 budget is sized for this worst case and for typical Arabic, Devanagari and Han layouts, whose canonical form is roughly six times their
  character count.
- **Scheme evolution.** See §4.13.

#### 4.2.3 Read-time verification of a version

For every published version a business operation uses:

1. Obtain the expected registration for the **version id** from the Authority: `(state, formVersionNumber, layoutDigest, scheme,
   layoutSchemaVersion, canonicalByteLength, provenance)` together with the organization's **enforcement mode** (§4.11). For record
   operations it is returned with the existing `VerifyRecordProjection` call (the business passes the version ids it selected; no extra
   round trip). Elsewhere `GetFormMetadataVerification` returns registrations for a set of version ids.
2. Require: state `Registered`; organization, form id and number equal to the stored row; scheme known; byte length equal; SHA-256 of
   `canonical_layout_text` equal to the registered digest (constant-time comparison).
3. Only then parse strictly (or take the cached parse for that digest, §4.8) and use the layout.

A version whose publication is `Pending` is reported as pending (retryable, no incident, §4.3.5). A version with no registration fails
closed as unregistered (§6 handles legacy versions before enforcement).

#### 4.2.4 Responses built from verified bytes

Every response that carries a layout is serialized from the verified model, never from the stored `jsonb` text. Record responses already
use `SerializePresentation` (`GetFormRecordHandler.cs:107`); under G21 the model it serializes is the one parsed from the verified canonical
bytes. `SerializePresentation` strips `sourceDigest` values (`FormLayout.cs:302-306`), so presentation bytes are deliberately **not** the
canonical bytes; the requirement is "serialized from the verified model" (G21-TS-29). Designer reads (`FormDesignerHandlers.cs:112`, `:1659`)
change from the raw stored text to the verified canonical bytes (current version) and to the verified draft bytes (§4.9). Projection (§4H)
happens **after** verification and is unchanged: translations travel with their elements and are removed with them.

#### 4.2.5 Version pointer and behaviour

- Historical: the version id comes from the signed record header (`created_form_version_id`); §4.2.3 verifies it.
- Latest and Hybrid: the business's `current_form_version_id` must equal the `BusinessFormVersionId` of the Authority's latest `Registered`
  publication of the form. If the latest publication is pending and its id equals the pointer, the read is pending (retryable). Any other
  difference fails closed (`FORM_VERSION_POINTER_MISMATCH`). Because the one-step registration path is retired (§4.11.2), the latest
  `Registered` publication always carries a business version id.
- `version_behavior` is part of the identity section (G21-TB), so a changed behaviour is detected before the layout is selected.

### 4.3 G21-TB and G21-TC — the form metadata manifest

#### 4.3.1 Structure

Each form has one Authority-held **form metadata head**: `(organization, form id, metadata revision, committed operation id, section
digests, provenance)`, with five sections:

| Section | Rows (business) | Canonical content per row |
|---|---|---|
| `identity` | the `form_definitions` row; active `form_definition_translations` rows | form id, organization id, name, description (or null), name source language, lifecycle status, version behaviour, name-translations revision; per active translation (sorted by language code, ordinal): language code, translated name, translated description (or null), source digest |
| `fields` | `field_definitions` of the form | field id, key, display name, description, data type, classification, protection mode, option selection mode, option list id (or null), group id (or null), lifecycle |
| `options` | `field_options` of the form's fields | option id, field id, key, display text, sort order, active flag, option list item id (or null) |
| `groups` | `group_definitions` of the form | group id, key, lifecycle |
| `relationships` | `form_relationship_definitions` whose parent is the form | relationship id, key, display name, child form id, minimum and maximum count, lifecycle |

Rows in each section are ordered by primary key (UUID byte order). Soft-removed translation rows are excluded (their removal is a change of
the section). Audit columns (`created_on`, `modified_by_user_id`, …) are excluded: they describe history, not meaning, and are covered by the
audit stream. The section split lets a list surface verify only the `identity` section without loading field and option rows (§7).

The Authority also holds the **current canonical body of every section** (`form_metadata_section_bodies`, §5) and the journal of every
committed body; this is what makes replay (§4.14), per-column permission checks and semantic validation (§4.3.3) possible.

#### 4.3.2 Canonical encoding (`form-metadata/v1`)

Each row is encoded with the RowHmac v1 framing of `docs/dynamic-forms/row-integrity-format.md` §2 (domain string, schema version, key
version, `entity_kind` = the canonical table name, organization id, primary key, row revision, registered columns with typed tags). The
section digest covers each row's canonical bytes **and its stored `RowSignature` tag**:

```
section_digest = SHA-256(
     "EnterpriseForms/FormMetadata/v1/" || section_name || 0x00
  || UUID16(organization_id) || UUID16(form_definition_id)
  || UInt32BE(row_count)
  || for each row in primary-key order:
       UInt32BE(len(row_canonical_bytes)) || row_canonical_bytes || row_signature (32 bytes) )
```

Rules:
- **No normalization on read.** RowHmac v1 normalizes text to NFC before encoding (row-integrity-format.md §3.5). The metadata encoder
  therefore first **refuses** any stored text that is not already NFC, or that contains bidirectional controls or disallowed format
  characters, so a canonically equivalent rewrite is a refusal and never verifies (G21-T-17).
- **Both sides use one encoder.** The Authority computes the digest from the bodies it receives (§4.3.3); the business recomputes it from
  stored rows at read time. Both use the same pure encoding library, pinned by shared cross-language vectors (G21-TS-03).
- **Why the tag is inside the digest.** The digest is unkeyed and anchored in the Authority; including the tag means a matching section
  digest establishes that every stored tag is exactly the tag the Authority issued for exactly those bytes (§4.3.7).

The column list and order for each section and each signed schema, with cross-language test vectors (Latin, French accents, Arabic,
Devanagari with ZWJ/ZWNJ, Han, empty versus null description), are fixed in `docs/dynamic-forms/form-metadata-format.md`, written with the
implementation.

#### 4.3.3 Changing metadata: verify, prepare, stage, commit, finalize

Every business operation that changes a covered row (create form, rename, edit description, change name source language, `PUT
/name-translations`, change version behaviour, archive or delete, add or edit a field, add, rename, reorder, deactivate or reactivate an
option, sync options from a list, create or edit a group or relationship definition) follows the Authority-first shape of
CROSS_SYSTEM_CONSISTENCY_PROTOCOL.md §3, under a per-form metadata lock in BusinessDb:

0. **Verify before change (resolves B2).** Read the form's head from the Authority (with the enforcement mode). If the form has no head, see
   §4.3.6. Otherwise load the current rows of every section the change touches, encode them and compare each section with the head. A
   mismatch refuses the change with `FORM_METADATA_INTEGRITY_FAILED` (423) and reports an incident (§4.7). This step applies in **every**
   mode in which a head exists, including ReportOnly: a change is never built on unverified rows. If the head names a committed operation
   that BusinessDb has not finalized, the change returns `FORM_METADATA_PENDING` and finalization runs first (§4.3.5).
1. **Build the candidate.** Construct the post-change canonical section bodies **only** from the verified rows plus the validated request.
2. **`PrepareFormMetadataChange`** to the Authority: operation id, idempotency key bound to the canonical request digest, form id,
   **expected metadata revision**, change kind, and the complete canonical bodies of the affected sections (small: names, translations,
   option rows, field rows). The Authority, at its current authorization revision:
   - recomputes the post-change section digests itself and compares the request's pre-change view with the bodies it holds (a business that
     verified in step 0 sends a consistent candidate; anything else is refused as `FORM_METADATA_STALE`);
   - **derives the changed columns** by comparing the candidate bodies with its current bodies, and requires the permission registered for
     each changed column class (§5 permission map): design on the form for names, descriptions, translations, fields, options, groups and
     relationships; design on **both** the parent and the child form for a relationship (as the business requires today,
     `FormDesignerHandlers.cs:1416-1417`); the form-publish permission for `version_behavior`; the form-archive permission for
     `lifecycle_status` changes. The Authority models only `design_form` today; until it models publish and archive permissions the map
     resolves them to `design_form`, which equals today's business behaviour (`FormDesignerHandlers.VersionBehavior.cs:37` checks design
     only). The CLAUDE.md §4B requirement of an explicit publish permission for version behaviour is therefore not met today, independently
     of G21; it is recorded as pre-existing finding G21-F-01 and the map makes it enforceable at the Authority as soon as the permissions
     exist;
   - refuses a `fields` body whose protection mode contradicts an active `FieldProtectionRequirement` or release (the same facts as
     `CommandPlanner.FieldSearch.cs:164-166`), and a field id bound to another form (D-H7 binding, `:226`);
   - refuses if the expected revision is stale or another change of the form is prepared and unexpired (`FORM_METADATA_PENDING`);
   - encodes the changed rows itself and issues their `RowSignature` tags bound to the operation id (§4.3.7);
   - journals the prepare (bodies, digests, tags) in its security journal; the journal body is archived independently (G14 item 2).
   The change is now `Prepared` with a bounded expiry (proposed 10 minutes). Nothing visible has changed.
3. **Stage.** The business writes the candidate rows, with their tags, to a staging table keyed by operation id
   (`form_metadata_change_candidates`, §5). Staged rows are invisible to every read; live tables are unchanged.
4. **`CommitFormMetadataChange`** (operation id). The Authority re-checks the actor's current permission at its current authorization
   revision, the expected head revision and the expiry, then in one Authority transaction advances the head to `(revision + 1, committed
   operation id, new section digests)`, records `Registered`, replaces the current section bodies, and writes journal and outbox entries.
   **This CAS is the only commit point.** A timed-out commit is never assumed to have failed: the business queries the operation status
   (CONS A5).
5. **Finalize.** Under the per-form lock the business applies the staged candidate to the live tables, verifies that the resulting sections
   equal the committed digests, records the finalized operation id, and writes the business audit envelope and outbox, in one BusinessDb
   transaction. A read that finds the head's committed operation not yet finalized returns `FORM_METADATA_PENDING` (retryable, no incident)
   and enqueues finalization.

**Recovery.** For every operation it prepared, the business asks the Authority for the operation's status and acts on that answer only:

| Authority status | Business action |
|---|---|
| `Registered` (committed) | finalize from the staged candidate; if the staged rows are missing or do not hash to the committed digests, the form becomes `RecoveryBlocked` (§4.3.5) |
| `Prepared`, unexpired | commit if the staged candidate is complete and hashes to the prepared digests; otherwise ask the Authority to abandon it |
| `Prepared`, expired, or `Abandoned` | the Authority has abandoned it (an expired prepare is abandoned by the Authority, never by the business); delete the staged candidate after the status check (CONS §3 step 5) |

Only one decision ever looks at BusinessDb rows: an unexpired `Prepared` change may be committed or abandoned based on whether its staged
rows are complete and hash to the prepared digests. That is harmless, because both outcomes precede the commit point and the commit rechecks
permission at the Authority. **No post-commit outcome is ever derived from BusinessDb:** no committed change is ever resolved as abandoned,
and nothing is registered, on the basis of BusinessDb rows; after the commit, rows are only verified against the committed digests (re-review
m-5). A hostile administrator who reverts a committed but unfinalized change, or who forges rows for a change that never committed,
produces a mismatch against the Authority head and a fail-closed state, never a registered or abandoned outcome of the administrator's
choosing (G21-T-30, G21-T-31). The earlier statement that "a wrong
resolution can only make reads fail closed" is withdrawn; it was false for `Abandoned` (G21-OD-03).

Concurrency: the Authority revision CAS serializes metadata changes per form. The business keeps its own optimistic tokens
(`form_definition_revision`, `name_translations_revision`, `draft_revision`, field and option revisions); the Authority revision is an
additional precondition, not a replacement.

#### 4.3.4 Reading metadata

1. Obtain the form's committed head (with committed operation id, provenance and enforcement mode) from the Authority: with
   `VerifyRecordProjection` for record reads; through `GetFormMetadataVerification` (batched, read-only) for list surfaces.
2. If the head's committed operation is not finalized in BusinessDb, the read is pending (§4.3.5).
3. Load the rows of the sections the operation needs (record reads already load fields, options and groups, `VerifiedRecordReader.cs:202-
   204`; translations and relationships are added), refuse non-NFC text, encode, hash, compare per section.
4. Only verified rows are used; a mismatch fails closed (§4.7).

#### 4.3.5 Pending and blocked states

- **Who drives recovery.** The business publication and metadata reconciliation worker (the existing C-188 recovery pattern) scans
  operations it prepared that are not finalized or not ended, and every read that observes an unfinalized committed operation enqueues it.
  The worker acts on Authority status only (§4.3.3).
- **Bounded pending duration.** A `Prepared` change expires at the Authority after the bounded expiry and is then abandoned there. A
  committed but unfinalized change is expected to finalize within seconds; one that remains unfinalized for more than a configured bound
  (proposed 5 minutes) raises an operational alert. Pending reads are retryable (409 `FORM_METADATA_PENDING`) and do not record an
  incident.
- **`RecoveryBlocked`.** A form whose committed change cannot be finalized because the staged candidate is missing or altered, or whose live
  rows mismatch the head while no change is pending, is quarantined: record and designer operations return 423
  `FORM_METADATA_INTEGRITY_FAILED`, lists withhold its name, and an incident is reported.
- **Repair.** Only by the replay command of §4.14 (`ReplayFormMetadata`), which materializes the Authority's journaled committed bodies and
  tags; it requires two distinct security operators with step-up (the §4J dual-approval pattern), records the evidence (head revision,
  journal body digests, archive receipts) and is audited. It never registers the current BusinessDb rows, never re-signs them and never
  advances the head. If a journaled body is missing from both the Authority journal and the archive, the form stays quarantined.

#### 4.3.6 Head lifecycle and bootstrap

- **Creation.** A new form's head is created **atomically with the Authority's `FormDefinition` resource registration** (the existing
  `RegisterFormDefinition` command, `FormDesignerHandlers.cs:190-196`, gains the initial identity body and empty field, option, group and
  relationship sections), from the creation request only, with provenance `Command` (named `Registered` before the re-review; renamed to
  the shared vocabulary of §4.10, X-1). The business stages the initial rows and finalizes
  them like any other change.
- **Forms without a head.** Under `Enforced`, a metadata change on a form without a head is refused (`FORM_METADATA_BASELINE_REQUIRED`,
  423), and reads fail closed. Under `Off` or `ReportOnly` (organizations that predate G21, before their baseline), changes to such legacy
  forms keep the pre-G21 path; **no head is ever created from unattested rows** outside the dual-approved baseline ceremony (§6). As soon as
  a form has a head, step 0 of §4.3.3 applies in every mode.
- **Deletion.** A deleted form keeps its head and history (lifecycle `Deleted` in the identity section); heads are never removed while any
  version, record or journal entry refers to the form.

#### 4.3.7 `RowSignature` on metadata rows (G21-OD-01 resolved: adopted)

CLAUDE.md §4L.1 lists `FormDefinitions`, `FormVersions`, `FieldDefinitions`, option and translation rows and `FormDrafts` (where
security-impacting) as mandatory `RowSignature` entities, and §4T.6 requires retaining per-row HMAC together with the anchored manifest. G21
therefore **adopts** `RowSignature` (`row_signature`, `row_signature_key_version`, `row_signature_schema_version`, `row_revision`, with the
§4L.1 constraints) on `form_versions`, `form_definitions`, `form_definition_translations`, `field_definitions`, `field_options`,
`group_definitions`, `form_relationship_definitions`, `form_drafts`, `option_lists` and `option_list_items`, as **defence in depth verified in
addition to the Authority anchor**, never instead of it.

- **Issued only by the Authority, only inside typed commands.** Tags are issued by the Authority's `IIntegrityMacProvider` inside
  `PrepareFormMetadataChange`, `PrepareFormVersionPublication`, `RegisterFormDraftRevision`, `PrepareOptionListChange`,
  `RegisterFormDefinition` and `ReplayFormMetadata`, over canonical RowHmac v1 bytes the Authority encodes from the validated body (never
  caller-supplied canonical bytes, row-integrity-format.md §5), for rows the command changes. Each signed schema includes the
  `metadata_change_operation_id` column, so a tag issued for an abandoned prepare can never verify as part of a committed state. There is no
  generic sign or verify endpoint.
- **Key.** The organization's existing row-integrity key family (purpose `row-integrity-v1`, row-integrity-format.md §4) with domain
  separation by `entity_kind`. No new key purpose and no key in BusinessDb.
- **Verification on every read.** The section digest (§4.3.2) covers each row's canonical bytes and stored tag and is anchored in the
  Authority, so a match establishes that each stored tag equals the tag the Authority issued for exactly those bytes. Because HMAC is
  deterministic, this is the same assurance the content path obtains from its expected-signature comparison (`ContentService.cs:1443`)
  before its provider call. The provider **recomputation** (`ContentService.cs:1451` analogue) is performed by the Authority where the
  anchor is not the source of truth or is under question: on baseline attestation, on replay after restore (restored rows are checked against
  their tags before comparison with the journal), in a scheduled full sweep of every form (detects tampering on forms nobody reads), before
  key-rotation re-signing, and on operator demand. Per-read provider calls are not made: under Azure Managed HSM each is a network
  operation, and §4L.3 forbids per-row HSM requests where a batch or equivalent check gives the same assurance. This trade-off is recorded for
  PRD-7 (G21-OD-13).
- **What HMAC adds beyond the anchor.** It keeps each row self-verifying when the head is unavailable for investigation, during baseline,
  replay and sweeps; it binds each row to its table, organization, primary key, revision and operation, so a row moved between forms or
  organizations fails even before the section comparison; and it satisfies §4L.1 and §4T.6 without a manifest-only deviation.
- **Rotation.** See §4.13.

### 4.4 `form_definition_translations`

The table (C14 §3.5) is covered as part of the `identity` section rather than by a separate manifest, because every surface that shows a
form name needs the whole identity (name, source language, translations) to apply the §4F fallback chain, and a partial set would itself be
a substitution channel (deleting the `fr` row makes the English name appear). Each row also carries a `RowSignature` (§4.3.7).
Consequences:

- Insert, update, soft removal and undelete (clearing `translation_removed_on`) of any row change the identity digest and are detected.
- Moving a row to another form or organization (changing `form_definition_id` or `tenant_id`) fails its `RowSignature` binding and removes it
  from one form's section while adding it to another's; both mismatch.
- Replaying an older set of rows (a restored backup) mismatches the current Authority head, whose revision is monotonic.
- The `PUT /name-translations` handler (one transaction, aggregate ETag, C14 §3.5) becomes one metadata change (§4.3.3).
- Responses keep returning `formNameTranslations` only where the form name is authorized (C14 §3.5); verification happens before that
  projection and never adds data to a response.

### 4.5 Translation-only publishes and search approvals

- A translation-only change of a draft changes the canonical layout and therefore the registered digest of the next version. The field
  manifest sent at prepare contains ids, types, classification, protection, **source-language** labels and option snapshot ids with
  **source-language** labels only — unchanged. `PlanRegistrationAsync` compares entries with `SameApprovedEntry`, finds them equal and
  carries each Active approval over to the new version number and digest (`CommandPlanner.FieldSearch.cs:266-273`). No approval is
  invalidated. G21 keeps this: translations are verified through the layout digest at read time, never through the field manifest.
- A change of `sourceLanguage` that also changes a source label changes the entry and invalidates the affected approval, as any label change
  does today.
- Metadata changes (G21-TB/TC/TD) are a separate Authority registry. They never read or change field search approvals. A rename of a form or
  an edit of its name translations has no effect on search. An option catalogue change does not affect search either, which uses the
  registered option snapshot (C7 M2).
- Required tests: G21-TS-20 (translation-only publish keeps every Active approval and the carried approval binds the new digest),
  G21-TS-21 (form-name translation change leaves approvals and capabilities unchanged).

### 4.6 Verification points in the business runtime

| ID | Operation | Code location (`main` `919b6394`) | Verifies |
|---|---|---|---|
| G21-VP-01 | Record view and edit read (also history, restore, lifecycle, documents, upload sessions, related-form child reads, which use the reader) | `VerifiedRecordReader.cs:190-221` | view and edit versions (TA), pointer for Latest/Hybrid, identity, fields, options, groups, relationships (TB/TC) |
| G21-VP-02 | Record response projection | `GetFormRecordHandler.cs:87-110` | response built from the verified layout model and verified catalogue rows only (§4.2.4) |
| G21-VP-03 | Record history and restore planning | `RecordHistoryHandler.cs:143-145`, `RestorePlanner.cs:169` | labels from the verified version snapshot; catalogue fallback only from verified rows |
| G21-VP-04 | Record create | `CreateFormRecordHandler.cs:180` | current version (TA, pointer), fields/options/groups (TC) before `CandidateBuilder` |
| G21-VP-05 | Record edit, shared contributor edit, restore write | `CandidateBuilder` callers (`CandidateBuilder.cs:533-580`, `:733-744`, `:793-803`) | edit version (TA), field types and protection modes from the verified `fields` section, option membership and availability from the verified `options` section; the metadata revision is bound into the content commit (§4.9) |
| G21-VP-06 | Export generation and job planning | `ExportGenerationService.cs:582,605`, `ExportJobHandlers.cs:327`, `ExportRecordSource.cs:169,180` | versions (TA) and fallback labels (TC); the export manifest records the verified layout digest |
| G21-VP-07 | Import planning and execution | `ImportCatalog.cs:96-118` | already compares the layout digest with the Authority at approval and execution (C13 §3.5); G21 adds TB/TC, binds the metadata revision into the execution commit, and switches to the shared verifier |
| G21-VP-08 | Record lists and indexed list engine | `ListRecordsHandler.cs:68`, `RecordListIndexedEngine.cs:113` | identity section per form shown (batched) |
| G21-VP-09 | Dashboard, notifications, tasks, sharing ("my access", access requests), audit explorer and security overview targets, related-form child names | `DashboardSectionHandlers.cs:174`, `NotificationHandlers.cs:49` and `MyAccessHandlers.cs:23` and `AccessRequestHandlers.cs:746` (all through `FormNameLocalization`), `AuditExplorerHandlers.cs:248`, `SecurityOverviewHandler.cs:115`, `ChildRecordHandlers.cs:39`, `IRecordDisplayDirectory.cs:32` | identity section per form shown |
| G21-VP-10 | Form catalogue and designer lists; form definition reads | FormDefinitions/FormDesigner handlers | identity (all callers), fields/options/groups/relationships (designers) |
| G21-VP-11 | Publish: draft verification, snapshot of catalogue labels and options, `NO_DRAFT_CHANGES` comparison, publish impact | `FormDesignerHandlers.cs:1278-1334` (`NO_DRAFT_CHANGES` at `:1324`), `SnapshotLabels` (`:1617`) | draft (TD) and TC sections before the snapshot is built; current version (TA) before comparison |
| G21-VP-12 | Version history, comparison and restore-to-draft | `FormDesignerHandlers.VersionComparison.cs:79-160`, `FormDesignerHandlers.cs:1371-1401` | each published version compared or restored (TA); the draft (TD) |
| G21-VP-13 | Search builder labels | `FieldSearchHandler.cs:73` | already Authority-sourced; unchanged |
| G21-VP-14 | Background jobs that read metadata (export, import, notification fan-out) | worker handlers | the same checks as their interactive counterparts; no job-only bypass |
| G21-VP-15 | Designer reads of the current version and the draft | `FormDesignerHandlers.cs:112-113`, `ToVersion` `:1659` | current version (TA) and draft (TD); responses built from verified bytes (§4.2.4) |
| G21-VP-16 | Option lists and option sync | `OptionListHandlers.cs:24-182`, `FormDesignerHandlers.cs:1187` | the option-list head (TD) before a list is shown, edited or synced into a field (§4.12) |

Verification lives in one shared FormDefinitions public port (for example `IVerifiedFormMetadataReader`), so every feature consumes the same
implementation (ADR-ARCH-001; no feature-local re-implementation).

### 4.7 Fail-closed behaviour and incident reporting

| Condition | Record read or write, export, import, publish, designer | List surface (name only) | Incident |
|---|---|---|---|
| Layout digest mismatch; unknown scheme; parse or encoding refusal (incl. non-NFC) | 423 `FORM_METADATA_INTEGRITY_FAILED`; nothing rendered or written | n/a | `ConfirmedIntegrityMismatch` |
| Version unregistered (Enforced) | 423 `FORM_VERSION_NOT_REGISTERED` | n/a | `ConfirmedIntegrityMismatch` (after §6 baseline; none before) |
| Version or metadata change pending, or committed but not finalized | 409 `FORM_METADATA_PENDING`, retryable | name withheld for that item, marked pending | none |
| Form without a head (Enforced) | 423 `FORM_METADATA_BASELINE_REQUIRED` | name withheld | `ConfirmedIntegrityMismatch` |
| Version pointer differs from the latest registered publication | 423 `FORM_VERSION_POINTER_MISMATCH` | n/a | `ConfirmedIntegrityMismatch` |
| Section digest mismatch | 423 `FORM_METADATA_INTEGRITY_FAILED` | item shown without its name and description: a neutral placeholder ("Form name unavailable") and an integrity marker; the item's id and record data follow their own checks | `ConfirmedIntegrityMismatch` |
| Metadata head advanced between validation and content commit | 409 `FORM_METADATA_CHANGED`, retryable after revalidation | n/a | none |
| Authority unavailable | 503 `AUTHORITY_UNAVAILABLE` (record reads already require the Authority) | names withheld, page still served if its own data verified | `VerificationServiceUnavailable` |
| `RecoveryBlocked` | 423 `FORM_METADATA_INTEGRITY_FAILED` until replay (§4.3.5) | name withheld | `IntegrityQuarantine` |

- Error responses never say which element, language or section failed (no disclosure of unauthorized structure).
- The new codes join the C14 code catalogue with Canadian English and Canadian French reasons (C14 §3.3).
- A list never substitutes another text (for example the field catalogue name or an older cached name) for a withheld name.
- Fail-closed metadata never blocks a security operation that does not depend on it (revocation, ownership transfer by id); it does block
  any operation that displays or validates with it.

**Independent intake (resolves M3).** The business triage store is written through `IBusinessStore` (`SecurityIncidentRecorder.cs:16`), so a
BusinessDb administrator can delete it. Every G21 mismatch is therefore reported **first** to the Authority with
`ReportFormMetadataIntegrityObservation` (organization, form id, metadata revision or version id, section name or `layout`, error code,
correlation id; never texts or values). The Authority records it in its own incident intake, journals and archives it, and rate-limits and
deduplicates per key. It changes no security state and grants nothing. The business also emits a nonsensitive OpenTelemetry security event
for SIEM forwarding and records the observation in the triage store as a projection for operators. If the Authority is unreachable the
observation is retried from a bounded in-process queue; it is never silently dropped and never changes the fail-closed outcome.

`SecurityIncidentObservation` (`SecurityIncidentDetection.cs:12-20`) has no form id, and its `DeduplicationKey` (`:32-34`) is keyed by
`FormRecordId` or else by `"service:" + code`, which would collapse every form's metadata incident into one per organization. G21 adds
`FormDefinitionId`, `FormMetadataRevision` (or `FormVersionId`) and `MetadataSectionName` to the observation and defines the key
`form-metadata:{formDefinitionId:N}:{revision or versionId:N}:{section}`, so each form, revision and section is one incident. The same key
is the Authority intake's deduplication key.

### 4.8 Caching bound to revision

- **Never cache a verification outcome** ("form X is valid"). Each request recomputes the digest of the bytes it uses (§4L.5).
- **Content-addressed parse cache:** parsed layout models keyed by `(organization, layout digest)`; safe because the key is recomputed from
  the bytes on every read. Same for encoded section bytes keyed by section digest.
- **Expected registrations of `Registered` versions** are immutable and may be cached in process memory keyed by `(organization, version id,
  Authority recovery epoch)` once obtained from the Authority. A recovery epoch change (§4R.5; not yet implemented) or any Authority-reported
  inconsistency flushes the cache. Until a recovery epoch exists, the cache lifetime is bounded (proposed 5 minutes, G21-OD-08).
- **Metadata heads, draft heads, option-list heads and the enforcement mode are mutable** and are never cached across requests; they come
  with the request's Authority call and are bound to its authorization revision.
- Client caches (TanStack Query) hold only responses the server built from verified metadata; a metadata change is visible after the
  normal refetch. No client-side verification or trust decision exists.

### 4.9 Write-time use, drafts and the publish path

- **Writes.** Option membership and availability on every write (create, edit, shared edit, restore, import) are evaluated against the
  verified `options` section; field types, groups, keys and protection modes used by `CandidateBuilder` come from the verified `fields` and
  `groups` sections. C14b organization availability policies are evaluated against their own verified heads (§4.10).
- **Write race closed (resolves m4).** The record content commit and the import execution commit — the two writes that already end in an
  Authority command — carry the form metadata revision and the version registration they validated against. The Authority refuses the commit
  if the head has advanced (`FORM_METADATA_CHANGED`, 409, retryable after revalidation). This matches C14b OD-C14b-4 A for organization
  catalogue heads; both bindings travel in the same commit.
- **Drafts are Authority-anchored (resolves M5; G21-OD-09 superseded).** Each form's draft has an Authority **draft head** `(form id, draft
  head revision, draft digest, based-on version id)`. Every draft save, restore-to-draft and discard is one typed command,
  `RegisterFormDraftRevision`: the request carries the canonical draft bytes and the expected draft head revision; the Authority checks
  design permission on the form, enforces the size cap, computes the digest, issues the `form_drafts` row tag (§4.3.7), and advances the
  draft head by CAS. **Stage first (re-review m-6):** before calling the Authority, the business stages the canonical draft bytes keyed by the
  operation id (`form_metadata_change_candidates`, section name `draft`) and sets an untrusted pending-draft marker
  (`form_drafts.pending_draft_operation_id`); the Authority CAS is the only commit point (idempotency key bound to the request digest, CONS
  A5); the business then finalizes by copying the staged bytes into `form_drafts.canonical_draft_layout_text` and clearing the marker in one
  transaction. A crash after the Authority commit is finalized **from the staged bytes** by the reconciliation worker or by the next read
  (which returns `FORM_METADATA_PENDING`, retryable, no incident, while the marker names the operation and the draft head has advanced) —
  no client retry is needed, no false incident is raised and the draft is not lost. Recovery acts on the Authority's status only: an
  operation the Authority did not commit has its staged bytes deleted; a committed one is finalized from staged bytes that hash to the draft
  head digest; staged bytes that are missing or altered after the commit, or a forged marker, fail closed with an incident (§4.7). The designer's draft read, publish impact and publish verify the stored draft
  against the draft head; a mismatch is `FORM_METADATA_INTEGRITY_FAILED` with an incident, and the designer can only start again from a
  verified published version (restore-to-draft), which is itself a registered save. Publication names the draft head revision it publishes
  from (§4.2.1).
  - *Why this option:* the alternative (a complete all-language semantic diff in the publish-impact response, its digest echoed on publish)
    only detects a rewrite if the designer actually reads every line of the diff in every language, and detects nothing a rewrite places in
    the diff before review. Registering each save makes any rewrite between two designer saves a cryptographic mismatch independent of human
    attention. The cost is one Authority round trip per explicit save (saves are per designer action and revision-counted, never per
    keystroke), within the §7 budget.
  - Draft bytes are **not** journaled or archived: a draft is working state, not committed meaning. After a BusinessDb restore an affected
    draft mismatches its head and is re-based from a verified published version; that is business data loss within the RPO, not an accepted
    rollback (G21-R-09).
- **Publish.** `SnapshotLabels` (`FormDesignerHandlers.cs:1617`) is built from the verified draft and the verified TC sections of the
  metadata revision named in the publication prepare.

### 4.10 Signed catalogue structure for C14b

C14b's organization-managed catalogues and option-availability policies (§4G) use the same mechanism with an organization scope, specified
in C14b §3.7: one Authority head per `(organization, head key)` over the closed set of **twelve** C14b head keys — the nine policy heads
`REGION`, `COUNTRY`, `ADMINISTRATIVE_DIVISION`, `TIME_ZONE`, `LANGUAGE`, `DATE_FORMAT`, `NUMBER_FORMAT`, `LIST_OPTION` and `FIELD_OPTION`
(one organization-wide head), plus `ORGANIZATION_DEFAULTS`, `LIST_DEPENDENCY` and `OPTION_AFFINITY` (C14b §3.7.1) — each with a monotonic
revision and a digest over canonical rows (`organization-catalog/v1`, the §4.3.2 encoding rules), changed only by an
`OrganizationOwner`-authorized command, verified on every lookup and on every save path that validates availability. The G21 rules binding
on C14b are:

- the **Authority-first protocol of §4.3.3**: verify before change, bodies in the command, invisible staging, the Authority's CAS as the only
  commit point, an untrusted finalize marker written with the business switch (C14b `catalog_finalized_operation_id`, this document's
  `form_metadata_finalized_operation_id` pattern), recovery decided from the Authority's status only;
- journaled canonical bodies for replay and reconciliation (C14b §3.7.4, "Reconciliation and anti-rollback");
- ids, not text; no business-only digests; fail closed for the affected catalogue type.

**Vocabulary mapping (re-review X-1; the same table is in C14b §3.7).** The two documents share one set of Authority-side states and
provenance values; where this document keeps an older name, the mapping is explicit — the names are **not** claimed identical.

| C14b (shared vocabulary) | Meaning | This document |
|---|---|---|
| `Prepared` | body journaled at the Authority; head not advanced; staged rows invisible | `Prepared` (§4.3.3 step 2) |
| `Committed` | the Authority CAS advanced the head — the only commit point | `Registered` change state, recorded at the commit (§4.3.3 step 4; §5 `change_state_name`); head state `Committed` |
| `Finalized` | the business switched its rows and wrote the finalize marker; C14b additionally has the Authority confirm the marker | "finalized" (§4.3.3 step 5; marker `form_metadata_finalized_operation_id`); no Authority-side state is recorded for it here |
| `Abandoned` | prepare expired or abandoned on the Authority side before commit | `Abandoned` |
| `RecoveryBlocked` | committed, but neither the staged candidate nor the current rows verify against the committed digest | `RecoveryBlocked` (§4.3.5) |
| Provenance `Command` | registered by an authorized typed command | `Command` (§4.3.6, §5; named `Registered` before the re-review) |
| Provenance `Attested` | baseline accepted through the §6 evidence comparison with two distinct approvers with step-up | `Attested` (§6) |
| Provenance `TrustOnFirstUse` | baseline taken from BusinessDb without evidence comparison; Development/Test only, recorded per environment (C14b §3.7.6) | not used (Development/Test republishes instead, provenance `Command`, §6) |

**Deliberate pending-read divergence (X-1).** During its pending window C14b serves the **last finalized state**: candidate rows are
invisible and the previous digest still verifies them, writes are fenced, and while a head is `Committed` the C14b finalize marker selects
exactly one digest (committed when the marker names the committed operation, previous otherwise, never both silently), so reads are safe
and **organization-wide catalogue availability is preserved**. This document instead **fails closed** for form metadata during its pending
window (`FORM_METADATA_PENDING`, G21-OD-02), which is form-scoped and retryable. Both are fail-closed for writes and neither undoes a
committed change. Recovery differs before the commit point: C14b always abandons an uncommitted operation, while §4.3.3 may commit an
unexpired `Prepared` change whose staged candidate is complete (m-5). An implementer must not apply either read rule to the other protocol.

**Ownership split with C14b (resolves the M4 ownership gap).** Organization-catalogue heads cover only OrganizationOwner-administered rows
(availability, defaults, dependencies, affinities, list configurations). **Designer-edited option-list content** — C2 `option_lists` and
`option_list_items`, which C14b §3.3 adopts as the §4F tenant list catalogue — is covered by G21's **option-list heads** (§4.12), not by the
per-form `options` section and not by C14b heads; C14b §3.7.1 and its §4 residual route it here (designed, unimplemented; residual until G21
is implemented). Global lists seeded from the reference catalogues are build-verified (next item).

**Global reference catalogues (C14b §3.1 amendment, recorded for PRD-7).** The original outline placed global facts "compiled into the code
(`RegionalCatalog`) … verified by the signed build". C14b OD-C14b-1 A moves them into relational tables while keeping the trust anchor in the
signed build: the seed generator computes a canonical digest per table (`reference-catalog/v1`), the digests are compiled into the release,
and the server loads the tables into an immutable snapshot, recomputes and compares the digests, and fails closed
(`CATALOG_INTEGRITY_UNVERIFIED`) on mismatch; no decision reads the live tables. The anchor is sound against the Level 2 adversary.
Consequence, stated explicitly: **global catalogues can be extended only by a signed release** (a new seed and new compiled digests), never
by data administration at run time.

### 4.11 Enforcement mode and the retired one-step registration

#### 4.11.1 Enforcement mode (resolves M2)

- **Source.** The mode is held only by the Authority, per organization, and returned with every `VerifyRecordProjection` and
  `GetFormMetadataVerification` result and every metadata, draft and option-list command result. The business never reads it from BusinessDb
  and never caches it across requests. A missing, unknown or unparsable mode is treated as **`Enforced`**.
- **Defaults.** Organizations created after G21 ships start `Enforced` (onboarding creates the mode with the organization). `Off` and
  `ReportOnly` exist only for organizations that predate G21, during the §6 rollout.
- **Changes.** `SetFormMetadataEnforcement` moves an organization towards `Enforced` with a single authorized security operator; it can be
  **relaxed only by a dual-approved command** (two distinct security administrators with step-up, a stated reason, audited and journaled;
  never the business API, never a migration). G21-OD-12 resolved accordingly.
- **Relaxation is bounded (re-review m-7).** The Authority **refuses** relaxation for every organization created `Enforced` (every
  organization created after G21 ships); the dual-approved relaxation exists only for organizations that predate G21, during the §6 rollout.
  A Level 2 production claim requires **every** organization to be `Enforced` (PB-12 evidence).
- **ReportOnly never weakens changes.** In ReportOnly, reads that mismatch are served and reported; a metadata change on a form with a head
  is still refused on mismatch (§4.3.3 step 0), and a registration is never built from unverified rows.

#### 4.11.2 One-step `RegisterPublishedFormVersion` retired (resolves M4b)

The one-step command (`CommandPlanner.cs:189`) registers a version by number with no business version id and no prepare/resolve, so "latest
Registered publication" and `PublishedFormVersion` could diverge (`ImportRules.cs:117-125` already reconciles both). Migration:
1. The Authority refuses the command for every organization whose mode is not `Off` (`COMMAND_RETIRED`), and for every organization created
   after G21 ships.
2. Once every organization is `Enforced`, the command kind is removed from the planner and the contracts (enum members kept as reserved
   values for journal readability; historical journal entries stay readable).
3. Versions registered by the one-step path before retirement are bound to their business version ids in the §6 baseline ceremony.
G21-TS-41 tests the refusal.

### 4.12 G21-TD — organization option lists (resolves M4a)

C2 option lists (`option_lists`, `option_list_items`; entities `FormDraft.cs:61-113`) are organization-scoped templates edited under
organization-level design permission (`OptionListHandlers.cs:176-182`) and copied into a field's `field_options` on binding and sync
(`FormDesignerHandlers.cs:1187`).

- **Head per list.** The Authority holds one **option-list head** per `(organization, option list id)`: revision, committed operation id,
  digest over the list row and its item rows (`form-metadata/v1` encoding, section name `option-list`), provenance.
- **Changes** (create list, rename, describe, add, edit, reorder, deactivate or reactivate items, archive) follow §4.3.3 with the command
  `PrepareOptionListChange` / `CommitOptionListChange`; permission: organization-level design (as today); bodies journaled; tags issued for
  changed rows.
- **Binding and sync verify the source.** Binding a list to a field and `SyncOptionsFromListAsync` verify the list against its head before
  copying; the resulting `field_options` change is a normal form metadata change (§4.3.3) whose body records the source list id, item ids and
  the list head revision it copied from; the Authority refuses the form change if that list head has since advanced.
- **Global lists** generated from reference catalogues (C14b §3.3) are not edited by designers and are build-verified (§4.10).
- Lists that predate G21 are attested in the §6 baseline ceremony like form metadata.

### 4.13 Scheme versioning, frozen encoders and key rotation (resolves M6)

- **Frozen encoders.** `layout-digest/v1` uses the repository-owned `LayoutDigestV1Encoder` (§4.2.2); `form-metadata/v1` uses the RowHmac v1
  encoder with the §4.3.2 pre-check. Neither depends on runtime default escaping, culture or normalization behaviour; vectors pin them.
- **Scheme migration (one Authority command per version or head; never from unverified bytes).** A new scheme (`layout-digest/v2`,
  `form-metadata/v2`) is introduced only with readers for both. Migration is `MigrateFormMetadataScheme`, issued per version or per head by a
  security operator:
  - *Layouts:* the Authority reads the archived canonical bytes of the version, verifies them against the registered v1 digest, and registers
    the v2 digest of the v2 canonical bytes, recorded with `migrated_from_digest` and the archive receipt of the v2 bytes. The v2 bytes are
    produced by the business codec from the verified v1 bytes (the Authority does not parse layouts; G21-OD-10 remainder) and archived; if the
    v1 bytes do not verify, the version is not migrated and stays on v1 or is quarantined.
  - *Sections and heads:* the Authority holds the canonical bodies and computes both encodings itself.
  - Registered v1 digests are never deleted; history remains verifiable under the scheme recorded with it (§4L.2). No path re-registers a
    digest from current BusinessDb rows.
- **Key rotation (§4L.6).** New tags use the current key version. Existing rows keep verifying under their recorded key version. Re-signing
  is a resumable, audited Authority job that, per row, first verifies the row against the current head (section digest) and its existing tag
  with the recorded key, then issues the new tag and a new head digest in one Authority transaction (a head revision, provenance unchanged).
  Rows that fail either check are never re-signed; the form is quarantined. **Key compromise:** incident procedure; because section digests
  are unkeyed and anchored in the Authority, the heads remain a valid reference; rows are re-signed only after verification against the head,
  and forms whose rows disagree are replayed from journaled bodies (§4.14). Retired verification keys are retained while any row, backup or
  journal entry refers to them.

### 4.14 Recovery and replay (resolves M1)

- **What is replayable.** Every committed metadata, option-list and catalogue body is in the Authority journal and its independent archive;
  every registered layout's canonical bytes are in the archive. Draft bytes are not (§4.9). Tags issued by the Authority are journaled with
  the bodies.
- **After a BusinessDb point-in-time restore.** Authority heads stay authoritative (§4R.1). Restored rows older than a head mismatch and fail
  closed. `ReplayFormMetadata` (dual-approved, §4.3.5) materializes, per affected form or list, the committed bodies and tags of the current
  head into the live tables, and missing `form_versions.canonical_layout_text` values from the archive, verifying each against its digest; it
  then checks that the sections equal the head. The pointer is restored from the latest Registered publication.
- **Quarantine rule.** If a journaled body or an archived layout is missing or does not verify, the affected form or list stays quarantined;
  the system never falls back to older text, a backup row or a digest-only state (COORDINATED_DISASTER_RECOVERY.md §1 caveat).
- **Authority-side recovery** restores heads, bodies, publications and the archive under G14, never from BusinessDb.
- **Recovery tests** (proposed entries for the G14 plan, `DISASTER_RECOVERY_TEST_PLAN.md`):
  - G21-DR-01: BusinessDb restored to before a rename; replay restores the committed name; no rollback.
  - G21-DR-02: BusinessDb restored to before a publication; the version and its canonical bytes are replayed from the archive; the pointer
    is restored.
  - G21-DR-03: archived layout missing; the version stays quarantined; no older version substituted.
  - G21-DR-04: journal body missing; the form stays quarantined.
  - G21-DR-05: restore during a prepared but uncommitted change; the change is abandoned by the Authority; no state from it appears.
  - G21-DR-06: option-list head replay after restore; a later sync uses the replayed items only.

### 4.15 Alternatives considered

| Alternative | Why not chosen (or deferred) |
|---|---|
| HMAC `RowSignature` only, no Authority head | Detects row edits but not deletion, insertion of a whole signed row, or replay of an older signed row set (§4L.4); still needs an Authority-anchored membership commitment. Adopted **together with** the head (§4.3.7), as §4T.6 requires |
| Head only, no `RowSignature` (the original G21-OD-01 recommendation) | A manifest-only scheme for entities §4L.1 lists; §4T.6 requires separate proof and independent review for that; rejected (B3) |
| Business-first recovery that infers the outcome from BusinessDb (the original §4.3.3) | Lets a hostile administrator choose the outcome (B1); rejected for CONS §3 |
| Bind option key and label into each signed record value (U11 option 2) | Fixes the option label of existing values only; leaves layout, translations, form names and new-option injection open; changes the record leaf format (Merkle v2) |
| Send the full canonical layout to the Authority and let it parse it and derive the field manifest | Partly adopted: the Authority now receives, hashes and archives the bytes; parsing and manifest derivation inside the Authority remain deferred (G21-OD-10) |
| Add translations to `PublishedFieldEntry` | Refused by OD-C14-10 A: every translation-only publish would invalidate search approvals |
| One digest over the whole form metadata | List surfaces would have to load every field and option row of every form shown; the section split keeps list verification cheap |
| Publish-impact complete-diff digest echo instead of draft registration | Depends on human review of every line; weaker than registering each save (§4.9) |

---

## 5. Proposed schema and contract changes (implementation reference)

Authority (AuthorityDb, owned by the Authority's FieldSearch/FormRegistry feature; names follow the multiword rule and table-derived keys):
- `form_version_publications`: add `layout_schema_version` (int), `canonical_layout_byte_length` (int), `layout_archive_receipt_reference`
  (text), `published_from_draft_head_revision` (bigint), `published_at_metadata_revision` (bigint), `layout_digest_provenance_name`
  (`Command`/`Attested`), `migrated_from_layout_digest` (bytea, nullable); no change to existing digests.
- `form_metadata_heads`: `form_metadata_head_id` (PK), `organization_id`, `form_definition_id` (unique per organization),
  `metadata_revision` (bigint, monotonic), `committed_operation_id`, `identity_section_digest`, `fields_section_digest`,
  `options_section_digest`, `groups_section_digest`, `relationships_section_digest` (bytea, 32 bytes each), `metadata_format_scheme`
  (`form-metadata/v1`), `head_provenance_name` (`Command`/`Attested`), `head_state_name` (`Committed`/`RecoveryBlocked`),
  `head_committed_on`.
- `form_metadata_section_bodies`: `form_metadata_section_body_id` (PK), organization, form, `section_name`, `metadata_revision`,
  `canonical_section_body` (bytea), `section_body_digest`.
- `form_metadata_changes`: `form_metadata_change_id` (PK), organization, form, operation id, idempotency key and request digest,
  `expected_metadata_revision`, `change_kind_name`, `prepared_section_digests_json`, `changed_column_classes_json`, `change_state_name`
  (`Prepared`/`Registered`/`Abandoned`), `change_expires_on`, preparing and committing security command ids and timestamps. Append-only
  under the G08 journal-immutability rules; bodies are in the security journal.
- `form_draft_heads`: `form_draft_head_id` (PK), organization, form, `draft_head_revision`, `draft_layout_digest`, `based_on_form_version_id`,
  `draft_head_committed_on`.
- `option_list_heads`: `option_list_head_id` (PK), organization, `option_list_id`, `option_list_revision_number`, `committed_operation_id`,
  `option_list_digest`, `head_provenance_name`, `head_state_name`.
- `form_metadata_enforcement_modes`: `form_metadata_enforcement_mode_id` (PK), `organization_id` (unique), `enforcement_mode_name`
  (`Off`/`ReportOnly`/`Enforced`), `enforcement_mode_revision`, `enforcement_changed_on`, approval references.
- `form_metadata_integrity_observations`: `form_metadata_integrity_observation_id` (PK), organization, form, revision or version id,
  `metadata_section_name`, `verification_error_code`, `observation_deduplication_key`, first and last observed timestamps, occurrence count.
- Permission map (configuration in the Authority, reviewed): column class → required Authority permission (§4.3.3).
- Security commands `PrepareFormMetadataChange`, `CommitFormMetadataChange`, `AbandonFormMetadataChange`, `RegisterFormDraftRevision`,
  `PrepareOptionListChange`, `CommitOptionListChange`, `AttestFormMetadataBaseline` (§6), `SetFormMetadataEnforcement` (§4.11),
  `ReplayFormMetadata` (§4.14), `MigrateFormMetadataScheme` (§4.13), `ReportFormMetadataIntegrityObservation` (§4.7); extended
  `RegisterFormDefinition` (§4.3.6) and `PrepareFormVersionPublication` (§4.2.1); read query `GetFormMetadataVerification(form ids, version
  ids, list ids)` returning registrations, heads and the enforcement mode; `VerifyRecordProjection` result extended with the registrations
  of the requested version ids, the form's head and the enforcement mode; content and import execution commits extended with the expected
  metadata revision (§4.9). `RegisterPublishedFormVersion` refused, then removed (§4.11.2).

Business (BusinessDb, owned by FormDefinitions/FormDesigner):
- `form_versions.canonical_layout_text` (text, mandatory after backfill); `form_drafts.canonical_draft_layout_text` (text);
  `form_drafts.pending_draft_operation_id` (untrusted pending-draft marker, §4.9; a forged value only produces a mismatch).
- `RowSignature` columns (`row_signature`, `row_signature_key_version`, `row_signature_schema_version`, `row_revision`) and
  `metadata_change_operation_id` on the ten entities of §4.3.7; signed schemas registered in `row-integrity-format.md` §7 and in
  `BusinessSignedSchemas` (implementation).
- `form_metadata_change_candidates`: `form_metadata_change_candidate_id` (PK), `tenant_id`, `form_definition_id` or `option_list_id`,
  `metadata_change_operation_id`, `metadata_section_name` (including `draft` for staged draft bytes, §4.9), `candidate_section_body`
  (bytea), `candidate_staged_on`; never read by display or validation paths.
- `form_metadata_finalized_operation_id` on `form_definitions` and `option_lists` (untrusted marker; a forged value only produces a
  mismatch).
- A per-form metadata lock (the existing publication lock may be reused).
- `SecurityIncidentObservation` gains `FormDefinitionId`, `FormMetadataRevision`/`FormVersionId` and `MetadataSectionName` (§4.7).

API (`/api/v1`): no new endpoints for ordinary users; new Problem Details codes (§4.7); `GET /form-definitions/{id}/authority-registration`
(C-188) extended with the metadata head state, draft head state and provenance for designers; security operator diagnostics for enforcement
mode, observations, provenance (`Command` vs `Attested`), pending operations and RecoveryBlocked forms (SecurityOperations).

---

## 6. Migration, backfill and rollout

1. **Inventory (read-only).** Per organization: published versions by status — Registered with business id (C-188 onward), registered by
   number only (C7 M2 to C-188, and any one-step registrations), unregistered (before C7 M2); forms and option lists by head (none yet);
   drafts; layouts whose re-serialization does not match their registered digest (expected zero; any hit is a finding, never "fixed");
   strict-reader regression over every stored layout (G21-TS-02).
2. **Ship verification in `Off` mode** for existing organizations (new organizations are `Enforced` from creation, §4.11.1), then switch
   existing organizations to **`ReportOnly`**: every verification point runs, mismatches are reported to the independent intake and the
   triage store, nothing is blocked on reads; changes to forms that have a head are still verified (§4.11.1). The one-step registration is
   refused from this point (§4.11.2). ReportOnly is not acceptable for production Level 2.
3. **Baseline attestation** (per organization, one ceremony; design changes frozen by the metadata, draft and publication locks):
   - compute section digests for every form and option list, canonical layout bytes and digests for every version, and draft digests, from
     BusinessDb;
   - compare with independent evidence: Authority `PublishedFormVersion` digests (C7 M2 onward), the most recent verified backup, the audit
     archive's form events (counts and change summaries; they carry no texts);
   - submit `AttestFormMetadataBaseline` with the canonical bodies (not only digests), canonical layout bytes and draft bytes; it requires two
     distinct approvers with step-up (the §4J dual-approval pattern). The Authority computes the digests, journals the bodies, archives the
     layouts, issues the `RowSignature` tags, binds version ids to numbers for number-only registrations and registers pre-C7 M2 versions;
   - everything created by the ceremony carries provenance **`Attested`**, distinct from `Command` (§4.10 vocabulary);
   - an attestation states only that BusinessDb matched the available evidence at that time; it cannot prove that rows were never tampered
     with before it (G21-R-05).
4. **Exit ReportOnly** when the organization shows zero unexplained observations over an agreed observation period and the §9 tests have
   passed in that environment.
5. **Enforced.** `SetFormMetadataEnforcement(Enforced)`; relaxable only by dual-approved command (§4.11.1).
6. **No re-signing of mismatched state.** A form, list or version that mismatches during baseline is excluded from attestation and stays
   unverified (fail closed under Enforced) until investigated; it is never registered from the current BusinessDb rows to make it pass
   (§4L.6).
7. **Disaster recovery.** §4.14.

**Attested provenance (m8).** `Attested` heads, versions and lists remain distinguishable in the Authority, in security operator diagnostics
and in PB-12 release evidence, and are never reported as "verified authentic": what verifies is that the current rows equal the attested
state. The evidence behind attestation is weak for the identity, fields, options, groups, relationships and option-list content (BusinessDb
backups, and audit records that carry no texts), stronger for layouts registered since C7 M2 (Authority digests). A form's head stays
`Attested` until its first registered change; each attested layout version stays `Attested` permanently. Evidence reports state the count of
`Attested` items per organization.

Development and Testing data: dev organizations may simply republish forms and re-enter metadata changes instead of attesting; that choice
is recorded per environment, and the resulting heads carry provenance `Command`. G21 does not use C14b's `TrustOnFirstUse` provenance
(§4.10).

---

## 7. Performance budget (proposed, unverified)

Envelope from PB-09: 250 fields per form, ten form languages, record read p95 < 1 s, record write p95 < 2 s, dashboard card < 2 s.

| Operation | Added work | Proposed budget (p95) |
|---|---|---|
| Record read, layout (TA) | SHA-256 of stored canonical bytes (no parse for verification; parse cache by digest); typical v3 layout 100–500 KB, worst case 6 MiB (non-Latin text expands about six-fold) | ≤ 5 ms typical, ≤ 25 ms at 6 MiB |
| Record read, catalogue (TB/TC) | encode and hash rows already loaded, plus translations and relationships | ≤ 5 ms |
| Authority round trips on record reads | none added (piggybacked on `VerifyRecordProjection`) | 0 |
| Authority-side cost of the extended `VerifyRecordProjection` | read head, registrations and mode by key (indexed rows); no MAC provider call for metadata (§4.3.7) | ≤ 5 ms added |
| List page (≤ 100 forms shown) | one batched `GetFormMetadataVerification`; identity rows for the forms shown | ≤ 15 ms business, ≤ 10 ms Authority |
| Dashboard (independently refreshing cards, PB-07) | each card that shows form names makes its own batched call (one per card per refresh) | ≤ 15 ms per card; card count bounded by the dashboard design |
| Record write (content commit) | metadata verification as for reads; expected metadata revision checked in the existing commit | ≤ 10 ms |
| Metadata change (designer) | verify + prepare (MAC per changed row) + stage + commit + finalize | ≤ 400 ms |
| Draft save (designer) | `RegisterFormDraftRevision` (hash up to 6 MiB, one MAC) | ≤ 300 ms |
| Publication | prepare carries up to 6 MiB; Authority hashes and archives the bytes | ≤ 800 ms at 6 MiB, ≤ 300 ms typical |
| Scheduled sweep | provider MAC recomputation for every metadata row, batched | off-peak; rate-limited against HSM quotas |

Measured items: p50/p95/p99 per verification point, Authority query latency and CPU per call, archive append latency, cache hit rates,
observation counts, pending counts and durations, sweep duration and HSM operation counts. Budgets are engineering targets to be confirmed by
staging measurement (§4T.7); verification is never skipped to meet them.

---

## 8. Threat cases

Adversary: hostile BusinessDb administrator unless stated. "Detected" means detected at the next verification point and failed closed
under Enforced.

| ID | Attack | Outcome under this design |
|---|---|---|
| G21-T-01 | Rewrite a published field label in `canonical_layout_text` or `layout_json` | TA digest mismatch (canonical text) or irrelevant (`jsonb` no longer read); 423; incident |
| G21-T-02 | Rewrite a translation (any of the ten languages), help text or placeholder | TA mismatch |
| G21-T-03 | Swap translation objects between two forms, or between two versions of one form | TA mismatch for both |
| G21-T-04 | Copy a layout from another organization's form | TA mismatch (organization, form and version id binding) |
| G21-T-05 | Replace a version's layout with an older version of the same form (replay) | TA mismatch for C-188-onward versions (id-bound); number-only registrations are bound to ids in the §6 ceremony |
| G21-T-06 | Delete a `form_versions` row | operation fails (version missing); never substituted; replayable from the archive (§4.14) |
| G21-T-07 | Move `current_form_version_id` to an older or newer version | pointer mismatch (Latest/Hybrid); Historical unaffected (signed header) |
| G21-T-08 | Change `version_behavior` to show records with another version | identity mismatch |
| G21-T-09 | Rewrite a form name or description | identity mismatch; name withheld on lists; 423 on record operations |
| G21-T-10 | Insert, update, soft-remove or undelete a `form_definition_translations` row | identity mismatch |
| G21-T-11 | Move a translation row to another form or organization | `RowSignature` binding fails; identity mismatch for both forms |
| G21-T-12 | Restore an older set of form-name translations or catalogue rows | mismatch with the Authority's monotonic head |
| G21-T-13 | Delete all translation rows so a fallback language is shown | identity mismatch (deletion changes the section) |
| G21-T-14 | Insert or reactivate an option, then wait for a user to select it | options mismatch; write refused before signing (closes U11 write path) |
| G21-T-15 | Relabel an option in the catalogue | options mismatch; record surfaces display the verified snapshot label |
| G21-T-16 | Rewrite a relationship display name or its child form id | relationships mismatch; layout snapshot label covered by TA |
| G21-T-17 | Replace NFC text by a canonically equivalent decomposed form, or insert bidi controls | encoder or parser refusal; mismatch |
| G21-T-18 | Rewrite `field_definitions` type, group, classification or protection mode | fields mismatch; writes refused; protection contradiction also refused by the Authority barrier (§2.2) |
| G21-T-19 | Change `field_definitions.field_display_name` to alter history and sharing labels | fields mismatch; surfaces use verified snapshot labels |
| G21-T-20 | Rewrite a draft before publication | draft head mismatch at designer read, publish impact and publish (§4.9) |
| G21-T-21 | Rewrite a version that is pending registration | the version's canonical bytes mismatch the digest the Authority computed at prepare; the read fails closed; the publication outcome is decided at the Authority (subject to B1-C191, §4.2.1) |
| G21-T-22 | Restore a BusinessDb backup older than the Authority heads | mismatch; fail closed; replay or quarantine (§4.14); no rollback |
| G21-T-23 | Trigger mismatches to probe hidden structure through error differences | one generic code per class; no element, language or section in responses |
| G21-T-24 | Exhaust availability by tampering (denial of service) | accepted: integrity over availability (§4L.5); incidents alert operators |
| G21-T-25 | Runtime upgrade changes JSON escaping | no effect: the frozen encoder does not use runtime escaping (§4.2.2); vectors prove historical equality |
| G21-T-26 | Business runtime registers a false layout or metadata body | outside Level 2 (G21-R-01); bodies and layouts are journaled or archived as evidence |
| G21-T-27 | Forge a metadata change through the business API without the required permission | the Authority refuses prepare (permission per changed column class, re-checked at commit) |
| G21-T-28 | Tamper with a form version between import approval and execution, or during export generation | imports compare with the Authority-registered digest and bind the metadata revision at execution; exports verify each version before use (G21-VP-06) |
| G21-T-29 | Tamper with a section (for example insert an option), then wait for a legitimate edit of the same section | step 0 of §4.3.3 detects the mismatch; the edit is refused; the injected row is never registered (B2) |
| G21-T-30 | Revert a committed but unfinalized change in BusinessDb (live or staged rows) | recovery acts on the Authority's `Registered` status; finalization finds the staged candidate altered or missing; `RecoveryBlocked`; no rollback (B1) |
| G21-T-31 | Forge pending or staged rows for a change that never committed | the Authority status is `Prepared`/`Abandoned`; nothing is registered; the forged rows mismatch the head (B1) |
| G21-T-32 | Tamper with an option-list item, then wait for a designer to sync the list into a field | option-list head mismatch; sync refused (§4.12) |
| G21-T-33 | Use the one-step registration to register a version without a business id | refused by the Authority (§4.11.2) |
| G21-T-34 | Flip the organization's enforcement mode in BusinessDb | no effect: the mode is read only from the Authority (§4.11.1) |
| G21-T-35 | Delete G21 incidents from the business triage store | the Authority intake and SIEM keep the observations (§4.7) |
| G21-T-36 | Delete staged candidate rows after the Authority commit | finalization impossible; `RecoveryBlocked`; replay from journaled bodies by dual-approved command |
| G21-T-37 | Change a metadata row between record-write validation and the content commit | the commit carries the validated metadata revision; a change of metadata advances the head and the commit is refused (`FORM_METADATA_CHANGED`); a change without a head advance is detected by verification (§4.9) |
| G21-T-38 | Copy a valid signed metadata row from another form or organization, or replay an older signed row | `RowSignature` binding (organization, primary key, revision, operation) and section digest mismatch |
| G21-T-39 | Replay a tag issued at an abandoned prepare | its operation id was never committed; the section digest does not contain it; mismatch |
| G21-T-40 | Set a forged `form_metadata_finalized_operation_id` | the read verifies live rows against the head; mismatch; fail closed |

---

## 9. Test plan

All adversarial tests run against real PostgreSQL 18 and the real Authority (Docker test profile), with hostile changes made through a
separate SQL connection as the business schema owner (the existing SEC-P and C-188 test harnesses). Unit vectors run in CI. Stage B and
Playwright tests are run only by the orchestrator, never against the development stack.

| ID | Kind | Test |
|---|---|---|
| G21-TS-01 | unit | Layout digest vectors: Latin, French, Arabic, Devanagari with ZWJ/ZWNJ, Han, Cyrillic; `LayoutDigestV1Encoder` bytes equal the recorded historical `JavaScriptEncoder.Default` bytes; no dependence on runtime escaping |
| G21-TS-02 | unit + migration | Byte stability and strict reader: stored v1, v2 and v3 fixtures and every stored layout of the inventoried environment re-serialize to their recorded bytes and digests; the strict reader accepts every genuine canonical text |
| G21-TS-03 | unit | `form-metadata/v1` vectors per section (shared by Authority and business encoders): empty vs null description, translation ordering, option ordering, NFC refusal, tag inclusion |
| G21-TS-04 | unit | Strict reader refuses unknown properties, duplicate keys, non-NFC text, bidi controls; size cap at 6 MiB of canonical bytes; fixed-point check at publication |
| G21-TS-05..12 | adversarial | G21-T-01, -02, -03, -04, -05, -07, -08, -17 each: record view, edit, history, export fail closed with the documented code; observation recorded at the Authority intake; nothing written |
| G21-TS-13..17 | adversarial | G21-T-09, -10, -11, -12, -13: record operations fail closed; list surfaces withhold the name and never show a substitute |
| G21-TS-18 | adversarial | G21-T-14: injected or reactivated option refused on create, edit, shared edit, restore and import before any Authority content command |
| G21-TS-19 | adversarial | G21-T-15, -16, -18, -19: catalogue relabels detected; record surfaces show verified snapshot labels only |
| G21-TS-20 | integration | Translation-only publish: every Active approval carried to the new version and digest; capabilities unchanged |
| G21-TS-21 | integration | Form-name translation change and option catalogue change leave search approvals and capabilities unchanged |
| G21-TS-22 | integration | Draft → publish → restore → draft round trip in ten languages verifies at every step |
| G21-TS-23 | fault | Crash after prepare, after staging, after the Authority commit and after finalization, for metadata changes, option-list changes and publications: recovery acts on Authority status only; pending reads return `FORM_METADATA_PENDING` without incident |
| G21-TS-24 | fault | Authority unavailable: record operations 503; lists withhold names; no unverified fallback |
| G21-TS-25 | integration | Concurrency: two metadata changes with the same expected revision; exactly one commits; the other is refused without partial state |
| G21-TS-26 | security | Metadata change without the required permission refused by the Authority, per column class (design, publish for version behaviour, archive for lifecycle, both forms for relationships); idempotent replay returns the original outcome; same key with a different body is 409 |
| G21-TS-27 | security | Error responses identical for mismatches in authorized and unauthorized elements (no structure disclosure) |
| G21-TS-28 | integration | Partial (shared) record read: verification of the whole layout before projection; projection output unchanged from baseline |
| G21-TS-29 | integration | Complete-read and designer responses are serialized from the model parsed from the verified canonical bytes, never from the `jsonb` text |
| G21-TS-30 | migration | Inventory and baseline attestation: dual approval required; bodies journaled; a mismatching form excluded and failing closed; no re-registration from current rows; provenance `Attested` |
| G21-TS-31 | migration | ReportOnly records observations without blocking reads; Enforced blocks; relaxing Enforced without dual approval refused; relaxing an organization created `Enforced` refused even with dual approval (m-7) |
| G21-TS-32 | recovery | BusinessDb restored to an older point: metadata and pointer mismatches fail closed; no rollback of the Authority head (see also G21-DR-01..06) |
| G21-TS-33 | cache | Parse cache keyed by digest never serves a model for different bytes; no outcome caching; registration cache flushed on epoch change; heads and mode never cached across requests |
| G21-TS-34 | performance | Budgets of §7 at the PB-09 envelope (250 fields × 10 languages; 6 MiB Han layout), p50/p95/p99 recorded, Authority-side included |
| G21-TS-35 | architecture | Every listed verification point uses the shared verifier port; no feature reads `layout_json`, catalogue, list or translation rows for display or validation without it (source scan) |
| G21-TS-36 | coverage | §11 #82 inventory lists every G21 table and column with its tier and signed schema, including `option_lists`, `option_list_items` and `form_drafts`; a new metadata column without a tier fails CI |
| G21-TS-37 | E2E | Tampered label: record page shows the accessible integrity error state in Canadian English and Canadian French; no partial form rendered |
| G21-TS-38 | E2E | Tampered form name: lists show the placeholder with the integrity marker; screen readers announce it |
| G21-TS-39 | adversarial | G21-T-06, -21, -22 as in §8 |
| G21-TS-40 | adversarial | G21-T-28: a version rewritten between import approval and execution, or during an export job, fails the job closed; the export manifest records the verified digest |
| G21-TS-41 | security | G21-T-33: one-step registration refused for every organization not `Off` and every new organization |
| G21-TS-42 | adversarial | G21-T-29: tamper a section, then a legitimate edit of the same section is refused with an observation; the head is unchanged |
| G21-TS-43 | adversarial | G21-T-30: revert a committed, unfinalized change (live and staged rows); the result is `RecoveryBlocked`, never `Abandoned`; dual-approved replay restores the committed state |
| G21-TS-44 | adversarial | G21-T-31: forge staged rows for an uncommitted change; nothing is registered; the form fails closed only if live rows were also changed |
| G21-TS-45 | adversarial | G21-T-32: tampered option-list item; list display, edit and sync refused; sync after a list head advance refused |
| G21-TS-46 | security | G21-T-34: the business ignores any BusinessDb mode; a missing Authority mode is `Enforced`; a new organization is `Enforced` |
| G21-TS-47 | security | G21-T-35: incidents survive deletion of the business triage store; deduplication per form, revision and section |
| G21-TS-48 | adversarial | G21-T-20: draft rewritten between saves; designer read, publish impact and publish refused; restore-to-draft from a verified version works |
| G21-TS-49 | fault | Draft save crash after the Authority commit: a retry with the same key completes; a different body with the same key is 409; **without any client retry**, the next read returns `FORM_METADATA_PENDING` (no incident) and the draft is finalized from the staged bytes (re-review m-6); a crash before the Authority commit leaves the draft unchanged and the staged bytes are deleted after the status check; staged bytes deleted or altered after the commit, or a forged pending-draft marker, fail closed with an incident |
| G21-TS-50 | adversarial | G21-T-37: metadata change between record-write validation and the content commit; the commit is refused with `FORM_METADATA_CHANGED`; import execution likewise |
| G21-TS-51 | unit + adversarial | `RowSignature` on every metadata entity: tags issued only inside typed commands; G21-T-38 and G21-T-39 detected; no generic signing endpoint (route and contract scan) |
| G21-TS-52 | security | Authority semantic checks: a `fields` body contradicting an active protection requirement refused; a field bound to another form refused; a pre-change view inconsistent with the Authority's bodies refused |
| G21-TS-53 | recovery | Scheme migration: a version whose archived v1 bytes do not verify is not migrated; migrated digests carry `migrated_from_digest`; v1 history still verifies |
| G21-TS-54 | recovery | Key rotation: rows verified against head and old tag before re-signing; a tampered row is not re-signed and the form is quarantined |
| G21-TS-55 | sweep | Scheduled sweep recomputes every metadata tag with the provider and reports mismatches on forms nobody reads |
| G21-TS-56 | adversarial | G21-T-36, G21-T-40: deleted staged candidate after commit; forged finalization marker |
| G21-TS-57 | integration | Form creation creates the head atomically with the Authority resource; a form without a head is refused under Enforced; no head is created from unattested rows |
| G21-TS-58 | performance | Dashboard with independently refreshing cards: per-card batched calls within §7; no shared cached verification outcome |

---

## 10. Residual risks (after implementation)

| ID | Risk |
|---|---|
| G21-R-01 | A compromised business runtime can submit false bodies or layouts for actions its callers are authorized to perform and can skip verification (outside the Level 2 model; narrowed because the Authority now computes digests, checks permissions per column and protection facts, and journals or archives what it registers) |
| G21-R-02 | Metadata is readable plaintext to a BusinessDb reader and is also held in the Authority journal and archive; this design protects integrity, not confidentiality (the Authority stores are independently administered and Canadian-resident under PB-10) |
| G21-R-03 | A draft rewrite is detected only from the first registered save onward; drafts that predate the baseline rely on attestation |
| G21-R-04 | Tampering causes denial of service for affected forms (accepted; integrity over availability) |
| G21-R-05 | Baseline attestation cannot prove that legacy metadata was untampered before the attestation; `Attested` provenance is carried through (§6) |
| G21-R-06 | Until a recovery epoch exists (§4R.5), cached `Registered` registrations rely on a bounded lifetime |
| G21-R-07 | Text already shown, exported or downloaded cannot be recalled after a later detection |
| G21-R-08 | Unkeyed section digests reveal equality of metadata to anyone who can read the Authority heads (low-entropy texts could be guessed); Authority heads are not exposed outside the Authority and security diagnostics |
| G21-R-09 | Draft bytes are not journaled: after a restore, draft edits made after the restore point are lost (business data loss within the RPO; no rollback accepted) |
| G21-R-10 | Per-read verification of metadata tags relies on the Authority-anchored digest over bytes and tags, with provider recomputation at change, baseline, replay, sweep and rotation (§4.3.7, G21-OD-13) |

---

## 11. Open decisions for owner and independent review

| ID | Decision | Recommendation or resolution |
|---|---|---|
| G21-OD-01 | Add §4L.1 `RowSignature` HMAC columns to the metadata entities | **Resolved: adopted** (§4.3.7): on all ten entities, issued only by the Authority inside typed commands, verified in addition to the anchor, consistent with §4T.6. Owner-delegated (C-234), not independent |
| G21-OD-02 | Pending metadata or version: fail closed (retryable) or accept the pending digest | Fail closed, retryable, no incident (§4L.4) |
| G21-OD-03 | Recovery of metadata changes without a C-191-style attestation | **Resolved: the original recommendation is rejected.** Recovery decides the outcome from the Authority's journal and head only (§4.3.3); there is nothing for the business to attest. The publication counterpart is open item B1-C191 (under verification). Owner-delegated (C-234), not independent |
| G21-OD-04 | Add `form_versions.canonical_layout_text` | **Resolved: mandatory** (§4.2.2), with `form_drafts.canonical_draft_layout_text`. Owner-delegated (C-234), not independent |
| G21-OD-05 | One per-form manifest with five sections vs separate per-table manifests | Five sections under one revision |
| G21-OD-06 | List surfaces: withhold a mismatching name per item vs fail the whole response | Withhold per item, with marker and incident |
| G21-OD-07 | Canonical layout size cap | **Resolved:** 6 MiB of canonical bytes, consistent with the existing 1,000,000-character input limit (§4.2.2); confirmed by measurement in §9. Owner-delegated (C-234), not independent |
| G21-OD-08 | Registration cache lifetime before a recovery epoch exists | 5 minutes |
| G21-OD-09 | Reviewed-snapshot digest echo on publish | **Resolved: superseded** by the Authority draft head (§4.9). Owner-delegated (C-234), not independent |
| G21-OD-10 | Authority-side digest computation (full layout sent to the Authority) | **Partly resolved:** the Authority receives, hashes and archives the canonical bytes and computes every metadata digest from bodies (§4.2.1, §4.3.3). Remaining open: parsing layouts and deriving the field manifest inside the Authority; revisit after PRD-7. Owner-delegated (C-234), not independent |
| G21-OD-11 | Legacy versions: baseline attestation vs mandatory republish vs permanent read-only unverified state | Attestation with `Attested` provenance, with republish allowed instead in Development/Testing |
| G21-OD-12 | Enforcement mode governance | **Resolved** (§4.11.1): mode held and returned only by the Authority; unknown is `Enforced`; new organizations `Enforced`; tightening by one security operator, relaxing only by two distinct security administrators with step-up, audited, never the business API, and refused for organizations created `Enforced`; production Level 2 requires every organization `Enforced` (re-review m-7). Owner-delegated (C-234), not independent |
| G21-OD-13 | Per-read metadata tag verification through the anchored digest over bytes and tags, with provider recomputation at change, baseline, replay, sweep and rotation, instead of a provider call per row per read | Accept, for PRD-7 review (§4.3.7, G21-R-10) |
| G21-OD-14 | Bounds: prepared-change expiry and unfinalized-commit alert threshold | 10 minutes and 5 minutes, confirmed by staging measurement |

Pre-existing findings recorded for PRD-7 (not introduced by G21 and not changed by this document):
- **G21-F-01:** changing a form's version behaviour requires only design permission (`FormDesignerHandlers.VersionBehavior.cs:37`), and the
  Authority models no separate publish or archive permission; CLAUDE.md §4B requires explicit permission for publishing and version
  behaviour. G21's permission map (§4.3.3) makes the distinction enforceable once the permissions exist. **Fixed** in `c4e51f9c` by
  requiring organization administration (Authority `ManageOrganization`) in addition to design for the change; a dedicated publish
  permission remains part of the G21 permission map.
- **G21-F-02:** publication recovery's `Abandoned` resolution relies on a business observation of BusinessDb
  (`FormPublicationAbandonmentAttestor.cs:7-16`); open item B1-C191 (under verification, §4.2.1).

---

## 12. What remains open

Everything in this document remains to be implemented, tested and reviewed. None of it is in C14's scope beyond this document (C14 design
§3.9; OD-C14-10 A). Specifically, until implementation and verification:

- **G21 stays OPEN.** Published labels, help text, option snapshots and translations in all ten languages, form names and descriptions,
  `form_definition_translations`, option catalogue text, option-list content, drafts and relationship labels are **not verified at read
  time**; option membership on writes is validated against unsigned rows (U11).
- C14's own integrity statements stand unchanged: translations are inside the registered layout digest but are not verified on read;
  `form_definition_translations` rows are unsigned; C14 makes no integrity claim for them.
- **B1-C191 (under verification):** whether the implemented publication resolution can be steered by a hostile BusinessDb administrator; if
  confirmed, the publication protocol must adopt the §4.3.3 shape before G21-TA is reported as enforced.
- The format documents `docs/dynamic-forms/form-metadata-format.md` and `docs/dynamic-forms/layout-digest-format.md`, the signed schemas,
  Authority migrations and commands, the shared verifier port, the verification points of §4.6, the new error codes and their Canadian
  English and Canadian French texts, the baseline ceremony tooling, the §11 #82 coverage inventory entries, the G14 recovery entries
  G21-DR-01..06 and every test in §9.
- The C14b catalogue part (§4.10), designed in C14b's WP-0.
- The owner's open decisions G21-OD-02, -05, -06, -08, -11, -13, -14 (the others are resolved under owner delegation, C-234, and are not
  independently reviewed).
- **Independent review in PRD-7** (RM-3). PRD-7's scope must include:
  - this whole design, including the corrections recorded in §13;
  - the C14b §3.1 amendment (database-held global catalogues anchored by digests compiled into the signed build; extension only by release,
    §4.10);
  - C14b §3.7's adoption of §4.3.3 as corrected here (Authority-first; outcome from the Authority only), and the C14b/G21 ownership split
    for option lists (§4.10, §4.12);
  - pre-existing findings G21-F-01 and G21-F-02 (B1-C191);
  - G21-OD-13 (per-read tag verification through the anchored digest);
  - **reviewer independence:** neither the implementing assistant nor the owner; a separately engaged reviewer;
  - **required evidence:** the executed §9 tests and G21-DR-01..06 against real PostgreSQL 18 and the real Authority, the staging (Azure)
    measurement of §7 with Managed HSM, the coverage inventory, and the baseline ceremony records, linked under PB-12.
- Staging (Azure) measurement of §7 and execution of §9 before any production Level 2 claim (PB-12 evidence).

Constraint already relevant to the codec: until `canonical_layout_text` exists, `Serialize(Parse(stored))` must stay byte-identical for
stored v1, v2 and v3 layouts (§4.2.2); otherwise existing registered digests stop matching (C-188 recovery and C13 import approval already
compare them today).

---

## 13. AI review record

One fresh-context AI design review (one Claude Code subagent, read-only, 2026-12-02; **not an independent review and not PRD-7**) of the
2026-11-30 version found 3 Blocking, 7 Material and 10 Minor findings. All were dispositioned in this revision by the implementing assistant
under owner-delegated authority (C-234), using the order binding security and integrity, tenant isolation, historical evidence, functional
requirements, reuse, minimal complexity. A targeted AI re-review of this revision followed (second table below).

| Finding | Summary | Disposition | Where |
|---|---|---|---|
| B1 | Recovery inferred the commit outcome from BusinessDb | **Fixed.** Authority-first: invisible staging, the Authority CAS is the only commit point, recovery acts on Authority status only; the "wrong resolution only fails closed" claim withdrawn; G21-OD-03 resolved; T-30, T-31, TS-43, TS-44 added. Publication counterpart recorded as open item B1-C191 (under verification) and G21-F-02 | §4.3.3, §4.3.5, §4.2.1, §11 |
| B2 | Changes built from unverified rows; behaviour without a head unspecified | **Fixed.** Step 0 verifies affected sections against the head before every change in every mode; forms without a head refused under Enforced; heads created only at form creation or by attestation; T-29, TS-42, TS-57 added | §4.3.3, §4.3.6 |
| B3 | Recommendation to omit `RowSignature` contradicted §4L.1/§4T.6 | **Fixed.** G21-OD-01 resolved: `RowSignature` adopted on ten entities, issued only by the Authority inside typed commands, verified in addition to the anchor; T-38, T-39, TS-51 added | §4.3.7, §5 |
| M1 | No replayable bodies | **Fixed.** Commands carry bodies; the Authority journals and archives them; canonical layout bytes archived at publication; replay, quarantine rule and G21-DR-01..06 defined | §4.2.1, §4.3.3, §4.14 |
| M2 | Enforcement-mode source unspecified | **Fixed.** Mode only from the Authority; unknown = Enforced; new organizations Enforced; relaxing only by dual-approved command; G21-OD-12 resolved; T-34, TS-46 | §4.11.1 |
| M3 | Incidents to the adversary's store; dedup key lacked the form | **Fixed.** Independent Authority intake plus SIEM; observation gains form id, revision and section; dedup key defined; T-35, TS-47 | §4.7 |
| M4 | Option lists uncovered; one-step registration open | **Fixed.** Option-list heads (G21-TD) with verified sync; C14b ownership split stated; one-step registration refused then removed with a migration; T-32, T-33, TS-41, TS-45 | §4.10, §4.11.2, §4.12 |
| M5 | Drafts launder tampering | **Fixed.** Authority draft head registered on every save (chosen over the diff echo, with justification); G21-OD-09 superseded; T-20 updated, TS-48, TS-49 | §4.9 |
| M6 | Scheme migration, encoder pinning, key rotation unspecified | **Fixed.** Repository-owned frozen encoder; per-version/per-head migration command verifying under the old scheme; rotation and compromise procedure; TS-53, TS-54 | §4.2.2, §4.13 |
| M7 | Opaque digests; permissions coarser than columns | **Fixed.** Bodies in commands; Authority computes digests, derives changed columns and applies the permission map, checks protection facts and bindings; G21-OD-10 partly resolved; TS-26, TS-52. Today's single design permission for version behaviour recorded as pre-existing G21-F-01 | §4.3.3, §5, §11 |
| m1 | Stale code facts | **Fixed.** All references re-verified against `main` `919b6394`; designer reads added (G21-VP-15); TS-29 reworded to "serialized from the verified model" | §2, §4.6, §9 |
| m2 | Parser not strict | **Fixed.** `canonical_layout_text` mandatory (G21-OD-04 resolved); strict reader as a new obligation with a whole-environment regression test; fixed-point check at publication | §4.2.2, TS-02, TS-04 |
| m3 | Size caps disagreed | **Fixed.** 6 MiB canonical-byte cap reconciled with the 1,000,000-character input limit; §7 sized for non-Latin layouts; G21-OD-07 resolved | §4.2.2, §7 |
| m4 | Write TOCTOU | **Fixed (closed, not accepted).** Metadata revision bound into content and import execution commits; `FORM_METADATA_CHANGED`; T-37, TS-50 | §4.9 |
| m5 | Pending/RecoveryBlocked underspecified | **Fixed.** Recovery driver, bounded durations with alerting, dual-approved replay with journaled-body evidence, never registering current rows; G21-OD-14 | §4.3.5 |
| m6 | Head lifecycle; relationship permission | **Fixed.** Head created atomically with `RegisterFormDefinition`; relationship changes require design on both forms | §4.3.6, §4.3.3 |
| m7 | Confidentiality dependency unstated | **Fixed.** Dependency on Amendment A1 and the Authority protection barrier written down; File-field protection source confirmed (always encrypted) | §2.2 |
| m8 | Attested provenance | **Fixed.** `Attested` distinct in Authority, diagnostics and PB-12 evidence; never reported as verified authentic; weak evidence stated | §6, §5 |
| m9 | Authority-side cost | **Fixed.** Authority-side and per-card costs added to the budget and measurements | §7, TS-58 |
| m10 | PRD-7 obligations | **Fixed.** PRD-7 scope listed, including the C14b §3.1 amendment, C14b §3.7 adoption, reviewer independence and required evidence | §12, §4.10 |

No finding was left unresolved within scope. Items that remain open by nature (not deficiencies of this design): B1-C191 verification of
implemented code, G21-F-01 (Authority permission model), and the implementation and independent review of everything above.

**Targeted AI re-review (2026-12-02).** One read-only, fresh-context Claude Code subagent re-reviewed the corrections at `5eb44278` against
`10491a7b` (**an AI review: not independent, not human, not PRD-7, not an acceptance**). It confirmed B1–B3 and M1–M7 as resolved with no
fail-open path introduced, and found one material cross-document finding (X-1) and three minor findings for this document (m-5…m-7); the
C14b-only findings (CM-1, CM-2, m-1…m-4) are recorded in C14b §16. The orchestrator's binding dispositions were applied exactly.
**Owner-delegated design disposition (C-234): approved as a design; not independent.** G21 remains **OPEN**, not implemented, and PRD-7 is
outstanding.

| Finding | Summary | Disposition | Where |
|---|---|---|---|
| X-1 | §4.10 claimed C14b's `Registered`/`Abandoned`/`RecoveryBlocked` meant the same as here; provenance names and pending-read semantics differed; only some C14b head keys listed; stale "Replayable journal" reference | **Fixed.** One vocabulary with an explicit mapping table (`Prepared` → `Committed` (here `Registered`) → `Finalized`, `Abandoned`, `RecoveryBlocked`; provenance `Command`/`Attested`/`TrustOnFirstUse`); head provenance `Registered` renamed `Command`; all twelve C14b head keys listed; deliberate pending-read divergence recorded (C14b serves the last finalized state; G21 fails closed, G21-OD-02); reference fixed to C14b §3.7.4; option-list routing restated | §4.10, §4.3.6, §5, §6 |
| m-5 | "No outcome is ever derived from BusinessDb rows" overstated: an unexpired `Prepared` change is committed or abandoned from the staged rows | **Fixed.** Reworded: that pre-commit decision is harmless (both outcomes precede the commit point, which rechecks permission); no post-commit outcome is ever derived from BusinessDb | §4.3.3 |
| m-6 | Draft crash after the Authority commit produced a false incident and a lost draft | **Fixed.** Draft bytes staged first with an untrusted pending-draft marker; the Authority commit is the only commit point; a crash after it finalizes from the staged bytes without a client retry or an incident; TS-49 extended | §4.9, §5, §9 |
| m-7 | Two-approver relaxation of enforcement was unbounded | **Fixed.** Refused for organizations created `Enforced`; available only for pre-G21 organizations during the §6 rollout; a Level 2 production claim requires every organization `Enforced` (PB-12); TS-31 extended | §4.11.1, §9 |
