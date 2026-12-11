using AuthorizationAuthority.Application.Common.Ports;
using AuthorizationAuthority.Application.Features.SecurityCommands;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.DocumentSecurity;
using AuthorizationAuthority.Domain.Features.FieldSearch;

namespace AuthorizationAuthority.Application.Features.DocumentSecurity;

/// <summary>
/// BL-DOCSEC-01 DS-1 (§9.2): the governing field entry is the entry of the form's <b>latest registered publication that contains the
/// field</b>, alone. A version named by the business is never used: the Authority does not hold the business VersionBehavior or record
/// version pointers, and a tampered business layout is never read.
/// </summary>
public static class DocumentSecurityGoverningEntry
{
    public sealed record Governing(int FormVersionNumber, PublishedFieldEntry Entry);

    /// <param name="registeredHighestFirst">The form's registered versions, highest version number first.</param>
    public static Governing? Find(IReadOnlyList<PublishedFormVersion> registeredHighestFirst, Guid fieldDefinitionId)
    {
        foreach (var version in registeredHighestFirst.OrderByDescending(v => v.FormVersionNumber))
        {
            var entry = FieldSearchRules.ReadManifest(version).FirstOrDefault(e => e.FieldDefinitionId == fieldDefinitionId);
            if (entry is not null)
            {
                return new Governing(version.FormVersionNumber, entry);
            }
        }

        return null;
    }

    public static async Task<Governing?> FindAsync(IAuthorityScope scope, Guid organizationId, Guid formDefinitionId, Guid fieldDefinitionId, CancellationToken cancellationToken) =>
        Find(await scope.GetPublishedFormVersionsAsync(organizationId, formDefinitionId, cancellationToken).ConfigureAwait(false), fieldDefinitionId);

    /// <summary>The organization policy row (tracked) and the policy it denotes (the default when absent).</summary>
    public static async Task<(OrganizationDocumentSecurityPolicy? Row, DocumentSecurityOrganizationPolicy Policy)> ReadPolicyAsync(IAuthorityScope scope, Guid organizationId, CancellationToken cancellationToken)
    {
        var row = await scope.DocumentSecurity.FindPolicyAsync(organizationId, cancellationToken).ConfigureAwait(false);
        return (row, DocumentSecurityRules.PolicyOf(row));
    }

    /// <summary>Whether the organization's Phase 2 enforcement is active.</summary>
    public static bool EnforcementActive(OrganizationDocumentSecurityPolicy? row) =>
        row is not null && string.Equals(row.EnforcementPhaseName, DocumentSecurityEnforcementPhaseNames.Enforced, StringComparison.Ordinal);
}
