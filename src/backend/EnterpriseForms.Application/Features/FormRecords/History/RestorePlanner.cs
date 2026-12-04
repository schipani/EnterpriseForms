using System.Security.Cryptography;
using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Features.FormDefinitions.Layout;
using EnterpriseForms.Application.Features.FormRecords.Staging;
using EnterpriseForms.Application.Features.FormRecords.Values;
using EnterpriseForms.Contracts.Features;
using EnterpriseForms.Domain.Features.FormDefinitions;
using EnterpriseForms.Domain.Features.FormRecords;

namespace EnterpriseForms.Application.Features.FormRecords.History;

/// <summary>
/// Phase C6 M3 restore plan (architecture §4.2): turns one verified earlier version into a COMPLETE owner write applied to
/// the verified current head, so the ordinary owner write path does the rest (validation against the current form,
/// protection under the current field policy, identity, prepare/stage/commit).
/// <list type="bullet">
/// <item><b>Exact (OD-11):</b> every field gets the source's value; a field with a value now but none in the source is cleared.
/// Repeating sections get the source's entries in the source's order.</item>
/// <item><b>Identity rule I-R:</b> the write never names a source-only item id. A value of a field that has a value now keeps
/// the current item (as any owner edit); a value or entry that exists only in the source is written as a NEW item, so a share
/// edge left behind by a removed item can never cover a restored value. Entries are matched by their stable id only.</item>
/// <item><b>Not restored:</b> related records, header status, owners, shares, protection policy and classification. Documents are
/// not value rows: the caller carries them from the current head and (Phase C16 FR-C6-05) restores selected document versions
/// (<see cref="RestoreDocumentPlanner"/>).</item>
/// <item><b>Phase C16 FR-C6-02 (<see cref="Selection"/>):</b> only selected fields, sections and entries are restored; excluded fields
/// and everything not selected stay exactly as they are now. Partial entry selection never removes a current entry.</item>
/// <item><b>OD-12:</b> values of fields that are still defined but no longer placed are restored (type-checked) and flagged.</item>
/// <item><b>OD-13:</b> a value that was stored encrypted in the source and would now be stored as plaintext (the field was
/// released since) is listed in <see cref="RestorePlan.PlaintextAcknowledgementFieldKeys"/>; the caller requires an explicit
/// acknowledgement. The current field policy (and with it the organization floor) always decides how a value is stored.</item>
/// </list>
/// Source values are decrypted here (after the Authority verified the version); an unavailable or unusable key fails the whole
/// restore with <c>HISTORIC_KEY_UNAVAILABLE</c>. Nothing here writes.
/// </summary>
public static class RestorePlanner
{
    public static class Changes
    {
        public const string Unchanged = "Unchanged";
        public const string Changed = "Changed";
        public const string Added = "Added";
        public const string Cleared = "Cleared";

        /// <summary>C16-AIR-04: the version's value of this field was disposed by retention; the current value is kept.</summary>
        public const string DisposedByRetention = "DisposedByRetention";
    }

    public sealed record Snapshot(IReadOnlyList<FieldValueRowBase> Values, IReadOnlyList<FormRecordGroupRevision> Occurrences);

    public sealed record RestorePlan(
        Dictionary<string, string> Values,
        List<CandidateBuilder.GroupWrite> GroupWrites,
        List<RestoreFieldChangeResponse> Fields,
        List<RestoreSectionChangeResponse> Sections,
        List<string> PlaintextAcknowledgementFieldKeys,
        List<string> ChangedFieldKeys,
        List<string> ClearedFieldKeys,
        string? Unsupported)
    {
        public bool HasChanges => Values.Count > 0 || GroupWrites.Count > 0;

        /// <summary>C14: the repeating section that makes the restore unsupported (its key, for the client's message).</summary>
        public string? UnsupportedGroupKey { get; init; }

        /// <summary>Phase C16: the restore is unsupported because the record or the version has nested repeating-section entries.</summary>
        public bool UnsupportedNestedSection { get; init; }

        /// <summary>C16-AIR-04: fields whose value in the version was disposed by retention (never written; the current value stays).</summary>
        public List<string> RetentionDisposedFieldKeys { get; init; } = [];
    }

    /// <summary>
    /// E-1: decrypts the restorable rows of both verified snapshots (asynchronously; a key that cannot open a row refuses the
    /// restore before anything is planned), then plans synchronously.
    /// </summary>
    public static async Task<RestorePlan> BuildAsync(
        Snapshot current,
        Snapshot source,
        FormLayout layout,
        IReadOnlyList<FieldDefinition> fields,
        IReadOnlyList<GroupDefinition> groups,
        IReadOnlyDictionary<Guid, FieldOption> optionsById,
        Encryption.IFieldEncryptionService encryption,
        CancellationToken cancellationToken,
        Selection? selection = null,
        IReadOnlySet<Guid>? retentionDisposedFieldIds = null)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(fields);
        var restorable = fields.Where(f => f.FieldDataType != FieldDataTypes.File).Select(f => f.FieldDefinitionId).ToHashSet();
        var currentDecrypted = await DecryptAsync(encryption, current.Values, restorable, fromSource: false, cancellationToken).ConfigureAwait(false);
        var sourceDecrypted = await DecryptAsync(encryption, source.Values, restorable, fromSource: true, cancellationToken).ConfigureAwait(false);
        return Build(current, source, layout, fields, groups, optionsById, currentDecrypted, sourceDecrypted, selection, retentionDisposedFieldIds);
    }

    private static async Task<DecryptedFieldValues> DecryptAsync(Encryption.IFieldEncryptionService encryption, IReadOnlyList<FieldValueRowBase> rows, HashSet<Guid> restorable, bool fromSource, CancellationToken cancellationToken)
    {
        try
        {
            return await DecryptedFieldValues.DecryptAsync(encryption, rows.Where(r => restorable.Contains(r.FieldDefinitionId)), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is Documents.Ports.EncryptionUnavailableException or CryptographicException)
        {
            // The rows verified; an envelope that cannot be opened means its key is unavailable (no historic KEK retention yet, R-08).
            var refused = new BusinessException(fromSource ? "HISTORIC_KEY_UNAVAILABLE" : "ENCRYPTION_UNAVAILABLE", 503, "a key needed to read this version is not available; nothing was restored");
            Encryption.DecryptionFailure.CarryOver(ex, refused); // E0-4: the API boundary records the decryption failure once
            throw refused;
        }
    }

    /// <summary>
    /// Phase C16 FR-C6-02: the part of a version a restore applies (validated against the form and the version by <see cref="Build"/>).
    /// <see cref="All"/> is the C6 exact restore of every value.
    /// </summary>
    public sealed record Selection(IReadOnlySet<string>? FieldKeys, IReadOnlySet<string>? GroupKeys, IReadOnlySet<Guid>? GroupEntryIds, IReadOnlySet<string> ExcludedFieldKeys)
    {
        public static readonly Selection All = new(null, null, null, new HashSet<string>(StringComparer.Ordinal));

        public static Selection From(RestoreSelectionRequest? request) => request is null
            ? All
            : new(request.FieldKeys?.ToHashSet(StringComparer.Ordinal), request.GroupKeys?.ToHashSet(StringComparer.Ordinal), request.GroupEntryIds?.ToHashSet(), (request.ExcludedFieldKeys ?? []).ToHashSet(StringComparer.Ordinal));

        public bool IsAll => FieldKeys is null && GroupKeys is null && GroupEntryIds is null && ExcludedFieldKeys.Count == 0;

        public bool Includes(FieldDefinition field) =>
            !ExcludedFieldKeys.Contains(field.FieldKey) && (field.GroupDefinitionId is not null || FieldKeys is null || FieldKeys.Contains(field.FieldKey));
    }

    /// <summary>Plans a restore from already-decrypted snapshots (<see cref="BuildAsync"/>); performs no key operation.</summary>
    public static RestorePlan Build(
        Snapshot current,
        Snapshot source,
        FormLayout layout,
        IReadOnlyList<FieldDefinition> fields,
        IReadOnlyList<GroupDefinition> groups,
        IReadOnlyDictionary<Guid, FieldOption> optionsById,
        DecryptedFieldValues currentDecrypted,
        DecryptedFieldValues sourceDecrypted,
        Selection? selection = null,
        IReadOnlySet<Guid>? retentionDisposedFieldIds = null)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(fields);
        ArgumentNullException.ThrowIfNull(groups);
        selection ??= Selection.All;
        var fieldById = fields.ToDictionary(f => f.FieldDefinitionId);
        var placedFields = layout.Elements.Where(e => e.FieldDefinitionId is not null).Select(e => e.FieldDefinitionId!.Value).ToHashSet();
        var placedGroups = layout.Sections.Where(s => s.Repeat is not null).ToDictionary(s => s.Repeat!.GroupDefinitionId, s => s);
        var groupById = groups.ToDictionary(g => g.GroupDefinitionId);
        RequireKnownSelection(selection, fields, groups, source);
        var plan = new RestorePlan([], [], [], [], [], [], [], null);

        string Wire(FieldDefinition field, IEnumerable<FieldValueRowBase> rows, bool fromSource) =>
            FieldValueCodec.FormatField(field, rows, optionsById, fromSource ? sourceDecrypted : currentDecrypted);

        bool Restorable(FieldDefinition field) => field.FieldDataType != FieldDataTypes.File;

        // C16-AIR-04: the Authority lists the fields whose value leaves in the version were disposed by retention. Their absence in the
        // version is not "no value": they are never written (the current value stays) and are shown as disposed.
        bool Disposed(Guid fieldDefinitionId) => retentionDisposedFieldIds is not null && retentionDisposedFieldIds.Contains(fieldDefinitionId);

        IEnumerable<Guid> ScopeFields(IReadOnlyList<FieldValueRowBase> currentRows, IReadOnlyList<FieldValueRowBase> sourceRows, Guid? groupDefinitionId) =>
            currentRows.Select(r => r.FieldDefinitionId).Concat(sourceRows.Select(r => r.FieldDefinitionId)).Distinct()
                .Where(id => fieldById.TryGetValue(id, out var f) && f.GroupDefinitionId == groupDefinitionId && Restorable(f))
                .OrderBy(id => fieldById[id].FieldKey, StringComparer.Ordinal);

        // True when restoring the scope's selected fields would change any value (no recording).
        bool ScopeDiffers(IReadOnlyList<FieldValueRowBase> currentRows, IReadOnlyList<FieldValueRowBase> sourceRows, Guid? groupDefinitionId) =>
            ScopeFields(currentRows, sourceRows, groupDefinitionId).Any(id => selection.Includes(fieldById[id]) && !Disposed(id)
                && !string.Equals(Wire(fieldById[id], currentRows.Where(r => r.FieldDefinitionId == id), false), Wire(fieldById[id], sourceRows.Where(r => r.FieldDefinitionId == id), true), StringComparison.Ordinal));

        // Compares one scope (top level or one entry) and records the field rows of the preview; returns the write for that scope.
        // Phase C16: fields outside the selection (or excluded) are neither written nor listed; they stay exactly as they are.
        Dictionary<string, string> CompareScope(IReadOnlyList<FieldValueRowBase> currentRows, IReadOnlyList<FieldValueRowBase> sourceRows, Guid? groupDefinitionId, string path, bool newEntry)
        {
            var write = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var id in ScopeFields(currentRows, sourceRows, groupDefinitionId))
            {
                var field = fieldById[id];
                if (!selection.Includes(field))
                {
                    continue;
                }

                if (Disposed(id))
                {
                    var disposedKey = path + field.FieldKey;
                    var kept = Wire(field, currentRows.Where(r => r.FieldDefinitionId == id), false);
                    plan.RetentionDisposedFieldKeys.Add(disposedKey);
                    plan.Fields.Add(new RestoreFieldChangeResponse(disposedKey, field.FieldDisplayName, path.Length == 0 ? null : path.TrimEnd('.'), kept, kept, Changes.DisposedByRetention,
                        groupDefinitionId is null ? placedFields.Contains(id) : placedGroups.ContainsKey(groupDefinitionId.Value) && placedFields.Contains(id),
                        field.FieldProtectionMode == FieldProtectionModes.ApplicationEncrypted, false));
                    continue;
                }

                var currentField = currentRows.Where(r => r.FieldDefinitionId == id).ToList();
                var sourceField = sourceRows.Where(r => r.FieldDefinitionId == id).ToList();
                var currentWire = Wire(field, currentField, false);
                var sourceWire = Wire(field, sourceField, true);
                var change = string.Equals(currentWire, sourceWire, StringComparison.Ordinal) ? Changes.Unchanged
                    : sourceWire.Length == 0 ? Changes.Cleared
                    : currentWire.Length == 0 ? Changes.Added
                    : Changes.Changed;
                var willEncrypt = field.FieldProtectionMode == FieldProtectionModes.ApplicationEncrypted;
                var needsAck = change is Changes.Added or Changes.Changed && !willEncrypt && sourceField.Any(r => r is FieldEncryptedValue);
                if (newEntry && sourceWire.Length > 0)
                {
                    write[field.FieldKey] = sourceWire;
                }
                else if (!newEntry && change != Changes.Unchanged)
                {
                    write[field.FieldKey] = sourceWire; // empty string clears (missing value = no row)
                }

                var key = path + field.FieldKey;
                if (needsAck)
                {
                    plan.PlaintextAcknowledgementFieldKeys.Add(key);
                }

                if (change == Changes.Cleared)
                {
                    plan.ClearedFieldKeys.Add(key);
                }
                else if (change != Changes.Unchanged)
                {
                    plan.ChangedFieldKeys.Add(key);
                }

                plan.Fields.Add(new RestoreFieldChangeResponse(key, field.FieldDisplayName, path.Length == 0 ? null : path.TrimEnd('.'), currentWire, sourceWire, change,
                    groupDefinitionId is null ? placedFields.Contains(id) : placedGroups.ContainsKey(groupDefinitionId.Value) && placedFields.Contains(id), willEncrypt, needsAck));
            }

            return write;
        }

        // ---- Top level ----
        var top = CompareScope(current.Values.Where(v => v.FormRecordGroupId is null).ToList(), source.Values.Where(v => v.FormRecordGroupId is null).ToList(), null, "", false);
        foreach (var (key, wire) in top)
        {
            plan.Values[key] = wire;
        }

        // ---- Repeating sections ----
        // Phase C16: restoring a version with nested repeating sections (entries inside entries) is refused rather than approximated;
        // the per-section writes below address record-level sections only. Values are never lost: nothing is written.
        if (current.Occurrences.Concat(source.Occurrences).FirstOrDefault(o => o.ParentFormRecordGroupId is not null) is { } nestedEntry)
        {
            var nestedKey = groupById.TryGetValue(nestedEntry.GroupDefinitionId, out var nestedDefinition) ? nestedDefinition.GroupKey : nestedEntry.GroupDefinitionId.ToString("D");
            return plan with { Unsupported = $"the repeating section '{nestedKey}' is nested in another section's entries; versions with nested entries cannot be restored yet", UnsupportedGroupKey = nestedKey, UnsupportedNestedSection = true };
        }

        var groupIds = current.Occurrences.Select(o => o.GroupDefinitionId).Concat(source.Occurrences.Select(o => o.GroupDefinitionId)).Concat(placedGroups.Keys).Distinct()
            .OrderBy(id => groupById.TryGetValue(id, out var g) ? g.GroupKey : id.ToString("D"), StringComparer.Ordinal);
        foreach (var groupId in groupIds)
        {
            var groupKey = groupById.TryGetValue(groupId, out var definition) ? definition.GroupKey : groupId.ToString("D");
            var label = placedGroups.TryGetValue(groupId, out var section) ? section.Title : groupKey;
            var currentEntries = current.Occurrences.Where(o => o.GroupDefinitionId == groupId).OrderBy(o => o.GroupSortOrder).ThenBy(o => o.FormRecordGroupId).ToList();
            var sourceEntries = source.Occurrences.Where(o => o.GroupDefinitionId == groupId).OrderBy(o => o.GroupSortOrder).ThenBy(o => o.FormRecordGroupId).ToList();
            var currentIds = currentEntries.Select(o => o.FormRecordGroupId).ToHashSet();
            List<FieldValueRowBase> CurrentRowsOf(Guid entry) => currentIds.Contains(entry) ? current.Values.Where(v => v.FormRecordGroupId == entry).ToList() : [];
            List<FieldValueRowBase> SourceRowsOf(Guid entry) => source.Values.Where(v => v.FormRecordGroupId == entry).ToList();

            // Phase C16: every entry of the version with its change (for the selection of entries), independent of the selection.
            var entries = sourceEntries.Select((entry, index) => new RestoreEntryChangeResponse(entry.FormRecordGroupId, index + 1,
                !currentIds.Contains(entry.FormRecordGroupId) ? Changes.Added : ScopeDiffers(CurrentRowsOf(entry.FormRecordGroupId), SourceRowsOf(entry.FormRecordGroupId), groupId) ? Changes.Changed : Changes.Unchanged)).ToList();
            var sourceIds = sourceEntries.Select(o => o.FormRecordGroupId).ToList();
            var removedNow = currentEntries.Count(o => !sourceIds.Contains(o.FormRecordGroupId));
            var addedNow = sourceEntries.Count(o => !currentIds.Contains(o.FormRecordGroupId));
            if (selection.GroupKeys is not null && !selection.GroupKeys.Contains(groupKey))
            {
                // Not selected: the section stays exactly as it is now (listed so the person can select it).
                if (sourceEntries.Count > 0 || currentEntries.Count > 0)
                {
                    plan.Sections.Add(new RestoreSectionChangeResponse(groupKey, label, currentEntries.Count, currentEntries.Count, 0, 0, placedGroups.ContainsKey(groupId), entries));
                }

                continue;
            }

            var occurrenceWrites = new List<CandidateBuilder.OccurrenceWrite>();
            var anyValueChange = false;
            int added, removed, restoredCount;
            if (selection.GroupEntryIds is null)
            {
                // The whole section, exactly as in the version (C6): its entries in its order; entries that exist only now are removed.
                for (var index = 0; index < sourceEntries.Count; index++)
                {
                    var entry = sourceEntries[index];
                    var existing = currentIds.Contains(entry.FormRecordGroupId);
                    var changesBefore = plan.ChangedFieldKeys.Count + plan.ClearedFieldKeys.Count;
                    var values = CompareScope(CurrentRowsOf(entry.FormRecordGroupId), SourceRowsOf(entry.FormRecordGroupId), groupId, $"{groupKey}[{index + 1}].", !existing);
                    anyValueChange |= plan.ChangedFieldKeys.Count + plan.ClearedFieldKeys.Count > changesBefore;
                    // An entry that exists now keeps its stable id; an entry that exists only in the source is created as a new entry.
                    occurrenceWrites.Add(new CandidateBuilder.OccurrenceWrite(existing ? entry.FormRecordGroupId : null, values));
                }

                var sameStructure = currentEntries.Select(o => o.FormRecordGroupId).SequenceEqual(sourceIds);
                if (sameStructure && !anyValueChange)
                {
                    if (sourceEntries.Count > 0 || currentEntries.Count > 0)
                    {
                        plan.Sections.Add(new RestoreSectionChangeResponse(groupKey, label, currentEntries.Count, sourceEntries.Count, 0, 0, placedGroups.ContainsKey(groupId), entries));
                    }

                    continue;
                }

                (added, removed, restoredCount) = (addedNow, removedNow, sourceEntries.Count);
            }
            else
            {
                // Phase C16 FR-C6-02: selected entries only. Every current entry stays (none is removed, current order kept); a selected
                // entry that exists now gets the version's values; a selected entry that exists only in the version is appended as new.
                var selected = sourceEntries.Where(e => selection.GroupEntryIds.Contains(e.FormRecordGroupId)).ToDictionary(e => e.FormRecordGroupId);
                foreach (var entry in currentEntries)
                {
                    var values = new Dictionary<string, string>(StringComparer.Ordinal);
                    if (selected.ContainsKey(entry.FormRecordGroupId))
                    {
                        var changesBefore = plan.ChangedFieldKeys.Count + plan.ClearedFieldKeys.Count;
                        values = CompareScope(CurrentRowsOf(entry.FormRecordGroupId), SourceRowsOf(entry.FormRecordGroupId), groupId, $"{groupKey}[{sourceIds.IndexOf(entry.FormRecordGroupId) + 1}].", false);
                        anyValueChange |= plan.ChangedFieldKeys.Count + plan.ClearedFieldKeys.Count > changesBefore;
                    }

                    occurrenceWrites.Add(new CandidateBuilder.OccurrenceWrite(entry.FormRecordGroupId, values));
                }

                var appended = sourceEntries.Where(e => selected.ContainsKey(e.FormRecordGroupId) && !currentIds.Contains(e.FormRecordGroupId)).ToList();
                foreach (var entry in appended)
                {
                    occurrenceWrites.Add(new CandidateBuilder.OccurrenceWrite(null, CompareScope([], SourceRowsOf(entry.FormRecordGroupId), groupId, $"{groupKey}[{sourceIds.IndexOf(entry.FormRecordGroupId) + 1}].", true)));
                }

                if (appended.Count == 0 && !anyValueChange)
                {
                    plan.Sections.Add(new RestoreSectionChangeResponse(groupKey, label, currentEntries.Count, currentEntries.Count, 0, 0, placedGroups.ContainsKey(groupId), entries));
                    continue;
                }

                (added, removed, restoredCount) = (appended.Count, 0, currentEntries.Count + appended.Count);
            }

            if (!placedGroups.ContainsKey(groupId))
            {
                // The ordinary write path carries entries of a section that is no longer in the form unchanged and cannot rewrite
                // them; such a section can never be restored (exactly or in part). Phase C16: it can be left out of the selection.
                plan = plan with { Unsupported = $"the repeating section '{groupKey}' is no longer part of the current form and differs from this version; it cannot be restored", UnsupportedGroupKey = groupKey };
                plan.Sections.Add(new RestoreSectionChangeResponse(groupKey, label, currentEntries.Count, restoredCount, added, removed, false, entries));
                continue;
            }

            plan.GroupWrites.Add(new CandidateBuilder.GroupWrite(groupKey, occurrenceWrites));
            plan.Sections.Add(new RestoreSectionChangeResponse(groupKey, label, currentEntries.Count, restoredCount, added, removed, true, entries));
        }

        return plan;
    }

    /// <summary>
    /// Phase C16: every key and id of a selection names something of this form and version: top-level field keys, section keys, the
    /// version's entry ids and field keys to exclude. Anything else is refused (nothing is restored by guesswork).
    /// </summary>
    private static void RequireKnownSelection(Selection selection, IReadOnlyList<FieldDefinition> fields, IReadOnlyList<GroupDefinition> groups, Snapshot source)
    {
        if (selection.IsAll)
        {
            return;
        }

        var topLevel = fields.Where(f => f.GroupDefinitionId is null && f.FieldDataType != FieldDataTypes.File).Select(f => f.FieldKey).ToHashSet(StringComparer.Ordinal);
        var allKeys = fields.Where(f => f.FieldDataType != FieldDataTypes.File).Select(f => f.FieldKey).ToHashSet(StringComparer.Ordinal);
        var groupKeys = groups.Select(g => g.GroupKey).ToHashSet(StringComparer.Ordinal);
        var entryIds = source.Occurrences.Select(o => o.FormRecordGroupId).ToHashSet();
        var unknown = (selection.FieldKeys ?? new HashSet<string>()).Where(k => !topLevel.Contains(k))
            .Concat((selection.GroupKeys ?? new HashSet<string>()).Where(k => !groupKeys.Contains(k)))
            .Concat(selection.ExcludedFieldKeys.Where(k => !allKeys.Contains(k)))
            .Concat((selection.GroupEntryIds ?? new HashSet<Guid>()).Where(id => !entryIds.Contains(id)).Select(id => id.ToString("D")))
            .ToList();
        if (unknown.Count > 0)
        {
            throw new BusinessException("RESTORE_SELECTION_INVALID", 422, "the selection names fields, sections or entries that are not part of this form and version") { FieldKeys = unknown };
        }
    }
}
