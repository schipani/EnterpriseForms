using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using EnterpriseForms.Integrity.Exports;

namespace EnterpriseForms.Application.Features.Exports.ArtifactFormat;

/// <summary>One exported value of <c>records/{id}.json</c> (invariant; option ids with the published label).</summary>
public sealed record ExportRecordValueV1(
    Guid FieldDefinitionId,
    Guid? FormRecordGroupId,
    string ItemKind,
    Guid ItemId,
    string FieldDataType,
    JsonElement Value,
    Guid? FieldOptionId,
    string? OptionLabel);

/// <summary>
/// An exported document version of a record entry. BL-DOCSEC-01 DS-2a WP-D review M1: <paramref name="RemovedFromHead"/> is true for a
/// version of an attachment no longer on the record's exported head (governance packages only; written only when true, so every other
/// entry keeps its earlier bytes). An importer never makes such a version a live attachment of the imported record.
/// </summary>
public sealed record ExportRecordDocumentV1(Guid FileAttachmentId, int VersionNumber, Guid FieldDefinitionId, string EntryName, string ContentType, long ByteLength, string Sha256, bool RetainedVersion,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] bool? RemovedFromHead = null);

/// <summary>
/// <c>records/{formRecordId}.json</c> (WP-0 §3.1): the record header, form version, content revision and committed operation, the authorized
/// typed values keyed by field and group occurrence, option ids with the published labels, the authorized child links and the exported
/// document versions. A partial projection carries no lifecycle status and no repeating-section values. BL-DOCSEC-01 DS-2a:
/// <c>withheldDocumentCount</c> is the number of this record's document versions the export withheld (listed in the manifest's
/// <c>withheldDocuments</c>); it is written only when non-zero, so a record with nothing withheld keeps its earlier bytes, and a record that
/// carries it never claims its documents are complete (<c>projection</c> describes the field values only).
/// </summary>
public sealed record ExportRecordEntryV1(
    int SchemaVersion,
    Guid FormRecordId,
    Guid FormDefinitionId,
    Guid FormVersionId,
    long ContentRevision,
    Guid CommittedOperationId,
    string Projection,
    string? RecordStatus,
    DateTimeOffset? SubmittedOn,
    string DateTimeTimeZone,
    IReadOnlyList<ExportRecordValueV1> Values,
    IReadOnlyList<Guid> ChildFormRecordIds,
    IReadOnlyList<ExportRecordDocumentV1> Documents,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ExportPrincipalClaimV1? OwnerClaim = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ExportPrincipalClaimV1? CreatedByClaim = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ExportParentLinkV1? ParentLink = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] int WithheldDocumentCount = 0);

/// <summary>Phase C17 (format §5): a principal reference as a <b>claim</b> of the source organization; it confers nothing anywhere.</summary>
public sealed record ExportPrincipalClaimV1(string PrincipalKind, Guid SourcePrincipalId);

/// <summary>Phase C17 (format §5): an exported child's link to its exported parent, from the child's own signed header (relationship definition, list order).</summary>
public sealed record ExportParentLinkV1(Guid ParentFormRecordId, Guid FormRelationshipDefinitionId, long ListSortOrder);

/// <summary>Phase C17 (format §8): <c>history/{formRecordId}/{contentRevision}.json</c> of a MigrationPackage.</summary>
public sealed record ExportHistoryEntryV1(
    int SchemaVersion,
    Guid FormRecordId,
    Guid FormDefinitionId,
    Guid FormVersionId,
    long ContentRevision,
    Guid CommittedOperationId,
    string? RecordStatus,
    DateTimeOffset? SubmittedOn,
    string DateTimeTimeZone,
    IReadOnlyList<ExportRecordValueV1> Values,
    IReadOnlyList<ExportHistoryDocumentReferenceV1> Documents,
    DateTimeOffset AcceptedOn,
    string ActorKind,
    ExportPrincipalClaimV1? ActorClaim);

public sealed record ExportHistoryDocumentReferenceV1(Guid FileAttachmentId, int VersionNumber, Guid FieldDefinitionId);

/// <summary>Phase C17 (format §6): <c>definitions/forms/{formDefinitionId}.json</c>.</summary>
public sealed record ExportFormDefinitionEntryV1(
    int SchemaVersion,
    Guid FormDefinitionId,
    string FormDefinitionName,
    string FormDefinitionDescription,
    string NameSourceLanguageCode,
    string VersionBehavior,
    string LifecycleStatus,
    Guid? CurrentFormVersionId,
    IReadOnlyList<ExportFieldDefinitionV1> Fields,
    IReadOnlyList<ExportGroupDefinitionV1> Groups,
    IReadOnlyList<ExportRelationshipDefinitionV1> Relationships,
    IReadOnlyList<ExportFormVersionSummaryV1> Versions);

public sealed record ExportFieldDefinitionV1(Guid FieldDefinitionId, string FieldKey, string FieldDisplayName, string FieldDescription, string FieldDataType, string FieldClassification,
    string FieldProtectionMode, bool IsSearchable, string LifecycleStatus, string OptionSelectionMode, Guid? GroupDefinitionId, IReadOnlyList<ExportFieldOptionV1> Options);

public sealed record ExportFieldOptionV1(Guid FieldOptionId, string OptionKey, string OptionDisplayText, int OptionSortOrder, bool IsActive);

public sealed record ExportGroupDefinitionV1(Guid GroupDefinitionId, string GroupKey, string GroupDisplayName, string LifecycleStatus);

public sealed record ExportRelationshipDefinitionV1(Guid FormRelationshipDefinitionId, string RelationshipDefinitionKey, string RelationshipDisplayName, Guid ChildFormDefinitionId,
    int MinimumChildCount, int MaximumChildCount, string LifecycleStatus);

public sealed record ExportFormVersionSummaryV1(Guid FormVersionId, int VersionNumber, int LayoutSchemaVersion, DateTimeOffset PublishedOn, string ChangeReason, Guid? RestoredFromFormVersionId);

/// <summary>Phase C17 (format §6): <c>definitions/versions/{formVersionId}.json</c>, the immutable published layout as a JSON value.</summary>
public sealed record ExportFormVersionEntryV1(int SchemaVersion, Guid FormVersionId, Guid FormDefinitionId, int VersionNumber, int LayoutSchemaVersion, JsonElement Layout);

/// <summary>Phase C17 (format §7): <c>identities/principals.json</c>, claims only.</summary>
public sealed record ExportPrincipalsEntryV1(int SchemaVersion, IReadOnlyList<ExportUserClaimV1> Users, IReadOnlyList<ExportTeamClaimV1> Teams);

public sealed record ExportUserClaimV1(Guid SourceUserId, string DisplayNameClaim, string? EmailAddressClaim, string? SubjectIdentifierClaim);

public sealed record ExportTeamClaimV1(Guid SourceTeamId, string TeamNameClaim);

/// <summary>A field label as the record's layout shows it (designer metadata, never a value).</summary>
public sealed record ExportIndexFieldLabelV1(Guid FieldDefinitionId, string FieldLabel);

/// <summary>
/// What one processed record contributes to the manifest and layouts (kept encrypted inside the artifact, never delivered).
/// BL-DOCSEC-01 DS-2a: <c>WithheldDocuments</c> lists the record's document versions the Authority's release decision withheld (null when none).
/// </summary>
public sealed record ExportIndexRecordV1(
    Guid FormRecordId,
    Guid FormDefinitionId,
    Guid FormVersionId,
    long ContentRevision,
    Guid CommittedOperationId,
    bool CompleteProjection,
    string? MerkleRoot,
    long? LeafCount,
    IReadOnlyList<ExportManifestItemV1> Items,
    IReadOnlyList<ExportManifestDocumentV1> Documents,
    IReadOnlyList<Guid> DocumentFieldIds,
    IReadOnlyList<Guid> ChildFormRecordIds,
    IReadOnlyList<ExportManifestEntryV1> Entries,
    IReadOnlyList<ExportIndexFieldLabelV1> FieldLabels,
    IReadOnlyList<ExportManifestHistoryRevisionV3>? Histories = null,
    IReadOnlyList<ExportPrincipalClaimV1>? Principals = null,
    IReadOnlyList<ExportManifestWithheldDocumentV1>? WithheldDocuments = null);

/// <summary>The step index entry (<c>_index/{n}.json</c>) of one advance step.</summary>
public sealed record ExportStepIndexV1(int SchemaVersion, IReadOnlyList<ExportIndexRecordV1> Records);

public static class ExportJson
{
    public static JsonSerializerOptions Options { get; } = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    public static byte[] Serialize<T>(T value) => JsonSerializer.SerializeToUtf8Bytes(value, Options);

    public static T Parse<T>(ReadOnlySpan<byte> utf8)
    {
        try
        {
            return JsonSerializer.Deserialize<T>(utf8, Options) ?? throw new ExportArtifactFormatException("ENTRY_UNREADABLE");
        }
        catch (JsonException)
        {
            throw new ExportArtifactFormatException("ENTRY_UNREADABLE");
        }
    }

    /// <summary>The JSON value of an invariant wire string of the given field data type (numbers stay numbers, never strings).</summary>
    public static JsonElement TypedValue(string fieldDataType, string invariant, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(invariant);
        ArgumentNullException.ThrowIfNull(zone);
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            switch (fieldDataType)
            {
                case "Integer" when long.TryParse(invariant, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var integer):
                    writer.WriteNumberValue(integer);
                    break;
                case "Decimal" when decimal.TryParse(invariant, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number):
                    writer.WriteRawValue(number.ToString(CultureInfo.InvariantCulture), skipInputValidation: false);
                    break;
                case "Boolean" when invariant is "true" or "false":
                    writer.WriteBooleanValue(invariant == "true");
                    break;
                case "DateTime":
                    writer.WriteStringValue(DateTimeIn(invariant, zone));
                    break;
                default:
                    writer.WriteStringValue(invariant);
                    break;
            }
        }

        return JsonDocument.Parse(buffer.ToArray()).RootElement.Clone();
    }

    /// <summary>An invariant UTC instant as offset-bearing ISO 8601 in <paramref name="zone"/> (I-2). Anything else is returned unchanged.</summary>
    public static string DateTimeIn(string invariantUtc, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);
        if (!DateTimeOffset.TryParse(invariantUtc, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var instant))
        {
            return invariantUtc;
        }

        var local = TimeZoneInfo.ConvertTime(instant, zone);
        return local.ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture);
    }

    /// <summary>The IANA zone, or a refusal (never a silent substitution).</summary>
    public static TimeZoneInfo Zone(string ianaTimeZoneId)
    {
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(ianaTimeZoneId);
        }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException or ArgumentException)
        {
            throw new Common.BusinessException("INVALID_REQUEST", 422, "presentation_iana_time_zone_id is not a known IANA time zone");
        }
    }
}

/// <summary>
/// The lossy CSV (WP-0 §3.1, I-3) rendered from the archive's record entries: one form, one row per record, one column per included field,
/// no documents, related records or repeating-section values. Headers: record id, form version, content revision, then each field's label
/// (date-time headers name the time zone). Deterministic, so publication and download compute the same <c>contentSha256</c>.
/// </summary>
public sealed class ExportCsvRenderer
{
    private readonly IReadOnlyList<ExportManifestFieldV1> fields;
    private readonly string timeZone;

    public ExportCsvRenderer(IReadOnlyList<ExportManifestFieldV1> fields, string timeZone)
    {
        this.fields = fields ?? throw new ArgumentNullException(nameof(fields));
        this.timeZone = timeZone;
    }

    public byte[] Header()
    {
        var cells = new List<string> { ExportCsv.StringCell("formRecordId"), ExportCsv.StringCell("formVersionId"), ExportCsv.StringCell("contentRevision") };
        cells.AddRange(fields.Select(f => ExportCsv.StringCell(f.FieldDataType == "DateTime" ? f.FieldLabel + " [" + timeZone + "]" : f.FieldLabel)));
        return [.. ExportCsv.ByteOrderMark, .. Encoding.UTF8.GetBytes(ExportCsv.Row(cells))];
    }

    public byte[] Row(ExportRecordEntryV1 record)
    {
        ArgumentNullException.ThrowIfNull(record);
        var cells = new List<string>
        {
            ExportCsv.TypedCell(record.FormRecordId.ToString("D")),
            ExportCsv.TypedCell(record.FormVersionId.ToString("D")),
            ExportCsv.TypedCell(record.ContentRevision.ToString(CultureInfo.InvariantCulture)),
        };
        foreach (var field in fields)
        {
            var values = record.Values.Where(v => v.FieldDefinitionId == field.FieldDefinitionId && v.FormRecordGroupId is null).ToList();
            if (field.FieldDataType == "Option")
            {
                cells.Add(ExportCsv.StringCell(string.Join("; ", values.Select(v => v.OptionLabel ?? string.Empty))));
            }
            else if (field.FieldDataType == "String")
            {
                cells.Add(ExportCsv.StringCell(values.Count == 0 ? string.Empty : values[0].Value.GetString()));
            }
            else
            {
                cells.Add(ExportCsv.TypedCell(values.Count == 0 ? string.Empty : values[0].Value.ValueKind switch
                {
                    JsonValueKind.String => values[0].Value.GetString(),
                    JsonValueKind.True => "true",
                    JsonValueKind.False => "false",
                    _ => values[0].Value.GetRawText(),
                }));
            }
        }

        return Encoding.UTF8.GetBytes(ExportCsv.Row(cells));
    }
}
