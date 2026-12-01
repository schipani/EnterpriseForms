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
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<ExportManifestFormVersionV1>? FormVersions = null);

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
public sealed record ExportManifestDocumentV1(Guid FileAttachmentId, int VersionNumber, Guid FormRecordId, string ContentType, long ByteLength, string Sha256);

/// <summary>One archive entry (name built from ids), its plaintext SHA-256 and length.</summary>
public sealed record ExportManifestEntryV1(string EntryName, string Sha256, long ByteLength);

/// <summary>Strict JSON binding of <see cref="ExportManifestV1"/> (camelCase; unknown or duplicate properties, missing members and nulls where not allowed are refused).</summary>
public static partial class ExportManifestJsonV1
{
    /// <summary>Schema 1 (C12): no label languages.</summary>
    public const int SchemaVersion = 1;

    /// <summary>Schema 2 (C14, OD-C14-8 A): <c>formVersions[].labelLanguage</c> and <c>fields[].labelLanguage</c> are required.</summary>
    public const int SchemaVersion2 = 2;

    /// <summary>The version the business runtime writes.</summary>
    public const int CurrentSchemaVersion = SchemaVersion2;

    public static bool IsSupportedSchemaVersion(int schemaVersion) => schemaVersion is SchemaVersion or SchemaVersion2;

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
        return manifest;
    }

    /// <summary>
    /// Schema 1: no <c>formVersions</c> and no field <c>labelLanguage</c>. Schema 2: <c>formVersions</c> lists each exported form version
    /// exactly once (the versions of <c>records[]</c>, each with its form) with a language tag, and every field has one. Anything else is refused.
    /// </summary>
    private static void RequireVersionShape(ExportManifestV1 manifest)
    {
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
