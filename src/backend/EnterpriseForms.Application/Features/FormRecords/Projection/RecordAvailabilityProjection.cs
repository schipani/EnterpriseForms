using EnterpriseForms.Application.Features.FormRecords.Values;
using EnterpriseForms.Contracts.Features;
using EnterpriseForms.Domain.Features.FormDefinitions;
using EnterpriseForms.Domain.Features.Organizations;

namespace EnterpriseForms.Application.Features.FormRecords.Projection;

/// <summary>
/// Phase C14b (WP-0 §3.6 "Availability in projections", §4G "explicit disabled/invalid status", m3, M4): annotates the option values a
/// verified read releases with their current availability. Only values already in the caller's projection are annotated — nothing is
/// added, no hidden field is consulted beyond what the projection releases, and stored values are never changed.
/// <list type="bullet">
/// <item><c>DeactivatedByDesigner</c> / <c>DisabledByOrganization</c>: the option's effective availability (designer, <c>FIELD_OPTION</c>
/// overlay, <c>LIST_OPTION</c> policy of its list item).</item>
/// <item><c>IncompatibleWithParent</c>: emitted only when the field's <c>optionDependency</c> parent field is itself inside the caller's
/// projection (M4); otherwise no incompatibility status is emitted, so a status never reveals a hidden parent value.</item>
/// <item>A type whose head could not be verified gets no status at all (never <c>Available</c>) and is listed in
/// <c>catalogIntegrityUnverifiedTypes</c> (m3).</item>
/// </list>
/// </summary>
public static class RecordAvailabilityProjection
{
    public static List<FieldValueResponse> Annotate(VerifiedRecord verified, IReadOnlyList<FieldValueResponse> values, OptionAvailability availability)
    {
        ArgumentNullException.ThrowIfNull(verified);
        ArgumentNullException.ThrowIfNull(values);
        ArgumentNullException.ThrowIfNull(availability);
        var optionTypesReadable = availability.IsReadable(CatalogTypeKeys.FieldOption) && availability.IsReadable(CatalogTypeKeys.ListOption);
        var dependenciesReadable = availability.IsReadable(CatalogHeadKeys.ListDependency);
        var fields = verified.FieldsById;
        var dependencies = verified.Layout.Elements.Where(e => e.FieldDefinitionId is not null && e.OptionDependency is not null)
            .GroupBy(e => e.FieldDefinitionId!.Value).ToDictionary(g => g.Key, g => g.First().OptionDependency!.ParentFieldDefinitionId);
        // The caller's projection: every field of a complete read; the released fields of a partial (share-scoped) read.
        var projectedFields = verified.IsComplete ? fields.Keys.ToHashSet() : values.Select(v => v.FieldDefinitionId).ToHashSet();

        FieldOption? OptionOf(Guid fieldId, string key) =>
            verified.Options.FirstOrDefault(o => o.FieldDefinitionId == fieldId && string.Equals(o.OptionKey, key, StringComparison.Ordinal));

        var result = new List<FieldValueResponse>(values.Count);
        foreach (var value in values)
        {
            if (!fields.TryGetValue(value.FieldDefinitionId, out var field) || field.FieldDataType != FieldDataTypes.Option || OptionOf(field.FieldDefinitionId, value.StringValue) is not { } option)
            {
                result.Add(value);
                continue;
            }

            var dependent = dependencies.TryGetValue(field.FieldDefinitionId, out var parentFieldId);
            if (!optionTypesReadable || (dependent && !dependenciesReadable))
            {
                result.Add(value with { AvailabilityStatus = null }); // m3: never Available for an unverified type
                continue;
            }

            var status = availability.StatusOf(option);
            if (status == CatalogAvailabilityStatus.Available && dependent && projectedFields.Contains(parentFieldId))
            {
                // The parent's stored value in the same entry, or at the top level (m10); a projected parent without a value allows nothing.
                var parentWire = values.FirstOrDefault(v => v.FieldDefinitionId == parentFieldId && v.FormRecordGroupId == value.FormRecordGroupId)?.StringValue
                                 ?? values.FirstOrDefault(v => v.FieldDefinitionId == parentFieldId && v.FormRecordGroupId is null)?.StringValue;
                if (!availability.IsCompatibleWithParent(option, parentWire is null ? null : OptionOf(parentFieldId, parentWire)))
                {
                    status = CatalogAvailabilityStatus.IncompatibleWithParent;
                }
            }

            result.Add(value with { AvailabilityStatus = Wire(status) });
        }

        return result;
    }

    /// <summary>The catalogue types whose availability this read could not report (m3), for a projection that holds option values.</summary>
    public static IReadOnlyList<string> UnverifiedTypes(VerifiedRecord verified, OptionAvailability availability)
    {
        ArgumentNullException.ThrowIfNull(verified);
        ArgumentNullException.ThrowIfNull(availability);
        if (!verified.Fields.Any(f => f.FieldDataType == FieldDataTypes.Option))
        {
            return [];
        }

        return verified.Layout.Elements.Any(e => e.OptionDependency is not null)
            ? availability.UnverifiedTypes(CatalogTypeKeys.FieldOption, CatalogTypeKeys.ListOption, CatalogHeadKeys.ListDependency)
            : availability.UnverifiedTypes(CatalogTypeKeys.FieldOption, CatalogTypeKeys.ListOption);
    }

    /// <summary>
    /// One option of a field inside the caller's projection with its current availability (status and cause), or without either when the
    /// option heads could not be verified (m3) or no organization availability applies (fixtures).
    /// </summary>
    public static FieldOptionResponse Option(FieldOption option, OptionAvailability availability)
    {
        ArgumentNullException.ThrowIfNull(option);
        ArgumentNullException.ThrowIfNull(availability);
        var response = new FieldOptionResponse(option.FieldOptionId, option.OptionKey, option.OptionDisplayText, option.OptionSortOrder, option.IsActive);
        if (!availability.IsOrganizationScoped || !availability.IsReadable(CatalogTypeKeys.FieldOption) || !availability.IsReadable(CatalogTypeKeys.ListOption))
        {
            return response;
        }

        var status = availability.StatusOf(option);
        return response with { AvailabilityStatus = Wire(status), UnavailableCause = status == CatalogAvailabilityStatus.Available ? null : OptionUnavailableCauseCodes.Of(status) };
    }

    /// <summary>The wire value of a status (<c>OptionAvailabilityStatuses</c>).</summary>
    public static string Wire(CatalogAvailabilityStatus status) => status switch
    {
        CatalogAvailabilityStatus.DisabledByOrganization => OptionAvailabilityStatuses.DisabledByOrganization,
        CatalogAvailabilityStatus.DeactivatedByDesigner => OptionAvailabilityStatuses.DeactivatedByDesigner,
        CatalogAvailabilityStatus.IncompatibleWithParent => OptionAvailabilityStatuses.IncompatibleWithParent,
        _ => OptionAvailabilityStatuses.Available,
    };
}
