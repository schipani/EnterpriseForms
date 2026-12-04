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

    /// <summary>Per source record (or form): the refusal code; descendants of a failed record are not imported.</summary>
    public Dictionary<Guid, string> Failed { get; set; } = [];

    public int SkippedValueCount { get; set; }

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

    /// <summary>The wire values of one package revision for the target form, by field key, and its repeating entries in source order.</summary>
    public sealed record MappedRevision(Dictionary<string, string> Values, Dictionary<string, List<(Guid SourceOccurrenceId, Dictionary<string, string> Values)>> Groups, int SkippedValues);

    /// <param name="placedFieldIds">Source field ids placed in the target form's current version (values of other fields are not importable through the normal path and are counted).</param>
    public static MappedRevision MapRevision(MigrationRecordEntry entry, MigrationFormDefinition form, IReadOnlySet<Guid> placedFieldIds)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(form);
        var fields = form.Fields.ToDictionary(f => f.FieldDefinitionId);
        var groupKeys = (form.Groups ?? []).ToDictionary(g => g.GroupDefinitionId, g => g.GroupKey);
        var optionKeys = form.Fields.SelectMany(f => (f.Options ?? []).Select(o => (o.FieldOptionId, o.OptionKey))).ToDictionary(o => o.FieldOptionId, o => o.OptionKey);
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        var groups = new Dictionary<string, List<(Guid, Dictionary<string, string>)>>(StringComparer.Ordinal);
        var skipped = 0;
        foreach (var byOccurrence in entry.Values.GroupBy(v => v.FormRecordGroupId))
        {
            var target = values;
            if (byOccurrence.Key is { } occurrence)
            {
                var first = byOccurrence.First();
                if (!fields.TryGetValue(first.FieldDefinitionId, out var groupField) || groupField.GroupDefinitionId is not { } groupId || !groupKeys.TryGetValue(groupId, out var groupKey))
                {
                    skipped += byOccurrence.Count();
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
                if (!fields.TryGetValue(byField.Key, out var field) || field.FieldDataType == "File" || !placedFieldIds.Contains(field.FieldDefinitionId))
                {
                    skipped += byField.Count();
                    continue;
                }

                if (field.FieldDataType == "Option")
                {
                    var keys = byField.Where(v => v.FieldOptionId is { } id && optionKeys.ContainsKey(id)).Select(v => optionKeys[v.FieldOptionId!.Value]).ToList();
                    skipped += byField.Count() - keys.Count;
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
                    skipped++;
                    continue;
                }

                target[field.FieldKey] = text.Normalize(NormalizationForm.FormC);
            }
        }

        return new MappedRevision(values, groups, skipped);
    }

    /// <summary>
    /// The update request of a later revision: every value of the revision, an explicit clear (empty) for a top-level value the previous
    /// revision had and this one has not, and for every repeating section of either revision its complete entry list (kept entries by their
    /// target id, new entries without one; omitted entries are removed).
    /// </summary>
    public static (Dictionary<string, string> Values, List<RecordGroupValuesRequest> Groups) UpdateOf(MappedRevision current, MappedRevision? previous, IReadOnlyDictionary<Guid, Guid> occurrences)
    {
        var values = new Dictionary<string, string>(current.Values, StringComparer.Ordinal);
        foreach (var key in previous?.Values.Keys ?? Enumerable.Empty<string>())
        {
            values.TryAdd(key, string.Empty);
        }

        var groupKeys = current.Groups.Keys.Union(previous?.Groups.Keys ?? Enumerable.Empty<string>(), StringComparer.Ordinal).Order(StringComparer.Ordinal);
        var groups = groupKeys.Select(key => new RecordGroupValuesRequest(key,
            (current.Groups.GetValueOrDefault(key) ?? []).Select(o => new RecordOccurrenceValuesRequest(occurrences.TryGetValue(o.SourceOccurrenceId, out var target) ? target : null, ClearedOf(o.Values, previous, key, o.SourceOccurrenceId))).ToList()))
            .ToList();
        return (values, groups);
    }

    private static Dictionary<string, string> ClearedOf(Dictionary<string, string> values, MappedRevision? previous, string groupKey, Guid occurrence)
    {
        var result = new Dictionary<string, string>(values, StringComparer.Ordinal);
        var before = previous?.Groups.GetValueOrDefault(groupKey)?.FirstOrDefault(o => o.SourceOccurrenceId == occurrence).Values;
        foreach (var key in before?.Keys ?? Enumerable.Empty<string>())
        {
            result.TryAdd(key, string.Empty);
        }

        return result;
    }

    public static List<RecordGroupValuesRequest> CreateGroupsOf(MappedRevision revision) =>
        revision.Groups.OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => new RecordGroupValuesRequest(g.Key, g.Value.Select(o => new RecordOccurrenceValuesRequest(null, o.Values)).ToList())).ToList();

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
