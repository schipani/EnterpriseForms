using System.Text;
using System.Text.Json.Nodes;
using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Features.FormDefinitions.CreateFormDefinition;
using EnterpriseForms.Application.Features.FormDefinitions.Layout;
using EnterpriseForms.Application.Features.FormRecords.Encryption;
using EnterpriseForms.Application.Features.FormRecords.Staging;
using EnterpriseForms.Application.Features.FormRecords.Values;
using EnterpriseForms.Application.Features.Imports.Sources;
using EnterpriseForms.Contracts.Features;
using EnterpriseForms.Domain.Features.FormDefinitions;
using EnterpriseForms.Domain.Features.Imports;
using EnterpriseForms.Domain.Features.RelatedForms;

namespace EnterpriseForms.Application.Features.Imports.Planning;

/// <summary>Row issue codes of the planner (codes only; values are never echoed).</summary>
public static class ImportIssueCodes
{
    public const string FieldNotInTargetVersion = "FIELD_NOT_IN_TARGET_VERSION";
    public const string AmbiguousRelationship = "AMBIGUOUS_RELATIONSHIP";
    public const string ParentNotImported = "PARENT_NOT_IMPORTED";
    public const string OwnerClaimIgnored = "IMPORT_OWNER_CLAIM_IGNORED";
    public const string PartialSource = "PartialSource";

    /// <summary>
    /// BL-DOCSEC-01 DS-2a review M1: the archive withheld document versions of this record (Protected documents; the signed manifest lists
    /// them). A warning: the record imports without them, and its documents are not complete.
    /// </summary>
    public const string DocumentsWithheld = "IMPORT_DOCUMENTS_WITHHELD";
    public const string ExcludedByMapping = "EXCLUDED_BY_MAPPING";
    public const string DuplicateExcluded = "DUPLICATE_EXCLUDED";
    public const string FormNotImportable = "FORM_NOT_IMPORTABLE";
    public const string FieldNotImportable = "FIELD_NOT_IMPORTABLE";
    public const string DocumentNotPermitted = "DOCUMENT_NOT_PERMITTED";
    public const string DocumentTooLarge = "FILE_TOO_LARGE";
    public const string DocumentTypeNotAllowed = "CONTENT_TYPE_NOT_ALLOWED";
    public const string DocumentCountExceeded = "FILE_COUNT_EXCEEDED";
    public const string TreeTooDeep = "IMPORT_TREE_TOO_DEEP";

    /// <summary>Issues that do not make an item invalid (warnings carried in the report).</summary>
    public static readonly IReadOnlySet<string> Warnings = new HashSet<string>(StringComparer.Ordinal) { OwnerClaimIgnored, PartialSource, DocumentsWithheld, ExcludedByMapping };
}

/// <summary>One structural issue: a code with the target field key or the source column index (never a value or a header).</summary>
public sealed record ImportIssue(string Code, string? FieldKey = null, int? ColumnIndex = null);

/// <summary>One document version of an item in import order (attachment ordinal from 0, version from 1).</summary>
public sealed record ImportPlannedDocument(int AttachmentOrdinal, int VersionNumber, Guid FileFieldDefinitionId, string Sha256Hex, long ByteLength, long DataOffset, string FileName, string DeclaredContentType);

/// <summary>One planned item (root or child) of an import: structural identity, mapped wire values and the issues found.</summary>
public sealed class ImportPlannedItem
{
    public int Ordinal { get; init; }

    public int RowNumber { get; init; }

    public string ItemPath { get; init; } = string.Empty;

    public ImportPlannedItem? Parent { get; init; }

    public Guid FormDefinitionId { get; set; }

    public Guid FormVersionId { get; set; }

    public FormRelationshipDefinition? Relationship { get; set; }

    /// <summary>The item's form in the catalog (null when it could not be resolved).</summary>
    public ImportCatalogForm? Form { get; set; }

    public Dictionary<string, string> Values { get; } = new(StringComparer.Ordinal);

    public List<(string GroupKey, Dictionary<string, string> Values)> Groups { get; } = [];

    public List<ImportPlannedDocument> Documents { get; } = [];

    public string? SourceRecordKey { get; set; }

    public List<ImportIssue> Issues { get; } = [];

    /// <summary>Excluded by an explicit duplicate choice (never a silent merge).</summary>
    public bool DuplicateExcluded { get; set; }

    public string IdempotencyKey { get; set; } = string.Empty;

    public Guid FormRecordId { get; set; }

    public string? CandidateDigestHex { get; set; }

    public bool IsValid => !DuplicateExcluded && CandidateDigestHex is not null && Issues.All(i => ImportIssueCodes.Warnings.Contains(i.Code));

    /// <summary>Approvable: valid, and every ancestor approvable (a child of an item that is not imported cannot be placed).</summary>
    public bool IsApprovable => IsValid && (Parent is null || Parent.IsApprovable);

    public IReadOnlyList<RecordGroupValuesRequest> GroupRequests() =>
        Groups.GroupBy(g => g.GroupKey, StringComparer.Ordinal)
            .Select(g => new RecordGroupValuesRequest(g.Key, g.Select(e => new RecordOccurrenceValuesRequest(null, e.Values)).ToList())).ToList();
}

/// <summary>The planned items in ordinal order (preorder: parents before children).</summary>
public sealed record ImportPlan(IReadOnlyList<ImportPlannedItem> Items, ImportCatalog Catalog)
{
    public IEnumerable<ImportPlannedItem> Approvable => Items.Where(i => i.IsApprovable);
}

/// <summary>
/// Phase C13 WP2 (WP-0 §3.2, §3.5, §3.7, §3.10, §15 B1, M2, M4): maps a parsed source onto the target form (and its child forms) under the
/// stored mapping, derives the deterministic identity of every item from the job seed, computes each item's candidate digest over the
/// canonical mapped candidate, and validates every item with the shared record validator (error-collecting, side-effect free). It is
/// deterministic: the same source, mapping, catalog and seed always give the same plan, which is how every step recomputes the bound digests.
/// Imported owner, team, share, role, classification and identifier claims are never read as permissions or targets.
/// </summary>
public sealed class ImportPlanner(IFieldEncryptionService encryption)
{
    private static readonly HashSet<string> OwnershipHeaders = new(StringComparer.Ordinal)
    {
        "owner", "ownerid", "owneruser", "owneruserid", "ownerteam", "ownerteamid", "team", "teamid", "share", "shares", "sharedwith", "role", "roles", "classification",
        "organization", "organizationid", "tenant", "tenantid", "createdby", "createdbyuserid",
    };

    /// <summary>Whether a CSV header names an ownership or permission claim (it can only be mapped to "Do not import").</summary>
    public static bool IsOwnershipHeader(string header) =>
        OwnershipHeaders.Contains(new string((header ?? string.Empty).Normalize(NormalizationForm.FormKC).ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray()));

    /// <param name="availability">Phase C14b: the organization's effective option availability (null = designer deactivation only, fixtures).
    /// With <paramref name="validate"/>, the interpretation time zone must be enabled (m5) and every item is validated against it.</param>
    public async Task<ImportPlan> PlanAsync(ImportParsedSource source, ImportCatalog catalog, ImportMappingConfiguration mapping, ImportJob job, byte[] seed, bool validate, CancellationToken cancellationToken, OptionAvailability? availability = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(mapping);
        ArgumentNullException.ThrowIfNull(job);
        if (validate && availability is not null)
        {
            RequireEnabledZone(mapping.Presets.TimeZone, availability);
        }

        var items = new List<ImportPlannedItem>();
        var byRow = new Dictionary<int, ImportPlannedItem>();
        // C-221 (I-12): a CSV owner, team, share, role or identifier column can only be marked Do not import; each such column is reported on
        // every row (IMPORT_OWNER_CLAIM_IGNORED with its column index; never the header or a value), as JSON ownership claims are, so the
        // dry-run and execution reports show what was ignored instead of discarding it silently.
        IReadOnlyList<int> ignoredOwnershipColumns = [];
        if (source.Format == ImportSourceFormats.Csv)
        {
            PrepareCsvMapping(source, catalog.Target, mapping);
            ignoredOwnershipColumns = (mapping.Columns ?? []).Where(c => c.Target == ImportColumnTargets.DoNotImport && c.ColumnIndex < source.Headers.Count && IsOwnershipHeader(source.Headers[c.ColumnIndex]))
                .Select(c => c.ColumnIndex).Order().ToList();
        }

        foreach (var record in source.Records)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var parent = record.ParentRowNumber is { } parentRow ? byRow.GetValueOrDefault(parentRow) : null;
            if (record.ParentRowNumber is not null && parent is null)
            {
                throw new ImportSourceException(ImportSourceErrorCodes.Malformed, "a child record precedes its parent", record.RowNumber);
            }

            var item = new ImportPlannedItem
            {
                Ordinal = items.Count,
                RowNumber = record.RowNumber,
                ItemPath = (parent is null ? string.Empty : parent.ItemPath + "/") + "r" + record.RowNumber.ToString(System.Globalization.CultureInfo.InvariantCulture),
                Parent = parent,
            };
            if (!Integrity.Imports.ImportApprovedItemSetV1.IsItemPath(item.ItemPath))
            {
                throw new ImportSourceException(ImportSourceErrorCodes.LimitExceeded, "the record tree is too deep", record.RowNumber);
            }

            items.Add(item);
            byRow[record.RowNumber] = item;
            var form = ResolveForm(item, record, catalog, source.Format);
            if (form is null)
            {
                continue;
            }

            item.FormDefinitionId = form.FormDefinitionId;
            item.FormVersionId = form.FormVersionId;
            item.Form = form;
            foreach (var claim in record.OwnershipClaims)
            {
                _ = claim;
                item.Issues.Add(new ImportIssue(ImportIssueCodes.OwnerClaimIgnored));
            }

            foreach (var column in ignoredOwnershipColumns)
            {
                item.Issues.Add(new ImportIssue(ImportIssueCodes.OwnerClaimIgnored, ColumnIndex: column));
            }

            if (record.PartialSource)
            {
                item.Issues.Add(new ImportIssue(ImportIssueCodes.PartialSource));
            }

            if (record.WithheldDocumentCount > 0)
            {
                item.Issues.Add(new ImportIssue(ImportIssueCodes.DocumentsWithheld));
            }

            switch (source.Format)
            {
                case ImportSourceFormats.Csv:
                    MapCsv(item, record, form, mapping);
                    break;
                case ImportSourceFormats.Json:
                    MapJson(item, record, form, mapping, seed);
                    break;
                default:
                    MapArchive(item, record, form, mapping);
                    break;
            }

            item.IdempotencyKey = ImportDigests.ItemIdempotencyKey(seed, job.ImportJobId, item.RowNumber, item.ItemPath);
            item.FormRecordId = CreateFormDefinitionHandler.DeterministicId(item.IdempotencyKey, "record");
            item.CandidateDigestHex = CandidateDigest(item, form, job, seed);
            if (validate)
            {
                await ValidateAsync(item, form, job, cancellationToken, availability).ConfigureAwait(false);
            }
        }

        foreach (var item in items.Where(i => i.Parent is { } p && !p.IsApprovable && i.Issues.All(x => x.Code != ImportIssueCodes.ParentNotImported)))
        {
            item.Issues.Add(new ImportIssue(ImportIssueCodes.ParentNotImported));
        }

        return new ImportPlan(items, catalog);
    }

    /// <summary>Validates the CSV mapping against the header count and the target form (MAPPING_INCOMPLETE, owner-claim columns).</summary>
    private static void PrepareCsvMapping(ImportParsedSource source, ImportCatalogForm form, ImportMappingConfiguration mapping)
    {
        var columns = mapping.Columns ?? [];
        if (columns.Count != source.ColumnCount || columns.Any(c => c.ColumnIndex >= source.ColumnCount))
        {
            throw new BusinessException(ImportErrorCodes.MappingIncomplete, 422, "every source column must be mapped to a field or marked Do not import");
        }

        foreach (var column in columns)
        {
            var header = column.ColumnIndex < source.Headers.Count ? source.Headers[column.ColumnIndex] : string.Empty;
            if (column.Target != ImportColumnTargets.DoNotImport && IsOwnershipHeader(header))
            {
                throw new BusinessException(ImportErrorCodes.OwnerClaimMappingRefused, 422, "an owner, team, share, role or identifier column can only be marked Do not import") { FieldKeys = [] };
            }

            if (column.Target == ImportColumnTargets.Field)
            {
                var field = form.Fields.FirstOrDefault(f => f.FieldKey == column.FieldKey);
                if (field is null || !form.PlacedFieldIds.Contains(field.FieldDefinitionId) || field.GroupDefinitionId is not null || field.FieldDataType == FieldDataTypes.File)
                {
                    throw new BusinessException(ImportCsvShape(field), 422, "a CSV column maps to a top-level, non-repeating, non-document field of the current version") { FieldKeys = column.FieldKey is null ? [] : [column.FieldKey] };
                }
            }
        }
    }

    private static string ImportCsvShape(FieldDefinition? field) =>
        field is not null && (field.GroupDefinitionId is not null || field.FieldDataType == FieldDataTypes.File) ? ImportSourceErrorCodes.CsvShapeUnsupported : ImportErrorCodes.MappingInvalid;

    private static ImportCatalogForm? ResolveForm(ImportPlannedItem item, ImportSourceRecord record, ImportCatalog catalog, string format)
    {
        if (item.Parent is null)
        {
            if (format == ImportSourceFormats.JsonArchive && record.SourceFormDefinitionId != catalog.TargetFormDefinitionId)
            {
                // SEC-32: an archive record of another form is never mapped onto the target.
                item.Issues.Add(new ImportIssue(ImportIssueCodes.FormNotImportable));
                return null;
            }

            return catalog.Target;
        }

        if (!catalog.Forms.TryGetValue(item.Parent.FormDefinitionId, out var parentForm))
        {
            item.Issues.Add(new ImportIssue(ImportIssueCodes.ParentNotImported));
            return null;
        }

        FormRelationshipDefinition? relationship;
        if (format == ImportSourceFormats.Json)
        {
            string? key;
            try
            {
                key = ImportIdentifierGuard.Resolve(record.ParentRelationshipKey ?? string.Empty, parentForm.ChildRelationships.Select(r => r.RelationshipDefinitionKey));
            }
            catch (ImportSourceException)
            {
                throw new ImportSourceException(ImportSourceErrorCodes.IdentifierSpoofed, "a relationship key is confusable with a relationship of the form", record.RowNumber);
            }

            relationship = key is null ? null : parentForm.ChildRelationships.Single(r => r.RelationshipDefinitionKey == key);
            if (relationship is null)
            {
                item.Issues.Add(new ImportIssue(ImportIssueCodes.AmbiguousRelationship));
                return null;
            }
        }
        else
        {
            // §3.10 (review 2 M4): the manifest names the parent but not the list; exactly one active relationship from the parent form to the
            // child form places the child, otherwise AMBIGUOUS_RELATIONSHIP (never a guess).
            var candidates = parentForm.ChildRelationships.Where(r => r.ChildFormDefinitionId == record.SourceFormDefinitionId).ToList();
            if (candidates.Count != 1)
            {
                item.Issues.Add(new ImportIssue(ImportIssueCodes.AmbiguousRelationship));
                return null;
            }

            relationship = candidates[0];
        }

        if (!catalog.Forms.TryGetValue(relationship.ChildFormDefinitionId, out var childForm))
        {
            item.Issues.Add(new ImportIssue(ImportIssueCodes.FormNotImportable));
            return null;
        }

        item.Relationship = relationship;
        return childForm;
    }

    private static void MapCsv(ImportPlannedItem item, ImportSourceRecord record, ImportCatalogForm form, ImportMappingConfiguration mapping)
    {
        foreach (var column in mapping.Columns ?? [])
        {
            var cell = record.Values.FirstOrDefault(v => v.SourceKey == column.ColumnIndex.ToString(System.Globalization.CultureInfo.InvariantCulture))?.Text ?? string.Empty;
            if (column.Target == ImportColumnTargets.SourceRecordKey)
            {
                item.SourceRecordKey = cell.Length == 0 ? null : cell.Normalize(NormalizationForm.FormC);
                continue;
            }

            if (column.Target != ImportColumnTargets.Field || cell.Length == 0)
            {
                continue;
            }

            var field = form.Fields.First(f => f.FieldKey == column.FieldKey);
            var wire = ImportValueConverter.FromCsv(field, form.Options, cell, mapping.Presets, out var issue);
            if (wire is null)
            {
                item.Issues.Add(new ImportIssue(issue ?? ImportValueConverter.ValueInvalid, field.FieldKey, column.ColumnIndex));
                continue;
            }

            if (wire.Length > 0)
            {
                item.Values[field.FieldKey] = wire;
            }
        }
    }

    private static void MapJson(ImportPlannedItem item, ImportSourceRecord record, ImportCatalogForm form, ImportMappingConfiguration mapping, byte[] seed)
    {
        item.SourceRecordKey = record.SourceRecordKey;
        var excluded = mapping.ExcludedSourceKeyMacs.ToHashSet(StringComparer.Ordinal);
        var topLevel = form.Fields.Where(f => f.GroupDefinitionId is null && form.PlacedFieldIds.Contains(f.FieldDefinitionId)).ToList();
        foreach (var value in record.Values)
        {
            var field = ResolveJsonField(value.SourceKey, topLevel, excluded, seed, item);
            if (field is not null)
            {
                MapJsonValue(item, item.Values, field, form, value);
            }
        }

        foreach (var entry in record.GroupEntries)
        {
            string? groupKey;
            try
            {
                groupKey = ImportIdentifierGuard.Resolve(entry.GroupKey ?? string.Empty, form.Groups.Where(g => form.PlacedGroupIds.Contains(g.GroupDefinitionId)).Select(g => g.GroupKey));
            }
            catch (ImportSourceException)
            {
                throw new ImportSourceException(ImportSourceErrorCodes.IdentifierSpoofed, "a group key is confusable with a group of the form", record.RowNumber);
            }

            if (groupKey is null)
            {
                if (excluded.Contains(ImportDigests.MappingKeyMac(seed, entry.GroupKey ?? string.Empty)))
                {
                    item.Issues.Add(new ImportIssue(ImportIssueCodes.ExcludedByMapping));
                    continue;
                }

                throw new BusinessException(ImportErrorCodes.MappingIncomplete, 422, "a source group key is neither a group of the form nor marked Do not import");
            }

            var group = form.Groups.Single(g => g.GroupKey == groupKey);
            RefuseNested(group);
            var entryValues = new Dictionary<string, string>(StringComparer.Ordinal);
            var groupFields = form.Fields.Where(f => f.GroupDefinitionId == group.GroupDefinitionId && form.PlacedFieldIds.Contains(f.FieldDefinitionId)).ToList();
            foreach (var value in entry.Values)
            {
                var field = ResolveJsonField(value.SourceKey, groupFields, excluded, seed, item);
                if (field is not null)
                {
                    MapJsonValue(item, entryValues, field, form, value);
                }
            }

            item.Groups.Add((groupKey, entryValues));
        }
    }

    private static FieldDefinition? ResolveJsonField(string sourceKey, IReadOnlyList<FieldDefinition> fields, HashSet<string> excluded, byte[] seed, ImportPlannedItem item)
    {
        string? key;
        try
        {
            key = ImportIdentifierGuard.Resolve(sourceKey, fields.Select(f => f.FieldKey));
        }
        catch (ImportSourceException)
        {
            throw new ImportSourceException(ImportSourceErrorCodes.IdentifierSpoofed, "a field key is confusable with a field of the form", item.RowNumber);
        }

        if (key is not null)
        {
            return fields.First(f => f.FieldKey == key);
        }

        if (excluded.Contains(ImportDigests.MappingKeyMac(seed, sourceKey)))
        {
            item.Issues.Add(new ImportIssue(ImportIssueCodes.ExcludedByMapping));
            return null;
        }

        throw new BusinessException(ImportErrorCodes.MappingIncomplete, 422, "a source key holds data but is neither a field of the target form nor marked Do not import");
    }

    private static void MapJsonValue(ImportPlannedItem item, Dictionary<string, string> into, FieldDefinition field, ImportCatalogForm form, ImportSourceValue value)
    {
        if (field.FieldDataType == FieldDataTypes.File)
        {
            item.Issues.Add(new ImportIssue(ImportIssueCodes.FieldNotImportable, field.FieldKey));
            return;
        }

        string? wire;
        string? issue = null;
        switch (value.Kind)
        {
            case ImportSourceValueKind.Null:
                return;
            case ImportSourceValueKind.List:
                wire = field.FieldDataType == FieldDataTypes.Option ? ImportValueConverter.OptionKeys(field, form.Options, value.Items ?? [], out issue) : null;
                break;
            case ImportSourceValueKind.Text when field.FieldDataType == FieldDataTypes.Option:
                wire = ImportValueConverter.OptionKeys(field, form.Options, [value.Text ?? string.Empty], out issue);
                break;
            case ImportSourceValueKind.Text:
                wire = (value.Text ?? string.Empty).Normalize(NormalizationForm.FormC);
                break;
            case ImportSourceValueKind.Number when field.FieldDataType is FieldDataTypes.Integer or FieldDataTypes.Decimal:
            case ImportSourceValueKind.Boolean when field.FieldDataType == FieldDataTypes.Boolean:
                wire = value.Text;
                break;
            default:
                wire = null;
                break;
        }

        if (wire is null)
        {
            item.Issues.Add(new ImportIssue(issue ?? ImportValueConverter.ValueInvalid, field.FieldKey));
            return;
        }

        if (wire.Length > 0)
        {
            into[field.FieldKey] = wire;
        }
    }

    private static void MapArchive(ImportPlannedItem item, ImportSourceRecord record, ImportCatalogForm form, ImportMappingConfiguration mapping)
    {
        item.SourceRecordKey = record.SourceRecordKey;
        var excluded = mapping.ExcludedFieldIds.ToHashSet();
        foreach (var value in record.Values)
        {
            var field = ResolveArchiveField(value.SourceKey, form, excluded, mapping, item, groupDefinitionId: null);
            if (field is not null)
            {
                MapArchiveValue(item, item.Values, field, form, value);
            }
        }

        foreach (var entry in record.GroupEntries)
        {
            var entryValues = new Dictionary<string, string>(StringComparer.Ordinal);
            GroupDefinition? group = null;
            var skipped = false;
            foreach (var value in entry.Values)
            {
                var field = ResolveArchiveField(value.SourceKey, form, excluded, mapping, item, groupDefinitionId: group?.GroupDefinitionId ?? Guid.Empty);
                if (field is null)
                {
                    skipped = true;
                    continue;
                }

                var fieldGroup = form.Groups.FirstOrDefault(g => g.GroupDefinitionId == field.GroupDefinitionId);
                if (fieldGroup is null || !form.PlacedGroupIds.Contains(fieldGroup.GroupDefinitionId) || (group is not null && group.GroupDefinitionId != fieldGroup.GroupDefinitionId))
                {
                    item.Issues.Add(new ImportIssue(ImportIssueCodes.FieldNotInTargetVersion, field.FieldKey));
                    skipped = true;
                    continue;
                }

                RefuseNested(fieldGroup);
                group = fieldGroup;
                MapArchiveValue(item, entryValues, field, form, value);
            }

            if (group is not null)
            {
                item.Groups.Add((group.GroupKey, entryValues));
            }
            else if (!skipped)
            {
                item.Issues.Add(new ImportIssue(ImportIssueCodes.FieldNotInTargetVersion));
            }
        }

        // Documents: each source attachment in first-appearance order is one document (ordinal), its versions imported in order 1..n.
        var ordinals = new Dictionary<Guid, int>();
        var versions = new Dictionary<Guid, int>();
        foreach (var document in record.Documents)
        {
            var field = form.Fields.FirstOrDefault(f => f.FieldDefinitionId == document.FieldDefinitionId);
            if (field is null || field.FieldDataType != FieldDataTypes.File || !form.PlacedFieldIds.Contains(field.FieldDefinitionId))
            {
                if (excluded.Contains(document.FieldDefinitionId) || mapping.ExcludeFieldsNotInTargetVersion)
                {
                    item.Issues.Add(new ImportIssue(ImportIssueCodes.ExcludedByMapping));
                    continue;
                }

                item.Issues.Add(new ImportIssue(ImportIssueCodes.FieldNotInTargetVersion, field?.FieldKey));
                continue;
            }

            if (!ordinals.TryGetValue(document.SourceFileAttachmentId, out var ordinal))
            {
                ordinal = ordinals.Count;
                ordinals[document.SourceFileAttachmentId] = ordinal;
            }

            var version = versions.GetValueOrDefault(document.SourceFileAttachmentId) + 1;
            versions[document.SourceFileAttachmentId] = version;
            item.Documents.Add(new ImportPlannedDocument(ordinal, version, field.FieldDefinitionId, document.Sha256Hex, document.ByteLength, document.DataOffset, document.FileName, document.DeclaredContentType));
        }
    }

    private static FieldDefinition? ResolveArchiveField(string sourceKey, ImportCatalogForm form, HashSet<Guid> excluded, ImportMappingConfiguration mapping, ImportPlannedItem item, Guid? groupDefinitionId)
    {
        _ = groupDefinitionId;
        if (!Guid.TryParseExact(sourceKey, "D", out var id))
        {
            item.Issues.Add(new ImportIssue(ImportIssueCodes.FieldNotInTargetVersion));
            return null;
        }

        // SEC-32: an id resolves only to a field of this item's form in this organization; anything else is data, never a target.
        var field = form.Fields.FirstOrDefault(f => f.FieldDefinitionId == id);
        if (field is null || !form.PlacedFieldIds.Contains(id))
        {
            if (excluded.Contains(id) || mapping.ExcludeFieldsNotInTargetVersion)
            {
                item.Issues.Add(new ImportIssue(ImportIssueCodes.ExcludedByMapping));
                return null;
            }

            item.Issues.Add(new ImportIssue(ImportIssueCodes.FieldNotInTargetVersion, field?.FieldKey));
            return null;
        }

        if (excluded.Contains(id))
        {
            item.Issues.Add(new ImportIssue(ImportIssueCodes.ExcludedByMapping));
            return null;
        }

        return field;
    }

    private static void MapArchiveValue(ImportPlannedItem item, Dictionary<string, string> into, FieldDefinition field, ImportCatalogForm form, ImportSourceValue value)
    {
        if (value.Kind == ImportSourceValueKind.Null)
        {
            return;
        }

        if (field.FieldDataType == FieldDataTypes.Option)
        {
            var keys = new List<string>();
            foreach (var optionId in value.Items ?? [])
            {
                var option = Guid.TryParseExact(optionId, "D", out var id) ? form.Options.FirstOrDefault(o => o.FieldOptionId == id && o.FieldDefinitionId == field.FieldDefinitionId) : null;
                if (option is null)
                {
                    item.Issues.Add(new ImportIssue("VALIDATION_FAILED", field.FieldKey));
                    return;
                }

                keys.Add(option.OptionKey);
            }

            if (keys.Count > 0)
            {
                into[field.FieldKey] = string.Join(',', keys);
            }

            return;
        }

        if (value.Kind == ImportSourceValueKind.List || value.Text is null)
        {
            item.Issues.Add(new ImportIssue(ImportValueConverter.ValueInvalid, field.FieldKey));
            return;
        }

        into[field.FieldKey] = value.Text.Normalize(NormalizationForm.FormC);
    }

    /// <summary>
    /// The item candidate digest (§3.4, review 2 B1) over the canonical mapped candidate: organization, job, item and parent paths, form and
    /// version, owner subject, every target field with its typed canonical value (entries in order), and the document entries. Null when a
    /// value has no canonical form (the item is then invalid and never approved).
    /// </summary>
    private static string? CandidateDigest(ImportPlannedItem item, ImportCatalogForm form, ImportJob job, byte[] seed)
    {
        var fieldsByKey = form.Fields.ToDictionary(f => f.FieldKey, StringComparer.Ordinal);
        JsonArray? Values(Dictionary<string, string> values)
        {
            var array = new JsonArray();
            foreach (var (key, wire) in values.OrderBy(v => fieldsByKey[v.Key].FieldDefinitionId))
            {
                var canonical = ImportValueConverter.Canonical(fieldsByKey[key], form.Options, wire);
                if (canonical is null)
                {
                    return null;
                }

                array.Add(new JsonObject { ["field"] = fieldsByKey[key].FieldDefinitionId.ToString("D"), ["value"] = canonical });
            }

            return array;
        }

        var top = Values(item.Values);
        if (top is null)
        {
            return null;
        }

        var groups = new JsonArray();
        foreach (var (groupKey, values) in item.Groups)
        {
            var entry = Values(values);
            if (entry is null)
            {
                return null;
            }

            groups.Add(new JsonObject { ["group"] = form.Groups.First(g => g.GroupKey == groupKey).GroupDefinitionId.ToString("D"), ["values"] = entry });
        }

        var candidate = new JsonObject
        {
            ["domain"] = ImportDigests.ItemDigestLabel,
            ["organizationId"] = job.TenantId.ToString("D"),
            ["importJobId"] = job.ImportJobId.ToString("D"),
            ["itemPath"] = item.ItemPath,
            ["parentItemPath"] = item.Parent?.ItemPath,
            ["formDefinitionId"] = item.FormDefinitionId.ToString("D"),
            ["formVersionId"] = item.FormVersionId.ToString("D"),
            ["formRelationshipDefinitionId"] = item.Relationship?.FormRelationshipDefinitionId.ToString("D"),
            ["ownerSubjectKind"] = item.Parent is null ? job.OwnerSubjectKind : "Inherited",
            ["ownerTeamId"] = item.Parent is null ? job.OwnerTeamId?.ToString("D") : null,
            ["values"] = top,
            ["groups"] = groups,
            ["documents"] = new JsonArray(item.Documents.Select(d => (JsonNode)new JsonObject
            {
                ["attachmentOrdinal"] = d.AttachmentOrdinal,
                ["versionNumber"] = d.VersionNumber,
                ["fileFieldDefinitionId"] = d.FileFieldDefinitionId.ToString("D"),
                ["sha256"] = d.Sha256Hex,
                ["byteLength"] = d.ByteLength,
            }).ToArray()),
        };
        return ImportDigests.ItemCandidateDigest(seed, candidate);
    }

    /// <summary>
    /// The error-collecting, side-effect-free validation entry (§3.5) over the shared CandidateBuilder/FieldValueCodec: every value is checked
    /// on its own (so every type, option and deactivated-option error is collected), then the full rule pass (requiredness, rules, dependent
    /// options, repeating-group bounds) runs over the values that passed, with no key operation and no write. Document entries are checked
    /// against the field's upload policy (type allowlist, size, count).
    /// </summary>
    /// <param name="availability">Phase C14b (WP-0 §3.6, AC-C13-21): the same effective availability as every user write path; an organization-
    /// disabled option is an <c>ORGANIZATION_OPTION_DISABLED</c> row issue and an incompatible parent/child pair a <c>DEPENDENT_OPTION_INVALID</c>
    /// row issue. Unverified or pending catalogue heads are not row issues: they fail the validation closed (retried later), never a row.</param>
    public async Task ValidateAsync(ImportPlannedItem item, ImportCatalogForm form, ImportJob job, CancellationToken cancellationToken, OptionAvailability? availability = null)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(form);
        ArgumentNullException.ThrowIfNull(job);
        availability ??= OptionAvailability.DesignerOnly;
        availability.RequireCurrent(OptionAvailability.RecordFenceHeads(form.Layout, form.Fields));
        item.Issues.RemoveAll(i => i.Code is "VALIDATION_FAILED" or "ORGANIZATION_OPTION_DISABLED" or "DEPENDENT_OPTION_INVALID" or "GROUP_OCCURRENCE_COUNT" or "INVALID_REQUEST" or "RECORD_TOO_LARGE"
            or "FIELD_HIDDEN_BY_RULE" or "FIELD_READ_ONLY" or ImportIssueCodes.DocumentNotPermitted or ImportIssueCodes.DocumentTooLarge or ImportIssueCodes.DocumentTypeNotAllowed or ImportIssueCodes.DocumentCountExceeded
            or "GROUP_ADD_NOT_ALLOWED");
        var fieldsByKey = form.Fields.ToDictionary(f => f.FieldKey, StringComparer.Ordinal);
        var elements = form.Layout.Elements.Where(e => e.FieldDefinitionId is not null).GroupBy(e => e.FieldDefinitionId!.Value).ToDictionary(g => g.Key, g => g.First());
        var now = DateTimeOffset.UnixEpoch;
        Dictionary<string, string> Survivors(Dictionary<string, string> values, string path)
        {
            var survivors = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (key, wire) in values)
            {
                var field = fieldsByKey[key];
                try
                {
                    if (FieldValueCodec.IsMultiSelect(field))
                    {
                        _ = FieldValueCodec.CreateSelectionRows(field, elements.GetValueOrDefault(field.FieldDefinitionId), form.Options, FormRules.SplitSelection(wire), job.TenantId, item.FormRecordId, now, job.RequestedByUserId, availability: availability);
                    }
                    else
                    {
                        _ = FieldValueCodec.CreateRow(field, elements.GetValueOrDefault(field.FieldDefinitionId), form.Options, wire, job.TenantId, item.FormRecordId, Guid.CreateVersion7(), now, job.RequestedByUserId, availability);
                    }

                    survivors[key] = wire;
                }
                catch (BusinessException ex)
                {
                    item.Issues.Add(new ImportIssue(ex.ErrorCode, path + key));
                }
            }

            return survivors;
        }

        var top = Survivors(item.Values, string.Empty);
        var groups = new List<RecordGroupValuesRequest>();
        foreach (var group in item.Groups.GroupBy(g => g.GroupKey, StringComparer.Ordinal))
        {
            var entries = new List<RecordOccurrenceValuesRequest>();
            var index = 0;
            foreach (var (_, values) in group)
            {
                index++;
                entries.Add(new RecordOccurrenceValuesRequest(null, Survivors(values, $"{group.Key}[{index}].")));
            }

            groups.Add(new RecordGroupValuesRequest(group.Key, entries));
        }

        var reported = item.Issues.Where(i => i.FieldKey is not null).Select(i => i.FieldKey!).ToHashSet(StringComparer.Ordinal);
        try
        {
            var applied = await CandidateBuilder.ApplyValuesDetailedAsync([], top, form.Layout, form.Fields, form.Options, null, job.TenantId, item.FormRecordId, now, job.RequestedByUserId,
                form.Options.ToDictionary(o => o.FieldOptionId), encryption, cancellationToken, creating: true,
                groups: new CandidateBuilder.GroupInput(form.Groups, [], RecordGroupWrites.From(groups)), protectRows: false, availability: availability).ConfigureAwait(false);
            CandidateBuilder.EnsureWithinCeiling(applied.Rows.Count + applied.Occurrences.Count + item.Documents.Count + 1);
        }
        catch (BusinessException ex) when (!CatalogPolicyCodes.IsRetryable(ex.ErrorCode) && ex.ErrorCode != CatalogPolicyCodes.IntegrityUnverified)
        {
            var keys = ex.FieldKeys.Where(k => !reported.Contains(k)).ToList();
            if (ex.FieldKeys.Count == 0)
            {
                item.Issues.Add(new ImportIssue(ex.ErrorCode));
            }

            foreach (var key in keys)
            {
                item.Issues.Add(new ImportIssue(ex.ErrorCode, key));
            }
        }

        // Document entries against the field's upload policy (the type the archive declares is checked here and decided by content sniffing later).
        foreach (var byField in item.Documents.GroupBy(d => d.FileFieldDefinitionId))
        {
            var element = form.Layout.Elements.FirstOrDefault(e => e.Kind == LayoutElementKinds.DocumentCollection && e.FieldDefinitionId == byField.Key);
            var field = form.Fields.First(f => f.FieldDefinitionId == byField.Key);
            if (element?.Upload is not { } policy)
            {
                item.Issues.Add(new ImportIssue(ImportIssueCodes.DocumentNotPermitted, field.FieldKey));
                continue;
            }

            if (byField.Select(d => d.AttachmentOrdinal).Distinct().Count() > policy.MaxFiles)
            {
                item.Issues.Add(new ImportIssue(ImportIssueCodes.DocumentCountExceeded, field.FieldKey));
            }

            if (byField.Any(d => d.ByteLength > Math.Min(policy.MaxFileSizeBytes, Documents.UploadSessions.UploadLimits.MaxSizeBytes)))
            {
                item.Issues.Add(new ImportIssue(ImportIssueCodes.DocumentTooLarge, field.FieldKey));
            }

            if (byField.Any(d => !policy.AllowedContentTypes.Contains(d.DeclaredContentType.ToLowerInvariant(), StringComparer.Ordinal)))
            {
                item.Issues.Add(new ImportIssue(ImportIssueCodes.DocumentTypeNotAllowed, field.FieldKey));
            }
        }
    }

    /// <summary>
    /// Phase C14b (WP-0 §3.6, m5): the import interpretation time zone must be enabled for the organization (the import API refuses a
    /// disabled zone server-side, not only the picker). Refused like any other disabled organization option, naming only the preset.
    /// </summary>
    public static void RequireEnabledZone(string ianaTimeZoneId, OptionAvailability availability)
    {
        ArgumentNullException.ThrowIfNull(availability);
        availability.RequireCurrent(Domain.Features.Organizations.CatalogTypeKeys.TimeZone);
        if (!availability.IsTimeZoneEnabled(ianaTimeZoneId))
        {
            throw new BusinessException(OptionUnavailableException.Code, 422, "the import time zone is disabled by your organization; choose an enabled time zone")
            {
                Reason = ErrorReason.Of("DISABLED_BY_ORGANIZATION"),
                FieldKeys = ["presets.timeZone"],
            };
        }
    }

    /// <summary>Phase C16: an import addresses record-level repeating sections only; entries nested in other entries are refused, never flattened.</summary>
    private static void RefuseNested(GroupDefinition group)
    {
        if (group.ParentGroupDefinitionId is not null)
        {
            throw new BusinessException(ImportErrorCodes.NestedSectionUnsupported, 422, $"'{group.GroupKey}' repeats inside the entries of another section; nested entries cannot be imported");
        }
    }
}
