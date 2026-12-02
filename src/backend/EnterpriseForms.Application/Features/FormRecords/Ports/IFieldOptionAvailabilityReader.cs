using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Persistence;
using EnterpriseForms.Application.Features.FormRecords.Projection;
using EnterpriseForms.Application.Features.FormRecords.Values;
using EnterpriseForms.Domain.Features.Organizations;

namespace EnterpriseForms.Application.Features.FormRecords.Ports;

/// <summary>
/// Phase C14b (WP-0 §3.6 "Search builder", OD-C14b-5 A): the public FormRecords port that tells another feature (field search) the current
/// availability of options it already holds — only the ids it passes in, of one form; it never lists options. The caller passes only
/// options of fields the user may search (from the Authority's capabilities), so nothing beyond the caller's own predicate choices is
/// described. Returns null when the organization's option catalogue could not be verified (statuses are then omitted, never "Available").
/// </summary>
public interface IFieldOptionAvailabilityReader
{
    Task<IReadOnlyDictionary<Guid, string>?> StatusesAsync(RequestContext context, Guid formDefinitionId, IReadOnlyCollection<Guid> fieldOptionIds, CancellationToken cancellationToken);
}

/// <summary>The implementation over the form's option definitions and the organization's effective availability.</summary>
public sealed class FieldOptionAvailabilityReader(IBusinessStore store, IOptionAvailabilitySource availabilitySource) : IFieldOptionAvailabilityReader
{
    public async Task<IReadOnlyDictionary<Guid, string>?> StatusesAsync(RequestContext context, Guid formDefinitionId, IReadOnlyCollection<Guid> fieldOptionIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(fieldOptionIds);
        if (fieldOptionIds.Count == 0)
        {
            return new Dictionary<Guid, string>();
        }

        var availability = await availabilitySource.GetAsync(context, cancellationToken).ConfigureAwait(false);
        if (!availability.IsReadable(CatalogTypeKeys.FieldOption) || !availability.IsReadable(CatalogTypeKeys.ListOption))
        {
            return null;
        }

        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var wanted = fieldOptionIds.ToHashSet();
        var options = (await scope.GetFieldOptionsAsync(formDefinitionId, cancellationToken).ConfigureAwait(false)).Where(o => wanted.Contains(o.FieldOptionId));
        return options.ToDictionary(o => o.FieldOptionId, o => RecordAvailabilityProjection.Wire(availability.StatusOf(o)));
    }
}
