using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Features.FormDefinitions.CreateFormDefinition;
using EnterpriseForms.Contracts.Features;

namespace EnterpriseForms.Application.Features.Organizations;

/// <summary>
/// BL-DOCSEC-01 DS-1 (§9.4): the organization's document security policy. The Authority holds it and decides every rule (organization
/// owner, step-up, availability of levels, the policy revision); BusinessDb holds no copy. Reads and the impact preview are organization
/// owner reads at the Authority; a change is the <c>UpdateDocumentSecurityPolicy</c> security command, with <c>If-Match</c> on the policy
/// revision (the Authority answers 412 when it is stale) and an idempotency key. Nothing here relaxes or interprets an Authority refusal.
/// </summary>
public sealed class DocumentSecurityPolicyHandlers(IDocumentSecurityAuthority documentSecurity, AuthorityCommandAwaiter awaiter)
{
    public async Task<DocumentSecurityPolicyResponse> GetAsync(RequestContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        return ToResponse(await ReadAsync(context, cancellationToken).ConfigureAwait(false));
    }

    public async Task<DocumentSecurityPolicyImpactResponse> PreviewImpactAsync(RequestContext context, PreviewDocumentSecurityPolicyImpactRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(request);
        var (levels, minimum) = RequireProposal(request.PermittedDocumentSecurityLevels, request.MinimumDocumentSecurityLevel);
        DocumentSecurityPolicyImpactPreview preview;
        try
        {
            preview = await documentSecurity.PreviewDocumentSecurityPolicyImpactAsync(context.ToDelegatedUser(), context.OrganizationId, new DocumentSecurityPolicyImpactRequest(levels, minimum), cancellationToken).ConfigureAwait(false);
        }
        catch (AuthorityClientException ex)
        {
            throw DocumentSecurityRefusals.ToBusiness(ex);
        }

        return new DocumentSecurityPolicyImpactResponse(preview.FieldsWithChangedEffectiveSettings, preview.FieldsAcceptingNoNewDocuments, preview.DocumentsBelowNewMinimum, preview.DocumentSecurityPolicyRevision, preview.ProposalRefusalReasonCode);
    }

    /// <param name="expectedPolicyRevision">The <c>If-Match</c> policy revision (0 for the default policy).</param>
    public async Task<DocumentSecurityPolicyResponse> UpdateAsync(RequestContext context, UpdateDocumentSecurityPolicyRequest request, long expectedPolicyRevision, string idempotencyKey, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(idempotencyKey);
        var (levels, minimum) = RequireProposal(request.PermittedDocumentSecurityLevels, request.MinimumDocumentSecurityLevel);
        var reason = request.ChangeReason?.Trim();
        if (reason is { Length: > 2000 })
        {
            throw new BusinessException("INVALID_REQUEST", 422, "the change reason is limited to 2000 characters");
        }

        // The current authorization revision for the command's compare-and-set (the read is itself an organization owner read).
        var current = await ReadAsync(context, cancellationToken).ConfigureAwait(false);
        var payload = HumanCommandPayload.Serialize(new Dictionary<string, object>
        {
            ["permitted_document_security_levels"] = levels,
            ["minimum_document_security_level"] = minimum,
            ["expected_document_security_policy_revision"] = expectedPolicyRevision,
        }, request.UseDevelopmentStepUp);
        var command = await awaiter.SubmitAndAwaitAsync(context.ToDelegatedUser(), new SecurityCommandRequest(context.OrganizationId, SecurityCommandKind.UpdateDocumentSecurityPolicy,
            new ResourceReference(ProtectedResourceKind.Organization, context.OrganizationId), current.AuthorizationRevision, payload, string.IsNullOrEmpty(reason) ? null : reason),
            "document-security-policy:" + idempotencyKey, cancellationToken).ConfigureAwait(false);
        if (command.CommandStatus != SecurityCommandStatus.Effective)
        {
            throw new PendingCommandException(new CommandOutcome(command.CommandId, command.CommandStatus.ToString(), command.AuthorizationRevision, false));
        }

        return ToResponse(await ReadAsync(context, cancellationToken).ConfigureAwait(false));
    }

    private async Task<DocumentSecurityPolicyView> ReadAsync(RequestContext context, CancellationToken cancellationToken)
    {
        try
        {
            return await documentSecurity.GetDocumentSecurityPolicyAsync(context.ToDelegatedUser(), context.OrganizationId, cancellationToken).ConfigureAwait(false);
        }
        catch (AuthorityClientException ex)
        {
            throw DocumentSecurityRefusals.ToBusiness(ex);
        }
    }

    /// <summary>Shape only (present, bounded); every rule on the levels themselves is the Authority's.</summary>
    private static (IReadOnlyList<string> Levels, string Minimum) RequireProposal(IReadOnlyList<string>? levels, string? minimum)
    {
        if (levels is null || levels.Count is 0 or > 3 || levels.Any(string.IsNullOrWhiteSpace) || string.IsNullOrWhiteSpace(minimum))
        {
            throw new BusinessException("INVALID_REQUEST", 422, "permittedDocumentSecurityLevels (one to three levels) and minimumDocumentSecurityLevel are required");
        }

        return (levels, minimum);
    }

    private static DocumentSecurityPolicyResponse ToResponse(DocumentSecurityPolicyView view) =>
        new(view.PermittedDocumentSecurityLevels, view.MinimumDocumentSecurityLevel, view.DocumentSecurityPolicyRevision, view.EnforcementPhaseName, view.AvailableDocumentSecurityLevels, view.IsDefaultPolicy);
}
