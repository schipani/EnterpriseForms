using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using EnterpriseForms.Application.Common;
using EnterpriseForms.Contracts.Features;
using EnterpriseForms.Domain.Features.Imports;

namespace EnterpriseForms.Application.Features.Imports.Planning;

/// <summary>Column targets of a CSV mapping.</summary>
public static class ImportColumnTargets
{
    public const string Field = "Field";
    public const string DoNotImport = "DoNotImport";
    public const string SourceRecordKey = "SourceRecordKey";

    public static readonly IReadOnlyList<string> All = [Field, DoNotImport, SourceRecordKey];
}

/// <summary>
/// The stored mapping (<c>import_jobs.mapping_configuration_json</c>): CSV columns by index, exclusions, presets, owner choice and duplicate
/// detection. It never holds a source value or header: JSON source keys that are excluded are stored only as keyed MACs (K_map from the job
/// seed), archive exclusions are target field ids. The canonical form is part of the dry-run digest, so any later rewrite is detected.
/// </summary>
public sealed record ImportMappingConfiguration(
    int SchemaVersion,
    IReadOnlyList<ImportColumnMapping>? Columns,
    IReadOnlyList<string> ExcludedSourceKeyMacs,
    IReadOnlyList<Guid> ExcludedFieldIds,
    bool ExcludeFieldsNotInTargetVersion,
    ImportParsingPresets Presets,
    string OwnerSubjectKind,
    Guid? OwnerTeamId,
    bool DuplicateDetection)
{
    public const int CurrentSchemaVersion = 1;

    public static readonly IReadOnlyList<string> DateFormats = ["yyyy-MM-dd", "dd/MM/yyyy", "MM/dd/yyyy"];

    public static readonly IReadOnlyList<string> NumberFormats = ["Invariant", "en-CA", "fr-CA", "de-DE"];

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };

    public static ImportMappingConfiguration Parse(string? json)
    {
        if (string.IsNullOrEmpty(json))
        {
            throw new BusinessException(ImportErrorCodes.MappingRequired, 409, "the import has no mapping yet");
        }

        ImportMappingConfiguration? parsed;
        try
        {
            parsed = JsonSerializer.Deserialize<ImportMappingConfiguration>(json, Options);
        }
        catch (JsonException)
        {
            throw new BusinessException(ImportErrorCodes.MappingInvalid, 409, "the stored mapping is not readable");
        }

        // Second AI review B7: a stored form with a missing or null member (System.Text.Json leaves it null despite the non-nullable
        // declaration) is unreadable, never a NullReferenceException later.
        if (parsed is null || parsed.ExcludedSourceKeyMacs is null || parsed.ExcludedSourceKeyMacs.Any(m => m is null) || parsed.ExcludedFieldIds is null || parsed.Presets is null
            || parsed.OwnerSubjectKind is null || (parsed.Columns is { } columns && columns.Any(c => c is null)))
        {
            throw new BusinessException(ImportErrorCodes.MappingInvalid, 409, "the stored mapping is not readable");
        }

        return parsed;
    }

    public string Serialize() => JsonSerializer.Serialize(this, Options);

    /// <summary>The canonical structure bound into the dry-run digest (§3.5): every element that changes what is written.</summary>
    public JsonObject Canonical() => new()
    {
        ["schemaVersion"] = SchemaVersion,
        ["columns"] = new JsonArray((Columns ?? []).OrderBy(c => c.ColumnIndex).Select(c => (JsonNode)new JsonObject
        {
            ["columnIndex"] = c.ColumnIndex,
            ["target"] = c.Target,
            ["fieldKey"] = c.FieldKey,
        }).ToArray()),
        ["excludedSourceKeyMacs"] = new JsonArray(ExcludedSourceKeyMacs.Order(StringComparer.Ordinal).Select(m => (JsonNode)JsonValue.Create(m)!).ToArray()),
        ["excludedFieldIds"] = new JsonArray(ExcludedFieldIds.Order().Select(f => (JsonNode)JsonValue.Create(f.ToString("D"))!).ToArray()),
        ["excludeFieldsNotInTargetVersion"] = ExcludeFieldsNotInTargetVersion,
        ["presets"] = new JsonObject { ["dateFormat"] = Presets.DateFormat, ["numberFormat"] = Presets.NumberFormat, ["timeZone"] = Presets.TimeZone },
        ["ownerSubjectKind"] = OwnerSubjectKind,
        ["ownerTeamId"] = OwnerTeamId?.ToString("D"),
        ["duplicateDetection"] = DuplicateDetection,
    };

    /// <summary>Validates and normalizes a mapping request for a source of <paramref name="format"/> with <paramref name="columnCount"/> columns (CSV).</summary>
    public static ImportMappingConfiguration From(UpdateImportMappingRequest request, string format, Func<string, string> keyMac)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(keyMac);
        var presets = request.Presets ?? new ImportParsingPresets();
        if (!DateFormats.Contains(presets.DateFormat, StringComparer.Ordinal) || !NumberFormats.Contains(presets.NumberFormat, StringComparer.Ordinal) || !ImportValueConverter.IsKnownZone(presets.TimeZone))
        {
            throw Invalid("the parsing presets are not supported");
        }

        if (request.OwnerSubjectKind is not (ImportOwnerSubjectKinds.User or ImportOwnerSubjectKinds.Team)
            || (request.OwnerSubjectKind == ImportOwnerSubjectKinds.Team) != (request.OwnerTeamId is { } team && team != Guid.Empty))
        {
            throw Invalid("the owner is the importer (User) or one team (Team with a team id)");
        }

        List<ImportColumnMapping>? columns = null;
        var excludedMacs = new List<string>();
        var excludedFields = new List<Guid>();
        switch (format)
        {
            case ImportSourceFormats.Csv:
                if (request.Columns is not { Count: > 0 } given || request.ExcludedSourceKeys is { Count: > 0 })
                {
                    throw Invalid("a CSV mapping lists every column by index (and no source keys)");
                }

                columns = [];
                foreach (var column in given)
                {
                    if (column is null || column.ColumnIndex < 0 || !ImportColumnTargets.All.Contains(column.Target, StringComparer.Ordinal)
                        || (column.Target == ImportColumnTargets.Field) != !string.IsNullOrEmpty(column.FieldKey) || (column.FieldKey?.Length ?? 0) > 256)
                    {
                        throw Invalid("a column mapping names an index and a target (Field with a field key, DoNotImport or SourceRecordKey)");
                    }

                    columns.Add(column with { FieldKey = column.FieldKey?.Normalize(System.Text.NormalizationForm.FormC) });
                }

                if (columns.Select(c => c.ColumnIndex).Distinct().Count() != columns.Count || columns.Count(c => c.Target == ImportColumnTargets.SourceRecordKey) > 1
                    || columns.Where(c => c.Target == ImportColumnTargets.Field).GroupBy(c => c.FieldKey, StringComparer.Ordinal).Any(g => g.Count() > 1))
                {
                    throw Invalid("each column is mapped once, each field at most once, and at most one source record key column is chosen");
                }

                columns = columns.OrderBy(c => c.ColumnIndex).ToList();
                break;
            case ImportSourceFormats.Json:
                if (request.Columns is { Count: > 0 })
                {
                    throw Invalid("a JSON source is mapped by field key; columns do not apply");
                }

                excludedMacs = (request.ExcludedSourceKeys ?? []).Where(k => !string.IsNullOrEmpty(k)).Select(keyMac).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
                break;
            case ImportSourceFormats.JsonArchive:
                if (request.Columns is { Count: > 0 })
                {
                    throw Invalid("an archive is mapped by field id; columns do not apply");
                }

                foreach (var key in request.ExcludedSourceKeys ?? [])
                {
                    excludedFields.Add(Guid.TryParseExact(key, "D", out var id) && id != Guid.Empty ? id : throw Invalid("archive exclusions are field ids"));
                }

                excludedFields = excludedFields.Distinct().Order().ToList();
                break;
            default:
                throw new BusinessException(ImportErrorCodes.StateInvalid, 409, "the source has not been completed yet");
        }

        if (format != ImportSourceFormats.JsonArchive && request.ExcludeFieldsNotInTargetVersion)
        {
            throw Invalid("excluding fields not in the current version applies to archives only");
        }

        return new ImportMappingConfiguration(CurrentSchemaVersion, columns, excludedMacs, excludedFields, request.ExcludeFieldsNotInTargetVersion, presets, request.OwnerSubjectKind,
            request.OwnerSubjectKind == ImportOwnerSubjectKinds.Team ? request.OwnerTeamId : null, request.DuplicateDetection);
    }

    private static BusinessException Invalid(string detail) => new(ImportErrorCodes.MappingInvalid, 422, detail);
}
