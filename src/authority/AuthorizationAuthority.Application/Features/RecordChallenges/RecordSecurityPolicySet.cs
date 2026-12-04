using AuthorizationAuthority.Application.Common.Ports;
using AuthorizationAuthority.Domain.Features.RecordChallenges;

namespace AuthorizationAuthority.Application.Features.RecordChallenges;

/// <summary>
/// Phase C15 outstanding (OD-AI-1): an organization's record security policies, read once. The effective policy of a record is the strictest
/// of the organization policy and its form's policy (Required &gt; Optional; Concealed &gt; AuthorizedListing); an absent row is Optional and
/// AuthorizedListing.
/// </summary>
public sealed class RecordSecurityPolicySet
{
    private readonly Dictionary<Guid, RecordSecurityPolicy> forms;

    private RecordSecurityPolicySet(RecordSecurityPolicy? organization, Dictionary<Guid, RecordSecurityPolicy> forms)
    {
        Organization = organization;
        this.forms = forms;
        var all = forms.Values.Append(organization).OfType<RecordSecurityPolicy>().ToList();
        AnyRequired = all.Any(p => p.ChallengeRequirementName == RecordChallengeRequirements.Required);
        AnyConcealed = all.Any(p => p.DiscoveryModeName == RecordDiscoveryModes.Concealed);
    }

    public RecordSecurityPolicy? Organization { get; }

    public bool AnyRequired { get; }

    public bool AnyConcealed { get; }

    /// <summary>Whether any form-level policy is stricter than nothing (when false, every record's effective policy is the organization's).</summary>
    public bool HasFormPolicies => forms.Count > 0;

    public RecordSecurityPolicy? FormPolicy(Guid formDefinitionId) => forms.GetValueOrDefault(formDefinitionId);

    public string OrganizationRequirement => Organization?.ChallengeRequirementName ?? RecordChallengeRequirements.Optional;

    public string OrganizationDiscovery => Organization?.DiscoveryModeName ?? RecordDiscoveryModes.AuthorizedListing;

    /// <summary>The effective (strictest) requirement and discovery mode of a record of <paramref name="formDefinitionId"/> (null: organization only).</summary>
    public (string Requirement, string Discovery) EffectiveFor(Guid? formDefinitionId)
    {
        var form = formDefinitionId is { } id ? forms.GetValueOrDefault(id) : null;
        return (RecordChallengeRequirements.Strictest(OrganizationRequirement, form?.ChallengeRequirementName ?? RecordChallengeRequirements.Optional),
            RecordDiscoveryModes.Strictest(OrganizationDiscovery, form?.DiscoveryModeName ?? RecordDiscoveryModes.AuthorizedListing));
    }

    public static async Task<RecordSecurityPolicySet> LoadAsync(IAuthorityScope scope, Guid organizationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        var rows = await scope.RecordChallenges.GetSecurityPoliciesAsync(organizationId, cancellationToken).ConfigureAwait(false);
        var organization = rows.FirstOrDefault(p => p.PolicyScopeName == RecordSecurityPolicyScopes.Organization);
        var forms = rows.Where(p => p.PolicyScopeName == RecordSecurityPolicyScopes.Form && p.FormDefinitionId is not null).ToDictionary(p => p.FormDefinitionId!.Value);
        return new RecordSecurityPolicySet(organization, forms);
    }
}
