using System.Security.Cryptography;
using System.Text;
using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Common.Ports;
using AuthorizationAuthority.Application.Features.DocumentSecurity;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.DocumentSecurity;
using AuthorizationAuthority.Domain.Features.FieldSearch;
using AuthorizationAuthority.Domain.Features.Organizations;

namespace AuthorizationAuthority.Application.Features.SecurityCommands;

/// <summary>
/// BL-DOCSEC-01 DS-1: the organization document security policy command (§9.4) and the document-security checks of form publication
/// (§9.2): validation of field settings and the step-up confirmation of a loosening, taken at Prepare, bound to the staged manifest digest
/// and re-validated by Resolve; the compatibility path <c>RegisterPublishedFormVersion</c> applies the same check.
/// </summary>
public static partial class CommandPlanner
{
    /// <summary>
    /// <c>UpdateDocumentSecurityPolicy</c>: Organization Owner, the human-command step-up gate, If-Match on the policy revision. The policy
    /// never permits Sealed and never sets an unavailable minimum. The journalled payload records the previous and new values (never the
    /// step-up evidence). It advances the authorization revision like every security command; it changes no relationship.
    /// </summary>
    private static async Task<CommandPlan> UpdateDocumentSecurityPolicyAsync(IAuthorityScope scope, Guid organizationId, BoundActor actor, SecurityCommandRequest request, DesiredStateGraph graph, HumanCommandStepUpGate humanGate, DocumentSecurityAvailability availability, CancellationToken cancellationToken)
    {
        var payload = CanonicalJson.Deserialize<UpdateDocumentSecurityPolicyPayload>(request.CommandPayload);
        RequireResource(request, ResourceKind.Organization, organizationId);
        if (!graph.HasOrganizationRole(organizationId, actor.AuthorityUserId, OrganizationRoleNames.OrganizationOwner))
        {
            throw AuthorityException.Forbidden("changing the document security policy requires the organization owner");
        }

        humanGate.RequireStepUp(payload.StepUpEvidence);
        var row = await scope.DocumentSecurity.FindPolicyAsync(organizationId, cancellationToken).ConfigureAwait(false);
        var currentRevision = row?.DocumentSecurityPolicyRevision ?? 0;
        if (payload.ExpectedDocumentSecurityPolicyRevision != currentRevision)
        {
            throw new AuthorityException(DocumentSecurityErrorCodes.PolicyRevisionStale, 412, false, "expected_document_security_policy_revision is stale");
        }

        var previous = DocumentSecurityRules.PolicyOf(row);
        var proposed = DocumentSecurityRules.ValidateProposedPolicy(payload.PermittedDocumentSecurityLevels, payload.MinimumDocumentSecurityLevel, availability);
        var isNew = row is null;
        row ??= new OrganizationDocumentSecurityPolicy
        {
            OrganizationDocumentSecurityPolicyId = Guid.CreateVersion7(),
            OrganizationId = organizationId,
            EnforcementPhaseName = DocumentSecurityEnforcementPhaseNames.IntentsRecorded,
        };
        row.PermittedDocumentSecurityLevels = DocumentSecurityRules.Serialize(proposed.PermittedLevels);
        row.MinimumDocumentSecurityLevel = proposed.MinimumLevel;
        row.DocumentSecurityPolicyRevision = checked(currentRevision + 1);
        var plan = new CommandPlan
        {
            DocumentSecurityPolicy = row,
            DocumentSecurityPolicyIsNew = isNew,
            // Complete body (§5.8): enough to rebuild the policy columns; never the step-up evidence.
            NormalizedPayloadJson = CanonicalJson.Serialize(new
            {
                organization_id = organizationId,
                previous_permitted_document_security_levels = previous.PermittedLevels,
                previous_minimum_document_security_level = previous.MinimumLevel,
                previous_document_security_policy_revision = currentRevision,
                permitted_document_security_levels = proposed.PermittedLevels,
                minimum_document_security_level = proposed.MinimumLevel,
                document_security_policy_revision = row.DocumentSecurityPolicyRevision,
                enforcement_phase_name = row.EnforcementPhaseName,
            }),
        };
        return plan;
    }

    /// <summary>
    /// §9.2/§9.4: validates every field entry's document-security settings against the current organization policy and availability, and
    /// reports whether any entry loosens its settings relative to its baseline (the latest registered entry containing the field, or the
    /// pre-feature default for a field never registered). A File field entry that drops its settings is compared as the pre-feature default.
    /// </summary>
    internal static async Task<bool> ValidateDocumentSecurityAndDetectLooseningAsync(IAuthorityScope scope, Guid organizationId, Guid formDefinitionId, IReadOnlyList<PublishedFieldEntry> fields, DocumentSecurityAvailability availability, CancellationToken cancellationToken)
    {
        var policy = DocumentSecurityRules.PolicyOf(await scope.DocumentSecurity.FindPolicyAsync(organizationId, cancellationToken).ConfigureAwait(false));
        var fileEntries = fields.Where(f => f.DocumentSecurity is not null || string.Equals(f.FieldDataType, "File", StringComparison.Ordinal)).ToList();
        foreach (var entry in fileEntries)
        {
            DocumentSecurityRules.ValidatePublishedEntry(entry, policy, availability);
        }

        if (fileEntries.Count == 0)
        {
            return false;
        }

        var registered = await scope.GetPublishedFormVersionsAsync(organizationId, formDefinitionId, cancellationToken).ConfigureAwait(false);
        foreach (var entry in fileEntries)
        {
            var baseline = DocumentSecurityGoverningEntry.Find(registered, entry.FieldDefinitionId);
            if (DocumentSecurityRules.Loosens(entry.DocumentSecurity, baseline?.Entry.DocumentSecurity))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The SHA-256 of a staged manifest (the value a loosening confirmation is bound to).</summary>
    internal static byte[] ManifestDigest(string fieldManifestJson) => SHA256.HashData(Encoding.UTF8.GetBytes(fieldManifestJson));

    /// <summary>The step-up confirmation of a loosening (the same gate as publication registration); a missing confirmation has its own code.</summary>
    private static void RequireLooseningConfirmation(FieldSearchApprovalGate gate, string? stepUpEvidence)
    {
        if (string.IsNullOrEmpty(stepUpEvidence))
        {
            throw new AuthorityException(DocumentSecurityErrorCodes.LooseningRequiresStepUp, 403, false, "this publication loosens a field's document security settings and needs step-up confirmation");
        }

        gate.RequireStepUp(stepUpEvidence);
    }

    /// <summary>
    /// Resolve (§9.2): a staged manifest that loosens a field (judged again now) registers only if Prepare recorded a confirmation bound to
    /// this exact manifest and the latest registered version is still the one it was confirmed against; otherwise the publication must be
    /// prepared again.
    /// </summary>
    private static async Task RequireConfirmedLooseningAtResolveAsync(IAuthorityScope scope, Guid organizationId, FormVersionPublication pending, IReadOnlyList<PublishedFieldEntry> fields, DocumentSecurityAvailability availability, CancellationToken cancellationToken)
    {
        if (!await ValidateDocumentSecurityAndDetectLooseningAsync(scope, organizationId, pending.FormDefinitionId, fields, availability, cancellationToken).ConfigureAwait(false))
        {
            return;
        }

        var latest = await scope.FindLatestPublishedFormVersionAsync(organizationId, pending.FormDefinitionId, cancellationToken).ConfigureAwait(false);
        if (pending.DocumentSecurityConfirmationDigest is not { Length: 32 } confirmed
            || !CryptographicOperations.FixedTimeEquals(confirmed, ManifestDigest(pending.FieldManifestJson))
            || pending.DocumentSecurityBaselineVersionNumber != (latest?.FormVersionNumber ?? 0))
        {
            throw new AuthorityException(DocumentSecurityErrorCodes.LooseningConfirmationStale, 409, false, "the document security loosening was not confirmed for this manifest and baseline; prepare the publication again");
        }
    }
}
