# G21 — Signed Form Metadata: Design

**Status (2026-11-30):**

| Item | State |
|---|---|
| Document | **Design for independent review.** Design and documentation only. It is not an implementation, not a contract amendment and not an authorization to implement |
| Authorization | Phase C14 WP6 (`PHASE_C14_WP0_LOCALIZATION_PROPOSAL.md` §3.9, §10, §12; decision C-227); roadmap **RM-3 (approved)**: "G21: design in Phase C14, independent review in PRD-7"; **OD-C14-10 A** (translations do not join the Authority's `PublishedFieldEntry` in C14; G21 read verification is the remedy) |
| Implementation | **None.** No code, migration, configuration, test or data change. Nothing in this document is built or verified |
| G21 | **OPEN.** Published labels, translations, form names, option catalog text and relationship labels are **not verified at read time**. This document does not close G21 and makes no claim that the gap is closed |
| Review | Prepared by the implementing assistant (C14 lane L-G21). **Not an independent review.** The independent review is PRD-7 |
| Baseline | `main` `d67626f0` (C14 WP-0 integrated). Layout schema version 2 on `main`; schema version 3 is being implemented in parallel C14 lanes as specified in the C14 design §3.4 |

**Identifiers introduced** (prefix `G21-`, unused in the repository at the time of writing): metadata tiers G21-TA..G21-TC; verification
points G21-VP-01..G21-VP-14; threat cases G21-T-01..G21-T-28; tests G21-TS-01..G21-TS-40; residual risks G21-R-01..G21-R-08; open
decisions G21-OD-01..G21-OD-12.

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
**Record reads, record writes, exports, history, sharing dialogs and every list that shows a form name do not.**

This design closes the gap in three tiers, each anchored in the Authority rather than in BusinessDb:

- **G21-TA — published versions (immutable).** Every business read that uses a published layout recomputes the layout digest from the
  stored bytes and compares it with the Authority-registered digest for that exact version id. The comparison covers labels, help text,
  option snapshots and every translation in all ten form languages, because they are all inside the layout. The record's version pointer
  (`current_form_version_id`) is checked against the Authority's latest registered publication. Mismatch fails closed.
- **G21-TB — form identity metadata (mutable).** Form name, description, name source language, `form_definition_translations`, lifecycle
  status and version behaviour form one canonical **identity section**. Its digest is committed in the Authority by an authorized,
  revision-checked command whenever it changes, and verified wherever a form name or description is shown.
- **G21-TC — form catalog metadata (mutable).** Field definitions, option catalog rows (text, order, active state), repeating-group
  definitions and relationship definitions (including relationship display names) form further sections of the same per-form manifest,
  committed and verified the same way. Writes validate option membership against the verified catalog; record surfaces display labels from
  the verified version snapshot.

Translations never enter the Authority's `PublishedFieldEntry` (OD-C14-10 A): search approvals keep comparing ids and source-language
labels, so a translation-only publish registers a new layout digest without invalidating any approval. Form-name translations live in the
identity section, which no search approval reads.

The rollout is Off → ReportOnly → Enforced per organization, after a dual-approved baseline attestation for metadata that predates
registration. Until that sequence completes in an organization and the tests in §9 pass, nothing in this document protects anything.

---

## 1. Scope and normative sources

In scope: published layouts (`form_versions.layout_json`) including C14 schema v3 translations and option snapshots; the version pointer and
version behaviour; form names and descriptions and their translations (`form_definitions`, `form_definition_translations`); field
definitions; the option catalog (`field_options`); repeating-group definitions; relationship definitions and their display names; the
signed catalog structure that C14b needs for §4G organization catalogs (outline only, §4.10).

Out of scope here: record content (G03, already Authority-anchored); authorization graph (G02); search completeness (G06); unpublished
drafts beyond the narrow publish check in §4.9 (G21-R-03); confidentiality of plaintext metadata against a BusinessDb reader (metadata is
designer-authored presentation text and is readable by a database reader; this design protects integrity only).

Normative sources:
- **CLAUDE.md §4L** (keyed integrity, canonical encoding, verification on every security-relevant read, fail closed, no silent re-signing,
  anti-rollback, coverage inventory §4L.1 and §11 #82); **§4M** (business database never authoritative; Authority-anchored state);
  **§4O** ("Form-version metadata and authorization graph are independently integrity-protected in their respective registries"); **§4N**
  (prepare/commit/resolve, fail-closed pending states); **§4R** (no rollback through restore); **§4F/§4G** (translations, frozen per
  version; organization catalogs).
- **SECURITY_GAP_ASSESSMENT.md** G21 row (P1; production Level 2 blocker; "Design review of an Authority-anchored signed form-version/option
  snapshot … validated on every write and read; or explicit independent risk acceptance. No unreviewed fix."); **docs/PHASE_C5_STATUS.md**
  §11.4 (U11 assessment, severity Medium).
- **PHASE_C14_WP0_LOCALIZATION_PROPOSAL.md** §1 (integrity today), §3.4 (layout v3, NFC, pinned encoder, digest), §3.5 (form-name
  translations, unsigned), §3.9 (G21 obligation), §4, §12, §13.
- **FORWARD_ROADMAP_PROPOSAL.md** RM-3; rows C14, C14b, PRD-7.
- `docs/dynamic-forms/row-integrity-format.md` (canonical typed encoding conventions reused in §4.3.2).

---

## 2. Current state (stated precisely)

### 2.1 What the Authority holds today

| Authority record | Since | Content | Used by |
|---|---|---|---|
| `PublishedFormVersion` (`FieldSearchEntities.cs`) | C7 M2 (C-67) | organization, form id, version **number**, `LayoutDigest` (SHA-256), `LayoutDigestScheme` = `layout-digest/v1`, field manifest (per field: id, data type, classification, protection mode, source label ≤ 300, option snapshot ids and source labels ≤ 300, repeating flag), layout title snapshot | search approvals and capabilities (`CommandPlanner.FieldSearch.cs`), import approval (`ImportRules.cs:118`) |
| `FormVersionPublication` | C-188 (2026-11-24) | the same, plus **`BusinessFormVersionId`** and state Pending/Registered/Abandoned | publication barrier, recovery, import approval and execution (`ImportRules.cs:125`) |
| Record header leaf (row-integrity `form_records` schema 2) | Stage A | signed `form_definition_id` and `created_form_version_id` of each record | record verification |

The digest is computed only by the business runtime: SHA-256 over the UTF-8 bytes of `FormLayoutCodec.Serialize(FormLayoutCodec.Parse(
storedLayoutJson))` (`FormDesignerHandlers.AuthorityRegistration.cs:76-91`; the same function in `ImportCatalog.cs:96-97`). The column is
`jsonb`, so the stored text is re-canonicalized before hashing. The Authority never sees the layout bytes; it stores the digest it is given
together with the field manifest the business built from the same layout.

### 2.2 The read-time gap

- **Published layouts are not re-checked on read.** `VerifiedRecordReader.cs:221` parses `version.LayoutJson` from BusinessDb and hands it to
  every record surface (view, edit, history, restore, lifecycle, documents, upload sessions) without comparing it with the registered digest.
  The same holds for `CreateFormRecordHandler.cs:180` (new records), `ExportGenerationService.cs:578` and `ExportJobHandlers.cs:327`
  (exports), and the designer's version comparison (`FormDesignerHandlers.VersionComparison.cs:143`). The only business paths that compare
  the digest with the Authority are C-188 publication recovery and C13 imports.
- **The complete-record response returns the raw stored text** (`GetFormRecordHandler.cs:103`, `version.LayoutJson` for complete reads), not
  the canonical re-serialization, so even a verified digest would not cover what the client receives unless the response is rebuilt from
  the verified bytes (§4.2.4).
- **Version selection is unverified.** Latest and Hybrid behaviour select `form_definitions.current_form_version_id`; Historical uses the
  signed `created_form_version_id`. The pointer and `form_definitions.version_behavior` are unsigned, so a database administrator can make a
  record render or validate against another (older or newer) version of the same form.
- **Labels from the relational catalog are unverified.** Record and history responses carry `FieldDisplayName`, `FieldDescription`,
  `FieldClassification` and `OptionDisplayText` from `field_definitions` / `field_options` (`GetFormRecordHandler.cs:83-86`,
  `RecordHistoryHandler.cs:95-97`, `RestorePlanner.cs:166`), which the web client uses as fallbacks in history, sharing and option display
  (`historyModel.ts:62`, `EditShareDialog.tsx:58`, `options.ts:97,103`). Exports fall back to them too (`ExportRecordSource.cs:169,180`).
- **Option membership on write is unverified.** `CandidateBuilder` validates option keys and availability against the `field_options` rows
  (`CandidateBuilder.cs:536-580, 793-794`; OPT-4G1). A database administrator can insert or reactivate an option; an authorized user can then
  select it and the Authority signs the authorized write (U11).
- **Form names, descriptions and their translations are unsigned.** `form_definitions.form_definition_name` / `form_definition_description`
  are read on ≈46 surfaces (record lists, `ListRecordsHandler.cs:65`, `RecordListIndexedEngine.cs:110`, dashboard, notifications, sharing,
  audit explorer, related forms). C14 adds `form_definition_translations` with the same status: **unsigned, no manifest, no Authority
  digest** (C14 design §3.5).
- **Relationship display names are unsigned** (`form_relationship_definitions.relationship_display_name`, returned by
  `GetFormRecordHandler.cs:106`; also snapshotted into published layouts by `SnapshotLabels`).
- **Versions not covered by registration.** Versions published before C7 M2 have no Authority record. Versions published between C7 M2 and
  C-188 are registered by **number** only, without the business version id.

Consequence (unchanged from U11, extended by C14): a BusinessDb administrator can relabel a field, an option or a form in any language, swap
translations, replay an older text or point a form at another of its versions, and every reader sees the altered meaning. This has **no
confidentiality or authorization impact**: no access is granted, no protected value is decrypted, and search, sharing and content
verification stay Authority-decided. It is an integrity-of-meaning gap, severity Medium, a production Level 2 blocker (C5 §11.4).

### 2.3 Trust assumptions

- The Level 2 adversary controls BusinessDb (read and write, including the business schema owner) but not the Authority, its database, its
  signing keys or the business runtime process (§4M).
- The business runtime computes digests and the Authority stores them. A compromised business runtime can register a false layout or false
  catalog metadata and can skip verification. That is outside the Level 2 threat model, as for every other business-computed digest, and is
  recorded as G21-R-01.

---

## 3. What must be integrity-protected

| Metadata | Where it lives | Mutability | Tier | Anchor |
|---|---|---|---|---|
| Published layout: title, sections, field labels, help text, placeholders, validation rules, conditional rules, dependencies, defaults, grid placement, protection snapshot, related-list labels | `form_versions.layout_json` | immutable | G21-TA | registered layout digest |
| Option snapshots in a published layout (ids, keys, labels, order, active flag) | inside the layout | immutable | G21-TA | registered layout digest |
| Layout v3 translations in all ten languages (`titleTranslations`, section/field/related-list `translations`, option snapshot `translations`, `sourceLanguage`) | inside the layout | immutable | G21-TA | registered layout digest |
| Version identity: version id, form id, version number, schema version | `form_versions` columns | immutable | G21-TA | `FormVersionPublication` (id, number, digest) |
| Current version pointer | `form_definitions.current_form_version_id` | changes on publish | G21-TA | latest Registered `FormVersionPublication` |
| Form name, description, name source language, lifecycle status, version behaviour, name-translations revision | `form_definitions` | mutable | G21-TB | identity section digest |
| Form-name translations (active rows: language, name, description) | `form_definition_translations` | mutable (soft removal) | G21-TB | identity section digest |
| Field definitions: key, display name, description, data type, classification, protection mode, option selection mode, group, lifecycle | `field_definitions` | mutable | G21-TC | fields section digest |
| Option catalog: id, field, key, display text, sort order, active flag | `field_options` | mutable | G21-TC | options section digest |
| Repeating-group definitions: key, lifecycle | `group_definitions` | mutable | G21-TC | groups section digest |
| Relationship definitions hosted by the form: key, display name, child form id, minimum/maximum, lifecycle | `form_relationship_definitions` | mutable | G21-TC | relationships section digest |
| Organization catalogs and option-availability policies (§4G) | C14b tables | mutable | C14b | per catalog manifest (§4.10) |

Not covered by this design: draft layouts (`form_drafts`, G21-R-03); `sourceDigest` values (designer metadata inside the layout; covered
incidentally by the layout digest once published); global catalogs compiled into the code (`RegionalCatalog`), whose integrity is that of the
signed build (PB-11).

---

## 4. Design

### 4.1 Principles

1. **The Authority is the anchor, not BusinessDb.** No verification compares business rows with digests or signatures stored in BusinessDb.
   A digest stored only in BusinessDb proves nothing against the Level 2 adversary.
2. **Verify before use.** Metadata is verified before it is rendered, projected, used to validate a write, exported or compared. A record
   surface never falls back to unverified metadata.
3. **Fail closed, never repair.** A mismatch denies the operation (or withholds the text on a list surface), records a security incident and
   is never resolved by recomputing and re-registering the current BusinessDb state (§4L.6).
4. **Ids, not text, carry meaning for security.** Nothing in this design makes a label an identifier. Search approvals keep binding to ids
   and source-language labels already held by the Authority (OD-C14-10 A).
5. **Reuse.** Tier A reuses the existing `layout-digest/v1` registration and the C-188 prepare/resolve barrier. Tiers B and C reuse the same
   command pattern, the row-integrity typed encoding and the existing incident recorder.
6. **No signing oracle.** The Authority accepts a new digest only through a typed, authorized, revision-checked design command; there is no
   "register this digest" endpoint usable without design authority on that form.

### 4.2 G21-TA — published versions

#### 4.2.1 Registration (unchanged except where stated)

Publishing keeps the C-188 sequence: `PrepareFormVersionPublication` (with digest and field manifest) before the business commit,
`ResolveFormVersionPublication` after it. The digest scheme stays `layout-digest/v1` for every schema version (v1, v2, v3): it is a digest of
the canonical serialization, whatever the schema version. Translations and option-snapshot translations are inside that serialization and
therefore inside the digest; they are **not** added to the field manifest (OD-C14-10 A, §4.5).

Added by G21: the prepared payload carries the layout's `layoutSchemaVersion` and the canonical byte length, which the Authority stores
with the publication and returns on verification (a cheap pre-check and a bound for the size budget, §7).

#### 4.2.2 Canonical serialization

`layout-digest/v1` is SHA-256 over the UTF-8 bytes of `FormLayoutCodec.Serialize(model)`, where `model` is the strict parse of the stored
layout. For the digest to be stable for the lifetime of every registered version:

- **Pinned encoder.** The serializer's `Encoder` is set explicitly to the behaviour of `JavaScriptEncoder.Default` as of .NET 10 (every
  non-ASCII character and the HTML-sensitive ASCII characters escaped as `\uXXXX`), as the C14 design §3.4 requires. A runtime upgrade that
  changes default escaping must not change these bytes; conformance vectors detect it in CI (G21-TS-01).
- **Byte stability across codec versions.** For every stored v1 and v2 layout, `Serialize(Parse(stored))` must produce exactly the bytes it
  produced when the version was registered. A codec change that adds a default-valued property, reorders properties or changes number
  formatting for an older schema version silently breaks every registered digest of that schema version. Rule: older schema versions
  re-serialize byte-identically (regression vectors per schema version, G21-TS-02); otherwise a new scheme id (`layout-digest/v2`) with a
  reader for both is required. (This constraint applies to the C14 v3 codec work now; it is handed to the owning lane as a request.)
- **Deterministic maps.** Translation maps and option-translation maps serialize with ordinal-sorted keys (C14 §3.4).
- **Unicode.** Every text is NFC before it is stored (C14 §3.4). The strict reader **refuses** a stored v3 layout containing non-NFC text,
  bidirectional controls or disallowed format characters rather than normalizing it, so canonically equivalent substitution is detected as a
  refusal, never silently accepted. The digest is computed over the stored code points exactly; verification never normalizes.
- **Strict parse.** Unknown properties, duplicate keys (which `jsonb` cannot hold, but a text column could), invalid ids and out-of-range
  values are refused by the parser; a layout the parser refuses yields no digest and never matches.

Recommended storage change (G21-OD-04): add `form_versions.canonical_layout_text` (`text`), holding the exact canonical bytes written at
publish. Verification then hashes the stored bytes directly without a parse and re-serialize round trip, the parsed model can be cached by
digest (§4.8), and codec evolution can no longer break the digest of an existing version. The `jsonb` column stays for existing SQL use;
reads that need verification use the text column only.

#### 4.2.3 Read-time verification of a version

For every published version a business operation uses:

1. Obtain the expected registration for the **version id** from the Authority: `(state, formVersionNumber, layoutDigest, scheme,
   layoutSchemaVersion, canonicalByteLength)`. For record operations it is returned with the existing `VerifyRecordProjection` call (the
   business passes the version ids it selected; no extra round trip). Elsewhere a batched read-only query returns registrations for a set of
   version ids.
2. Require: state `Registered`; organization, form id and number equal to the stored row; scheme known; digest of the canonical bytes equal
   to the registered digest (constant-time comparison).
3. Only then parse (or take the cached parse for that digest) and use the layout.

A version whose publication is `Pending` is reported as pending (retryable, no incident, §4.7) — the C-188 barrier already makes it
unsearchable, and §4L.4 requires pending states to fail closed. A version with no registration fails closed as unregistered (§6 handles
legacy versions before enforcement).

#### 4.2.4 Response built from verified bytes

Every response that carries a layout is serialized from the verified model (or the verified canonical text), never from the raw stored
`jsonb` text. For complete reads this replaces `version.LayoutJson` in `GetFormRecordHandler.cs:103`; partial reads already re-serialize the
projected model. Projection (§4H) happens **after** verification and is unchanged: translations travel with their elements and are removed
with them.

#### 4.2.5 Version pointer and behaviour

- Historical: the version id comes from the signed record header (`created_form_version_id`); §4.2.3 verifies it.
- Latest and Hybrid: the business's `current_form_version_id` must equal the `BusinessFormVersionId` of the Authority's latest `Registered`
  publication of the form. If the latest publication is `Pending` and its id equals the pointer, the read is pending (retryable). Any other
  difference fails closed (`FORM_VERSION_POINTER_MISMATCH`).
- `version_behavior` is part of the identity section (G21-TB), so a changed behaviour is detected before the layout is selected.

### 4.3 G21-TB and G21-TC — the form metadata manifest

#### 4.3.1 Structure

Each form has one Authority-held **form metadata head**: `(organization, form id, metadata revision, committed operation id, section
digests)`, with five sections:

| Section | Rows (business) | Canonical content per row |
|---|---|---|
| `identity` | the `form_definitions` row; active `form_definition_translations` rows | form id, organization id, name, description (or null), name source language, lifecycle status, version behaviour, name-translations revision; per active translation (sorted by language code, ordinal): language code, translated name, translated description (or null), source digest |
| `fields` | `field_definitions` of the form | field id, key, display name, description, data type, classification, protection mode, option selection mode, group id (or null), lifecycle |
| `options` | `field_options` of the form's fields | option id, field id, key, display text, sort order, active flag |
| `groups` | `group_definitions` of the form | group id, key, lifecycle |
| `relationships` | `form_relationship_definitions` whose parent is the form | relationship id, key, display name, child form id, minimum and maximum count, lifecycle |

Rows in each section are ordered by primary key (UUID byte order). Soft-removed translation rows are excluded (their removal is a change of
the section). Audit columns (`created_on`, `modified_by_user_id`, …) are excluded: they describe history, not meaning, and are covered by the
audit stream. The section split lets a list surface verify only the `identity` section without loading field and option rows (§7).

#### 4.3.2 Canonical encoding (`form-metadata/v1`)

Binary, reusing the conventions of `docs/dynamic-forms/row-integrity-format.md`: big-endian integers; `UUID16` in RFC 4122 network order;
`Text` as `UInt32BE(byte_len) || UTF-8`; explicit null markers; booleans as one byte; typed tags as in row-integrity v1.

```
section_digest = SHA-256(
     "EnterpriseForms/FormMetadata/v1/" || section_name || 0x00
  || UUID16(organization_id) || UUID16(form_definition_id)
  || UInt32BE(row_count)
  || for each row in primary-key order:
       UInt32BE(field_count) || for each designated column in the documented order: tag || encoded value )
```

Differences from row-integrity v1, both deliberate:
- **No normalization on read.** Texts must already be NFC (enforced at write by the business validators, C14 §3.4). The encoder refuses a
  non-NFC text instead of normalizing it, so a canonically equivalent rewrite is a refusal (G21-T-17).
- **Unkeyed digests.** The anchor is the Authority-held value, obtained over the authenticated Authority channel, so a keyed MAC adds no
  protection against the Level 2 adversary here; see G21-OD-01 for the §4L.1 RowSignature question.

The column list and order for each section, with cross-language test vectors (Latin, French accents, Arabic, Devanagari with ZWJ/ZWNJ, Han,
empty versus null description), are fixed in a format document `docs/dynamic-forms/form-metadata-format.md` written with the implementation.

#### 4.3.3 Changing metadata: prepare, commit, resolve

Every business operation that changes a covered row (create form, rename, edit description, change name source language, `PUT
/name-translations`, change version behaviour, archive or delete, add or edit a field, add, rename, reorder, deactivate or reactivate an
option, create or edit a group or relationship definition) follows the C-188 shape, under a per-form metadata lock in BusinessDb:

1. Validate the change and build the post-change rows in memory; compute the post-change digests of the affected sections.
2. `PrepareFormMetadataChange` to the Authority: form id, **expected metadata revision**, affected section names, their new digests, change
   kind; authorized by design authority on the form (the same `design_form` permission the business handler checks), re-checked at the
   Authority's current authorization revision; idempotency key bound to the request digest. The Authority refuses if the expected revision is
   stale or another change is pending (`FORM_METADATA_PENDING`).
3. Business commit (rows, audit envelope, outbox) in one transaction.
4. `ResolveFormMetadataChange(Registered)`: the Authority advances the head (new revision, new section digests, committed operation id).
   On an unknown commit outcome nothing is guessed; the change stays pending.

**Recovery** (no new change needed): under the metadata lock the business recomputes the affected sections from BusinessDb. Stored digests
equal to the pending digests → resolve `Registered`; equal to the committed digests → resolve `Abandoned`; anything else → `RecoveryBlocked`
(the form's metadata stays unverified and fails closed until an exceptional, separately authorized repair procedure, as C-191). Both
candidate states were authorized by a design command, and a wrong resolution can only make reads fail closed, never accept an unauthorized
state; an attestation like C-191's is therefore not required here (G21-OD-03 records this choice).

Concurrency: the Authority revision CAS serializes metadata changes per form. The business keeps its own optimistic tokens
(`form_definition_revision`, `name_translations_revision`, `draft_revision`, field and option revisions); the Authority revision is an
additional precondition, not a replacement.

#### 4.3.4 Reading metadata

1. Obtain the form's committed head (and any pending change) from the Authority: with `VerifyRecordProjection` for record reads; through a
   batched read-only query for list surfaces (up to the page size, §7).
2. Load the rows of the sections the operation needs (record reads already load fields, options and groups, `VerifiedRecordReader.cs:202-
   204`; translations and relationships are added), encode, hash, compare per section.
3. Only verified rows are used. A section that matches a pending digest is pending (retryable); a mismatch fails closed (§4.7).

### 4.4 `form_definition_translations`

The table (C14 §3.5) is covered as part of the `identity` section rather than by a per-row signature or a separate manifest, because every
surface that shows a form name needs the whole identity (name, source language, translations) to apply the §4F fallback chain, and a
partial set would itself be a substitution channel (deleting the `fr` row makes the English name appear). Consequences:

- Insert, update, soft removal and undelete (clearing `translation_removed_on`) of any row change the identity digest and are detected.
- Moving a row to another form or organization (changing `form_definition_id` or `tenant_id`) removes it from one form's section and adds it
  to another's; both mismatch.
- Replaying an older set of rows (a restored backup) mismatches the current Authority head, whose revision is monotonic.
- The `PUT /name-translations` handler (one transaction, aggregate ETag, C14 §3.5) becomes one metadata change: prepare with the new
  identity digest, commit, resolve.
- Responses keep returning `formNameTranslations` only where the form name is authorized (C14 §3.5); verification happens before that
  projection and never adds data to a response.

### 4.5 Translation-only publishes and search approvals

- A translation-only change of a draft changes the canonical layout and therefore the registered digest of the next version. The field
  manifest sent at prepare contains ids, types, classification, protection, **source-language** labels and option snapshot ids with
  **source-language** labels only — unchanged. `PlanRegistrationAsync` compares entries with `SameApprovedEntry`, finds them equal and
  carries each Active approval over to the new version number and digest (`CommandPlanner.FieldSearch.cs:270-274`). No approval is
  invalidated. G21 keeps this: translations are verified through the layout digest at read time, never through the field manifest.
- A change of `sourceLanguage` that also changes a source label changes the entry and invalidates the affected approval, as any label change
  does today.
- Metadata changes (G21-TB/TC) are a separate Authority registry. They never read or change field search approvals. A rename of a form or
  an edit of its name translations has no effect on search. An option catalog change does not affect search either, which uses the
  registered option snapshot (C7 M2).
- Required tests: G21-TS-20 (translation-only publish keeps every Active approval and the carried approval binds the new digest),
  G21-TS-21 (form-name translation change leaves approvals and capabilities unchanged).

### 4.6 Verification points in the business runtime

| ID | Operation | Code location (baseline) | Verifies |
|---|---|---|---|
| G21-VP-01 | Record view and edit read (also history, restore, lifecycle, documents, upload sessions, related-form child reads, which use the reader) | `VerifiedRecordReader.cs:194-221` | view and edit versions (TA), pointer for Latest/Hybrid, identity, fields, options, groups, relationships (TB/TC) |
| G21-VP-02 | Record response projection | `GetFormRecordHandler.cs:83-106` | response built from verified layout and verified catalog rows only (§4.2.4) |
| G21-VP-03 | Record history and restore planning | `RecordHistoryHandler.cs:95-106`, `RestorePlanner.cs:166` | labels from the verified version snapshot; catalog fallback only from verified rows |
| G21-VP-04 | Record create | `CreateFormRecordHandler.cs:170-180` | current version (TA, pointer), fields/options/groups (TC) before `CandidateBuilder` |
| G21-VP-05 | Record edit, shared contributor edit, restore write | `CandidateBuilder` callers | edit version (TA), option membership and availability from the verified `options` section |
| G21-VP-06 | Export generation and job planning | `ExportGenerationService.cs:578`, `ExportJobHandlers.cs:327`, `ExportRecordSource.cs:169,180` | versions (TA) and fallback labels (TC); proposed: the export manifest records the verified layout digest (it does not today) |
| G21-VP-07 | Import planning and execution | `ImportCatalog.cs:96-118` | already compares the layout digest with the Authority at approval and execution (C13 §3.5); G21 adds TB/TC and switches to the shared verifier |
| G21-VP-08 | Record lists and indexed list engine | `ListRecordsHandler.cs:65-76`, `RecordListIndexedEngine.cs:110-120` | identity section per form shown (batched) |
| G21-VP-09 | Dashboard, notifications, tasks, sharing ("my access", access requests), audit explorer and security overview targets, related-form child names | `DashboardSectionHandlers.cs:170`, `NotificationHandlers.cs:50`, `MyAccessHandlers.cs:24`, `AccessRequestHandlers.cs:746`, `AuditExplorerHandlers.cs:231`, `SecurityOverviewHandler.cs:102`, `ChildRecordHandlers.cs:37`, `IRecordDisplayDirectory.cs:26` | identity section per form shown |
| G21-VP-10 | Form catalog and designer lists; form definition reads | FormDefinitions/FormDesigner handlers | identity (all callers), fields/options/groups/relationships (designers) |
| G21-VP-11 | Publish: snapshot of catalog labels and options, `NO_DRAFT_CHANGES` comparison, publish impact | `FormDesignerHandlers.cs:1285-1300`, `SnapshotLabels` | TC sections before the snapshot is built; current version (TA) before comparison |
| G21-VP-12 | Version history, comparison and restore-to-draft | `FormDesignerHandlers.VersionComparison.cs:71-148`, `FormDesignerHandlers.cs:1365` | each published version compared or restored (TA) |
| G21-VP-13 | Search builder labels | `FieldSearchHandler.cs:61` | already Authority-sourced; unchanged |
| G21-VP-14 | Background jobs that read metadata (export, import, notification fan-out) | worker handlers | the same checks as their interactive counterparts; no job-only bypass |

Verification lives in one shared FormDefinitions public port (for example `IVerifiedFormMetadataReader`), so every feature consumes the same
implementation (ADR-ARCH-001; no feature-local re-implementation).

### 4.7 Fail-closed behaviour

| Condition | Record read or write, export, import, publish | List surface (name only) | Incident |
|---|---|---|---|
| Layout digest mismatch; unknown scheme; parse refusal (incl. non-NFC v3) | 423 `FORM_METADATA_INTEGRITY_FAILED`; nothing rendered or written | n/a | `ConfirmedIntegrityMismatch` |
| Version unregistered (enforcement on) | 423 `FORM_VERSION_NOT_REGISTERED` | n/a | `ConfirmedIntegrityMismatch` (after §6 baseline; none before) |
| Version or metadata change pending | 409 `FORM_METADATA_PENDING`, retryable | name withheld for that item, marked pending | none |
| Version pointer differs from the latest registered publication | 423 `FORM_VERSION_POINTER_MISMATCH` | n/a | `ConfirmedIntegrityMismatch` |
| Section digest mismatch | 423 `FORM_METADATA_INTEGRITY_FAILED` | item shown without its name and description: a neutral code-based placeholder ("Form name unavailable") and an integrity marker; the item's id and record data follow their own checks | `ConfirmedIntegrityMismatch` (one per form and revision, deduplicated) |
| Authority unavailable | 503 `AUTHORITY_UNAVAILABLE` (record reads already require the Authority) | names withheld, page still served if its own data verified | `VerificationServiceUnavailable` |
| Metadata `RecoveryBlocked` | 423 `FORM_METADATA_INTEGRITY_FAILED` until separately authorized repair | name withheld | `IntegrityQuarantine` |

- Error responses never say which element, language or section failed (no disclosure of unauthorized structure); the incident record holds
  the section name, form id and revision for operators.
- The new codes join the C14 code catalogue with English and French reasons (C14 §3.3).
- A list never substitutes another text (for example the field catalog name or an older cached name) for a withheld name.
- Fail-closed metadata never blocks a security operation that does not depend on it (revocation, ownership transfer by id); it does block
  any operation that displays or validates with it.

### 4.8 Caching bound to revision

- **Never cache a verification outcome** ("form X is valid"). Each request recomputes the digest of the bytes it uses (§4L.5).
- **Content-addressed parse cache:** parsed layout models keyed by `(organization, layout digest)`; safe because the key is recomputed from
  the bytes on every read. Same for encoded section bytes keyed by section digest.
- **Expected registrations of `Registered` versions** are immutable and may be cached in process memory keyed by `(organization, version id,
  Authority recovery epoch)` once obtained from the Authority. A recovery epoch change (§4R.5; not yet implemented) or any Authority-reported
  inconsistency flushes the cache. Until a recovery epoch exists, the cache lifetime is bounded (proposed 5 minutes, G21-OD-08).
- **Metadata heads are mutable** and are never cached across requests; they come with the request's Authority call and are bound to its
  authorization revision.
- Client caches (TanStack Query) hold only responses the server built from verified metadata; a metadata change is visible after the
  normal refetch. No client-side verification or trust decision exists.

### 4.9 Write-time use and the publish path

- Option membership and availability on every write (create, edit, shared edit, restore, import) are evaluated against the verified
  `options` section, never against unverified rows (closes the U11 write path once enforced). C14b organization availability policies are
  evaluated against their own verified catalog manifest (§4.10).
- Field types, groups and keys used by `CandidateBuilder` come from the verified `fields` and `groups` sections.
- Publishing builds `SnapshotLabels` from verified catalog sections. The draft itself is unsigned (G21-R-03). Proposed narrow mitigation
  (G21-OD-09): the publish-impact response returns the canonical digest of the exact snapshot the designer reviewed; the publish request
  echoes it; the server refuses the publish (`DRAFT_CHANGED_SINCE_REVIEW`) if the snapshot it is about to register differs. This detects a
  BusinessDb rewrite between review and publish, not one made before the designer opened the review.

### 4.10 Signed catalog structure for C14b (outline)

C14b's organization-managed catalogs and option-availability policies (§4G) use the same mechanism with an organization scope: one
Authority-held head per `(organization, catalog type key)` with a monotonic revision and a digest over the canonical rows (`organization-
catalog/v1`, same encoding rules), changed only by an `OrganizationOwner`-authorized prepare/commit/resolve command, verified on every lookup
and on every save path that validates availability (records, imports, preferences, background edits, APIs). Global facts compiled into the
code (`RegionalCatalog`, version `2026.11.1`) are verified by the signed build, not by this registry. C14b's WP-0 fixes the catalog types,
columns and vectors; this outline is binding only in its principles (Authority anchor, no business-only digests, fail closed, ids not text).

### 4.11 Alternatives considered

| Alternative | Why not chosen (or deferred) |
|---|---|
| HMAC `RowSignature` on each metadata row, verified on read, no Authority head | Detects row edits but not deletion, insertion of a whole signed row elsewhere, or replay of an older signed row set (§4L.4); still needs an Authority-anchored membership commitment, which alone already detects edits |
| Bind option key and label into each signed record value (U11 option 2) | Fixes the option label of existing values only; leaves layout, translations, form names and new-option injection open; changes the record leaf format (Merkle v2) |
| Send the full canonical layout to the Authority and let it compute the digest and derive the field manifest | Removes the business runtime from digest computation (narrows G21-R-01) at the cost of moving layout parsing into the Authority; worth considering after PRD-7 (G21-OD-10) |
| Add translations to `PublishedFieldEntry` | Refused by OD-C14-10 A: every translation-only publish would invalidate search approvals |
| One digest over the whole form metadata | List surfaces would have to load every field and option row of every form shown; the section split keeps list verification cheap |

---

## 5. Proposed schema and contract changes (implementation reference)

Authority (AuthorityDb, owned by the Authority's FieldSearch/FormRegistry feature; names follow the multiword rule and table-derived keys):
- `form_version_publications`: add `layout_schema_version` (int) and `canonical_layout_byte_length` (int); no change to existing digests.
- `form_metadata_heads`: `form_metadata_head_id` (PK), `organization_id`, `form_definition_id` (unique per organization),
  `metadata_revision` (bigint, monotonic), `committed_operation_id`, `identity_section_digest`, `fields_section_digest`,
  `options_section_digest`, `groups_section_digest`, `relationships_section_digest` (bytea, 32 bytes each), `metadata_format_scheme`
  (`form-metadata/v1`), `head_state_name` (`Committed` / `RecoveryBlocked`), `head_committed_on`.
- `form_metadata_changes`: `form_metadata_change_id` (PK), organization, form, `expected_metadata_revision`, `change_kind_name`,
  `prepared_section_digests_json`, `change_state_name` (`Pending` / `Registered` / `Abandoned`), preparing and resolving security command
  ids and timestamps. Append-only under the G08 journal-immutability rules.
- Security commands `PrepareFormMetadataChange`, `ResolveFormMetadataChange`, `AttestFormMetadataBaseline` (§6) and
  `SetFormMetadataEnforcement` (§6); read query `GetFormMetadataVerification(form ids, version ids)` returning registrations and heads;
  `VerifyRecordProjection` result extended with the registrations of the requested version ids and the form's head.

Business (BusinessDb, owned by FormDefinitions): optional `form_versions.canonical_layout_text` (G21-OD-04); a per-form metadata lock (the
existing publication lock may be reused).

API (`/api/v1`): no new endpoints for ordinary users; new Problem Details codes (§4.7); `GET /form-definitions/{id}/authority-registration`
(C-188) extended with the metadata head state for designers; security operator diagnostics for enforcement mode, mismatches and
RecoveryBlocked forms (SecurityOperations).

---

## 6. Migration, backfill and rollout

1. **Inventory (read-only).** Per organization: published versions by status — Registered with business id (C-188 onward), registered by
   number only (C7 M2 to C-188), unregistered (before C7 M2); forms by metadata head (none yet); layouts whose re-serialization does not
   match their registered digest (expected zero; any hit is a finding, never "fixed").
2. **Ship verification in `Off` mode**, then switch organizations to **`ReportOnly`**: every verification point runs, mismatches are
   recorded as incidents and metrics, nothing is blocked. ReportOnly is not acceptable for production Level 2.
3. **Baseline attestation** (per organization, one ceremony; design changes frozen by the metadata and publication locks):
   - compute section digests for every form and canonical layout digests for every version from BusinessDb;
   - compare with independent evidence: Authority `PublishedFormVersion` digests (C7 M2 onward), the most recent verified backup, the audit
     archive's form events (counts and change summaries; they carry no texts);
   - submit `AttestFormMetadataBaseline` with the full digest set; it requires two distinct approvers with step-up (the §4J dual-approval
     pattern), records provenance `Attested` (distinct from `Registered`), binds version ids to numbers for C7 M2–C-188
     registrations and registers pre-C7 M2 versions;
   - an attestation states only that BusinessDb matched the available evidence at that time; it cannot prove that rows were never tampered
     with before the attestation (G21-R-05).
4. **Exit ReportOnly** when the organization shows zero unexplained mismatches over an agreed observation period and the §9 tests have
   passed in that environment.
5. **Enforced.** `SetFormMetadataEnforcement(Enforced)` is monotonic per organization: it can be relaxed only by a dual-approved, audited
   command with a stated reason (no ordinary API or migration path), mirroring the irreversible-floor pattern of §4J.
6. **No re-signing of mismatched state.** A form that mismatches during baseline is excluded from attestation and stays unverified (fail
   closed under Enforced) until investigated; its metadata is never registered from the current BusinessDb rows to make it pass (§4L.6).
7. **Disaster recovery.** After a BusinessDb restore the Authority heads stay authoritative (§4R.1): restored metadata older than the head
   mismatches and fails closed; recovery replays the authorized changes or quarantines the form. Authority-side recovery must restore heads
   and publications with the journal, never from BusinessDb.

Development and Testing data: dev organizations may simply republish forms and re-enter metadata changes instead of attesting; that choice
is recorded per environment.

---

## 7. Performance budget (proposed, unverified)

Envelope from PB-09: 250 fields per form, ten form languages, record read p95 < 1 s, dashboard card < 2 s.

| Operation | Added work | Proposed budget (p95) |
|---|---|---|
| Record read, layout (TA) | canonical bytes (with `canonical_layout_text`: none; without: parse + serialize) + SHA-256; typical v3 layout 100–500 KB | ≤ 5 ms with the text column; ≤ 20 ms without |
| Record read, catalog (TB/TC) | encode and hash rows already loaded, plus translations and relationships | ≤ 5 ms |
| Authority round trips on record reads | none added (piggybacked on `VerifyRecordProjection`) | 0 |
| List page (≤ 100 forms shown) | one batched Authority query; identity rows for the forms shown | ≤ 15 ms |
| Metadata change (designer) | prepare + resolve commands | ≤ 300 ms, as publish today |
| Worst-case layout size | cap canonical layout bytes at draft save and publish (G21-OD-07; proposed 2 MiB) | bounded |

Measured items: p50/p95/p99 per verification point, cache hit rates, mismatch counts, pending counts and durations, Authority query
latency. Budgets are engineering targets to be confirmed by staging measurement (§4T.7); verification is never skipped to meet them.

---

## 8. Threat cases

Adversary: hostile BusinessDb administrator unless stated. "Detected" means detected at the next verification point and failed closed
under Enforced.

| ID | Attack | Outcome under this design |
|---|---|---|
| G21-T-01 | Rewrite a published field label in `layout_json` | TA digest mismatch; 423; incident |
| G21-T-02 | Rewrite a translation (any of the ten languages), help text or placeholder | TA mismatch |
| G21-T-03 | Swap translation objects between two forms, or between two versions of one form | TA mismatch for both |
| G21-T-04 | Copy a layout from another organization's form | TA mismatch (organization, form and version id binding) |
| G21-T-05 | Replace a version's layout with an older version of the same form (replay) | TA mismatch for C-188-onward versions (id-bound); for number-only registrations, prevented after the §6 id binding |
| G21-T-06 | Delete a `form_versions` row | operation fails (version missing); never substituted |
| G21-T-07 | Move `current_form_version_id` to an older or newer version | pointer mismatch (Latest/Hybrid); Historical unaffected (signed header) |
| G21-T-08 | Change `version_behavior` to show records with another version | identity mismatch |
| G21-T-09 | Rewrite a form name or description | identity mismatch; name withheld on lists; 423 on record operations |
| G21-T-10 | Insert, update, soft-remove or undelete a `form_definition_translations` row | identity mismatch |
| G21-T-11 | Move a translation row to another form or organization | identity mismatch for both forms |
| G21-T-12 | Restore an older set of form-name translations or catalog rows | mismatch with the Authority's monotonic head |
| G21-T-13 | Delete all translation rows so a fallback language is shown | identity mismatch (deletion changes the section) |
| G21-T-14 | Insert or reactivate an option, then wait for a user to select it | options mismatch; write refused before signing (closes U11 write path) |
| G21-T-15 | Relabel an option in the catalog | options mismatch; record surfaces display the verified snapshot label |
| G21-T-16 | Rewrite a relationship display name or its child form id | relationships mismatch; layout snapshot label covered by TA |
| G21-T-17 | Replace NFC text by a canonically equivalent decomposed form, or insert bidi controls | parse/encode refusal; mismatch |
| G21-T-18 | Rewrite `field_definitions` type, group or classification | fields mismatch; writes refused |
| G21-T-19 | Change `field_definitions.field_display_name` to alter history and sharing labels | fields mismatch; surfaces use verified snapshot labels |
| G21-T-20 | Edit a draft before publication | not detected by TA/TB/TC (draft unsigned); narrowed by the reviewed-digest check (§4.9); G21-R-03 |
| G21-T-21 | Rewrite a version that is pending registration | recovery finds the mismatch → RecoveryBlocked (C-191) |
| G21-T-22 | Restore a BusinessDb backup older than the Authority heads | mismatch; fail closed; no rollback of metadata (§4R) |
| G21-T-23 | Trigger mismatches to probe hidden structure through error differences | one generic code per class; no element, language or section in responses |
| G21-T-24 | Exhaust availability by tampering (denial of service) | accepted: integrity over availability (§4L.5); incidents alert operators |
| G21-T-25 | Runtime upgrade changes JSON escaping | CI vectors fail before release; in production a mismatch fails closed (availability, not integrity) |
| G21-T-26 | Business runtime registers a false layout or metadata digest | outside Level 2 (G21-R-01) |
| G21-T-27 | Forge a metadata change through the business API without design authority | Authority refuses prepare (permission re-checked at its revision) |
| G21-T-28 | Tamper with a form version between import approval and execution, or during export generation | imports already compare with the Authority-registered digest (C13); exports verify each version before use (G21-VP-06) |

---

## 9. Test plan

All adversarial tests run against real PostgreSQL 18 and the real Authority (Docker test profile), with hostile changes made through a
separate SQL connection as the business schema owner (the existing SEC-P and C-188 test harnesses). Unit vectors run in CI. Stage B and
Playwright tests are run only by the orchestrator, never against the development stack.

| ID | Kind | Test |
|---|---|---|
| G21-TS-01 | unit | Layout digest vectors: Latin, French, Arabic, Devanagari with ZWJ/ZWNJ, Han, Cyrillic; pinned encoder bytes; fails if runtime escaping changes |
| G21-TS-02 | unit | Byte stability: stored v1, v2 and v3 fixtures re-serialize to their recorded bytes and digests |
| G21-TS-03 | unit | `form-metadata/v1` vectors per section: empty vs null description, translation ordering, option ordering, NFC refusal |
| G21-TS-04 | unit | Strict parser refuses unknown properties, non-NFC v3 text, bidi controls, oversize layouts |
| G21-TS-05..12 | adversarial | G21-T-01, -02, -03, -04, -05, -07, -08, -17 each: record view, edit, history, export fail closed with the documented code; incident recorded; nothing written |
| G21-TS-13..17 | adversarial | G21-T-09, -10, -11, -12, -13: record operations fail closed; list surfaces withhold the name and never show a substitute |
| G21-TS-18 | adversarial | G21-T-14: injected or reactivated option refused on create, edit, shared edit, restore and import before any Authority content command |
| G21-TS-19 | adversarial | G21-T-15, -16, -18, -19: catalog relabels detected; record surfaces show verified snapshot labels only |
| G21-TS-20 | integration | Translation-only publish: every Active approval carried to the new version and digest; capabilities unchanged |
| G21-TS-21 | integration | Form-name translation change and option catalog change leave search approvals and capabilities unchanged |
| G21-TS-22 | integration | Draft → publish → restore → draft round trip in ten languages verifies at every step |
| G21-TS-23 | fault | Crash between prepare and commit, and between commit and resolve, for publication and metadata changes: pending reads return `FORM_METADATA_PENDING` without incident; recovery resolves Registered / Abandoned / RecoveryBlocked correctly |
| G21-TS-24 | fault | Authority unavailable: record operations 503; lists withhold names; no unverified fallback |
| G21-TS-25 | integration | Concurrency: two metadata changes with the same expected revision; exactly one succeeds; the other is refused without partial state |
| G21-TS-26 | security | Metadata change without design authority refused by the Authority; idempotent replay returns the original outcome |
| G21-TS-27 | security | Error responses identical for mismatches in authorized and unauthorized elements (no structure disclosure) |
| G21-TS-28 | integration | Partial (shared) record read: verification of the whole layout before projection; projection output unchanged from baseline |
| G21-TS-29 | integration | Complete-read response layout bytes equal the verified canonical bytes, not the raw `jsonb` text |
| G21-TS-30 | migration | Inventory and baseline attestation: dual approval required; a mismatching form excluded and failing closed; no re-registration from current rows |
| G21-TS-31 | migration | ReportOnly records incidents without blocking; Enforced blocks; relaxing Enforced without dual approval refused |
| G21-TS-32 | recovery | BusinessDb restored to an older point: metadata and pointer mismatches fail closed; no rollback of the Authority head |
| G21-TS-33 | cache | Parse cache keyed by digest never serves a model for different bytes; no outcome caching; registration cache flushed on epoch change |
| G21-TS-34 | performance | Budgets of §7 at the PB-09 envelope (250 fields × 10 languages), p50/p95/p99 recorded |
| G21-TS-35 | architecture | Every listed verification point uses the shared verifier port; no feature reads `layout_json`, catalog or translation rows for display without it (source scan) |
| G21-TS-36 | coverage | §11 #82 inventory lists every G21 table and column with its tier; a new metadata column without a tier fails CI |
| G21-TS-37 | E2E | Tampered label: record page shows the accessible integrity error state in English and French; no partial form rendered |
| G21-TS-38 | E2E | Tampered form name: lists show the placeholder with the integrity marker; screen readers announce it |
| G21-TS-39 | adversarial | G21-T-06, -21, -22 as in §8 |
| G21-TS-40 | adversarial | G21-T-28: a version rewritten between import approval and execution, or during an export job, fails the job closed; the export manifest records the verified digest |

---

## 10. Residual risks (after implementation)

| ID | Risk |
|---|---|
| G21-R-01 | A compromised business runtime can register false digests and skip verification (outside the Level 2 model; narrowed by G21-OD-10) |
| G21-R-02 | Metadata is readable plaintext to a BusinessDb reader; this design protects integrity, not confidentiality |
| G21-R-03 | Drafts are unsigned; a rewrite before the designer's review is published as authentic (narrowed by §4.9) |
| G21-R-04 | Tampering causes denial of service for affected forms (accepted; integrity over availability) |
| G21-R-05 | Baseline attestation cannot prove that legacy metadata was untampered before the attestation |
| G21-R-06 | Until a recovery epoch exists (§4R.5), cached `Registered` registrations rely on a bounded lifetime |
| G21-R-07 | Text already shown, exported or downloaded cannot be recalled after a later detection |
| G21-R-08 | Unkeyed section digests reveal equality of metadata to anyone who can read the Authority heads (low-entropy texts could be guessed); Authority heads are not exposed outside the Authority and security diagnostics |

---

## 11. Open decisions for owner and independent review

| ID | Decision | Recommendation |
|---|---|---|
| G21-OD-01 | Also add §4L.1 `RowSignature` HMAC columns to `form_versions`, `form_definitions`, `form_definition_translations`, `field_definitions`, `field_options`, `group_definitions`, `form_relationship_definitions` | Not required for detection (the Authority anchor detects edit, insertion, deletion and replay); §4L.1 lists these entities, so omitting HMAC must be an explicit reviewed decision, not a silent narrowing. If HMAC is added it is defence in depth, verified in addition to the anchor |
| G21-OD-02 | Pending metadata or version: fail closed (retryable) or accept the pending digest | Fail closed, retryable, no incident (§4L.4) |
| G21-OD-03 | Recovery of metadata changes without a C-191-style attestation | Accept (§4.3.3: both candidate states authorized; a wrong resolution only fails closed) |
| G21-OD-04 | Add `form_versions.canonical_layout_text` | Yes |
| G21-OD-05 | One per-form manifest with five sections vs separate per-table manifests | Five sections under one revision |
| G21-OD-06 | List surfaces: withhold a mismatching name per item vs fail the whole response | Withhold per item, with marker and incident |
| G21-OD-07 | Canonical layout size cap | 2 MiB, to be confirmed by measurement |
| G21-OD-08 | Registration cache lifetime before a recovery epoch exists | 5 minutes |
| G21-OD-09 | Reviewed-snapshot digest echo on publish | Yes |
| G21-OD-10 | Authority-side digest computation (full layout sent to the Authority) | Defer; revisit after PRD-7 |
| G21-OD-11 | Legacy versions: baseline attestation vs mandatory republish vs permanent read-only unverified state | Attestation, with republish allowed instead in Development/Testing |
| G21-OD-12 | Enforcement mode governance: who may relax Enforced | Two distinct security administrators with step-up; audited; never the business API |

---

## 12. What remains open

Everything in this document remains to be implemented, tested and reviewed. None of it is in C14's scope beyond this document (C14 design
§3.9; OD-C14-10 A). Specifically, until implementation and verification:

- **G21 stays OPEN.** Published labels, help text, option snapshots and translations in all ten languages, form names and descriptions,
  `form_definition_translations`, option catalog text and relationship labels are **not verified at read time**; option membership on
  writes is validated against unsigned rows (U11).
- C14's own integrity statements stand unchanged: translations are inside the registered layout digest but are not verified on read;
  `form_definition_translations` rows are unsigned; C14 makes no integrity claim for them.
- The format document `docs/dynamic-forms/form-metadata-format.md`, Authority migrations, commands, the shared verifier port, the
  verification points of §4.6, the new error codes and their English and French texts, the baseline ceremony tooling, the §11 #82 coverage
  inventory entries and every test in §9.
- The C14b catalog part of G21 (§4.10), designed in C14b's WP-0.
- Independent review in **PRD-7** (RM-3), and the owner's decisions G21-OD-01..G21-OD-12.
- Staging (Azure) measurement of §7 and execution of §9 before any production Level 2 claim (PB-12 evidence).

Constraint already relevant to C14 implementation: the layout codec must keep `Serialize(Parse(stored))` byte-identical for stored v1 and v2
layouts (§4.2.2); otherwise existing registered digests stop matching (C-188 recovery and C13 import approval already compare them today).
