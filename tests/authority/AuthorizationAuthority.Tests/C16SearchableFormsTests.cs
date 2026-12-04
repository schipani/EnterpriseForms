using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Features.Authorization;
using AuthorizationAuthority.Application.Features.FieldSearch;
using AuthorizationAuthority.Application.Features.SecurityCommands;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.FieldSearch;
using AuthorizationAuthority.Domain.Features.Organizations;
using Xunit;

namespace AuthorizationAuthority.Tests;

/// <summary>
/// Phase C16 (C16-AIR-06/18): search across forms takes its candidate forms from the Authority — live forms with an Active approval on
/// which the caller holds query_fields, while plaintext search is permitted — never from business form rows.
/// </summary>
public sealed class C16SearchableFormsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static FieldSearchApproval Approval(ExportWorld w, Guid form, string state = FieldSearchApprovalStates.Active) => new()
    {
        FieldSearchApprovalId = Guid.CreateVersion7(), OrganizationId = w.Org, FormDefinitionId = form, FieldDefinitionId = Guid.CreateVersion7(), ApprovedFormVersionNumber = 1,
        ApprovedFieldDataType = "String", ApprovedFieldClassification = "Public", ApprovedProtectionMode = "Standard", ApprovalStateName = state, ApprovedOn = DateTimeOffset.UtcNow,
    };

    [Fact]
    public async Task OnlyLiveFormsWithAnActiveApprovalAndQueryPermissionAreListed()
    {
        using var w = new ExportWorld();
        var service = new FieldSearchCapabilityService(w.Store, new PermissionCheckService(w.Store, w.Verifier), FieldSearchApprovalGate.Unavailable);
        var withdrawnOnly = Guid.CreateVersion7();
        var retired = Guid.CreateVersion7();
        w.Store.Resources.Add(new AuthorityResource { AuthorityResourceId = Guid.CreateVersion7(), OrganizationId = w.Org, ResourceTypeName = ResourceTypeNames.FormDefinition, ResourceEntityId = withdrawnOnly, ResourceLifecycleState = ResourceLifecycleStates.Active });
        w.Store.Resources.Add(new AuthorityResource { AuthorityResourceId = Guid.CreateVersion7(), OrganizationId = w.Org, ResourceTypeName = ResourceTypeNames.FormDefinition, ResourceEntityId = retired, ResourceLifecycleState = ResourceLifecycleStates.Revoked });
        w.Store.Approvals.AddRange([Approval(w, w.FormA), Approval(w, w.FormB), Approval(w, withdrawnOnly, FieldSearchApprovalStates.Withdrawn), Approval(w, retired)]);
        foreach (var form in new[] { w.FormA, w.FormB, withdrawnOnly, retired })
        {
            w.Allow(ResourceTypeNames.FormDefinition, form, "query_fields", w.Reader);
        }

        // Plaintext search not permitted by the organization: nothing is searchable.
        Assert.Empty((await service.SearchableFormsAsync(ExportWorld.Actor(w.Reader), new SearchableFormsRequest(w.Org), Guid.CreateVersion7(), Ct)).FormDefinitionIds);

        w.Store.Policies.Add(new OrganizationProtectionPolicy { OrganizationProtectionPolicyId = Guid.CreateVersion7(), OrganizationId = w.Org, PlaintextSearchPermitted = true });
        var listed = await service.SearchableFormsAsync(ExportWorld.Actor(w.Reader), new SearchableFormsRequest(w.Org), Guid.CreateVersion7(), Ct);
        Assert.Equal(new[] { w.FormA, w.FormB }.Order(), listed.FormDefinitionIds);
        Assert.Equal(7, listed.AuthorizationRevision);

        // Without query_fields a form is absent (the same answer as a form without approvals).
        w.Deny(ResourceTypeNames.FormDefinition, w.FormB, "query_fields", w.Reader);
        Assert.Equal([w.FormA], (await service.SearchableFormsAsync(ExportWorld.Actor(w.Reader), new SearchableFormsRequest(w.Org), Guid.CreateVersion7(), Ct)).FormDefinitionIds);
        Assert.Empty((await service.SearchableFormsAsync(ExportWorld.Actor(w.Other), new SearchableFormsRequest(w.Org), Guid.CreateVersion7(), Ct)).FormDefinitionIds);
    }
}
