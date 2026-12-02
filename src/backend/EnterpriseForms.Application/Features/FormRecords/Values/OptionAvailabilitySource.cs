using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Features.Organizations.Catalogues.Abstractions;

namespace EnterpriseForms.Application.Features.FormRecords.Values;

/// <summary>
/// Phase C14b: the organization's effective option availability for one request (or import step) — the port the record, import and
/// designer write paths and the record projections use. Implemented by <see cref="OrganizationOptionAvailabilitySource"/> over the
/// Organizations feature's public effective-availability provider.
/// </summary>
public interface IOptionAvailabilitySource
{
    /// <summary>
    /// The verified availability of <see cref="RequestContext.OrganizationId"/> (one batched Authority head read for
    /// <see cref="OptionAvailability.ConsultedHeads"/>). Never throws for an unverified head: it is reported per head key, so reads still
    /// return stored values (m3) and only the saves that need that head fail closed.
    /// </summary>
    Task<OptionAvailability> GetAsync(RequestContext context, CancellationToken cancellationToken);
}

/// <summary>The adapter over lane L-BE-CAT's <see cref="IOrganizationCatalogAvailabilityProvider"/> (the one effective-availability source).</summary>
public sealed class OrganizationOptionAvailabilitySource(IOrganizationCatalogAvailabilityProvider provider) : IOptionAvailabilitySource
{
    public async Task<OptionAvailability> GetAsync(RequestContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var state = await provider.GetStateAsync(context.ToDelegatedUser(), context.OrganizationId, OptionAvailability.ConsultedHeads, cancellationToken).ConfigureAwait(false);
        return OptionAvailability.FromState(state);
    }
}
