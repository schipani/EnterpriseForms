using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Features.Organizations.Catalogues.Abstractions;
using EnterpriseForms.Domain.Features.Organizations;

namespace EnterpriseForms.Application.Features.Exports;

/// <summary>
/// Phase C14b (WP-0 §3.6 exports row; delta review m5; re-review m-2; IO-13): the export API refuses a presentation time zone the organization
/// disabled — server-side, not only in the picker. A business-only check: it needs a verified <c>TIME_ZONE</c> head (else 503
/// <c>CATALOG_INTEGRITY_UNVERIFIED</c>) and refuses with <c>CATALOG_POLICY_PENDING</c> while that head is Committed but not Finalized. Residual
/// (stated): a policy change committed between this check and the job's admission is not fenced; jobs already admitted are unaffected.
/// </summary>
public sealed class ExportTimeZoneGuard(IOrganizationCatalogAvailabilityProvider availability)
{
    public const string TimeZoneDisabledCode = "TIME_ZONE_DISABLED_BY_ORGANIZATION";

    public async Task RequireEnabledAsync(RequestContext context, string ianaTimeZoneId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var state = await availability.GetStateAsync(context.ToDelegatedUser(), context.OrganizationId, [CatalogTypeKeys.TimeZone], cancellationToken).ConfigureAwait(false);
        state.RequireSettledForBusinessOnlyCheck(CatalogTypeKeys.TimeZone);
        if (!state.ResolveReferenceEntry(CatalogTypeKeys.TimeZone, ianaTimeZoneId).IsAvailable)
        {
            throw new BusinessException(TimeZoneDisabledCode, 422, "the presentation time zone is not available for the organization") { FieldKeys = ["presentationIanaTimeZoneId"] };
        }
    }
}
