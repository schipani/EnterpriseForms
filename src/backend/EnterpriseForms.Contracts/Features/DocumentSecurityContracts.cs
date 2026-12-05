namespace EnterpriseForms.Contracts.Features;

/// <summary>
/// BL-DOCSEC-01 DS-1 (§9.4): the organization's document security policy as the Authority holds it (organization owners only).
/// <c>DocumentSecurityPolicyRevision</c> is 0 while the organization still has the default policy and is the ETag an update names in
/// <c>If-Match</c>. <c>AvailableDocumentSecurityLevels</c> are the levels the platform offers now (Secured only in DS-1).
/// </summary>
public sealed record DocumentSecurityPolicyResponse(
    IReadOnlyList<string> PermittedDocumentSecurityLevels,
    string MinimumDocumentSecurityLevel,
    long DocumentSecurityPolicyRevision,
    string EnforcementPhaseName,
    IReadOnlyList<string> AvailableDocumentSecurityLevels,
    bool IsDefaultPolicy);

/// <summary>
/// BL-DOCSEC-01 DS-1: a new organization document security policy, through the Authority's <c>UpdateDocumentSecurityPolicy</c> security
/// command (organization owner, step-up, <c>If-Match</c> on the policy revision, <c>Idempotency-Key</c>). <c>UseDevelopmentStepUp</c>
/// carries the synthetic development step-up marker; the Authority alone decides whether it is accepted.
/// </summary>
public sealed record UpdateDocumentSecurityPolicyRequest(
    IReadOnlyList<string>? PermittedDocumentSecurityLevels,
    string? MinimumDocumentSecurityLevel,
    string? ChangeReason = null,
    bool UseDevelopmentStepUp = false);

/// <summary>BL-DOCSEC-01 DS-1: a proposed policy for the impact preview (nothing changes).</summary>
public sealed record PreviewDocumentSecurityPolicyImpactRequest(IReadOnlyList<string>? PermittedDocumentSecurityLevels, string? MinimumDocumentSecurityLevel);

/// <summary>
/// BL-DOCSEC-01 DS-1: counts only (no field, record or document identity). <c>ProposalRefusalReasonCode</c> is set when the proposal
/// itself would be refused (for example a level that is not available).
/// </summary>
public sealed record DocumentSecurityPolicyImpactResponse(
    int FieldsWithChangedEffectiveSettings,
    int FieldsAcceptingNoNewDocuments,
    int DocumentsBelowNewMinimum,
    long DocumentSecurityPolicyRevision,
    string? ProposalRefusalReasonCode);
