using System.Text.Json;
using System.Text.Json.Serialization;

namespace EnterpriseForms.Integrity.Exports;

/// <summary>
/// Phase C12 (WP-0 §3.8, §3.8.1): the <c>manifest.json</c> contract. The business runtime writes it as the last artifact part and sends
/// its exact bytes to the Authority's Bind publication, which parses them with <see cref="ExportManifestJsonV1.Parse"/> (strict) and
/// checks every claim against its own facts before signing. It carries identities, digests, counts and labels of the caller's own
/// authorized projection, never field values (values live in <c>records/*.json</c> and the CSV).
/// Property names are camelCase. Documented in <c>docs/dynamic-forms/export-manifest-seal-format.md</c>.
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
    string? CsvContentSha256);

/// <summary>Values are invariant (ISO 8601, decimal point, option ids); date-time values are offset-bearing in <paramref name="DateTimeTimeZone"/> (an IANA id).</summary>
public sealed record ExportManifestValueConventionsV1(string ValueFormat, string DateTimeTimeZone);

/// <summary>PB-13: identifiers are organization-local Authority ids; a re-import into another organization needs an explicit mapping (Phase C13).</summary>
public sealed record ExportManifestIdentityMappingV1(string IdentifierScope, bool ReimportRequiresIdentityMapping);

/// <summary>An included field: id, its form, the layout label, data type and classification (the Authority checks type and classification).</summary>
public sealed record ExportManifestFieldV1(Guid FieldDefinitionId, Guid FormDefinitionId, string FieldLabel, string FieldDataType, string FieldClassification);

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
public static class ExportManifestJsonV1
{
    public const int SchemaVersion = 1;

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

        try
        {
            return JsonSerializer.Deserialize<ExportManifestV1>(utf8, Options) ?? throw new IntegrityFormatException(IntegrityFormatErrorCode.TypeMismatch, "export manifest: null");
        }
        catch (JsonException ex)
        {
            throw new IntegrityFormatException(IntegrityFormatErrorCode.TypeMismatch, "export manifest: " + ex.Message);
        }
    }
}
