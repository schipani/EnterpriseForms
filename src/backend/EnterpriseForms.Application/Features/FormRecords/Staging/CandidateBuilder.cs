using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Features.FormDefinitions.Layout;
using EnterpriseForms.Application.Features.FormRecords.Values;
using EnterpriseForms.Domain.Features.Documents;
using EnterpriseForms.Domain.Features.FormDefinitions;
using EnterpriseForms.Domain.Features.FormRecords;
using EnterpriseForms.Domain.Features.Organizations;

namespace EnterpriseForms.Application.Features.FormRecords.Staging;

/// <summary>
/// Builds the full candidate snapshot for a write (v1 policy: every leaf re-signed under the candidate operation).
/// Unchanged items keep their item identity; changed items keep identity with new content; new keys create new items;
/// attachments are carried forward as fresh per-operation copies of the committed version rows.
/// </summary>
public static class CandidateBuilder
{
    /// <summary>The authority refuses a candidate with more items than this (header, values, occurrences and attachments).</summary>
    public const int MaxCandidateItems = 500;

    public static FormRecordRevision CloneHeader(FormRecordRevision current) => new()
    {
        FormRecordRevisionId = Guid.CreateVersion7(),
        TenantId = current.TenantId,
        FormRecordId = current.FormRecordId,
        FormDefinitionId = current.FormDefinitionId,
        CreatedFormVersionId = current.CreatedFormVersionId,
        CreatedByUserId = current.CreatedByUserId,
        RecordStatus = current.RecordStatus,
        SubmittedOn = current.SubmittedOn,
        ParentFormRecordId = current.ParentFormRecordId,
        FormRelationshipDefinitionId = current.FormRelationshipDefinitionId,
        RelationshipSortOrder = current.RelationshipSortOrder,
    };

    /// <summary>Per-operation copy of a committed or processed attachment version row (same object key and envelope, new physical row).</summary>
    public static FileAttachmentVersion CloneAttachment(FileAttachmentVersion v, string versionState = "Committed") => new()
    {
        FileAttachmentVersionId = Guid.CreateVersion7(),
        TenantId = v.TenantId,
        FormRecordId = v.FormRecordId,
        FileAttachmentId = v.FileAttachmentId,
        FieldDefinitionId = v.FieldDefinitionId,
        VersionNumber = v.VersionNumber,
        OriginalFileName = v.OriginalFileName,
        DetectedContentType = v.DetectedContentType,
        PlaintextSizeBytes = v.PlaintextSizeBytes,
        PlaintextSha256 = v.PlaintextSha256,
        CiphertextSizeBytes = v.CiphertextSizeBytes,
        CiphertextSha256 = v.CiphertextSha256,
        StorageProviderName = v.StorageProviderName,
        StorageObjectKey = v.StorageObjectKey,
        EncryptionAlgorithmName = v.EncryptionAlgorithmName,
        EncryptionKeyReference = v.EncryptionKeyReference,
        EncryptionEnvelopeVersion = v.EncryptionEnvelopeVersion,
        WrappedDataKey = v.WrappedDataKey,
        EncryptionNoncePrefix = v.EncryptionNoncePrefix,
        EncryptionSegmentSizeBytes = v.EncryptionSegmentSizeBytes,
        // E3-M2b-2 (S-3): Envelope v2 metadata and the signed schema version are carried with the envelope.
        DataKeyIdentifier = v.DataKeyIdentifier,
        DataKeyCommitmentBytes = v.DataKeyCommitmentBytes,
        KeyWrapAlgorithmCode = v.KeyWrapAlgorithmCode,
        RowSignatureSchemaVersion = v.RowSignatureSchemaVersion,
        ScanVerdict = v.ScanVerdict,
        ScannerName = v.ScannerName,
        ScanSignatureName = v.ScanSignatureName,
        ScannedOn = v.ScannedOn,
        UploadedByUserId = v.UploadedByUserId,
        UploadedOn = v.UploadedOn,
        VersionState = versionState,
    };

    /// <summary>Per-operation copy of a committed repeating-group occurrence row (same stable occurrence id and order, new physical row).</summary>
    public static FormRecordGroupRevision CloneOccurrence(FormRecordGroupRevision g, long? sortOrder = null) => new()
    {
        FormRecordGroupRevisionId = Guid.CreateVersion7(),
        TenantId = g.TenantId,
        FormRecordId = g.FormRecordId,
        FormRecordGroupId = g.FormRecordGroupId,
        GroupDefinitionId = g.GroupDefinitionId,
        ParentFormRecordGroupId = g.ParentFormRecordGroupId,
        GroupSortOrder = sortOrder ?? g.GroupSortOrder,
        CreatedOn = g.CreatedOn,
        CreatedByUserId = g.CreatedByUserId,
    };

    /// <summary>Refuses a candidate the authority would refuse anyway, before anything is registered or staged, with a clear reason.</summary>
    public static void EnsureWithinCeiling(int itemCountIncludingHeader)
    {
        if (itemCountIncludingHeader > MaxCandidateItems)
        {
            throw new BusinessException("RECORD_TOO_LARGE", 422, $"a record can hold at most {MaxCandidateItems} stored items (values, selections, entries and documents); this change would need {itemCountIncludingHeader}");
        }
    }

    /// <summary>
    /// Applies a values dictionary (field key → invariant wire value; empty string = clear) to the current typed rows.
    /// <paramref name="editableItems"/> null = owner (any mutation); otherwise only listed items may change and nothing may be added or removed.
    /// </summary>
    public static async Task<List<FieldValueRowBase>> ApplyValuesAsync(
        IReadOnlyList<FieldValueRowBase> currentValues,
        IReadOnlyDictionary<string, string> values,
        FormLayout layout,
        IReadOnlyList<FieldDefinition> fields,
        IReadOnlyList<FieldOption> options,
        IReadOnlySet<Guid>? editableItems,
        Guid tenantId,
        Guid formRecordId,
        DateTimeOffset now,
        Guid actorUserId,
        IReadOnlyDictionary<Guid, FieldOption> optionsById,
        Encryption.IFieldEncryptionService encryption,
        CancellationToken cancellationToken,
        RecordWriteOrigin origin = RecordWriteOrigin.User,
        bool creating = false) =>
        (await ApplyValuesDetailedAsync(currentValues, values, layout, fields, options, editableItems, tenantId, formRecordId, now, actorUserId, optionsById, encryption, cancellationToken, origin, creating).ConfigureAwait(false)).Rows;

    /// <summary>
    /// Rows of the new candidate (values and occurrences), the keys of fields whose value a visibility rule cleared (explicit
    /// opt-in per field; audited by the caller) and what changed in each repeating section (ids and counts only).
    /// </summary>
    public sealed record ApplyResult(List<FieldValueRowBase> Rows, IReadOnlyList<string> ClearedByRuleFieldKeys, List<FormRecordGroupRevision> Occurrences, IReadOnlyList<GroupChange> GroupChanges)
    {
        public ApplyResult(List<FieldValueRowBase> rows, IReadOnlyList<string> clearedByRuleFieldKeys)
            : this(rows, clearedByRuleFieldKeys, [], [])
        {
        }
    }

    /// <summary>Audit summary of one repeating section's change (never values).</summary>
    public sealed record GroupChange(string GroupKey, IReadOnlyList<Guid> AddedOccurrenceIds, IReadOnlyList<Guid> RemovedOccurrenceIds, bool Reordered, int OccurrenceCount);

    /// <summary>The complete new occurrence list of one repeating section, in display order.</summary>
    public sealed record GroupWrite(string GroupKey, IReadOnlyList<OccurrenceWrite> Occurrences);

    /// <summary>
    /// One occurrence: an existing stable id (its omitted field keys stay unchanged) or null for a new entry. <c>Groups</c> (Phase C16):
    /// the complete entry lists of the sections nested in this entry (null = keep them as they are).
    /// </summary>
    public sealed record OccurrenceWrite(Guid? FormRecordGroupId, IReadOnlyDictionary<string, string> Values, IReadOnlyList<GroupWrite>? Groups = null);

    /// <summary>Repeating-group state of the record: the form's group definitions, the committed occurrences, and the requested writes (null = keep every section as is).</summary>
    public sealed record GroupInput(IReadOnlyList<GroupDefinition> Definitions, IReadOnlyList<FormRecordGroupRevision> CurrentOccurrences, IReadOnlyList<GroupWrite>? Writes);

    /// <summary>
    /// The write rules of a record, in order: (1) every supplied key names a known field of its scope (top level, or the
    /// occurrence's repeating section); (2) occurrence ids are the record's own, each listed once; adding, removing and
    /// reordering entries follow the section's settings and entry bounds; (3) each changed value validates against the layout
    /// and option catalog and is protected per the field's policy, and a stored option that is no longer available blocks the
    /// save only when its field is changed or lies in the effective editable submission scope (OPT-4G1, C-222; a value outside
    /// that scope is carried unchanged); (4) a read-only field cannot be changed by a user write
    /// (create, and a new entry, may only receive its configured default); (5) conditional rules are evaluated per scope — the
    /// top level on top-level values, each occurrence on the top-level values plus its own — a field hidden by a rule cannot be
    /// changed (its stored value is retained, or cleared only when the designer opted in with clear-when-hidden), a visible
    /// required field must have a value, and a dependent dropdown's selection must be allowed by its parent's selection.
    /// Rules, requiredness and dependencies are enforced for full-scope (owner) writes; a shared contributor writes only the
    /// items its share grants, cannot see the fields a rule may read, is never told anything about them, and cannot change
    /// repeating sections.
    /// E-1: key operations are asynchronous. The current encrypted values are decrypted first (the rows this logic reads,
    /// nothing else), the rules run synchronously on plaintext wires, and the surviving rows of encrypted fields are sealed
    /// last; the outcome is the same as sealing each row as it is produced.
    /// </summary>
    public static async Task<ApplyResult> ApplyValuesDetailedAsync(
        IReadOnlyList<FieldValueRowBase> currentValues,
        IReadOnlyDictionary<string, string> values,
        FormLayout layout,
        IReadOnlyList<FieldDefinition> fields,
        IReadOnlyList<FieldOption> options,
        IReadOnlySet<Guid>? editableItems,
        Guid tenantId,
        Guid formRecordId,
        DateTimeOffset now,
        Guid actorUserId,
        IReadOnlyDictionary<Guid, FieldOption> optionsById,
        Encryption.IFieldEncryptionService encryption,
        CancellationToken cancellationToken,
        RecordWriteOrigin origin = RecordWriteOrigin.User,
        bool creating = false,
        GroupInput? groups = null,
        bool protectRows = true,
        OptionAvailability? availability = null)
    {
        ArgumentNullException.ThrowIfNull(encryption);
        ArgumentNullException.ThrowIfNull(currentValues);
        ArgumentNullException.ThrowIfNull(values);
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(fields);
        var fieldByKey = fields.ToDictionary(f => f.FieldKey, StringComparer.Ordinal);
        var fieldById = fields.ToDictionary(f => f.FieldDefinitionId);
        var elementByField = layout.Elements.Where(e => e.FieldDefinitionId is not null).ToDictionary(e => e.FieldDefinitionId!.Value);

        if (values.Values.Any(v => v is null || v.Length > 4000))
        {
            throw new BusinessException("INVALID_REQUEST", 422, "values must reference known field keys (max 4000 chars each)") { Reason = ErrorReason.Of("VALUES_TOO_LONG").Number("maxLength", 4000) };
        }

        foreach (var key in values.Keys)
        {
            if (!fieldByKey.TryGetValue(key, out var field))
            {
                throw new BusinessException("INVALID_REQUEST", 422, "values must reference known field keys (max 4000 chars each)") { Reason = ErrorReason.Of("UNKNOWN_FIELD").Key("fieldKey", key) };
            }

            if (field.GroupDefinitionId is not null)
            {
                throw new BusinessException("INVALID_REQUEST", 422, $"field '{key}' belongs to a repeating section; send its values per entry in 'groups'") { Reason = ErrorReason.Of("FIELD_IN_REPEATING_SECTION").Key("fieldKey", key) };
            }
        }

        if (groups is null && currentValues.Any(v => v.FormRecordGroupId is not null))
        {
            throw new InvalidOperationException("the record has repeating-section values; the caller must pass its group state");
        }

        // Every current value of a known field is read (carry-forward and change detection); a retired field's rows are not.
        var decrypted = await DecryptedFieldValues.DecryptAsync(encryption, currentValues.Where(v => fieldById.ContainsKey(v.FieldDefinitionId)), cancellationToken).ConfigureAwait(false);
        // Phase C14b (WP-0 §3.6): the organization's effective option availability; a write over a form with dropdowns validates against the
        // verified catalogue heads and fails closed when one is unverified or pending (§3.7.3). Null = designer deactivation only (fixtures).
        var effectiveAvailability = availability ?? OptionAvailability.DesignerOnly;
        effectiveAvailability.RequireCurrent(OptionAvailability.RecordFenceHeads(layout, fields));
        var context = new ScopeContext(layout, fieldByKey, fieldById, elementByField, options, optionsById, decrypted, editableItems, tenantId, formRecordId, now, actorUserId, origin, effectiveAvailability);

        // ---- Top level ----
        var top = ApplyScope(context, currentValues.Where(v => v.FormRecordGroupId is null).ToList(), values, null, null, creating, "");

        // ---- Repeating sections ----
        var definitions = groups?.Definitions ?? [];
        var currentOccurrences = groups?.CurrentOccurrences ?? [];
        var writes = groups?.Writes ?? [];
        var definitionByKey = definitions.ToDictionary(d => d.GroupKey, StringComparer.Ordinal);
        var repeatByGroup = layout.Sections.Where(s => s.Repeat is not null).ToDictionary(s => s.Repeat!.GroupDefinitionId, s => s);
        var writeByGroup = new Dictionary<Guid, GroupWrite>();
        foreach (var write in writes)
        {
            if (write is null || write.Occurrences is null || !definitionByKey.TryGetValue(write.GroupKey ?? string.Empty, out var definition) || !repeatByGroup.ContainsKey(definition.GroupDefinitionId))
            {
                throw new BusinessException("INVALID_REQUEST", 422, $"'{write?.GroupKey}' is not a repeating section of this form version") { Reason = ErrorReason.Of("NOT_A_REPEATING_SECTION").Key("groupKey", write?.GroupKey) };
            }

            if (!writeByGroup.TryAdd(definition.GroupDefinitionId, write))
            {
                throw new BusinessException("INVALID_REQUEST", 422, $"repeating section '{write.GroupKey}' is listed more than once") { Reason = ErrorReason.Of("REPEATING_SECTION_LISTED_TWICE").Key("groupKey", write.GroupKey) };
            }
        }

        if (writes.Count > 0 && editableItems is not null)
        {
            throw new BusinessException("FORBIDDEN", 403, "changing entries of a repeating section requires record ownership");
        }

        var scopes = new List<(ScopeResult Result, FormRecordGroupRevision Occurrence, string Path)>();
        var occurrenceRows = new List<FormRecordGroupRevision>();
        var groupChanges = new List<GroupChange>();
        var definitionById = definitions.ToDictionary(d => d.GroupDefinitionId);

        // Phase C16 nested repeating sections: sections are processed parents first; a nested section has one entry list ("slot") per
        // surviving entry of its parent section, written only inside that entry ('groups' of the occurrence). Bounds, add/remove/reorder
        // settings and sort order apply per slot. Removing an entry removes the entries nested in it (they leave the next accepted
        // revision with their values; earlier revisions are untouched). Forged, foreign or re-parented ids are refused.
        var parentOfGroup = repeatByGroup.ToDictionary(p => p.Key, p => p.Value.Repeat!.ParentGroupDefinitionId);
        var sectionOrder = layout.Sections.ToList();
        var orderedGroups = repeatByGroup.OrderBy(p => GroupNesting.Depth(p.Key, parentOfGroup)).ThenBy(p => sectionOrder.IndexOf(p.Value)).ToList();
        foreach (var (nestedGroupId, write) in writeByGroup)
        {
            if (parentOfGroup[nestedGroupId] is not null)
            {
                throw new BusinessException("INVALID_REQUEST", 422, $"'{write.GroupKey}' repeats inside the entries of another section; send its entries inside each parent entry") { Reason = ErrorReason.Of("NESTED_SECTION_OUTSIDE_ENTRY").Key("groupKey", write.GroupKey) };
            }
        }

        // Child writes by (nested group, parent entry id), collected while the parent's entries are planned.
        var childWrites = new Dictionary<(Guid Group, Guid Parent), GroupWrite>();
        // Surviving entries of each placed group, in display order, with whether each is new (its nested slots then start like a new record's).
        var survivors = new Dictionary<Guid, List<(Guid Id, bool IsNew, string Path)>>();

        foreach (var (groupId, section) in orderedGroups)
        {
            var parentGroupId = parentOfGroup[groupId];
            List<(Guid Id, bool IsNew, string Path)> slots = parentGroupId is { } pg ? survivors.GetValueOrDefault(pg) ?? [] : [(Guid.Empty, false, string.Empty)];
            var groupSurvivors = new List<(Guid Id, bool IsNew, string Path)>();
            survivors[groupId] = groupSurvivors;
            foreach (var (parentEntryId, parentIsNew, parentPath) in slots)
            {
                Guid? parentId = parentGroupId is null ? null : parentEntryId;
                GroupWrite? write;
                if (parentId is { } pid)
                {
                    childWrites.TryGetValue((groupId, pid), out write);
                }
                else
                {
                    writeByGroup.TryGetValue(groupId, out write);
                }

                PlanSlot(groupId, section, parentId, creating || parentIsNew, parentPath, write);
            }
        }

        // Occurrences of groups that are no longer placed in the current layout are carried unchanged (their values are kept, CLAUDE.md §3),
        // as long as the entry they are nested in (if any) is still part of the record.
        var keptOccurrenceIds = occurrenceRows.Select(o => o.FormRecordGroupId).ToHashSet();
        var orphans = currentOccurrences.Where(o => !repeatByGroup.ContainsKey(o.GroupDefinitionId)).OrderBy(o => o.GroupDefinitionId).ThenBy(o => o.ParentFormRecordGroupId).ThenBy(o => o.GroupSortOrder).ToList();
        for (var progressed = true; progressed;)
        {
            progressed = false;
            foreach (var orphan in orphans.Where(o => !keptOccurrenceIds.Contains(o.FormRecordGroupId) && (o.ParentFormRecordGroupId is null || keptOccurrenceIds.Contains(o.ParentFormRecordGroupId.Value))).ToList())
            {
                occurrenceRows.Add(CloneOccurrence(orphan));
                keptOccurrenceIds.Add(orphan.FormRecordGroupId);
                var carried = ApplyScope(context with { Origin = RecordWriteOrigin.System }, currentValues.Where(v => v.FormRecordGroupId == orphan.FormRecordGroupId).ToList(), new Dictionary<string, string>(), orphan.FormRecordGroupId, orphan.GroupDefinitionId, false, "");
                top.Rows.AddRange(carried.Rows);
                progressed = true;
            }
        }

        void PlanSlot(Guid groupId, LayoutSection section, Guid? parentId, bool slotCreating, string parentPath, GroupWrite? write)
        {
            var repeat = section.Repeat!;
            var groupKey = definitionById.TryGetValue(groupId, out var groupDefinition) ? groupDefinition.GroupKey : groupId.ToString("D");
            var existing = currentOccurrences.Where(o => o.GroupDefinitionId == groupId && o.ParentFormRecordGroupId == parentId).OrderBy(o => o.GroupSortOrder).ThenBy(o => o.FormRecordGroupId).ToList();
            var existingIds = existing.Select(o => o.FormRecordGroupId).ToHashSet();
            // Resulting occurrence list: (stable id, is new, supplied values).
            var planned = new List<(Guid Id, bool IsNew, IReadOnlyDictionary<string, string> Values, IReadOnlyList<GroupWrite>? Groups)>();
            if (write is null)
            {
                planned.AddRange(existing.Select(o => (o.FormRecordGroupId, false, (IReadOnlyDictionary<string, string>)new Dictionary<string, string>(), (IReadOnlyList<GroupWrite>?)null)));
                if (slotCreating && existing.Count == 0)
                {
                    // A new record starts with the section's minimum number of (empty) entries.
                    for (var i = 0; i < repeat.MinOccurrences; i++)
                    {
                        planned.Add((Guid.CreateVersion7(), true, new Dictionary<string, string>(), null));
                    }
                }
            }
            else
            {
                if (write.Occurrences.Count > LayoutRepeat.CeilingOccurrences)
                {
                    throw new BusinessException("GROUP_OCCURRENCE_COUNT", 422, $"'{section.Title}' allows at most {repeat.MaxOccurrences} entries") { Reason = ErrorReason.Of("TOO_MANY_ENTRIES").Key("groupKey", write.GroupKey).Number("maxEntries", repeat.MaxOccurrences) };
                }

                var seen = new HashSet<Guid>();
                foreach (var occurrence in write.Occurrences)
                {
                    if (occurrence is null || occurrence.Values is null)
                    {
                        throw new BusinessException("INVALID_REQUEST", 422, $"every entry of '{section.Title}' needs a values object") { Reason = ErrorReason.Of("ENTRY_VALUES_MISSING").Key("groupKey", write.GroupKey) };
                    }

                    if (occurrence.FormRecordGroupId is { } id)
                    {
                        // Forged, foreign (another record or section) and duplicated ids are refused, never adopted.
                        if (!existingIds.Contains(id))
                        {
                            throw new BusinessException("OCCURRENCE_UNKNOWN", 422, $"an entry of '{section.Title}' does not belong to this record");
                        }

                        if (!seen.Add(id))
                        {
                            throw new BusinessException("INVALID_REQUEST", 422, $"an entry of '{section.Title}' is listed more than once") { Reason = ErrorReason.Of("ENTRY_LISTED_TWICE").Key("groupKey", write.GroupKey) };
                        }

                        planned.Add((id, false, occurrence.Values, occurrence.Groups));
                    }
                    else
                    {
                        planned.Add((Guid.CreateVersion7(), true, occurrence.Values, occurrence.Groups));
                    }
                }
            }

            var added = planned.Where(p => p.IsNew).Select(p => p.Id).ToList();
            var keptIds = planned.Where(p => !p.IsNew).Select(p => p.Id).ToList();
            var removed = existing.Select(o => o.FormRecordGroupId).Where(id => !keptIds.Contains(id)).ToList();
            var reordered = !existing.Select(o => o.FormRecordGroupId).Where(keptIds.Contains).SequenceEqual(keptIds);
            var structureChanged = added.Count > 0 || removed.Count > 0 || reordered;

            if (origin == RecordWriteOrigin.User && !slotCreating)
            {
                if (added.Count > 0 && !repeat.AllowAdd)
                {
                    throw new BusinessException("GROUP_ADD_NOT_ALLOWED", 422, $"entries cannot be added to '{section.Title}'");
                }

                if (removed.Count > 0 && !repeat.AllowRemove)
                {
                    throw new BusinessException("GROUP_REMOVE_NOT_ALLOWED", 422, $"entries cannot be removed from '{section.Title}'");
                }

                if (reordered && !repeat.AllowReorder)
                {
                    throw new BusinessException("GROUP_REORDER_NOT_ALLOWED", 422, $"entries of '{section.Title}' cannot be reordered");
                }
            }

            if (slotCreating && !repeat.AllowAdd && origin == RecordWriteOrigin.User && planned.Count != repeat.MinOccurrences)
            {
                throw new BusinessException("GROUP_OCCURRENCE_COUNT", 422, $"'{section.Title}' has exactly {repeat.MinOccurrences} entries") { Reason = ErrorReason.Of("FIXED_ENTRY_COUNT").Key("groupKey", write?.GroupKey).Number("entries", repeat.MinOccurrences) };
            }

            // Bounds are checked whenever the entry list is created or changed (a bound tightened by a later version is enforced when the entries are next changed).
            if ((slotCreating || structureChanged) && (planned.Count < repeat.MinOccurrences || planned.Count > repeat.MaxOccurrences))
            {
                throw new BusinessException("GROUP_OCCURRENCE_COUNT", 422, $"'{section.Title}' needs between {repeat.MinOccurrences} and {repeat.MaxOccurrences} entries; {planned.Count} were given") { Reason = ErrorReason.Of("ENTRY_COUNT_OUT_OF_RANGE").Key("groupKey", write?.GroupKey).Number("minEntries", repeat.MinOccurrences).Number("maxEntries", repeat.MaxOccurrences).Number("givenEntries", planned.Count) };
            }

            for (var index = 0; index < planned.Count; index++)
            {
                var (id, isNew, occurrenceValues, nestedWrites) = planned[index];
                foreach (var key in occurrenceValues.Keys)
                {
                    if (!fieldByKey.TryGetValue(key, out var field) || field.GroupDefinitionId != groupId)
                    {
                        throw new BusinessException("INVALID_REQUEST", 422, $"'{key}' is not a field of the repeating section '{section.Title}'") { Reason = ErrorReason.Of("NOT_A_FIELD_OF_SECTION").Key("fieldKey", key).Key("groupKey", write?.GroupKey) };
                    }
                }

                if (occurrenceValues.Values.Any(v => v is null || v.Length > 4000))
                {
                    throw new BusinessException("INVALID_REQUEST", 422, "values must reference known field keys (max 4000 chars each)") { Reason = ErrorReason.Of("VALUES_TOO_LONG").Number("maxLength", 4000) };
                }

                var source = existing.FirstOrDefault(o => o.FormRecordGroupId == id);
                var occurrence = source is null
                    ? new FormRecordGroupRevision { FormRecordGroupRevisionId = Guid.CreateVersion7(), TenantId = tenantId, FormRecordId = formRecordId, FormRecordGroupId = id, GroupDefinitionId = groupId, ParentFormRecordGroupId = parentId, GroupSortOrder = index, CreatedOn = now, CreatedByUserId = actorUserId }
                    : CloneOccurrence(source, write is null ? source.GroupSortOrder : index);
                occurrenceRows.Add(occurrence);
                var path = $"{parentPath}{groupKey}[{index + 1}].";
                ScopeResult applied;
                try
                {
                    applied = ApplyScope(context, isNew ? [] : currentValues.Where(v => v.FormRecordGroupId == id).ToList(), occurrenceValues, id, groupId, slotCreating || isNew, path);
                }
                catch (OptionUnavailableException ex)
                {
                    throw ex.WithPathPrefix(path); // keeps unavailable_options, with the entry's path
                }
                catch (BusinessException ex) when (ex.FieldKeys.Count > 0 && ex.FieldKeys.Any(k => !k.Contains('[', StringComparison.Ordinal)))
                {
                    // Value validation names the bare field key; inside an entry the client addresses it as group[n].field.
                    throw new BusinessException(ex.ErrorCode, ex.HttpStatusCode, ex.Message) { FieldKeys = ex.FieldKeys.Select(k => k.Contains('[', StringComparison.Ordinal) ? k : path + k).ToList(), Reason = ex.Reason };
                }

                scopes.Add((applied, occurrence, path));
                survivors[groupId].Add((id, isNew, path));
                foreach (var nested in nestedWrites ?? [])
                {
                    if (nested is null || nested.Occurrences is null || !definitionByKey.TryGetValue(nested.GroupKey ?? string.Empty, out var nestedDefinition) || !parentOfGroup.TryGetValue(nestedDefinition.GroupDefinitionId, out var nestedParent) || nestedParent != groupId)
                    {
                        throw new BusinessException("INVALID_REQUEST", 422, $"'{nested?.GroupKey}' is not a section that repeats inside '{section.Title}'") { Reason = ErrorReason.Of("NOT_A_NESTED_SECTION").Key("groupKey", nested?.GroupKey).Key("parentGroupKey", groupKey) };
                    }

                    if (!childWrites.TryAdd((nestedDefinition.GroupDefinitionId, id), nested))
                    {
                        throw new BusinessException("INVALID_REQUEST", 422, $"repeating section '{nested.GroupKey}' is listed more than once in one entry") { Reason = ErrorReason.Of("REPEATING_SECTION_LISTED_TWICE").Key("groupKey", nested.GroupKey) };
                    }
                }
            }

            if (structureChanged)
            {
                groupChanges.Add(new GroupChange(groupKey, added, removed, reordered, planned.Count));
            }
        }

        // Values of removed occurrences are not carried: they leave the next accepted revision (earlier revisions are untouched).

        // Rule states of the candidate: the top level on top-level values, each occurrence on the top-level values, then the values of its
        // ancestor entries (outermost first, C16-AIR-15: a nested entry's rules may read its parent entries' fields, as in the renderer),
        // then its own.
        var topStates = FormRules.Evaluate(layout, fieldById, top.Wire);
        var scopeByOccurrence = scopes.ToDictionary(s => s.Occurrence.FormRecordGroupId);
        Dictionary<Guid, string> ScopeValues(int index)
        {
            var chain = new Stack<ScopeResult>();
            chain.Push(scopes[index].Result);
            for (var parent = scopes[index].Occurrence.ParentFormRecordGroupId; parent is { } parentId && scopeByOccurrence.TryGetValue(parentId, out var ancestor); parent = ancestor.Occurrence.ParentFormRecordGroupId)
            {
                chain.Push(ancestor.Result);
            }

            var merged = new Dictionary<Guid, string>(top.Wire);
            foreach (var level in chain)
            {
                foreach (var (id, wire) in level.Wire)
                {
                    merged[id] = wire;
                }
            }

            return merged;
        }

        var scopeStates = new List<IReadOnlyDictionary<Guid, FieldRuleState>>(scopes.Count);
        for (var index = 0; index < scopes.Count; index++)
        {
            scopeStates.Add(FormRules.Evaluate(layout, fieldById, ScopeValues(index)));
        }

        // ---- OPT-4G1 (C-222): stored selections that are no longer available (CLAUDE.md §4G historical values and save blocking) ----
        // A carried unavailable option blocks the save only inside the effective editable submission scope or when its field is
        // changed; occurrences of sections no longer placed are outside the scope by definition (carried unchanged above). Checked
        // after the read-only and hidden-by-rule refusals (a change of such a field is refused for that reason first) and before
        // the dependent-dropdown and requiredness refusals.
        void EnforceUnavailableOptions()
        {
            var unavailable = new List<UnavailableOptionReference>();
            EnforceHeldUnavailableOptions(context, top, topStates, unavailable);
            for (var index = 0; index < scopes.Count; index++)
            {
                EnforceHeldUnavailableOptions(context, scopes[index].Result, scopeStates[index], unavailable);
            }

            if (unavailable.Count > 0)
            {
                throw new OptionUnavailableException(unavailable);
            }
        }

        // ---- Read-only (user writes only): the server, not the form, is what keeps the value fixed ----
        if (origin == RecordWriteOrigin.User)
        {
            EnforceReadOnly(context, top);
            foreach (var scope in scopes)
            {
                EnforceReadOnly(context, scope.Result);
            }
        }

        // ---- Rules, requiredness and dependent dropdowns (full scope only) ----
        var cleared = new List<string>();
        if (editableItems is null)
        {
            var missing = new List<string>();
            var dependencyErrors = new List<string>();
            EnforceRules(context, top, top, topStates, null, top.Wire, cleared, missing, dependencyErrors);
            for (var index = 0; index < scopes.Count; index++)
            {
                var (result, occurrence, _) = scopes[index];
                EnforceRules(context, top, result, scopeStates[index], occurrence.GroupDefinitionId, ScopeValues(index), cleared, missing, dependencyErrors);
            }

            EnforceUnavailableOptions();
            if (dependencyErrors.Count > 0)
            {
                throw new BusinessException("DEPENDENT_OPTION_INVALID", 422, "selections not allowed for the chosen parent value: " + string.Join(", ", dependencyErrors)) { FieldKeys = dependencyErrors };
            }

            if (missing.Count > 0)
            {
                throw new BusinessException("VALIDATION_FAILED", 422, "required fields missing: " + string.Join(", ", missing)) { Reason = ErrorReason.Of("REQUIRED_VALUE_MISSING"), FieldKeys = missing };
            }
        }
        else
        {
            EnforceUnavailableOptions();
        }

        // Phase C13 (WP-0 §3.5): the import dry run's side-effect-free validation entry runs every rule above and stops here: the typed
        // plaintext rows are returned unsealed (no key operation) for the item candidate digest and are never written. Every write path
        // keeps protectRows = true, so protection cannot be skipped by a client.
        if (!protectRows)
        {
            return new ApplyResult(top.Rows.Concat(scopes.SelectMany(s => s.Result.Rows)).ToList(), cleared, occurrenceRows, groupChanges);
        }

        // Protection is applied to every surviving row, in order, after validation (so it cannot be skipped by a client).
        var rows = new List<FieldValueRowBase>(top.Rows.Count);
        foreach (var row in top.Rows.Concat(scopes.SelectMany(s => s.Result.Rows)))
        {
            var sealedRow = await FieldValueCodec.ProtectAsync(row, fieldById[row.FieldDefinitionId], optionsById, encryption, cancellationToken).ConfigureAwait(false);
            sealedRow.FormRecordGroupId = row.FormRecordGroupId;
            rows.Add(sealedRow);
        }

        return new ApplyResult(rows, cleared, occurrenceRows, groupChanges);
    }

    private sealed record ScopeContext(
        FormLayout Layout,
        IReadOnlyDictionary<string, FieldDefinition> FieldByKey,
        IReadOnlyDictionary<Guid, FieldDefinition> FieldById,
        IReadOnlyDictionary<Guid, LayoutElement> ElementByField,
        IReadOnlyList<FieldOption> Options,
        IReadOnlyDictionary<Guid, FieldOption> OptionsById,
        DecryptedFieldValues Decrypted,
        IReadOnlySet<Guid>? EditableItems,
        Guid TenantId,
        Guid FormRecordId,
        DateTimeOffset Now,
        Guid ActorUserId,
        RecordWriteOrigin Origin,
        OptionAvailability Availability);

    private sealed class ScopeResult(Guid? groupId, Guid? groupDefinitionId, bool creatingScope, string path)
    {
        public Guid? GroupId { get; } = groupId;

        /// <summary>The repeating group of the scope (null at the top level); fields belong to a scope by this id.</summary>
        public Guid? GroupDefinitionId { get; } = groupDefinitionId;

        public bool CreatingScope { get; } = creatingScope;

        public string Path { get; } = path;

        public List<FieldValueRowBase> Rows { get; } = [];

        public Dictionary<Guid, string> Wire { get; } = [];

        public HashSet<Guid> Changed { get; } = [];

        /// <summary>
        /// OPT-4G1: carried rows whose stored option is no longer available (decided after the rules ran), with the effective status
        /// (Phase C14b: designer deactivation, organization disabling, or a held pair incompatible with its parent).
        /// </summary>
        public List<(Guid FieldDefinitionId, Guid FieldValueItemId, FieldOption Option, CatalogAvailabilityStatus Status)> HeldUnavailable { get; } = [];
    }

    /// <summary>
    /// One scope (the top level, or one occurrence): carries unchanged values, applies supplied ones, adds new ones. Every row
    /// produced carries the scope's occurrence id, so a value can never move between occurrences.
    /// </summary>
    private static ScopeResult ApplyScope(ScopeContext c, List<FieldValueRowBase> currentValues, IReadOnlyDictionary<string, string> values, Guid? groupId, Guid? groupDefinitionId, bool creatingScope, string path)
    {
        var scope = new ScopeResult(groupId, groupDefinitionId, creatingScope, path);
        var options = c.Options;

        // A read-only dropdown with a default receives it on create (and in a new entry) even when the client omitted it: nobody can type it.
        var effective = new Dictionary<string, string>(values, StringComparer.Ordinal);
        if (creatingScope)
        {
            foreach (var element in c.Layout.Elements.Where(e => e is { Kind: LayoutElementKinds.Field, ReadOnly: true, DefaultOptionKeys.Count: > 0 }))
            {
                var field = c.FieldById.GetValueOrDefault(element.FieldDefinitionId!.Value);
                if (field is { FieldDataType: FieldDataTypes.Option } && field.GroupDefinitionId == groupDefinitionId && (!effective.TryGetValue(field.FieldKey, out var given) || given.Length == 0))
                {
                    var activeDefaults = ActiveDefaults(element, field, options, c.Availability);
                    if (activeDefaults.Count > 0)
                    {
                        effective[field.FieldKey] = string.Join(',', activeDefaults);
                    }
                }
            }
        }

        var wireParts = new Dictionary<Guid, List<string>>();
        var existingFieldIds = currentValues.Select(v => v.FieldDefinitionId).ToHashSet();

        // Rows are emitted as validated typed plaintext; ApplyValuesDetailedAsync seals encrypted fields after the rules ran.
        void Emit(FieldDefinition field, FieldValueRowBase typed, string wire)
        {
            typed.FormRecordGroupId = groupId;
            scope.Rows.Add(typed);
            if (!wireParts.TryGetValue(field.FieldDefinitionId, out var parts))
            {
                wireParts[field.FieldDefinitionId] = parts = [];
            }

            parts.Add(wire);
        }

        // An unchanged value is carried forward under the field's current protection (a legacy plaintext value of a field
        // strengthened since the last save is re-sealed here), still validated against the current layout (a tightened rule
        // blocks the save). OPT-4G1 (C-222): a stored option that is no longer available is carried as stored and recorded;
        // it blocks the save only when its field is changed or lies in the effective editable submission scope (CLAUDE.md §4G),
        // which is decided once the candidate's rule states are known (EnforceHeldUnavailableOptions).
        // Phase C14b (IO-11): held values are classified by effective availability (designer and organization), not IsActive alone.
        void Carry(FieldDefinition field, LayoutElement? element, FieldValueRowBase existing, string wire)
        {
            var held = field.FieldDataType == FieldDataTypes.Option
                ? options.FirstOrDefault(o => o.FieldDefinitionId == field.FieldDefinitionId && string.Equals(o.OptionKey, wire, StringComparison.Ordinal) && !c.Availability.IsSelectable(o))
                : null;
            if (held is null)
            {
                Emit(field, FieldValueCodec.CreateRow(field, element, options, wire, c.TenantId, c.FormRecordId, existing.FieldValueItemId, existing.CreatedOn, existing.CreatedByUserId, c.Availability), wire);
                return;
            }

            scope.HeldUnavailable.Add((field.FieldDefinitionId, existing.FieldValueItemId, held, c.Availability.StatusOf(held)));
            Emit(field, FieldValueCodec.CreateStoredRow(field, element, options, wire, c.TenantId, c.FormRecordId, existing.FieldValueItemId, existing.CreatedOn, existing.CreatedByUserId), wire);
        }

        foreach (var group in currentValues.GroupBy(v => v.FieldDefinitionId))
        {
            var field = c.FieldById.GetValueOrDefault(group.Key);
            if (field is null)
            {
                continue; // field retired from the definition entirely; value no longer carried (never for Stage B data)
            }

            var element = c.ElementByField.GetValueOrDefault(field.FieldDefinitionId);
            var rows = group.ToList();
            // Carry-forward re-creates the row under the field's *current* protection: a field strengthened to encryption
            // since the last save rewrites its legacy plaintext as ciphertext here (the audited migration's backfill step).
            var currentWires = rows.Select(r => FieldValueCodec.Format(r, c.OptionsById, c.Decrypted)).ToList();
            var hasNew = values.TryGetValue(field.FieldKey, out var wire);

            if (FieldValueCodec.IsMultiSelect(field))
            {
                var currentKeys = currentWires.ToHashSet(StringComparer.Ordinal);
                var newKeys = hasNew ? FormRules.SplitSelection(wire!) : currentKeys.ToList();
                var itemByKey = rows.Zip(currentWires).GroupBy(p => p.Second, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().First, StringComparer.Ordinal);
                if (hasNew && !currentKeys.SetEquals(newKeys))
                {
                    scope.Changed.Add(field.FieldDefinitionId);
                    if (c.EditableItems is not null)
                    {
                        throw new BusinessException("FORBIDDEN", 403, $"changing the selection of '{field.FieldKey}' requires record ownership");
                    }
                }

                foreach (var key in newKeys)
                {
                    var existing = itemByKey.GetValueOrDefault(key);
                    if (existing is not null)
                    {
                        Carry(field, element, existing, key);
                        continue;
                    }

                    Emit(field, FieldValueCodec.CreateRow(field, element, options, key, c.TenantId, c.FormRecordId, Guid.CreateVersion7(), c.Now, c.ActorUserId, c.Availability), key);
                }

                continue;
            }

            var current = rows[0];
            var currentWire = currentWires[0];
            if (!hasNew)
            {
                Carry(field, element, current, currentWire);
                continue;
            }

            if (string.Equals(wire, currentWire, StringComparison.Ordinal))
            {
                Carry(field, element, current, wire!);
                continue;
            }

            if (c.EditableItems is not null && !c.EditableItems.Contains(current.FieldValueItemId))
            {
                throw new BusinessException("FORBIDDEN", 403, $"field '{field.FieldKey}' is outside the caller's edit scope");
            }

            scope.Changed.Add(field.FieldDefinitionId);
            if (wire!.Length == 0)
            {
                if (c.EditableItems is not null)
                {
                    throw new BusinessException("FORBIDDEN", 403, "clearing items requires record ownership");
                }

                continue; // explicit clear: missing value means no row (CLAUDE.md §2.4)
            }

            Emit(field, FieldValueCodec.CreateRow(field, element, options, wire, c.TenantId, c.FormRecordId, current.FieldValueItemId, c.Now, c.ActorUserId, c.Availability), wire);
        }

        foreach (var (key, wire) in effective.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            var field = c.FieldByKey[key];
            if (existingFieldIds.Contains(field.FieldDefinitionId) || wire.Length == 0)
            {
                continue;
            }

            if (c.EditableItems is not null)
            {
                throw new BusinessException("FORBIDDEN", 403, "adding items requires record ownership");
            }

            scope.Changed.Add(field.FieldDefinitionId);
            var element = c.ElementByField.GetValueOrDefault(field.FieldDefinitionId);
            if (FieldValueCodec.IsMultiSelect(field))
            {
                foreach (var typed in FieldValueCodec.CreateSelectionRows(field, element, options, FormRules.SplitSelection(wire), c.TenantId, c.FormRecordId, c.Now, c.ActorUserId, availability: c.Availability))
                {
                    Emit(field, typed, FieldValueCodec.Format(typed, c.OptionsById));
                }

                continue;
            }

            Emit(field, FieldValueCodec.CreateRow(field, element, options, wire, c.TenantId, c.FormRecordId, Guid.CreateVersion7(), c.Now, c.ActorUserId, c.Availability), wire);
        }

        foreach (var (id, parts) in wireParts)
        {
            scope.Wire[id] = FieldValueCodec.IsMultiSelect(c.FieldById[id]) ? CanonicalSelection(c.FieldById[id], parts, options) : parts[0];
        }

        return scope;
    }

    private static void EnforceReadOnly(ScopeContext c, ScopeResult scope)
    {
        foreach (var element in c.Layout.Elements.Where(e => e is { Kind: LayoutElementKinds.Field, ReadOnly: true }))
        {
            var field = c.FieldById.GetValueOrDefault(element.FieldDefinitionId!.Value);
            if (field is null || field.GroupDefinitionId != scope.GroupDefinitionId || !scope.Changed.Contains(field.FieldDefinitionId))
            {
                continue;
            }

            var equalsDefault = scope.CreatingScope && element.DefaultOptionKeys is { Count: > 0 }
                                && string.Equals(scope.Wire.GetValueOrDefault(field.FieldDefinitionId) ?? string.Empty, CanonicalSelection(field, ActiveDefaults(element, field, c.Options, c.Availability), c.Options), StringComparison.Ordinal);
            if (!equalsDefault)
            {
                throw new BusinessException("FIELD_READ_ONLY", 403, $"field '{scope.Path}{field.FieldKey}' is read-only and cannot be changed") { FieldKeys = [scope.Path + field.FieldKey] };
            }
        }
    }

    /// <summary>
    /// OPT-4G1 (C-222), CLAUDE.md §4G: a stored selection that is no longer available stays stored and visible; the save is
    /// refused while it remains in the <b>effective editable submission scope</b>, or when its field is changed (an edit never
    /// keeps or re-selects it). The scope is deterministic and equals the record form's own notion of an editable field
    /// (<c>recordModel.ts</c> <c>layoutValues</c>): the field is placed in the edit layout (a field or a repeating section no
    /// longer placed is outside it), shown in the form, not read-only for a user write, visible under the candidate's rules,
    /// and, for an item-scoped write, one of the caller's editable items. Values outside the scope are carried unchanged and
    /// never make the record uneditable; a refusal names only fields inside the scope, which the caller can read.
    /// </summary>
    private static void EnforceHeldUnavailableOptions(ScopeContext c, ScopeResult scope, IReadOnlyDictionary<Guid, FieldRuleState> states, List<UnavailableOptionReference> unavailable)
    {
        foreach (var (fieldId, itemId, option, status) in scope.HeldUnavailable)
        {
            if (scope.Changed.Contains(fieldId) || InEditableSubmissionScope(c, fieldId, itemId, states))
            {
                unavailable.Add(UnavailableOptionReference.For(scope.Path + c.FieldById[fieldId].FieldKey, option, status));
            }
        }
    }

    private static bool InEditableSubmissionScope(ScopeContext c, Guid fieldId, Guid itemId, IReadOnlyDictionary<Guid, FieldRuleState> states) =>
        c.ElementByField.TryGetValue(fieldId, out var element)
        && element.ShowInForm
        && !(element.ReadOnly && c.Origin == RecordWriteOrigin.User)
        && (!states.TryGetValue(fieldId, out var state) || state.Visible)
        && (c.EditableItems is null || c.EditableItems.Contains(itemId));

    private static void EnforceRules(ScopeContext c, ScopeResult top, ScopeResult scope, IReadOnlyDictionary<Guid, FieldRuleState> states, Guid? groupId, IReadOnlyDictionary<Guid, string> readable, List<string> cleared, List<string> missing, List<string> dependencyErrors)
    {
        foreach (var element in c.Layout.Elements.Where(e => e.Kind == LayoutElementKinds.Field && e.FieldDefinitionId is { } id && c.FieldById.TryGetValue(id, out var f) && f.GroupDefinitionId == groupId))
        {
            var field = c.FieldById[element.FieldDefinitionId!.Value];
            var state = states[field.FieldDefinitionId];
            var present = scope.Wire.TryGetValue(field.FieldDefinitionId, out var held) && held.Length > 0;
            if (!state.Visible)
            {
                if (scope.Changed.Contains(field.FieldDefinitionId) && c.Origin == RecordWriteOrigin.User)
                {
                    throw new BusinessException("FIELD_HIDDEN_BY_RULE", 422, $"field '{scope.Path}{field.FieldKey}' is hidden by a rule and cannot be changed") { FieldKeys = [scope.Path + field.FieldKey] };
                }

                if (element.ClearWhenHidden && present)
                {
                    scope.Rows.RemoveAll(r => r.FieldDefinitionId == field.FieldDefinitionId);
                    scope.Wire.Remove(field.FieldDefinitionId);
                    cleared.Add(scope.Path + field.FieldKey);
                }

                continue;
            }

            if (state.Required && !present)
            {
                missing.Add(scope.Path + field.FieldKey);
                continue;
            }

            // Dependent dropdown: the stored selection must be allowed by the parent's selection (never cleared silently).
            if (present && element.OptionFilter is { } filter)
            {
                var parentWire = readable.GetValueOrDefault(filter.ParentFieldDefinitionId) ?? string.Empty;
                if (FormRules.DependentOptionViolation(filter, field, held!, parentWire) is not null)
                {
                    dependencyErrors.Add(scope.Path + field.FieldKey);
                }
            }

            if (present && element.OptionDependency is { } dependency)
            {
                EnforceRelationalDependency(c, top, scope, field, dependency, held!, readable, dependencyErrors);
            }
        }
    }

    /// <summary>
    /// Phase C14b (WP-0 §3.4, OD-C14b-3 A): a relational dependent selection must be a child, in the effective list dependencies (global
    /// plus the organization's own, minus unavailable items), of the list item of the parent's stored option; the parent is in the same
    /// entry or at the top level (m10). A new or changed pair (the child or the parent changed) is refused with DEPENDENT_OPTION_INVALID;
    /// a held historical pair is preserved and blocks only inside the effective editable submission scope (ORGANIZATION_OPTION_DISABLED,
    /// cause INCOMPATIBLE_WITH_PARENT). The server never clears either value.
    /// </summary>
    private static void EnforceRelationalDependency(ScopeContext c, ScopeResult top, ScopeResult scope, FieldDefinition field, LayoutOptionDependency dependency, string held, IReadOnlyDictionary<Guid, string> readable, List<string> dependencyErrors)
    {
        var parentId = dependency.ParentFieldDefinitionId;
        var parentWire = readable.GetValueOrDefault(parentId) ?? string.Empty;
        var parentOption = c.Options.FirstOrDefault(o => o.FieldDefinitionId == parentId && string.Equals(o.OptionKey, parentWire, StringComparison.Ordinal));
        var parentChanged = top.Changed.Contains(parentId) || scope.Changed.Contains(parentId);
        foreach (var key in FieldValueCodec.IsMultiSelect(field) ? FormRules.SplitSelection(held) : [held])
        {
            var childOption = c.Options.FirstOrDefault(o => o.FieldDefinitionId == field.FieldDefinitionId && string.Equals(o.OptionKey, key, StringComparison.Ordinal));
            if (childOption is null || c.Availability.IsCompatibleWithParent(childOption, parentOption))
            {
                continue;
            }

            if (scope.Changed.Contains(field.FieldDefinitionId) || parentChanged)
            {
                dependencyErrors.Add(scope.Path + field.FieldKey);
                return;
            }

            if (!scope.HeldUnavailable.Any(h => h.FieldDefinitionId == field.FieldDefinitionId && h.Option.FieldOptionId == childOption.FieldOptionId))
            {
                var itemId = scope.Rows.FirstOrDefault(r => r.FieldDefinitionId == field.FieldDefinitionId)?.FieldValueItemId ?? Guid.Empty;
                scope.HeldUnavailable.Add((field.FieldDefinitionId, itemId, childOption, CatalogAvailabilityStatus.IncompatibleWithParent));
            }
        }
    }

    /// <summary>Defaults that are effectively available now (Phase C14b: an organization-disabled default is never applied).</summary>
    private static List<string> ActiveDefaults(LayoutElement element, FieldDefinition field, IReadOnlyList<FieldOption> options, OptionAvailability availability) =>
        (element.DefaultOptionKeys ?? []).Where(k => options.Any(o => o.FieldDefinitionId == field.FieldDefinitionId && o.OptionKey == k && availability.IsSelectable(o))).ToList();

    private static string CanonicalSelection(FieldDefinition field, List<string> keys, IReadOnlyList<FieldOption> options)
    {
        if (!FieldValueCodec.IsMultiSelect(field))
        {
            return keys.Count > 0 ? keys[0] : string.Empty;
        }

        var order = options.Where(o => o.FieldDefinitionId == field.FieldDefinitionId).ToDictionary(o => o.OptionKey, o => o.OptionSortOrder, StringComparer.Ordinal);
        return string.Join(',', keys.Distinct(StringComparer.Ordinal).OrderBy(k => order.GetValueOrDefault(k, int.MaxValue)).ThenBy(k => k, StringComparer.Ordinal));
    }
}

/// <summary>Who is writing: ordinary users are bound by read-only and hidden-field rules; explicitly authorized system operations (e.g. a governed import) are not bound by read-only.</summary>
public enum RecordWriteOrigin
{
    User,
    System,
}
