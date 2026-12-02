using EnterpriseForms.Application.Common;

namespace EnterpriseForms.Application.Features.FormRecords.Values;

// TEMPORARY (lane L-BE-WRITE, Phase C14b): a narrow port for the organization's effective option availability, used by the record,
// import and designer write paths until lane L-BE-CAT's effective-availability provider (Application/Features/Organizations/Catalogues/
// Abstractions) is merged; then IOptionAvailabilitySource is implemented by an adapter over that provider and this file keeps only the
// port. The provider verifies the organization's headed rows against the Authority's heads (WP-0 §3.7.3) and the global facts against the
// build-compiled reference digests (§3.1); this port only carries the verified result.

/// <summary>Phase C14b: the organization's effective option availability for one request (or import step).</summary>
public interface IOptionAvailabilitySource
{
    /// <summary>
    /// The verified availability of <see cref="RequestContext.OrganizationId"/>. Never throws for an unverified head: it is reported as
    /// <see cref="CatalogHeadVerification.Unverified"/>, so reads still return stored values (m3) and validating saves fail closed.
    /// </summary>
    Task<OptionAvailability> GetAsync(RequestContext context, CancellationToken cancellationToken);
}
