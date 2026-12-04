using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Features.Exports;
using EnterpriseForms.Application.Features.Exports.Ports;
using EnterpriseForms.Contracts.Features;
using EnterpriseForms.Domain.Features.Exports;
using Xunit;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// Phase C17 (OD-AI-15): the business shape checks of the governance export intents (the Authority decides everything else). A governance
/// intent without a grant is refused with the Authority's code (PB13-12); it is a JSON archive with documents and related records, without a
/// field selection or record list; record history is a MigrationPackage option; AuthorizedProjection request digests are unchanged.
/// </summary>
public sealed class C17GovernanceExportScopeTests
{
    private static ExportScopeRequest Request(string intent, Guid? grant, string scopeKind = ExportScopeKinds.Organization, Guid? form = null, bool history = false, IReadOnlyList<Guid>? fields = null, bool documents = true) =>
        new(intent, ExportFormats.JsonArchive, scopeKind, form, null, documents, true, fields, "America/Toronto", grant, history);

    [Fact]
    public void AGovernanceIntentWithoutAGrantIsRefusedWithTheAuthorityCode()
    {
        var refused = Assert.Throws<BusinessException>(() => ExportScope.From(Request(ExportIntents.FullTenantAuthorized, null)));
        Assert.Equal(AuthorityExportErrorCodes.DataGovernanceGrantRequired, refused.ErrorCode);
        Assert.Equal(403, refused.HttpStatusCode);
        Assert.Equal(403, ExportErrorCodes.StatusOf(AuthorityExportErrorCodes.DataGovernanceGrantRequired));
        Assert.Contains(AuthorityExportErrorCodes.DataGovernanceGrantRequired, ExportErrorCodes.SubmissionRefusals);
    }

    [Fact]
    public void AGovernanceScopeIsAFullFidelityArchiveOfTheOrganizationOrOneForm()
    {
        var grant = Guid.CreateVersion7();
        var organization = ExportScope.From(Request(ExportIntents.MigrationPackage, grant, history: true));
        Assert.True(organization.IsGovernance);
        Assert.True(organization.DocumentsIncluded && organization.RelatedRecordsIncluded && organization.RecordHistoryIncluded);
        Assert.Null(organization.SelectedFieldDefinitionIds);
        var authority = organization.ToAuthority(Guid.CreateVersion7(), "c2Vzc2lvbg==", AuthorityExportResolveModes.Submit, Guid.CreateVersion7(), null);
        Assert.Equal((grant, true), (authority.DataGovernanceGrantId, authority.RecordHistoryIncluded));

        Assert.Throws<BusinessException>(() => ExportScope.From(Request(ExportIntents.FullTenantAuthorized, grant, history: true)));
        Assert.Throws<BusinessException>(() => ExportScope.From(Request(ExportIntents.FullTenantAuthorized, grant, fields: [Guid.CreateVersion7()])));
        Assert.Throws<BusinessException>(() => ExportScope.From(Request(ExportIntents.FullTenantAuthorized, grant, documents: false)));
        Assert.Throws<BusinessException>(() => ExportScope.From(Request(ExportIntents.FullTenantAuthorized, grant, ExportScopeKinds.Form)));
        Assert.Throws<BusinessException>(() => ExportScope.From(Request(ExportIntents.FullTenantAuthorized, grant, ExportScopeKinds.RecordList)));
        Assert.Equal(ExportScopeKinds.Form, ExportScope.From(Request(ExportIntents.FullTenantAuthorized, grant, ExportScopeKinds.Form, Guid.CreateVersion7())).ScopeKind);

        // A projection export can carry neither a grant nor history, and its request digest does not change with C17.
        Assert.Throws<BusinessException>(() => ExportScope.From(Request(ExportIntents.AuthorizedProjection, grant, ExportScopeKinds.Form, Guid.CreateVersion7())));
        var projection = ExportScope.From(Request(ExportIntents.AuthorizedProjection, null, ExportScopeKinds.Form, Guid.CreateVersion7()));
        Assert.Equal(projection.Digest(), (projection with { DataGovernanceGrantId = null }).Digest());
        Assert.NotEqual(organization.Digest(), (organization with { DataGovernanceGrantId = Guid.CreateVersion7() }).Digest());
    }
}
