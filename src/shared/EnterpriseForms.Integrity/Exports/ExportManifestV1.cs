using System.Text.Json;
using System.Text.Json.Serialization;

namespace EnterpriseForms.Integrity.Exports;

/// <summary>
/// Phase C12 (WP-0 §3.8, §3.8.1): the <c>manifest.json</c> contract. The business runtime writes it as the last artifact part and sends
/// its exact bytes to the Authority's Bind publication, which parses them with <see cref="ExportManifestJsonV1.Parse"/> (strict) and
/// checks every claim against its own facts before signing. It carries identities, digests, counts and labels of the caller's own
/// authorized projection, never field values (values live in <c>records/*.json</c> and the CSV).
/// Property names are camelCase. Documented in <c>docs/dynamic-forms/export-manifest-seal-format.md</c>.
/// <para>
/// Schema versions (C14, OD-C14-8 A): <c>1</c> (C12) and <c>2</c>. Version 2 adds <see cref="FormVersions"/> (the source language of the
/// labels of each exported form version, <c>labelLanguage</c>) and <see cref="ExportManifestFieldV1.LabelLanguage"/>; both are absent from
/// a version 1 manifest, which therefore serializes to exactly its C12 bytes. The reader accepts both versions and refuses any mixture.
/// </para>
/// </summary>
public sealed record ExportManifestV1(
    int SchemaVersion,
    Guid ExportJobId,
    Guid OrganizationId,
    string Intent,
    string Format,
    DateTimeOffset CreatedOn,
    Guid RequestedByUserId,
    Guid ExportAuthorizationId,
    string RecordSetDigest,
    long AuthorizationRevision,
    ExportManifestValueConventionsV1 ValueConventions,
    ExportManifestIdentityMappingV1 IdentityMapping,
    IReadOnlyList<ExportManifestFieldV1> Fields,
    IReadOnlyList<ExportManifestRecordV1> Records,
    IReadOnlyList<ExportManifestDocumentV1> Documents,
    IReadOnlyList<ExportManifestEntryV1> Entries,
    bool Lossy,
    string? CsvContentSha256,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<ExportManifestFormVersionV1>? FormVersions = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ExportManifestGovernanceV3? Governance = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<ExportManifestDefinitionV3>? Definitions = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<ExportManifestHistoryV3>? Histories = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? IdentitiesEntryName = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<ExportManifestWithheldDocumentV1>? WithheldDocuments = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Fidelity = null);

/// <summary>
/// BL-DOCSEC-01 DS-2a (C-254; proposal §5.5, §10.3, OD-DS-11b, OD-DS-11c): one document version the export withholds. Its content is not in
/// the archive (never decrypted; WP-D review M2: its stored ciphertext is only checked against its verified row); its identity, its level and registration revision as the Authority's
/// content-release decision reported them, and the reason are listed so the package is honestly partial. The Authority re-verifies every
/// listed item at publication (refused-as-withheld by its release decision, its level and registration revision unchanged) and checks that
/// the included and withheld documents together are exactly the authorized document set. A <c>MigrationPackage</c> keeps the level here
/// (the content is withheld). <paramref name="WithheldReasonCode"/> is <see cref="ExportManifestJsonV1.WithheldReasonPinRequired"/>.
/// BL-DOCSEC-01 DS-2a WP-D review M1: <paramref name="HeadDisposition"/> is <see cref="ExportManifestJsonV1.HeadDispositionRemovedFromHead"/>
/// for a version of an attachment no longer on the record's exported head (schema 3 only), absent otherwise.
/// </summary>
public sealed record ExportManifestWithheldDocumentV1(Guid FormRecordId, Guid FileAttachmentId, int VersionNumber, string DocumentSecurityLevel, long RegistrationRevision, string WithheldReasonCode,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? HeadDisposition = null);

/// <summary>
/// Schema 3 (Phase C17, <c>docs/data-lifecycle/C17_MIGRATION_PACKAGE_FORMAT.md</c> §4): the data-governance grant a
/// <c>FullTenantAuthorized</c> or <c>MigrationPackage</c> export executed. The Authority checks every member against the grant it holds.
/// BL-DOCSEC-01 DS-2a WP-D round-2 N3: <paramref name="RetainedVersionsComplete"/> is <c>true</c> in every governance manifest the Authority
/// publishes since WP-D (C-255): the Authority required the included and withheld document versions to equal its retained-version inventory
/// exactly before signing. A package without it (published before WP-D) proves nothing about absent versions; the member is absent there,
/// so such a manifest serializes to exactly its earlier bytes.
/// </summary>
public sealed record ExportManifestGovernanceV3(
    Guid DataGovernanceGrantId,
    string GrantScopeKind,
    Guid? ScopeFormDefinitionId,
    Guid ApprovedByUserId,
    Guid? TargetOrganizationId,
    Guid? TargetApprovedByUserId,
    bool RecordHistoryIncluded,
    int ExcludedChallengedRecordCount,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? RetainedVersionsComplete = null);

/// <summary>Schema 3: one exported form definition entry and its published versions (ascending version number).</summary>
public sealed record ExportManifestDefinitionV3(Guid FormDefinitionId, string EntryName, IReadOnlyList<ExportManifestDefinitionVersionV3> Versions);

/// <remarks>
/// Review C17-m6: <paramref name="LayoutDigest"/> is the SHA-256 (lower-case hex) of the version's canonical layout, the digest the Authority
/// registered for that version number (C-188); the Authority compares it before it signs and an importer recomputes it from the entry.
/// </remarks>
public sealed record ExportManifestDefinitionVersionV3(Guid FormVersionId, int VersionNumber, string EntryName,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? LayoutDigest = null);

/// <summary>Schema 3 (MigrationPackage with history): the earlier accepted revisions of one record (ascending).</summary>
public sealed record ExportManifestHistoryV3(Guid FormRecordId, IReadOnlyList<ExportManifestHistoryRevisionV3> Revisions);

/// <remarks>
/// Review C17-m5: <paramref name="LeafCount"/> is the Authority's accepted leaf count of that commit and <paramref name="Items"/> the field
/// value and selection items of the revision (identity and binding). The Authority checks both against the accepted commit before it signs, and
/// an importer checks that the entry's values are exactly those items. C17 re-review m5: this binds the item identities and the leaf count, not
/// the values themselves: the exporter reads each value through the Authority's historic verification (HMAC and leaf digests), but the
/// signed manifest does not carry a per-value digest an importer could recompute (that would need the canonical row bytes in the package).
/// </remarks>
public sealed record ExportManifestHistoryRevisionV3(long ContentRevision, Guid CommittedOperationId, string EntryName,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? LeafCount = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<ExportManifestItemV1>? Items = null);

/// <summary>
/// Schema 2 (C14, OD-C14-8 A): one exported form version and <paramref name="LabelLanguage"/>, the language of its source labels (the
/// layout's <c>sourceLanguage</c>; <c>en</c> for layouts before schema 3). Labels are exported in the source language whatever the
/// requester's interface or form display language.
/// </summary>
public sealed record ExportManifestFormVersionV1(Guid FormDefinitionId, Guid FormVersionId, string LabelLanguage);

/// <summary>Values are invariant (ISO 8601, decimal point, option ids); date-time values are offset-bearing in <paramref name="DateTimeTimeZone"/> (an IANA id).</summary>
public sealed record ExportManifestValueConventionsV1(string ValueFormat, string DateTimeTimeZone);

/// <summary>PB-13: identifiers are organization-local Authority ids; a re-import into another organization needs an explicit mapping (Phase C13).</summary>
public sealed record ExportManifestIdentityMappingV1(string IdentifierScope, bool ReimportRequiresIdentityMapping);

/// <summary>An included field: id, its form, the layout label, data type and classification (the Authority checks type and classification).</summary>
/// <remarks>Schema 2 (C14): <paramref name="LabelLanguage"/> is the language of <paramref name="FieldLabel"/> (the source language of the form version the label was taken from); absent in schema 1.</remarks>
public sealed record ExportManifestFieldV1(Guid FieldDefinitionId, Guid FormDefinitionId, string FieldLabel, string FieldDataType, string FieldClassification,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? LabelLanguage = null);

/// <summary>
/// One exported record. <paramref name="MerkleRoot"/> (lower-case hex) and <paramref name="LeafCount"/> are present only for a complete
/// projection (a full reader) and absent otherwise, because they would reveal the number of hidden items.
/// </summary>
public sealed record ExportManifestRecordV1(
    Guid FormRecordId,
    Guid FormDefinitionId,
    Guid FormVersionId,
    long ContentRevision,
    Guid CommittedOperationId,
    string? MerkleRoot,
    long? LeafCount,
    IReadOnlyList<ExportManifestItemV1> Items,
    IReadOnlyList<ExportManifestDocumentReferenceV1> Documents,
    IReadOnlyList<Guid> ChildFormRecordIds);

/// <summary>An included value item: <c>FieldValue</c> or <c>FieldSelection</c> leaf id, its field and its group occurrence (null at top level).</summary>
public sealed record ExportManifestItemV1(string ItemKind, Guid ItemId, Guid FieldDefinitionId, Guid? FormRecordGroupId);

/// <summary>An exported attachment version of the record.</summary>
public sealed record ExportManifestDocumentReferenceV1(Guid FileAttachmentId, int VersionNumber);

/// <summary>An exported document version: identity, its record, verified content type, plaintext length and SHA-256.</summary>
/// <remarks>
/// BL-DOCSEC-01 DS-1: <paramref name="DocumentSecurityLevel"/> and <paramref name="RegistrationRevision"/> are the level and registration
/// revision the Authority's content-release decision reported when the document was exported; an export download names them and the
/// Authority refuses with <c>EXPORT_DOCUMENT_SECURITY_CHANGED</c> when they no longer hold. Both are present or both absent (absent in a
/// manifest written before the feature, which therefore serializes to exactly its earlier bytes). They are a staleness check that can only
/// refuse, never a claim the Authority relies on to release. BL-DOCSEC-01 DS-2a WP-D review M1: <paramref name="HeadDisposition"/> is
/// <see cref="ExportManifestJsonV1.HeadDispositionRemovedFromHead"/> for a version of an attachment no longer on the record's exported head
/// (soft-deleted or unlinked; schema 3 only, the Authority checks it against its inventory), absent otherwise.
/// </remarks>
public sealed record ExportManifestDocumentV1(Guid FileAttachmentId, int VersionNumber, Guid FormRecordId, string ContentType, long ByteLength, string Sha256,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? DocumentSecurityLevel = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? RegistrationRevision = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? HeadDisposition = null);

/// <summary>One archive entry (name built from ids), its plaintext SHA-256 and length.</summary>
public sealed record ExportManifestEntryV1(string EntryName, string Sha256, long ByteLength);

/// <summary>Strict JSON binding of <see cref="ExportManifestV1"/> (camelCase; unknown or duplicate properties, missing members and nulls where not allowed are refused).</summary>
public static partial class ExportManifestJsonV1
{
    /// <summary>Schema 1 (C12): no label languages.</summary>
    public const int SchemaVersion = 1;

    /// <summary>Schema 2 (C14, OD-C14-8 A): <c>formVersions[].labelLanguage</c> and <c>fields[].labelLanguage</c> are required.</summary>
    public const int SchemaVersion2 = 2;

    /// <summary>Schema 3 (C17): schema 2 plus <c>governance</c>, <c>definitions</c>, <c>histories</c> and <c>identitiesEntryName</c> (governance intents only).</summary>
    public const int SchemaVersion3 = 3;

    /// <summary>The version the business runtime writes for <c>AuthorizedProjection</c> (governance intents write <see cref="SchemaVersion3"/>).</summary>
    public const int CurrentSchemaVersion = SchemaVersion2;

    public static bool IsSupportedSchemaVersion(int schemaVersion) => schemaVersion is SchemaVersion or SchemaVersion2 or SchemaVersion3;

    /// <summary>
    /// BL-DOCSEC-01 DS-2a: the <c>fidelity</c> label of a manifest that withholds documents. <c>withheldDocuments</c> and <c>fidelity</c> are
    /// both present (a non-empty list and this label) or both absent; a manifest without them serializes to exactly its earlier bytes. What
    /// each reader does with them: this strict parser (<see cref="Parse"/>: the Authority's publication, the business download and the C13
    /// archive import reader) binds them and refuses any malformed shape (<c>RequireWithheldShape</c>);
    /// a strict parser built before DS-2a refuses them as unknown members; the C17 migration package reader binds them with the same shape
    /// rule (its parser otherwise tolerates unknown members; a migration reader built before DS-2a would not notice them). Both import
    /// readers identify a partial package (a non-blocking finding with the withheld count); the import runs only with an Authority-checked
    /// acknowledgement of exactly its manifest digest, and its outcome is never complete.
    /// </summary>
    public const string PartialFidelity = "PartialDocumentsWithheld";

    /// <summary>BL-DOCSEC-01 DS-2a: the one reason a document is withheld (a Protected document is never exported, OD-DS-11b, OD-DS-11c).</summary>
    public const string WithheldReasonPinRequired = "DOCUMENT_PIN_REQUIRED";

    /// <summary>
    /// BL-DOCSEC-01 DS-2a WP-D review M1: the one head disposition a document (included or withheld) may carry: a version of an attachment
    /// no longer on the record's exported head. Schema 3 (governance) only; absent for every other document.
    /// </summary>
    public const string HeadDispositionRemovedFromHead = "RemovedFromHead";

    public const string InvariantValueFormat = "Invariant";

    public const string OrganizationLocalIdentifiers = "OrganizationLocalAuthority";

    /// <summary>The Authority's upper bound on the manifest it accepts (bytes).</summary>
    public const int MaximumManifestBytes = 16 * 1024 * 1024;

    public static JsonSerializerOptions Options { get; } = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        NumberHandling = JsonNumberHandling.Strict,
        WriteIndented = false,
        ReadCommentHandling = JsonCommentHandling.Disallow,
        AllowTrailingCommas = false,
        MaxDepth = 16,
    };

    public static byte[] Serialize(ExportManifestV1 manifest) => JsonSerializer.SerializeToUtf8Bytes(manifest, Options);

    /// <summary>Throws <see cref="IntegrityFormatException"/> for anything that is not one well-formed manifest.</summary>
    public static ExportManifestV1 Parse(ReadOnlySpan<byte> utf8)
    {
        if (utf8.Length is 0 or > MaximumManifestBytes)
        {
            throw new IntegrityFormatException(IntegrityFormatErrorCode.TypeMismatch, "export manifest: empty or too large");
        }

        ExportManifestV1 manifest;
        try
        {
            manifest = JsonSerializer.Deserialize<ExportManifestV1>(utf8, Options) ?? throw new IntegrityFormatException(IntegrityFormatErrorCode.TypeMismatch, "export manifest: null");
        }
        catch (JsonException ex)
        {
            throw new IntegrityFormatException(IntegrityFormatErrorCode.TypeMismatch, "export manifest: " + ex.Message);
        }

        RequireVersionShape(manifest);
        RequireDocumentSecurityShape(manifest);
        RequireWithheldShape(manifest);
        RequireHeadDispositionShape(manifest);
        return manifest;
    }

    /// <summary>
    /// Schema 1: no <c>formVersions</c> and no field <c>labelLanguage</c>. Schema 2: <c>formVersions</c> lists each exported form version
    /// exactly once (the versions of <c>records[]</c>, each with its form) with a language tag, and every field has one. Anything else is refused.
    /// </summary>
    private static void RequireVersionShape(ExportManifestV1 manifest)
    {
        var governanceMembers = manifest.Governance is not null || manifest.Definitions is not null || manifest.Histories is not null || manifest.IdentitiesEntryName is not null;
        if (manifest.SchemaVersion == SchemaVersion3)
        {
            // Schema 3 = schema 2 shape plus the four governance members, all required and well-formed.
            if (manifest.Governance is null || manifest.Definitions is null || manifest.Histories is null || string.IsNullOrEmpty(manifest.IdentitiesEntryName)
                || manifest.Definitions.Any(d => d is null || string.IsNullOrEmpty(d.EntryName) || d.Versions is null || d.Versions.Any(v => v is null || string.IsNullOrEmpty(v.EntryName) || !ExportManifestSealV1.IsDigestHex(v.LayoutDigest)))
                || manifest.Histories.Any(h => h is null || h.Revisions is null || h.Revisions.Any(r => r is null || string.IsNullOrEmpty(r.EntryName) || r.LeafCount is not > 0 || r.Items is null || r.Items.Any(i => i is null)))
                || manifest.Governance.ExcludedChallengedRecordCount < 0)
            {
                throw new IntegrityFormatException(IntegrityFormatErrorCode.TypeMismatch, "export manifest: schema 3 requires governance, definitions, histories and identitiesEntryName");
            }

            RequireSchema2Shape(manifest);
            return;
        }

        if (governanceMembers)
        {
            throw new IntegrityFormatException(IntegrityFormatErrorCode.TypeMismatch, "export manifest: governance members belong to schema 3 only");
        }

        if (manifest.SchemaVersion == SchemaVersion)
        {
            if (manifest.FormVersions is not null || (manifest.Fields ?? []).Any(f => f?.LabelLanguage is not null))
            {
                throw new IntegrityFormatException(IntegrityFormatErrorCode.TypeMismatch, "export manifest: schema 1 carries no label languages");
            }

            return;
        }

        if (manifest.SchemaVersion != SchemaVersion2)
        {
            throw new IntegrityFormatException(IntegrityFormatErrorCode.TypeMismatch, "export manifest: unsupported schema version");
        }

        RequireSchema2Shape(manifest);
    }

    /// <summary>BL-DOCSEC-01 DS-1: a document's recorded level and registration revision are both present (a known level, revision ≥ 0) or both absent.</summary>
    private static void RequireDocumentSecurityShape(ExportManifestV1 manifest)
    {
        foreach (var document in manifest.Documents ?? [])
        {
            if (document is null)
            {
                continue;
            }

            var levelKnown = document.DocumentSecurityLevel is "Secured" or "Protected" or "Sealed";
            if ((document.DocumentSecurityLevel is null) != (document.RegistrationRevision is null)
                || (document.DocumentSecurityLevel is not null && (!levelKnown || document.RegistrationRevision < 0)))
            {
                throw new IntegrityFormatException(IntegrityFormatErrorCode.TypeMismatch, "export manifest: a document's security level and registration revision must both be present and valid, or both absent");
            }
        }
    }

    /// <summary>WP-D review M1: a head disposition is absent or <see cref="HeadDispositionRemovedFromHead"/>, and only in schema 3.</summary>
    private static void RequireHeadDispositionShape(ExportManifestV1 manifest)
    {
        var dispositions = (manifest.Documents ?? []).Where(d => d is not null).Select(d => d.HeadDisposition)
            .Concat((manifest.WithheldDocuments ?? []).Where(w => w is not null).Select(w => w.HeadDisposition)).Where(h => h is not null).ToList();
        if (dispositions.Count > 0 && (manifest.SchemaVersion != SchemaVersion3 || dispositions.Any(h => h != HeadDispositionRemovedFromHead)))
        {
            throw new IntegrityFormatException(IntegrityFormatErrorCode.TypeMismatch, "export manifest: a document head disposition is RemovedFromHead, in schema 3 only");
        }
    }

    private static void RequireWithheldShape(ExportManifestV1 manifest) =>
        RequireWithheldShape(manifest.WithheldDocuments, manifest.Fidelity, (manifest.Records ?? []).Where(r => r is not null).Select(r => r.FormRecordId),
            (manifest.Documents ?? []).Where(d => d is not null).Select(d => (d.FormRecordId, d.FileAttachmentId)));

    /// <summary>
    /// BL-DOCSEC-01 DS-2a: <c>withheldDocuments</c> and <c>fidelity</c> are both absent, or a non-empty list of distinct document versions
    /// (each of an exported record, level Protected, a registration revision ≥ 1, the one reason) with the partial label; no withheld
    /// attachment is also an included document (the level is per attachment, so every version of a withheld attachment is withheld). Shared
    /// by this strict parser and the C17 migration package reader, so both apply the one rule. Throws <see cref="IntegrityFormatException"/>.
    /// </summary>
    public static void RequireWithheldShape(IReadOnlyList<ExportManifestWithheldDocumentV1>? withheld, string? fidelity, IEnumerable<Guid> recordIds,
        IEnumerable<(Guid FormRecordId, Guid FileAttachmentId)> includedDocuments)
    {
        ArgumentNullException.ThrowIfNull(recordIds);
        ArgumentNullException.ThrowIfNull(includedDocuments);
        if (withheld is null && fidelity is null)
        {
            return;
        }

        if (withheld is null || withheld.Count == 0 || fidelity != PartialFidelity
            || withheld.Any(w => w is null || w.VersionNumber < 1 || w.RegistrationRevision < 1 || w.DocumentSecurityLevel != "Protected" || w.WithheldReasonCode != WithheldReasonPinRequired))
        {
            throw new IntegrityFormatException(IntegrityFormatErrorCode.TypeMismatch, "export manifest: withheldDocuments and fidelity must both be absent, or a non-empty list of valid withheld documents with the partial label");
        }

        var records = recordIds.ToHashSet();
        var included = includedDocuments.ToHashSet();
        if (withheld.Select(w => (w.FormRecordId, w.FileAttachmentId, w.VersionNumber)).Distinct().Count() != withheld.Count
            || withheld.Any(w => !records.Contains(w.FormRecordId) || included.Contains((w.FormRecordId, w.FileAttachmentId))))
        {
            throw new IntegrityFormatException(IntegrityFormatErrorCode.TypeMismatch, "export manifest: a withheld document is listed twice, belongs to no exported record or is also included");
        }
    }

    private static void RequireSchema2Shape(ExportManifestV1 manifest)
    {
        var versions = manifest.FormVersions ?? throw new IntegrityFormatException(IntegrityFormatErrorCode.TypeMismatch, "export manifest: schema 2 requires formVersions");
        if (versions.Any(v => v is null || !LanguageTag().IsMatch(v.LabelLanguage ?? string.Empty)) || versions.Select(v => v.FormVersionId).Distinct().Count() != versions.Count)
        {
            throw new IntegrityFormatException(IntegrityFormatErrorCode.TypeMismatch, "export manifest: formVersions must list each version once with a language tag");
        }

        var listed = versions.ToDictionary(v => v.FormVersionId, v => v.FormDefinitionId);
        var used = (manifest.Records ?? []).Select(r => (r.FormVersionId, r.FormDefinitionId)).Distinct().ToList();
        if (used.Count != listed.Count || used.Any(u => !listed.TryGetValue(u.FormVersionId, out var form) || form != u.FormDefinitionId))
        {
            throw new IntegrityFormatException(IntegrityFormatErrorCode.TypeMismatch, "export manifest: formVersions must equal the versions of the exported records");
        }

        if ((manifest.Fields ?? []).Any(f => f is null || !LanguageTag().IsMatch(f.LabelLanguage ?? string.Empty)))
        {
            throw new IntegrityFormatException(IntegrityFormatErrorCode.TypeMismatch, "export manifest: schema 2 requires a labelLanguage on every field");
        }
    }

    /// <summary>A BCP 47 language tag of the form languages (for example <c>en</c>, <c>fr</c>, <c>zh-Hans</c>).</summary>
    [System.Text.RegularExpressions.GeneratedRegex("^[a-z]{2,3}(?:-[A-Za-z0-9]{2,8}){0,2}$", System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex LanguageTag();
}
