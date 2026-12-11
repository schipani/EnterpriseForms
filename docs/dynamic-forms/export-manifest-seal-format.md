# Export manifest seal and manifest contract — `EnterpriseForms/ExportManifestSeal/v1` (Phase C12 WP1, C-209)

- **Status:** implemented in Phase C12 WP1 (Development/Test only), not independently reviewed, not a production approval. Normative design:
  `docs/architecture/PHASE_C12_WP0_EXPORT_CENTER_PROPOSAL.md` §3.8 and §3.8.1 (OD-C12-4 C). Production key custody is **PRD-3**; outside
  Development/Testing the Authority always composes the Unavailable signer, so exports fail closed at publication there.
- **Code:** statement and digests `src/shared/EnterpriseForms.Integrity/Exports/ExportManifestSealV1.cs`; manifest contract
  `src/shared/EnterpriseForms.Integrity/Exports/ExportManifestV1.cs` (used by both the Authority and the business runtime); signer, gate,
  verifier and startup policy `src/authority/AuthorizationAuthority.Application/Features/Exports/ExportManifestSeal.cs`; checks before
  signing `ExportAuthorizationService.Publication.cs`.
- **Primitive:** ES256 (ECDSA P-256, SHA-256), fixed 64-byte IEEE P1363 signatures, exactly as the search entry seal providers produce and
  check them. No new primitive, algorithm or custody mechanism.

## 1. Purpose separation (C12-DR2-4/5)

- Its own options section `Exports:ManifestSeal` (`ExportManifestSealOptions`) with **no default key name or version**; its own
  `ExportManifestSigner`, `ExportManifestSigningGate` and `ExportManifestVerifier`; its own Vault HTTP client
  (`vault-transit-export-manifest-seal`). Nothing unkeyed is shared with the search seal registration.
- Startup refuses an export key name equal to the search seal key name, an export pin named like it, and any export pin whose
  SubjectPublicKeyInfo equals a search pin.
- Providers: `LocalDevelopment` (in-process synthetic key) or `VaultTransit` (non-exportable `ecdsa-p256`) in Development/Testing only;
  every other environment and every other configured value (Managed HSM included) composes `Unavailable`.
- The domain strings differ: `EnterpriseForms/ExportManifestSeal/v1` against `DynamicForms/SearchEntrySeal/v1`; the export verifier only
  accepts canonical export statements.

## 2. Signed statement

UTF-8 JSON, one object, produced by one serializer, **verifiers check only the signed bytes**:

- properties in this fixed order: `domain`, `organizationId`, `exportJobId`, `exportAuthorizationId`, `requestedByUserId`,
  `recordSetDigest`, `manifestSha256`, `contentSha256`, `artifactPartsDigest`, `intent`, `format`, `publishedOn`, `signingKeyName`,
  `signingKeyVersion`;
- no insignificant whitespace; canonical lower-case UUIDs (`D` format); lower-case hex SHA-256 digests (64 characters);
  `publishedOn` in UTC with millisecond precision (`yyyy-MM-ddTHH:mm:ss.fffZ`); `signingKeyVersion` an integer;
- `contentSha256` is the SHA-256 of the delivered CSV bytes for `format = Csv` and `null` for `JsonArchive`;
- the parser refuses duplicate keys, unknown or missing properties, another order, whitespace, non-canonical values and any other domain
  (the parsed statement must re-serialize to exactly the given bytes).

**Digests the statement carries:**

- `recordSetDigest`: SHA-256 over the lines `formRecordId:formDefinitionId:committedOperationId` (lower-case UUIDs), sorted ordinally and
  joined with `\n` (no trailing newline). A recipient recomputes it from `manifest.json`.
- `manifestSha256`: SHA-256 of the exact `manifest.json` bytes; computed by the Authority from the bytes it received at Bind publication.
- `artifactPartsDigest`: SHA-256 over the lines `partSequence:partAttemptId:ciphertextSha256` in ascending sequence order, joined with `\n`;
  part sequences are contiguous from 1.

## 3. `manifest.json` contract (`ExportManifestV1`, camelCase, strict binding)

Unknown or duplicate properties, missing members and nulls where not allowed are refused. Identities, digests, counts and labels only;
never field values (those are in `records/*.json` and the CSV).

| Property | Content |
|---|---|
| `schemaVersion` | `2` (written since C14); `1` (C12 manifests, still read and verified) — see “Schema versions” below |
| `exportJobId`, `organizationId`, `exportAuthorizationId`, `requestedByUserId` | must equal the Authority's authorization row |
| `intent`, `format` | `AuthorizedProjection`; `JsonArchive` or `Csv` |
| `createdOn` | UTC creation time |
| `recordSetDigest` | as in §2; must equal the Authority-held digest and the records listed |
| `authorizationRevision` | the authorization revision at publication (between the resolution revision and the current one) |
| `valueConventions` | `{ "valueFormat": "Invariant", "dateTimeTimeZone": "<IANA id chosen at submission>" }` |
| `identityMapping` | `{ "identifierScope": "OrganizationLocalAuthority", "reimportRequiresIdentityMapping": true }` (PB-13; re-import is Phase C13) |
| `fields[]` | `fieldDefinitionId`, `formDefinitionId`, `fieldLabel` (layout label, in the source language), `fieldDataType`, `fieldClassification`; schema 2: `labelLanguage` (the language of `fieldLabel`) |
| `records[]` | `formRecordId`, `formDefinitionId`, `formVersionId`, `contentRevision`, `committedOperationId`, `merkleRoot` and `leafCount` (complete projections only, otherwise absent), `items[]`, `documents[]`, `childFormRecordIds[]` |
| `records[].items[]` | `itemKind` (`FieldValue` or `FieldSelection`), `itemId` (the leaf id), `fieldDefinitionId`, `formRecordGroupId` (null at top level) |
| `records[].documents[]` | `fileAttachmentId`, `versionNumber` |
| `documents[]` | `fileAttachmentId`, `versionNumber`, `formRecordId`, `contentType`, `byteLength`, `sha256` |
| `entries[]` | `entryName` (built from ids; no leading `/`, `\`, control characters, empty, `.` or `..` segments), `sha256`, `byteLength` |
| `lossy` | `true` exactly for `Csv` |
| `csvContentSha256` | the CSV content digest for `Csv` (equal to the bind request's), `null` otherwise |
| `formVersions[]` | schema 2 only: `formDefinitionId`, `formVersionId`, `labelLanguage` — every form version of `records[]` exactly once |
| `documents[].documentSecurityLevel`, `documents[].registrationRevision` | BL-DOCSEC-01 DS-1: the level and registration revision the Authority's release decision reported at generation (both or neither) |
| `withheldDocuments[]` | BL-DOCSEC-01 DS-2a: `formRecordId`, `fileAttachmentId`, `versionNumber`, `documentSecurityLevel` (`Protected`), `registrationRevision` (≥ 1), `withheldReasonCode` (`DOCUMENT_PIN_REQUIRED`); absent when nothing is withheld |
| `fidelity` | BL-DOCSEC-01 DS-2a: `PartialDocumentsWithheld` exactly when `withheldDocuments` is present; absent otherwise |

**Schema versions (C14, OD-C14-8 A, AC-C14-13).** Labels (field labels in `fields[]`, CSV headers, `layouts/*.json`) are always the
invariant **source** labels of the exported version, whatever the requester's interface or form display language. Schema 2 records their
language: `formVersions[].labelLanguage` is the version's layout `sourceLanguage` (`en` for layouts before schema 3), and
`fields[].labelLanguage` is the language of the version the field's label was taken from. Both are business claims like the labels
themselves (the Authority does not hold translations, OD-C14-10 A) and are integrity-protected like the rest of the manifest: the
Authority signs `manifestSha256` over the exact bytes.

- Schema 1 manifests carry neither property; the new members are omitted when null, so a schema 1 manifest serializes to exactly its C12
  bytes and every C12 seal (`manifestSha256`) still verifies (pinned vector: `ExportManifestSchemaVersionTests` in
  `tests/integrity/EnterpriseForms.Integrity.Tests`).
- The strict reader (`ExportManifestJsonV1.Parse`) accepts schema 1 and 2 and refuses any mixture: a schema 1 manifest with a label
  language, a schema 2 manifest without `formVersions` or a field `labelLanguage`, a `formVersions` list that differs from the versions of
  `records[]` or repeats one, a value that is not a language tag, and any other `schemaVersion`.
- The Authority's Bind publication and the archive import reader accept both versions; the statement format (`ExportManifestSealV1`) is
  unchanged.

**Withheld documents (BL-DOCSEC-01 DS-2a, C-254; proposal §10.3, OD-DS-11b, OD-DS-11c).** Generation asks the Authority's
content-release decision for every document before any byte is decrypted. A document the decision refuses as withheld
(`DOCUMENT_SECURITY_WITHHELD`: a registered Protected document; ordinary exports exclude every Protected document whatever its unlock
state, and governance and migration packages withhold its content) is **not** included and never decrypted. Its stored ciphertext object is read only to check, without decryption, that it exists and
matches the size and SHA-256 of its Authority-verified version row (WP-D review M2); a missing or altered object fails the export closed
as an integrity failure with a security incident (`EXPORT_WITHHELD_DOCUMENT_CONTENT_MISSING`, `EXPORT_WITHHELD_DOCUMENT_CONTENT_MISMATCH`)
and is never listed as withheld. A withheld document is listed in `withheldDocuments[]` with the level and registration revision the decision reported, and the manifest carries
`fidelity: PartialDocumentsWithheld`. Every other refusal (registration missing, Sealed, a PIN or permission refusal) still invalidates the
export. The rules:

- `withheldDocuments` and `fidelity` are both absent (a manifest without them serializes to exactly its earlier bytes) or both present
  (a non-empty list and the partial label). Each entry belongs to a listed record, is listed once, is Protected at a registration
  revision ≥ 1 with the one reason code, and its attachment is not also an included document (the level is per attachment). What each
  reader does with them: the strict parser (`ExportManifestJsonV1.Parse`: the Authority's publication, the business download and the C13
  archive import reader) binds them and refuses any other shape; the C17 migration package reader binds them with the same shape rule
  (`ExportManifestJsonV1.RequireWithheldShape`) although it otherwise tolerates unknown members. A strict reader built before DS-2a
  refuses the unknown members; a C17 migration reader built before DS-2a tolerates unknown members and would **not** notice them, so
  only a DS-2a or later reader identifies a partial migration package.
- Each record entry (`records/{formRecordId}.json`) whose documents were withheld carries `withheldDocumentCount` (the number of its
  versions in `withheldDocuments[]`); the member is absent when nothing of that record is withheld, so a record entry without withheld
  documents keeps exactly its earlier bytes. Its `projection` stays `Complete` (the field projection); `withheldDocumentCount` says its
  documents are not complete. Both import readers refuse a record entry whose count differs from the manifest's list.
- The withheld list is part of the signed manifest bytes, so dropping an entry, moving an item between the included and withheld lists or
  changing a level breaks the seal (`manifestSha256`) and is refused at download as any other tampering.
- An export that withholds anything is never full fidelity. The signed manifest is the evidence; the job response's `fullFidelity`,
  `withheldDocumentCount` and `withheldDocuments` (identifiers and the reason code only) are non-authoritative display hints. The
  Authority's publication returns its re-verified withheld count and generation refuses a different count
  (`PUBLICATION_WITHHELD_MISMATCH`); a download refuses a job whose hint differs from the signed manifest
  (`MANIFEST_WITHHELD_HINT_MISMATCH`). Only the single-export read returns `withheldDocuments` (at most 500 entries, with
  `withheldDocumentsTruncated`); list and page responses carry the count only.
- Importing a partial archive (C13) is accepted only with an explicit acknowledgement: the dry run reports the withheld count, the
  manifest digest and `IMPORT_DOCUMENTS_WITHHELD` on each affected record; the approval must acknowledge exactly that manifest digest
  (`acknowledgedPartialSourceManifestSha256Hex`), and the Authority's ApproveImport compares it with its own publication of the export
  (organization, published manifest digest, published withheld count) and keeps the count and the acknowledgement with the
  authorization (`IMPORT_PARTIAL_SOURCE_NOT_ACKNOWLEDGED` otherwise, a journaled refusal). Every execution step re-reads the sealed
  archive and requires the Authority-held acknowledgement; the import ends `PartiallyCompleted` and reports the withheld count, never
  complete. Owner decision C-255: an export that left challenged records out is partial for the importer too. The Authority checks the same
  acknowledgement against its own excluded challenged record count of the export and stores that count beside the withheld count; a
  C13 archive reader refuses a governance package, so a C13 source cannot carry exclusions, and the check is defence in depth there.
- A withheld document that becomes releasable after generation stays withheld: the delivered package does not change, and an export
  download re-evaluates only the included documents (`EXPORT_DOCUMENT_SECURITY_CHANGED` when one of them changed level or registration).

**What the Authority checks before signing** (§3.8.1 checks 1–7): its authorization row (user, organization, job, not revoked or expired,
current session binding); the record set, Authority-bound forms and committed operations; Merkle roots and leaf counts against the
accepted heads, for complete projections only; child links equal to the Authority parent edges from in-scope records to resolved
children; every item in the caller's current readable items of the head's leaf index with its recorded field and group anchor; every
document version downloadable now, retained versions (full readers only) in the Authority's retained-version inventory (accepted on an
attachment leaf of an earlier commit of the same record and not disposed; governance exports must list that inventory exactly, see
"Retained versions" below), a leaf without version evidence refused; each field's data type and classification equal to the latest registered published version;
the selection, time zone, conventions, documents and entries consistent. Any failure refuses (`422 EXPORT_MANIFEST_REJECTED`, reason code
only) and revokes the authorization. Bind is once per job: an identical retry returns the stored statement and signature.

**Exact projections, selection and classification** (C12 AI implementation review, findings 3, 5, 7, 9 and 11):
- **No silent omission.** The listed items of a record equal the caller's readable projection exactly, not a subset: a complete
  projection lists every field leaf of the head whose bound field is in the selection (every field leaf for "all readable fields",
  repeating-section values included); a partial projection lists exactly the readable field leaves outside repeating sections in the
  selection. A readable item left out is `ITEMS_INCOMPLETE`, an extra one `ITEM_NOT_AUTHORIZED`. On the business side, a released value
  (or document) whose field definition row is missing fails the job as an integrity failure instead of being skipped.
- **Documents follow the selection.** A document is exported when documents are requested and its file field is selected (or "all
  readable fields"); its file field is listed in `fields[]` with its classification (`DOCUMENT_FIELD_NOT_LISTED` otherwise). Every
  downloadable current attachment of a selected file field is listed at its current version (`DOCUMENTS_INCOMPLETE` otherwise); full
  readers may add retained versions (ordinary exports), and governance exports list every retained version (next point). BL-DOCSEC-01 DS-2a: a document listed in `withheldDocuments[]` counts as listed, so the included
  and withheld documents together are exactly that set, disjoint (an omission that is not listed as withheld is `DOCUMENTS_INCOMPLETE`).
  Each withheld entry is re-verified through the Authority's own level resolver: registered Protected at exactly the claimed registration
  revision, else `WITHHELD_DOCUMENT_UNCONFIRMED` (a hostile business database cannot withhold a releasable document); each included
  document must still be Secured and, when its entry records a level, at that level and registration revision, else
  `DOCUMENT_SECURITY_CHANGED`. Withheld entries without documents in the scope are `DOCUMENTS_INCONSISTENT`. The Authority records the
  re-verified list with the publication (`published_withheld_document_count`, `published_withheld_documents_json`, bound once) and counts
  it in the `ExportPublished` journal entry. Layouts of complete projections are projected to the selected fields (and, with documents, the
  selected file fields); repeating sections are kept for complete projections.
- **Retained versions (BL-DOCSEC-01 DS-2a WP-D, C-255).** For governance intents (FullTenantAuthorized, MigrationPackage) the
  included and withheld versions of every exported attachment equal, exactly and each once, the Authority's expected inventory: the
  current version plus every version on an attachment leaf of an accepted commit at or below the exported revision, minus the versions
  the Authority recorded as disposed; and (review M1) every attachment with a non-disposed accepted version at or below the exported
  revision that is no longer on the head, each such version classified `RemovedFromHead`. The inventory is computed from Authority
  state only, with the revision pinned: built before the organization lock in a scope of its own, then re-validated under it (the heads are
  still the exported operations, the per-record count of accepted attachment-version dispositions is unchanged, levels and registrations are
  read under the lock) and the heads are read once more immediately before signing (N7), so a commit or a disposal between the computation
  and the signature refuses with `CONTENT_CHANGED` or `RETAINED_VERSION_INVENTORY_STALE` and signs nothing. Every governance manifest
  (schema 3) the Authority publishes carries `governance.retainedVersionsComplete: true` (N3, signed with the manifest): the Authority
  verified the inventory; a package without it was published before WP-D and is never treated as complete by an importer. A difference refuses with its own reason (`RETAINED_VERSION_MISSING`,
  `DOCUMENT_VERSION_DUPLICATE`, `RETAINED_VERSION_UNEXPECTED`, `RETAINED_VERSION_RENUMBERED`, `DOCUMENT_VERSION_INCLUDED_AND_WITHHELD`,
  `RETAINED_VERSION_DISPOSED`, `RETAINED_VERSION_INVENTORY_STALE`, `RETAINED_VERSION_INVENTORY_INVALID`, `CONTENT_CHANGED`,
  `RETAINED_VERSION_EVIDENCE_MISSING`, `RETAINED_VERSION_INVENTORY_BOUND_EXCEEDED`, `DOCUMENT_HEAD_DISPOSITION_MISMATCH`); a publication
  whose inventories together exceed the aggregate budget is refused `422 RETAINED_VERSION_INVENTORY_BUDGET_EXCEEDED` (review M3) and
  revoked. Ordinary exports keep optional retained versions of head attachments, each validated against the same inventory. Definitions, the inventory route, complexity, bounds and the legacy-leaf impact: `docs/data-lifecycle/C17_MIGRATION_PACKAGE_FORMAT.md`
  §4.2–§4.4.
- **Published document inventory (WP-D).** Every publication (governance and ordinary) records what the Authority verified about its
  document versions, bound once with the publication (`ck_export_authorization_document_inventory`, insert-once guard
  `trg_export_authorization_document_inventory_update`): six counts, included and withheld, each split by head disposition:
  `published_included_current_document_count`, `published_included_retained_document_count`,
  `published_included_removed_document_count`, `published_withheld_current_document_count`,
  `published_withheld_retained_document_count`, `published_withheld_removed_document_count` (the included counts add up to
  `published_document_count`, the withheld counts to `published_withheld_document_count`) and `published_document_inventory_sha256`,
  the SHA-256 of the canonical inventory `EnterpriseForms/ExportDocumentInventory/v1`: UTF-8 lines joined by LF with no trailing LF;
  first the domain line, then one line per included or withheld version,
  `formRecordId:fileAttachmentId:versionNumber:disposition:documentSecurityLevel:registrationRevision:headDisposition` (lower-case
  hyphenated UUIDs, invariant decimal integers, disposition `Included` or `Withheld`, the level and registration revision the Authority
  verified; head disposition `Current` for the attachment's version on the exported head, `Retained` for an earlier version of an
  attachment on the head, `RemovedFromHead` for a version of an attachment no longer on the head, soft-deleted or unlinked: review M1),
  sorted by record id, then attachment id (ordinal on the lower-case text), then version number (numeric). The format stays `v1`: the
  head disposition segment was added before any inventory was published. The withheld JSON (`published_withheld_documents_json`) covers
  withheld retained and removed-from-head versions as well. In a governance manifest (schema 3) a document (`documents[]` or
  `withheldDocuments[]`) of an attachment no longer on the head carries `headDisposition: "RemovedFromHead"`; no other document carries
  the member (the strict parser refuses it in schema 1 and 2, and any other value), and publication refuses a missing or wrong one with
  `DOCUMENT_HEAD_DISPOSITION_MISMATCH`. `GetPublishedExportDocumentInventoryAsync` returns this evidence
  (`PublishedExportDocumentInventory`, the two removed-from-head counts appended as `IncludedRemovedDocumentCount` and
  `WithheldRemovedDocumentCount`) to the organization's own consumers (organization offboarding); it is evidence of the verified
  publication, never an authorization. A publication bound before WP-D has no inventory digest and returns null. Test vector (two
  records; record A's attachment 1 included at versions 2 and 10, so the numeric sort puts 2 first; record B's attachment 2 withheld at
  versions 1 and 3, and its attachment 3, no longer on the head, included at version 1):

  ```
  EnterpriseForms/ExportDocumentInventory/v1
  01890000-0000-7000-8000-00000000000a:01890000-0000-7000-8000-000000000001:2:Included:Secured:0:Retained
  01890000-0000-7000-8000-00000000000a:01890000-0000-7000-8000-000000000001:10:Included:Secured:0:Current
  01890000-0000-7000-8000-00000000000b:01890000-0000-7000-8000-000000000002:1:Withheld:Protected:4:Retained
  01890000-0000-7000-8000-00000000000b:01890000-0000-7000-8000-000000000002:3:Withheld:Protected:4:Current
  01890000-0000-7000-8000-00000000000b:01890000-0000-7000-8000-000000000003:1:Included:Secured:0:RemovedFromHead
  ```

  SHA-256 `767c02d1aaf11ec6c610db38ca4100f5dd99c99570f34e228048d724d9d6ed1d`; the empty inventory (domain line only) is `5164a9f97cc0f1d39a88bdd0a43c35ac9a60b4640ee1a766f63ed22beea5f50a`.
- **Narrowing or widening is a scope change.** At submission and resume the Authority stores `readable_projection_digest`, a SHA-256
  over every resolved record's projection (complete or partial, its readable field items in the selection, its downloadable documents
  when requested). Bind recomputes it before any other claim; any difference refuses `409 EXPORT_SCOPE_CHANGED` and revokes, and the
  job becomes `Invalidated`. A resume with a different projection is refused the same way.
- **Classification.** A field is classified from the latest registered published version of its form that contains it (a field
  removed from the layout keeps the classification it was last published with), never below the organization's minimum field
  classification. A submission (or resume) selecting a field the Authority cannot classify is refused at once
  (`422 EXPORT_FIELD_NOT_EXPORTABLE`); the preview leaves such fields out of the picker.
- **Signing gate.** The gate signs only bytes equal to the canonical serialization of the statement it checked (and that re-serialize
  to themselves); anything else is refused before the signer is called.

## 4. Keys, pins and the synthetic Development/Test key

- Trusted public keys come from `Exports:ManifestSeal:PinnedKeys` only (never a database), each with an optional validity window
  (`NotBefore`, `NotAfter`) applied to the statement's `publishedOn`; on compromise `NotAfter` is set to the compromise instant.
  `GET internal/v1/export-authorizations/signing-keys` returns the pins with their SHA-256 fingerprints.
- **SYNTHETIC TEST KEY** — Development and the isolated Docker test stacks only, never a production key. Name `export-manifest-seal-v1`,
  version 1, distinct from `search-entry-seal-v1`:
  - SubjectPublicKeyInfo (base64): `MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAED5OYsxU12CEOkczjU5IZcMP72e59tt2dLL67OSJe4wVbjClm0dAfNLHZJ1fwKSm+g2BRb1SCplHM0f9Lp96ipA==`
  - **SHA-256 fingerprint: `307bb915216427f207a69568146914bfb54f907417b9d991835bfc857a1f8951`**
  - Security-test stack (`compose.security-test.yaml`): imported non-exportable into Vault Transit by `vault-export-seal-init`, provider
    `VaultTransit`. Development stack (`compose.dev-persistent.yaml`): provider `LocalDevelopment` with the same synthetic key, so the
    persistent Vault and its Authority policy are unchanged.
- Production signing key and its custody (Managed HSM) are PRD-3; the fingerprints of real keys are published with release evidence
  and operator documentation (PB-12), not only through the platform endpoint.

## 5. Verification by a recipient

1. Verify the signature over the statement bytes with the pinned key for (`signingKeyName`, `signingKeyVersion`), inside its window.
2. Check the domain.
3. Check `organizationId` and `exportJobId` against the expected organization and `manifest.json` (the key is per environment).
4. Check `manifestSha256` against `manifest.json` (or `contentSha256` against the CSV).
5. Recompute `recordSetDigest` from `manifest.json`.
6. Check every entry hash against the manifest.

The signature document (`GET /exports/{id}/manifest-signature`) without a download authorization uses the Authority's `PublishedRead`
check: the requester, from any of their live sessions, until the artifact expiry (not the generation session or deadline; review finding 10).

A signature means "authorized and published at `publishedOn`", not "currently authorized"; it never replaces the server's authorization
and completeness checks at publication and download.
