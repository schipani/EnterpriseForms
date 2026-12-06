using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using EnterpriseForms.Application.Features.Imports.Sources;
using EnterpriseForms.Contracts.Features;

namespace EnterpriseForms.Application.Features.Imports.Migration;

/// <summary>Usages of a principal claim in a package (what an approved mapping is used for).</summary>
public static class MigrationClaimUsages
{
    /// <summary>The owner of a root record: an approved mapping becomes a TransferOwnership command (owner-type; Organization Owner approval).</summary>
    public const string Owner = "Owner";

    /// <summary>The owner claim of a child record: children are owned through their parent in the Authority, so it is reported, not applied.</summary>
    public const string ChildOwner = "ChildOwner";

    /// <summary>Creator of a record: provenance only.</summary>
    public const string CreatedBy = "CreatedBy";

    /// <summary>Actor of an earlier revision: provenance only.</summary>
    public const string RevisionActor = "RevisionActor";
}

/// <summary>One stored mapping entry (identifiers only). A null target ignores the claim (reported, never applied).</summary>
public sealed record MigrationMappingEntry(string PrincipalKind, Guid SourcePrincipalId, Guid? TargetPrincipalId);

/// <summary>The execution cursor and the source → target identifier maps of a migration import (identifiers and codes only).</summary>
public sealed class MigrationImportProgress
{
    public Dictionary<Guid, Guid> Forms { get; set; } = [];

    public Dictionary<Guid, Guid> Fields { get; set; } = [];

    public Dictionary<Guid, Guid> Groups { get; set; } = [];

    public Dictionary<Guid, Guid> Options { get; set; } = [];

    public Dictionary<Guid, Guid> Relationships { get; set; } = [];

    public Dictionary<Guid, Guid> Versions { get; set; } = [];

    public HashSet<Guid> FormsWithRelationships { get; set; } = [];

    public Dictionary<Guid, Guid> Records { get; set; } = [];

    /// <summary>Per source record: how many package revisions (history, then the current one) are committed in the target.</summary>
    public Dictionary<Guid, int> RevisionsDone { get; set; } = [];

    /// <summary>Per source record: the target content revision after the last committed package revision.</summary>
    public Dictionary<Guid, long> TargetRevisions { get; set; } = [];

    /// <summary>Per source record: source repeating-entry id → target entry id.</summary>
    public Dictionary<Guid, Dictionary<Guid, Guid>> Occurrences { get; set; } = [];

    public HashSet<Guid> OwnersApplied { get; set; } = [];

    /// <summary>Revisions (<c>{record:N}:{index}</c>) whose values are committed; their new document versions may still be in progress.</summary>
    public HashSet<string> ValuesDone { get; set; } = [];

    /// <summary>Document versions (<c>{attachment:N}:{version}</c>) done: the target attachment, or empty when reported instead of imported.</summary>
    public Dictionary<string, Guid> DocumentsDone { get; set; } = [];

    /// <summary>Source attachment → target attachment (later versions replace it).</summary>
    public Dictionary<Guid, Guid> Attachments { get; set; } = [];

    /// <summary>Upload attempts per document version (an expired or failed session is begun again under the next attempt's key).</summary>
    public Dictionary<string, int> DocumentAttempts { get; set; } = [];

    public int SkippedDocumentCount { get; set; }

    public HashSet<Guid> OptionsDeactivated { get; set; } = [];

    public HashSet<Guid> LifecycleDone { get; set; } = [];

    public Dictionary<Guid, int> LifecycleSteps { get; set; } = [];

    /// <summary>Items reported but not fatal for their record (a document, a lifecycle transition, an option deactivation): source id → code.</summary>
    public Dictionary<Guid, string> Notes { get; set; } = [];

    /// <summary>Per source record (or form): the refusal code; descendants of a failed record are not imported.</summary>
    public Dictionary<Guid, string> Failed { get; set; } = [];

    public int SkippedValueCount { get; set; }

    /// <summary>Records the package left out because a record access challenge protected them (signed count; reported, never an error).</summary>
    public int ExcludedChallengedRecordCount { get; set; }

    /// <summary>
    /// BL-DOCSEC-01 DS-2a review M1: per source record, the document versions the package withheld (from the verified signed manifest at
    /// verification; reported with <c>MIGRATION_IMPORT_DOCUMENTS_WITHHELD</c>, never an error and never a failure count).
    /// </summary>
    public Dictionary<Guid, int> WithheldDocumentsByRecord { get; set; } = [];

    private static readonly JsonSerializerOptions Options_ = new(JsonSerializerDefaults.Web);

    public string Serialize() => JsonSerializer.Serialize(this, Options_);

    public static MigrationImportProgress Parse(string? json) => string.IsNullOrEmpty(json) ? new() : JsonSerializer.Deserialize<MigrationImportProgress>(json, Options_) ?? new();
}

/// <summary>Pure helpers of a migration import: claims and their usages, the mapping digest, layout id rewriting and revision value mapping.</summary>
public static class MigrationImportRules
{
    private static readonly JsonSerializerOptions WebOptions = new(JsonSerializerDefaults.Web);

    /// <summary>Every claim of the package with its usages and the number of records it appears in.</summary>
    public static IReadOnlyList<(string Kind, Guid SourceId, IReadOnlySet<string> Usages, int RecordCount)> Claims(MigrationPackage package)
    {
        ArgumentNullException.ThrowIfNull(package);
        var usages = new Dictionary<(string, Guid), (HashSet<string> Usages, HashSet<Guid> Records)>();
        void Add(MigrationPrincipalClaim? claim, string usage, Guid record)
        {
            if (claim is null || claim.SourcePrincipalId == Guid.Empty)
            {
                return;
            }

            var key = (claim.PrincipalKind, claim.SourcePrincipalId);
            if (!usages.TryGetValue(key, out var entry))
            {
                usages[key] = entry = ([], []);
            }

            entry.Usages.Add(usage);
            entry.Records.Add(record);
        }

        foreach (var record in package.Records)
        {
            Add(record.Current.OwnerClaim, record.ParentFormRecordId is null ? MigrationClaimUsages.Owner : MigrationClaimUsages.ChildOwner, record.Current.FormRecordId);
            Add(record.Current.CreatedByClaim, MigrationClaimUsages.CreatedBy, record.Current.FormRecordId);
            foreach (var revision in record.History)
            {
                Add(revision.ActorClaim, MigrationClaimUsages.RevisionActor, record.Current.FormRecordId);
            }
        }

        // Principals listed without a reference are claims too (they can be ignored).
        foreach (var user in package.Identities.Users)
        {
            usages.TryAdd(("User", user.SourceUserId), ([], []));
        }

        foreach (var team in package.Identities.Teams)
        {
            usages.TryAdd(("Team", team.SourceTeamId), ([], []));
        }

        return usages.Select(u => (u.Key.Item1, u.Key.Item2, (IReadOnlySet<string>)u.Value.Usages, u.Value.Records.Count))
            .OrderBy(c => c.Item1, StringComparer.Ordinal).ThenBy(c => c.Item2).ToList();
    }

    /// <summary>SHA-256 (hex) over the job and the sorted mapping lines <c>kind:source:target|-</c>: what the Authority approval binds.</summary>
    public static string MappingDigest(Guid jobId, IEnumerable<MigrationMappingEntry> entries)
    {
        var lines = entries.Select(e => e.PrincipalKind + ":" + e.SourcePrincipalId.ToString("D") + ":" + (e.TargetPrincipalId?.ToString("D") ?? "-")).Order(StringComparer.Ordinal);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("EnterpriseForms/MigrationIdentityMapping/v1\n" + jobId.ToString("D") + "\n" + string.Join("\n", lines))));
    }

    public static string SerializeMapping(IEnumerable<MigrationMappingEntry> entries) => JsonSerializer.Serialize(entries.ToList(), WebOptions);

    public static IReadOnlyList<MigrationMappingEntry> ParseMapping(string? json) =>
        string.IsNullOrEmpty(json) ? [] : JsonSerializer.Deserialize<List<MigrationMappingEntry>>(json, WebOptions) ?? [];

    /// <summary>
    /// The layout with every source identifier the import re-created (fields, groups, options, relationships, forms) replaced by its target
    /// identifier, by value: identifiers are UUIDs, so a string value equal to a mapped source id is that id. Anything else is kept and left
    /// to the normal layout validation of the draft save (an unknown reference is refused there, never guessed).
    /// </summary>
    public static string RewriteLayout(JsonElement layout, IReadOnlyDictionary<Guid, Guid> map)
    {
        var node = JsonNode.Parse(layout.GetRawText())!;
        Rewrite(node, map);
        return node.ToJsonString();
    }

    private static void Rewrite(JsonNode node, IReadOnlyDictionary<Guid, Guid> map)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var (key, child) in obj.ToList())
                {
                    if (child is JsonValue value && value.TryGetValue<string>(out var text) && Guid.TryParse(text, out var id) && map.TryGetValue(id, out var target))
                    {
                        obj[key] = target.ToString("D");
                    }
                    else if (child is not null)
                    {
                        Rewrite(child, map);
                    }
                }

                break;
            case JsonArray array:
                for (var i = 0; i < array.Count; i++)
                {
                    if (array[i] is JsonValue value && value.TryGetValue<string>(out var text) && Guid.TryParse(text, out var id) && map.TryGetValue(id, out var target))
                    {
                        array[i] = target.ToString("D");
                    }
                    else if (array[i] is { } child)
                    {
                        Rewrite(child, map);
                    }
                }

                break;
        }
    }

    public sealed record MappedRevision(Dictionary<string, string> Values, Dictionary<string, List<(Guid SourceOccurrenceId, Dictionary<string, string> Values)>> Groups, int InvalidValues);

    /// <summary>
    /// Every value of one package revision as the target's wire values, by field key, and its repeating entries in source order. File values
    /// are documents (imported through the upload pipeline) and are not values here. <see cref="MappedRevision.InvalidValues"/> counts only
    /// values the package itself makes unusable (a field or option the package's definition does not hold, a non-scalar value).
    /// </summary>
    public static MappedRevision MapRevision(MigrationRecordEntry entry, MigrationFormDefinition form)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(form);
        var fields = form.Fields.ToDictionary(f => f.FieldDefinitionId);
        var groupKeys = (form.Groups ?? []).ToDictionary(g => g.GroupDefinitionId, g => g.GroupKey);
        var optionKeys = form.Fields.SelectMany(f => (f.Options ?? []).Select(o => (o.FieldOptionId, o.OptionKey))).ToDictionary(o => o.FieldOptionId, o => o.OptionKey);
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        var groups = new Dictionary<string, List<(Guid, Dictionary<string, string>)>>(StringComparer.Ordinal);
        var invalid = 0;
        foreach (var byOccurrence in entry.Values.GroupBy(v => v.FormRecordGroupId))
        {
            var target = values;
            if (byOccurrence.Key is { } occurrence)
            {
                var first = byOccurrence.First();
                if (!fields.TryGetValue(first.FieldDefinitionId, out var groupField) || groupField.GroupDefinitionId is not { } groupId || !groupKeys.TryGetValue(groupId, out var groupKey))
                {
                    invalid += byOccurrence.Count();
                    continue;
                }

                if (!groups.TryGetValue(groupKey, out var list))
                {
                    groups[groupKey] = list = [];
                }

                target = new Dictionary<string, string>(StringComparer.Ordinal);
                list.Add((occurrence, target));
            }

            foreach (var byField in byOccurrence.GroupBy(v => v.FieldDefinitionId))
            {
                if (!fields.TryGetValue(byField.Key, out var field))
                {
                    invalid += byField.Count();
                    continue;
                }

                if (field.FieldDataType == "File")
                {
                    continue;
                }

                if (field.FieldDataType == "Option")
                {
                    var keys = byField.Where(v => v.FieldOptionId is { } id && optionKeys.ContainsKey(id)).Select(v => optionKeys[v.FieldOptionId!.Value]).ToList();
                    invalid += byField.Count() - keys.Count;
                    if (keys.Count > 0)
                    {
                        target[field.FieldKey] = string.Join(',', keys);
                    }

                    continue;
                }

                var row = byField.First();
                var text = row.Value.ValueKind switch
                {
                    JsonValueKind.String => row.Value.GetString(),
                    JsonValueKind.Number => row.Value.GetRawText(),
                    JsonValueKind.True => "true",
                    JsonValueKind.False => "false",
                    _ => null,
                };
                if (text is null)
                {
                    invalid++;
                    continue;
                }

                target[field.FieldKey] = text.Normalize(NormalizationForm.FormC);
            }
        }

        return new MappedRevision(values, groups, invalid);
    }

    /// <summary>
    /// The change one revision makes, as the request of the normal create or update path under the form version that is current when it is
    /// replayed (the counterpart of the version the source revision used). A first revision sends its values; a later one sends only what
    /// changed: a new or changed value, an explicit clear (empty) of a value the previous revision had, and for a changed repeating section
    /// its complete entry list (kept entries by their target id, new entries without one, omitted entries removed). A value that did not
    /// change is never sent, so values of fields a later version no longer places stay stored as they are (retained), exactly as in the
    /// source. <see cref="Change.OffLayoutChanges"/> counts changes to fields the current version does not place (a malformed history).
    /// </summary>
    public sealed record Change(Dictionary<string, string> Values, List<RecordGroupValuesRequest> Groups, int OffLayoutChanges);

    public static Change ChangeOf(MappedRevision current, MappedRevision? previous, IReadOnlySet<string> placedFields, IReadOnlySet<string> placedGroups, IReadOnlyDictionary<Guid, Guid> occurrences)
    {
        ArgumentNullException.ThrowIfNull(current);
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        var offLayout = 0;
        foreach (var key in current.Values.Keys.Union(previous?.Values.Keys ?? Enumerable.Empty<string>(), StringComparer.Ordinal))
        {
            var now = current.Values.GetValueOrDefault(key);
            var before = previous?.Values.GetValueOrDefault(key);
            if (string.Equals(now, before, StringComparison.Ordinal))
            {
                continue;
            }

            if (!placedFields.Contains(key))
            {
                offLayout++;
                continue;
            }

            values[key] = now ?? string.Empty;
        }

        var groups = new List<RecordGroupValuesRequest>();
        foreach (var groupKey in current.Groups.Keys.Union(previous?.Groups.Keys ?? Enumerable.Empty<string>(), StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            var now = current.Groups.GetValueOrDefault(groupKey) ?? [];
            var before = previous?.Groups.GetValueOrDefault(groupKey) ?? [];
            if (SameEntries(now, before))
            {
                continue;
            }

            if (!placedGroups.Contains(groupKey))
            {
                offLayout += Math.Max(1, now.Sum(o => o.Values.Count));
                continue;
            }

            groups.Add(new RecordGroupValuesRequest(groupKey, now.Select(o =>
            {
                var entryValues = new Dictionary<string, string>(o.Values, StringComparer.Ordinal);
                foreach (var key in before.FirstOrDefault(b => b.SourceOccurrenceId == o.SourceOccurrenceId).Values?.Keys ?? Enumerable.Empty<string>())
                {
                    entryValues.TryAdd(key, string.Empty);
                }

                return new RecordOccurrenceValuesRequest(previous is not null && occurrences.TryGetValue(o.SourceOccurrenceId, out var target) ? target : null, entryValues);
            }).ToList()));
        }

        return new Change(values, groups, offLayout);
    }

    private static bool SameEntries(List<(Guid SourceOccurrenceId, Dictionary<string, string> Values)> now, List<(Guid SourceOccurrenceId, Dictionary<string, string> Values)> before) =>
        now.Count == before.Count && now.Zip(before).All(p => p.First.SourceOccurrenceId == p.Second.SourceOccurrenceId
            && p.First.Values.Count == p.Second.Values.Count && p.First.Values.All(v => p.Second.Values.TryGetValue(v.Key, out var other) && string.Equals(v.Value, other, StringComparison.Ordinal)));

    /// <summary>Maps the response's entries (display order) to the revision's source entries (source order) section by section.</summary>
    public static void RecordOccurrences(MappedRevision revision, FormRecordResponse response, Dictionary<Guid, Guid> occurrences)
    {
        foreach (var group in response.Groups ?? [])
        {
            if (!revision.Groups.TryGetValue(group.GroupKey, out var sources))
            {
                continue;
            }

            for (var i = 0; i < Math.Min(sources.Count, group.Occurrences.Count); i++)
            {
                occurrences[sources[i].SourceOccurrenceId] = group.Occurrences[i].FormRecordGroupId;
            }
        }
    }

    /// <summary>The source field ids placed in a layout (a field element names its field id as a UUID string).</summary>
    public static IReadOnlySet<Guid> PlacedFieldIds(string layoutJson, IReadOnlyDictionary<Guid, Guid> targetToSource)
    {
        var result = new HashSet<Guid>();
        foreach (var (target, source) in targetToSource)
        {
            if (layoutJson.Contains(target.ToString("D"), StringComparison.OrdinalIgnoreCase))
            {
                result.Add(source);
            }
        }

        return result;
    }

    public static string Key(Guid jobId, string kind, params object[] parts) =>
        "migration:" + jobId.ToString("N") + ":" + kind + ":" + string.Join(":", parts.Select(p => Convert.ToString(p, CultureInfo.InvariantCulture)));
}
