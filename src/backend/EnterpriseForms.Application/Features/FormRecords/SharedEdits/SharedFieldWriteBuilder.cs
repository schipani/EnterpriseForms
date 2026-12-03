using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Features.Documents.UploadSessions;
using EnterpriseForms.Application.Features.FormDefinitions.Layout;
using EnterpriseForms.Application.Features.FormRecords.Projection;
using EnterpriseForms.Application.Features.FormRecords.Staging;
using EnterpriseForms.Application.Features.FormRecords.Values;
using EnterpriseForms.Contracts.Features;
using EnterpriseForms.Domain.Features.Documents;
using EnterpriseForms.Domain.Features.FormDefinitions;
using EnterpriseForms.Domain.Features.FormRecords;
using EnterpriseForms.Domain.Features.Organizations;

namespace EnterpriseForms.Application.Features.FormRecords.SharedEdits;

/// <summary>
/// Phase C5 share-editor write (decisions D2, D3, D6, D9, D15; resolves C5-F2/F3/F4 on the business side). The candidate
/// is the verified current snapshot copied verbatim — header, every value row (sealed ciphertext byte-for-byte, never
/// decrypted), every repeating entry and every document version, each keeping its signed schema version — with exactly
/// the edited items replaced under their stable item ids. Nothing outside the editor's read scope is decrypted. Every
/// supplied key outside the editor's editable projection is refused with one indistinguishable response. The Authority
/// re-decides all of this independently from the canonical bytes; this class is defense in depth, not the boundary.
/// </summary>
public static class SharedFieldWriteBuilder
{
    public const string NotEditableCode = "FIELD_NOT_EDITABLE";
    public const string NotEditableMessage = "this field cannot be changed with your access";

    public sealed record Result(FormRecordRevision Header, List<ISignedContentRow> Rows, List<FieldValueRowBase> EditedRows, IReadOnlyList<string> EditedFieldKeys);

    /// <param name="availability">Phase C14b: the organization's effective option availability (null = designer deactivation only, fixtures).</param>
    public static async Task<Result> BuildAsync(VerifiedRecord verified, IReadOnlyDictionary<string, string> values, IReadOnlyList<RecordGroupValuesRequest>? groups, Guid tenantId, Guid formRecordId, DateTimeOffset now, Guid actorUserId, CancellationToken cancellationToken, OptionAvailability? availability = null)
    {
        ArgumentNullException.ThrowIfNull(verified);
        ArgumentNullException.ThrowIfNull(values);
        availability ??= OptionAvailability.DesignerOnly;
        if (groups is { Count: > 0 })
        {
            throw NotEditable(null); // repeating entries are owner-only in V1 (C-17, D2)
        }

        var fieldsById = verified.FieldsById;
        var readable = ReadableRows(verified);
        var editableItems = (verified.Verification.EditableItems ?? []).Select(i => i.ItemId).ToHashSet();
        var access = SharedFieldEligibility.Compute(verified.Layout, fieldsById, readable, editableItems);
        var accessByKey = access.Values.ToDictionary(a => a.Field.FieldKey, StringComparer.Ordinal);

        // D9 / C5-F3: every supplied key is checked before any per-field validation; unknown, unshared, read-only and
        // otherwise ineligible keys get the same response, so the endpoint reveals nothing about the form's other fields.
        foreach (var key in values.Keys.OrderBy(k => k, StringComparer.Ordinal))
        {
            if (!accessByKey.TryGetValue(key, out var candidateAccess) || !candidateAccess.Editable)
            {
                throw NotEditable(key);
            }
        }

        var readableWire = new Dictionary<Guid, string>();
        async Task<string> ReadAsync(Guid fieldId)
        {
            // Decrypts only rows the editor is authorized to read, and only when needed (inputs of rules R1/R2 and the edited fields themselves).
            if (!readableWire.TryGetValue(fieldId, out var wire))
            {
                var rows = readable.Where(r => r.FieldDefinitionId == fieldId && r.FormRecordGroupId is null).ToList();
                var decrypted = await DecryptedFieldValues.DecryptAsync(verified.Encryption, rows, cancellationToken).ConfigureAwait(false);
                wire = rows.Count == 0 ? string.Empty : FieldValueCodec.FormatField(fieldsById[fieldId], rows, verified.OptionsById, decrypted);
                readableWire[fieldId] = wire;
            }

            return wire;
        }

        // Phase C14b (§3.7.3): validation needs verified, current catalogue heads (only after every key passed the indistinguishable check).
        availability.RequireCurrent(OptionAvailability.RecordFenceHeads(verified.Layout, verified.Fields));
        var edited = new Dictionary<Guid, FieldValueRowBase>();
        var editedKeys = new List<string>();
        var after = new Dictionary<Guid, string>();
        foreach (var (key, wire) in values.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            var fieldAccess = accessByKey[key];
            var field = fieldAccess.Field;
            if (wire is null || wire.Length > 4000)
            {
                throw new BusinessException("INVALID_REQUEST", 422, "values must be at most 4000 characters") { Reason = ErrorReason.Of("VALUE_TOO_LONG").Key("fieldKey", key).Number("maxLength", 4000), FieldKeys = [key] };
            }

            if (wire.Length == 0)
            {
                throw new BusinessException("CLEAR_NOT_PERMITTED", 422, "a shared value can be changed but not cleared; ask the record owner") { FieldKeys = [key] };
            }

            if (string.Equals(wire, await ReadAsync(field.FieldDefinitionId).ConfigureAwait(false), StringComparison.Ordinal))
            {
                continue; // unchanged value: carried verbatim, not re-encrypted
            }

            var current = fieldAccess.CurrentRow;
            var typed = FieldValueCodec.CreateRow(field, fieldAccess.Element, verified.Options, wire, tenantId, formRecordId, current.FieldValueItemId, now, actorUserId, availability);
            var protectedRow = await FieldValueCodec.ProtectAsync(typed, field, verified.OptionsById, verified.Encryption, cancellationToken).ConfigureAwait(false);
            if (protectedRow.EntityKind != current.EntityKind)
            {
                throw new BusinessException("FIELD_PROTECTION_MIGRATION_PENDING", 409, "this field's protection is being changed; try again later") { FieldKeys = [key] };
            }

            protectedRow.FormRecordGroupId = null;
            edited[current.FieldValueItemId] = protectedRow;
            editedKeys.Add(key);
            after[field.FieldDefinitionId] = FieldValueCodec.Format(typed, verified.OptionsById);
        }

        if (edited.Count == 0)
        {
            throw new BusinessException("NO_CHANGE", 422, "nothing to change: every supplied value equals the stored value");
        }

        await EnforceRulesAsync(verified, access, edited, after, ReadAsync, availability).ConfigureAwait(false);
        await EnforceHeldUnavailableOptionsAsync(verified, access, edited, after, ReadAsync, availability).ConfigureAwait(false);

        // Candidate: verbatim copies (new physical row ids, same signed schema version) + the edited rows.
        var header = CandidateBuilder.CloneHeader(verified.Header);
        header.RowSignatureSchemaVersion = verified.Header.RowSignatureSchemaVersion;
        var rows = new List<ISignedContentRow>(verified.AllRows.Count);
        foreach (var row in verified.AllRows)
        {
            rows.Add(row switch
            {
                FieldValueRowBase value when edited.TryGetValue(value.FieldValueItemId, out var replacement) && value.FormRecordGroupId is null => replacement,
                FieldValueRowBase value => KeepSchema(UploadSessionHandlers.CloneValue(value), value),
                FormRecordGroupRevision occurrence => KeepSchema(CandidateBuilder.CloneOccurrence(occurrence), occurrence),
                FileAttachmentVersion attachment => KeepSchema(CandidateBuilder.CloneAttachment(attachment), attachment),
                _ => throw new InvalidOperationException("unsupported signed row type " + row.GetType().Name), // fail closed
            });
        }

        CandidateBuilder.EnsureWithinCeiling(rows.Count + 1);
        return new Result(header, rows, edited.Values.ToList(), editedKeys);
    }

    /// <summary>Top-level value rows the Authority reported readable for this editor (D7), from the verified snapshot.</summary>
    public static List<FieldValueRowBase> ReadableRows(VerifiedRecord verified)
    {
        ArgumentNullException.ThrowIfNull(verified);
        var readableKeys = (verified.Verification.ReadableItems ?? []).Select(i => ((byte)i.ItemKind, i.ItemId)).ToHashSet();
        return verified.AllRows.OfType<FieldValueRowBase>().Where(r => r.FormRecordGroupId is null && readableKeys.Contains((r.ItemKindCode, r.ItemId))).ToList();
    }

    /// <summary>R1/R2 evaluated over readable values only (the static eligibility guarantees every input is readable).</summary>
    private static async Task EnforceRulesAsync(VerifiedRecord verified, IReadOnlyDictionary<Guid, SharedFieldAccess> access, Dictionary<Guid, FieldValueRowBase> edited, Dictionary<Guid, string> after, Func<Guid, Task<string>> read, OptionAvailability availability)
    {
        var fieldsById = verified.FieldsById;
        var elements = verified.Layout.Elements.Where(e => e.Kind == LayoutElementKinds.Field && e.FieldDefinitionId is not null).GroupBy(e => e.FieldDefinitionId!.Value).ToDictionary(g => g.Key, g => g.First());
        var editedFields = edited.Values.Select(r => r.FieldDefinitionId).ToHashSet();
        var involved = new HashSet<Guid>(editedFields);
        foreach (var fieldId in editedFields)
        {
            involved.UnionWith(SharedFieldEligibility.Closure(fieldId, elements));
            foreach (var (dependent, _) in elements.Where(e => SharedFieldEligibility.Closure(e.Key, elements).Contains(fieldId)))
            {
                involved.Add(dependent);
                involved.UnionWith(SharedFieldEligibility.Closure(dependent, elements));
            }
        }

        var wires = new Dictionary<Guid, string>();
        foreach (var fieldId in involved.Where(access.ContainsKey))
        {
            wires[fieldId] = after.TryGetValue(fieldId, out var changed) ? changed : await read(fieldId).ConfigureAwait(false);
        }

        var states = FormRules.Evaluate(verified.Layout, fieldsById, wires);
        foreach (var fieldId in editedFields)
        {
            var key = fieldsById[fieldId].FieldKey;
            if (states.TryGetValue(fieldId, out var state) && !state.Visible)
            {
                throw new BusinessException("FIELD_HIDDEN_BY_RULE", 422, $"field '{key}' is hidden by a rule and cannot be changed") { FieldKeys = [key] };
            }

            if (elements.GetValueOrDefault(fieldId)?.OptionFilter is { } filter && FormRules.DependentOptionViolation(filter, fieldsById[fieldId], wires.GetValueOrDefault(fieldId) ?? string.Empty, wires.GetValueOrDefault(filter.ParentFieldDefinitionId) ?? string.Empty) is not null)
            {
                throw new BusinessException("DEPENDENT_OPTION_INVALID", 422, $"the selection of '{key}' is not allowed for the chosen parent value") { FieldKeys = [key] };
            }

            // Phase C14b (§3.4): a relational dependent selection; its parent is in the eligibility closure, so it is readable (never hidden).
            if (elements.GetValueOrDefault(fieldId)?.OptionDependency is { } dependency && !RelationallyCompatible(verified, availability, fieldId, wires.GetValueOrDefault(fieldId) ?? string.Empty, wires.GetValueOrDefault(dependency.ParentFieldDefinitionId) ?? string.Empty))
            {
                throw new BusinessException("DEPENDENT_OPTION_INVALID", 422, $"the selection of '{key}' is not allowed for the chosen parent value") { FieldKeys = [key] };
            }

            foreach (var (dependent, element) in elements.Where(e => e.Key != fieldId && SharedFieldEligibility.Closure(e.Key, elements).Contains(fieldId)))
            {
                var present = wires.GetValueOrDefault(dependent) is { Length: > 0 };
                var dependentState = states.GetValueOrDefault(dependent);
                var violation = dependentState is null
                    || (!dependentState.Visible && element.ClearWhenHidden && present)
                    || (dependentState.Required && !present)
                    || (present && element.OptionFilter is { } childFilter && FormRules.DependentOptionViolation(childFilter, fieldsById[dependent], wires[dependent], wires.GetValueOrDefault(childFilter.ParentFieldDefinitionId) ?? string.Empty) is not null)
                    || (present && element.OptionDependency is { } childDependency && childDependency.ParentFieldDefinitionId == fieldId
                        && !RelationallyCompatible(verified, availability, dependent, wires[dependent], wires.GetValueOrDefault(fieldId) ?? string.Empty));
                if (violation)
                {
                    // Generic: the editor can read every input here, but the refusal never describes other fields.
                    throw new BusinessException("CHANGE_AFFECTS_OTHER_FIELDS", 422, "this change affects fields you cannot change; ask the record owner") { FieldKeys = [key] };
                }
            }
        }
    }

    /// <summary>
    /// OPT-4G1 (C-222), CLAUDE.md §4G and C-06: the owner write path refuses a save that still contains a no-longer-available
    /// option in its effective editable submission scope, even when only another field changed; the share-editor path applies
    /// the same rule to its own scope. That scope is the editor's editable fields (each one readable by the editor; multi-selects
    /// are never editable here) that are shown in the form and visible under the rules after this change. Visibility is
    /// evaluated from the field's rule inputs, which eligibility rule R1 guarantees the editor can read, so nothing outside the
    /// editor's read scope is decrypted and fields the editor cannot read or change never produce a refusal. Edited fields were
    /// already validated against the active catalog when their new value was encoded.
    /// </summary>
    private static async Task EnforceHeldUnavailableOptionsAsync(VerifiedRecord verified, IReadOnlyDictionary<Guid, SharedFieldAccess> access, Dictionary<Guid, FieldValueRowBase> edited, Dictionary<Guid, string> after, Func<Guid, Task<string>> read, OptionAvailability availability)
    {
        var fieldsById = verified.FieldsById;
        var elements = verified.Layout.Elements.Where(e => e.Kind == LayoutElementKinds.Field && e.FieldDefinitionId is not null).GroupBy(e => e.FieldDefinitionId!.Value).ToDictionary(g => g.Key, g => g.First());
        var editedFields = edited.Values.Select(r => r.FieldDefinitionId).ToHashSet();
        var unavailable = new List<UnavailableOptionReference>();
        foreach (var candidate in access.Values.Where(a => a.Editable && a.Element is { ShowInForm: true } && a.Field.FieldDataType == FieldDataTypes.Option && !editedFields.Contains(a.Field.FieldDefinitionId)).OrderBy(a => a.Field.FieldKey, StringComparer.Ordinal))
        {
            var fieldId = candidate.Field.FieldDefinitionId;
            FieldOption? stored;
            if (candidate.CurrentRow is FieldOptionValue plain)
            {
                stored = verified.OptionsById.GetValueOrDefault(plain.FieldOptionId);
            }
            else
            {
                var storedKey = await read(fieldId).ConfigureAwait(false); // an encrypted selection the editor can read
                stored = verified.Options.FirstOrDefault(o => o.FieldDefinitionId == fieldId && string.Equals(o.OptionKey, storedKey, StringComparison.Ordinal));
            }

            if (stored is null)
            {
                continue;
            }

            // Phase C14b: effective availability (designer and organization); a held relational pair whose parent (readable: closure) no
            // longer allows it is unavailable with cause INCOMPATIBLE_WITH_PARENT. Only these causes are ever reported, for this field only.
            var status = availability.StatusOf(stored);
            var wires = new Dictionary<Guid, string>();
            foreach (var input in SharedFieldEligibility.Closure(fieldId, elements).Where(access.ContainsKey))
            {
                wires[input] = after.TryGetValue(input, out var changed) ? changed : await read(input).ConfigureAwait(false);
            }

            if (status == CatalogAvailabilityStatus.Available && candidate.Element?.OptionDependency is { } dependency && access.ContainsKey(dependency.ParentFieldDefinitionId)
                && !RelationallyCompatible(verified, availability, fieldId, stored.OptionKey, wires.GetValueOrDefault(dependency.ParentFieldDefinitionId) ?? string.Empty))
            {
                status = CatalogAvailabilityStatus.IncompatibleWithParent;
            }

            if (status == CatalogAvailabilityStatus.Available)
            {
                continue;
            }

            if (FormRules.Evaluate(verified.Layout, fieldsById, wires).TryGetValue(fieldId, out var state) && !state.Visible)
            {
                continue; // hidden by a rule after this change: outside the editable scope, carried unchanged
            }

            unavailable.Add(UnavailableOptionReference.For(candidate.Field.FieldKey, stored, status));
        }

        if (unavailable.Count > 0)
        {
            throw new OptionUnavailableException(unavailable);
        }
    }

    /// <summary>Phase C14b (§3.4): whether the child selection is allowed for the parent's selection by the effective list dependencies.</summary>
    private static bool RelationallyCompatible(VerifiedRecord verified, OptionAvailability availability, Guid childFieldId, string childWire, string parentWire)
    {
        if (childWire.Length == 0)
        {
            return true;
        }

        var parentFieldId = verified.Layout.Elements.First(e => e.FieldDefinitionId == childFieldId).OptionDependency!.ParentFieldDefinitionId;
        var parent = verified.Options.FirstOrDefault(o => o.FieldDefinitionId == parentFieldId && string.Equals(o.OptionKey, parentWire, StringComparison.Ordinal));
        return FormRules.SplitSelection(childWire).All(key => verified.Options.FirstOrDefault(o => o.FieldDefinitionId == childFieldId && string.Equals(o.OptionKey, key, StringComparison.Ordinal)) is { } child
            && availability.IsCompatibleWithParent(child, parent));
    }

    private static T KeepSchema<T>(T copy, ISignedContentRow source)
        where T : ISignedContentRow
    {
        copy.RowSignatureSchemaVersion = source.RowSignatureSchemaVersion;
        return copy;
    }

    private static BusinessException NotEditable(string? key) => new(NotEditableCode, 403, NotEditableMessage) { FieldKeys = key is null ? [] : [key] };
}
