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
| `schemaVersion` | `1` |
| `exportJobId`, `organizationId`, `exportAuthorizationId`, `requestedByUserId` | must equal the Authority's authorization row |
| `intent`, `format` | `AuthorizedProjection`; `JsonArchive` or `Csv` |
| `createdOn` | UTC creation time |
| `recordSetDigest` | as in §2; must equal the Authority-held digest and the records listed |
| `authorizationRevision` | the authorization revision at publication (between the resolution revision and the current one) |
| `valueConventions` | `{ "valueFormat": "Invariant", "dateTimeTimeZone": "<IANA id chosen at submission>" }` |
| `identityMapping` | `{ "identifierScope": "OrganizationLocalAuthority", "reimportRequiresIdentityMapping": true }` (PB-13; re-import is Phase C13) |
| `fields[]` | `fieldDefinitionId`, `formDefinitionId`, `fieldLabel` (layout label), `fieldDataType`, `fieldClassification` |
| `records[]` | `formRecordId`, `formDefinitionId`, `formVersionId`, `contentRevision`, `committedOperationId`, `merkleRoot` and `leafCount` (complete projections only, otherwise absent), `items[]`, `documents[]`, `childFormRecordIds[]` |
| `records[].items[]` | `itemKind` (`FieldValue` or `FieldSelection`), `itemId` (the leaf id), `fieldDefinitionId`, `formRecordGroupId` (null at top level) |
| `records[].documents[]` | `fileAttachmentId`, `versionNumber` |
| `documents[]` | `fileAttachmentId`, `versionNumber`, `formRecordId`, `contentType`, `byteLength`, `sha256` |
| `entries[]` | `entryName` (built from ids; no leading `/`, `\`, control characters, empty, `.` or `..` segments), `sha256`, `byteLength` |
| `lossy` | `true` exactly for `Csv` |
| `csvContentSha256` | the CSV content digest for `Csv` (equal to the bind request's), `null` otherwise |

**What the Authority checks before signing** (§3.8.1 checks 1–7): its authorization row (user, organization, job, not revoked or expired,
current session binding); the record set, Authority-bound forms and committed operations; Merkle roots and leaf counts against the
accepted heads, for complete projections only; child links equal to the Authority parent edges from in-scope records to resolved
children; every item in the caller's current readable items of the head's leaf index with its recorded field and group anchor; every
document version downloadable now, retained versions (full readers only) confirmed by an earlier accepted commit of the same record, a
leaf without version evidence refused; each field's data type and classification equal to the latest registered published version;
the selection, time zone, conventions, documents and entries consistent. Any failure refuses (`422 EXPORT_MANIFEST_REJECTED`, reason code
only) and revokes the authorization. Bind is once per job: an identical retry returns the stored statement and signature.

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

A signature means "authorized and published at `publishedOn`", not "currently authorized"; it never replaces the server's authorization
and completeness checks at publication and download.
