using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Features.Authorization;
using AuthorizationAuthority.Application.Features.Exports;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.Exports;
using AuthorizationAuthority.Domain.Features.Organizations;
using AuthorizationAuthority.Domain.Features.RecordChallenges;
using EnterpriseForms.Integrity.Exports;
using Xunit;

namespace AuthorizationAuthority.Tests;

/// <summary>
/// Phase C17 (OD-AI-15, PB13-12/14/15/16): the data-governance grant of the FullTenantAuthorized and MigrationPackage intents. An owner
/// without an approved grant is refused; self-approval is refused; a grant lapses after 24 hours; it is used once; its revocation stops
/// the export; the export's content basis is the grant (never the requester's own access), challenged records are left out; the
/// governance manifest (schema 3) is checked against Authority facts before it is signed; grants never cross organizations.
/// </summary>
public sealed class DataGovernanceExportTests
{
    private const string ManageConfiguration = "manage_configuration";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<AuthorityException> RefusedAsync(Func<Task> action, string code)
    {
        var ex = await Assert.ThrowsAsync<AuthorityException>(action);
        Assert.Equal(code, ex.ErrorCode);
        return ex;
    }

    internal sealed class World : IDisposable
    {
        public ExportWorld W { get; } = new();

        /// <summary>A second organization owner (the approver); <see cref="ExportWorld.Owner"/> is the requesting owner.</summary>
        public Guid Approver { get; } = Guid.CreateVersion7();

        public World()
        {
            W.AddUser(W.Org, Approver);
            W.Allow(ResourceTypeNames.Organization, W.Org, ManageConfiguration, W.Owner);
            W.Allow(ResourceTypeNames.Organization, W.Org, ManageConfiguration, Approver);
        }

        public DataGovernanceGrantService Grants => new(W.Store, new PermissionCheckService(W.Store, W.Verifier), W.StepUp, W.Service, TimeProvider.System);

        public async Task<DataGovernanceGrantState> RequestAsync(string intent = ExportIntents.FullTenantAuthorized, bool history = false, Guid? user = null) =>
            await Grants.RequestAsync(ExportWorld.Actor(user ?? W.Owner), new RequestDataGovernanceGrantRequest(W.Org, intent, DataGovernanceGrantScopeKinds.Organization, null, null, history,
                "Organization offboarding export requested by the owner", HumanCommandStepUpGateEvidence), Guid.CreateVersion7(), Ct);

        public async Task<DataGovernanceGrantState> ApprovedAsync(string intent = ExportIntents.FullTenantAuthorized, bool history = false)
        {
            var grant = await RequestAsync(intent, history);
            return await Grants.ApproveAsync(ExportWorld.Actor(Approver), grant.DataGovernanceGrantId, new DecideDataGovernanceGrantRequest(W.Org, HumanCommandStepUpGateEvidence), Guid.CreateVersion7(), Ct);
        }

        public ExportScopeRequest Scope(string mode, Guid? grant, string intent = ExportIntents.FullTenantAuthorized, Guid? job = null, bool history = false) =>
            new(W.Org, W.SessionOf(W.Owner), mode, mode == ExportResolveModes.Preview ? null : job ?? Guid.CreateVersion7(), intent, "JsonArchive", ExportScopeKinds.Organization, null, null, true, true, null,
                "America/Toronto", mode == ExportResolveModes.Preview ? null : HumanCommandStepUpGateEvidence, grant, history);

        public void Dispose() => W.Dispose();
    }

    internal static string HumanCommandStepUpGateEvidence => Application.Features.SecurityCommands.HumanCommandStepUpGate.SyntheticStepUpEvidence;

    [Fact]
    public async Task AnOwnerWithoutAnApprovedGrantIsRefusedEvenWithExportPermission()
    {
        // PB13-12: being the organization owner (and holding export_records) never authorizes a full-organization export.
        using var world = new World();
        var w = world.W;
        w.AddRecord(w.FormA);
        w.AllowExport(w.FormA, w.Owner);
        await RefusedAsync(() => w.Service.ResolveAsync(ExportWorld.Actor(w.Owner), world.Scope(ExportResolveModes.Submit, null), Guid.CreateVersion7(), Ct), DataGovernanceErrorCodes.Required);

        var requested = await world.RequestAsync();
        await RefusedAsync(() => w.Service.ResolveAsync(ExportWorld.Actor(w.Owner), world.Scope(ExportResolveModes.Submit, requested.DataGovernanceGrantId), Guid.CreateVersion7(), Ct), DataGovernanceErrorCodes.Required);

        // A grant for the other intent does not match either.
        var approved = await world.ApprovedAsync(ExportIntents.MigrationPackage);
        await RefusedAsync(() => w.Service.ResolveAsync(ExportWorld.Actor(w.Owner), world.Scope(ExportResolveModes.Submit, approved.DataGovernanceGrantId), Guid.CreateVersion7(), Ct), DataGovernanceErrorCodes.Required);
        Assert.Empty(w.Store.ExportAuthorizations);
    }

    [Fact]
    public async Task TheRequesterCannotApproveTheirOwnGrantAndRequestingNeedsAnOwner()
    {
        using var world = new World();
        var w = world.W;
        var grant = await world.RequestAsync();
        await RefusedAsync(() => world.Grants.ApproveAsync(ExportWorld.Actor(w.Owner), grant.DataGovernanceGrantId, new DecideDataGovernanceGrantRequest(w.Org, HumanCommandStepUpGateEvidence), Guid.CreateVersion7(), Ct), DataGovernanceErrorCodes.SelfApproval);
        await RefusedAsync(() => world.Grants.RejectAsync(ExportWorld.Actor(w.Owner), grant.DataGovernanceGrantId, new DecideDataGovernanceGrantRequest(w.Org, HumanCommandStepUpGateEvidence), Guid.CreateVersion7(), Ct), DataGovernanceErrorCodes.SelfApproval);
        Assert.Equal(DataGovernanceGrantStatuses.Requested, w.Store.DataGovernanceGrants.Single().GrantStatusName);

        // A member without manage_configuration or administer_security can neither request nor decide.
        await Assert.ThrowsAsync<AuthorityException>(() => world.RequestAsync(user: w.Reader));
        await Assert.ThrowsAsync<AuthorityException>(() => world.Grants.ApproveAsync(ExportWorld.Actor(w.Reader), grant.DataGovernanceGrantId, new DecideDataGovernanceGrantRequest(w.Org, HumanCommandStepUpGateEvidence), Guid.CreateVersion7(), Ct));

        var approved = await world.Grants.ApproveAsync(ExportWorld.Actor(world.Approver), grant.DataGovernanceGrantId, new DecideDataGovernanceGrantRequest(w.Org, HumanCommandStepUpGateEvidence), Guid.CreateVersion7(), Ct);
        Assert.Equal(DataGovernanceGrantStatuses.Approved, approved.GrantStatus);
        Assert.Equal(world.Approver, approved.ApprovedByUserId);
        Assert.Contains(w.Store.Journal, j => j.JournalEventKind == DataGovernanceJournalKinds.Approved);
    }

    [Fact]
    public async Task AGrantLapsesAfterItsExpiryUnlessExecuted()
    {
        using var world = new World();
        var w = world.W;
        w.AddRecord(w.FormA);
        var grant = await world.ApprovedAsync();
        var row = w.Store.DataGovernanceGrants.Single();
        row.GrantRequestedOn = DateTimeOffset.UtcNow.AddHours(-25);
        row.GrantExpiresOn = DateTimeOffset.UtcNow.AddHours(-1);
        Assert.Equal(DataGovernanceGrantStatuses.Expired, row.EffectiveStatus(DateTimeOffset.UtcNow));
        await RefusedAsync(() => w.Service.ResolveAsync(ExportWorld.Actor(w.Owner), world.Scope(ExportResolveModes.Submit, grant.DataGovernanceGrantId), Guid.CreateVersion7(), Ct), DataGovernanceErrorCodes.Required);
        Assert.Empty(w.Store.ExportAuthorizations);
    }

    [Fact]
    public async Task TheExportCoversEveryRecordThroughTheGrantLeavesChallengedRecordsOutAndUsesTheGrantOnce()
    {
        using var world = new World();
        var w = world.W;
        var mine = w.AddRecord(w.FormA);
        var notMine = w.AddRecord(w.FormB);
        // The requester can neither discover nor read this record: an owner is not a reader of every record.
        w.Deny(ResourceTypeNames.FormRecord, notMine.FormRecordId, "discover", w.Owner);
        w.Deny(ResourceTypeNames.FormRecord, notMine.FormRecordId, "read", w.Owner);
        var challenged = w.AddRecord(w.FormA);
        w.Store.RecordChallenges.Add(new RecordAccessChallenge { RecordAccessChallengeId = Guid.CreateVersion7(), OrganizationId = w.Org, FormRecordId = challenged.FormRecordId, IsChallengeEnabled = true, ChallengeTypeName = "Passphrase", ChallengeSecretHash = new byte[32], ChallengePolicyVersion = 1 });
        var foreign = w.AddRecord(w.FormA, organizationId: w.OtherOrg);
        var grant = await world.ApprovedAsync();
        var before = w.Revisions();

        var resolution = await w.Service.ResolveAsync(ExportWorld.Actor(w.Owner), world.Scope(ExportResolveModes.Submit, grant.DataGovernanceGrantId), Guid.CreateVersion7(), Ct);

        Assert.Equal(new[] { mine.FormRecordId, notMine.FormRecordId }.Order(), resolution.Records.Select(r => r.FormRecordId).Order());
        Assert.DoesNotContain(resolution.Records, r => r.FormRecordId == foreign.FormRecordId || r.FormRecordId == challenged.FormRecordId);
        Assert.Equal(1, resolution.ExcludedChallengedRecordCount);
        Assert.Equal(new[] { w.FormA, w.FormB }.Order(), resolution.FormDefinitionIds);
        var authorization = w.Store.ExportAuthorizations.Single();
        Assert.Equal(grant.DataGovernanceGrantId, authorization.DataGovernanceGrantId);
        var executed = w.Store.DataGovernanceGrants.Single(g => g.DataGovernanceGrantId == grant.DataGovernanceGrantId);
        Assert.Equal(DataGovernanceGrantStatuses.Executed, executed.GrantStatusName);
        Assert.Equal(authorization.ExportAuthorizationId, executed.ExecutedExportAuthorizationId);
        Assert.Equal(before.Authorization, w.Revisions().Authorization); // evidence, never a security command

        // Generation checks hold through the grant (no export_records needed); a second export cannot reuse the grant.
        await w.Service.CheckGenerationAsync(ExportWorld.Actor(w.Owner), authorization.ExportAuthorizationId, new ExportAuthorizationCheckRequest(w.Org, w.SessionOf(w.Owner)), Guid.CreateVersion7(), Ct);
        await RefusedAsync(() => w.Service.ResolveAsync(ExportWorld.Actor(w.Owner), world.Scope(ExportResolveModes.Submit, grant.DataGovernanceGrantId), Guid.CreateVersion7(), Ct), DataGovernanceErrorCodes.Required);

        // The content basis: only for a record of the set, only with the export's own authorization, only for its requester.
        await using var scope = await w.Store.BeginScopeAsync(Ct);
        var bound = await ActorResolver.BindAsync(scope, w.Org, ExportWorld.Actor(w.Owner) with { GovernanceExportAuthorizationId = authorization.ExportAuthorizationId, DelegatedSessionDigestBase64 = w.SessionOf(w.Owner) }, Ct);
        Assert.True(await GovernanceExportBasis.GrantsCompleteReadAsync(scope, w.State, bound, notMine.FormRecordId, DateTimeOffset.UtcNow, Ct));
        await RefusedAsync(() => GovernanceExportBasis.GrantsCompleteReadAsync(scope, w.State, bound, challenged.FormRecordId, DateTimeOffset.UtcNow, Ct), AuthorityErrorCodes.NotFound);
        var plain = await ActorResolver.BindAsync(scope, w.Org, ExportWorld.Actor(w.Owner), Ct);
        Assert.False(await GovernanceExportBasis.GrantsCompleteReadAsync(scope, w.State, plain, notMine.FormRecordId, DateTimeOffset.UtcNow, Ct));
        var other = await ActorResolver.BindAsync(scope, w.Org, ExportWorld.Actor(world.Approver) with { GovernanceExportAuthorizationId = authorization.ExportAuthorizationId, DelegatedSessionDigestBase64 = w.SessionOf(world.Approver) }, Ct);
        await RefusedAsync(() => GovernanceExportBasis.GrantsCompleteReadAsync(scope, w.State, other, notMine.FormRecordId, DateTimeOffset.UtcNow, Ct), AuthorityErrorCodes.NotFound);
    }

    [Fact]
    public async Task RevokingTheGrantMidJobStopsGenerationAndTheContentBasis()
    {
        // PB13-15: credentials revoked mid-job: no publication and no retrievable package.
        using var world = new World();
        var w = world.W;
        var record = w.AddRecord(w.FormA);
        var grant = await world.ApprovedAsync();
        await w.Service.ResolveAsync(ExportWorld.Actor(w.Owner), world.Scope(ExportResolveModes.Submit, grant.DataGovernanceGrantId), Guid.CreateVersion7(), Ct);
        var authorization = w.Store.ExportAuthorizations.Single();

        var revoked = await world.Grants.RevokeAsync(ExportWorld.Actor(world.Approver), grant.DataGovernanceGrantId, new DecideDataGovernanceGrantRequest(w.Org), Guid.CreateVersion7(), Ct);

        Assert.Equal(DataGovernanceGrantStatuses.Revoked, revoked.GrantStatus);
        Assert.NotNull(authorization.AuthorizationRevokedOn);
        Assert.Equal(ExportRevocationReasons.GovernanceGrantRevoked, authorization.AuthorizationRevocationReasonCode);
        await RefusedAsync(() => w.Service.CheckGenerationAsync(ExportWorld.Actor(w.Owner), authorization.ExportAuthorizationId, new ExportAuthorizationCheckRequest(w.Org, w.SessionOf(w.Owner)), Guid.CreateVersion7(), Ct), ExportErrorCodes.AuthorizationRevoked);
        await RefusedAsync(() => w.Service.BindPublicationAsync(ExportWorld.Actor(w.Owner), authorization.ExportAuthorizationId, w.Bind(GovernanceManifest(w, authorization, grant, world.Approver), w.Owner), Guid.CreateVersion7(), Ct), ExportErrorCodes.AuthorizationRevoked);
        await using var scope = await w.Store.BeginScopeAsync(Ct);
        var bound = await ActorResolver.BindAsync(scope, w.Org, ExportWorld.Actor(w.Owner) with { GovernanceExportAuthorizationId = authorization.ExportAuthorizationId, DelegatedSessionDigestBase64 = w.SessionOf(w.Owner) }, Ct);
        await RefusedAsync(() => GovernanceExportBasis.GrantsCompleteReadAsync(scope, w.State, bound, record.FormRecordId, DateTimeOffset.UtcNow, Ct), AuthorityErrorCodes.NotFound);
    }

    [Fact]
    public async Task TheGovernanceManifestIsSignedOnlyWhenItsDefinitionsHistoryAndGrantMatchAuthorityFacts()
    {
        // PB13-14 (manifest round trip incl. versions and history) and PB13-16 (a tampered manifest is refused).
        async Task<(World World, ExportAuthorization Authorization, DataGovernanceGrantState Grant, ExportWorld.RecordFacts Record)> SubmittedAsync()
        {
            var world = new World();
            var w = world.W;
            var record = w.AddRecord(w.FormA);
            w.AddRecord(w.FormB, parent: record.FormRecordId);
            var grant = await world.ApprovedAsync(ExportIntents.MigrationPackage, history: true);
            await w.Service.ResolveAsync(ExportWorld.Actor(w.Owner), world.Scope(ExportResolveModes.Submit, grant.DataGovernanceGrantId, ExportIntents.MigrationPackage, history: true), Guid.CreateVersion7(), Ct);
            return (world, w.Store.ExportAuthorizations.Single(), grant, record);
        }

        var (good, authorization, grant, record) = await SubmittedAsync();
        using (good)
        {
            var manifest = GovernanceManifest(good.W, authorization, grant, good.Approver, record);
            var parsed = ExportManifestJsonV1.Parse(ExportManifestJsonV1.Serialize(manifest));
            Assert.Equal(ExportManifestJsonV1.SchemaVersion3, parsed.SchemaVersion);
            Assert.Equal(manifest.Histories![0].Revisions.Single().CommittedOperationId, parsed.Histories![0].Revisions.Single().CommittedOperationId);
            Assert.Equal(2, manifest.Histories.Count); // WP-D: every record with an earlier revision (parent and child)
            var publication = await good.W.Service.BindPublicationAsync(ExportWorld.Actor(good.W.Owner), authorization.ExportAuthorizationId, good.W.Bind(manifest, good.W.Owner), Guid.CreateVersion7(), Ct);
            Assert.Equal(ExportIntents.MigrationPackage, ExportManifestSealV1.Parse(Convert.FromBase64String(publication.StatementBase64)).Intent);
        }

        foreach (var tamper in new Func<ExportManifestV1, ExportManifestV1>[]
        {
            m => m with { Governance = m.Governance! with { ApprovedByUserId = Guid.CreateVersion7() } },
            m => m with { Governance = m.Governance! with { ExcludedChallengedRecordCount = 3 } },
            m => m with { Definitions = m.Definitions!.Skip(1).ToList() },
            m => m with { Histories = [new ExportManifestHistoryV3(m.Histories![0].FormRecordId, [m.Histories[0].Revisions[0] with { CommittedOperationId = Guid.CreateVersion7() }]), .. m.Histories.Skip(1)] },
            // Review C17-m5/m6: a history revision whose leaf count or items differ from the accepted commit, or a version whose layout is not
            // the registered one, is refused.
            m => m with { Histories = [new ExportManifestHistoryV3(m.Histories![0].FormRecordId, [m.Histories[0].Revisions[0] with { LeafCount = m.Histories[0].Revisions[0].LeafCount + 1 }]), .. m.Histories.Skip(1)] },
            m => m with { Histories = [new ExportManifestHistoryV3(m.Histories![0].FormRecordId, [m.Histories[0].Revisions[0] with { Items = [.. m.Histories[0].Revisions[0].Items!, new ExportManifestItemV1("FieldValue", Guid.CreateVersion7(), Guid.Empty, null)] }]), .. m.Histories.Skip(1)] },
            m => m with { Definitions = [m.Definitions![0] with { Versions = [m.Definitions[0].Versions[0] with { LayoutDigest = new string('f', 64) }] }, .. m.Definitions.Skip(1)] },
            m => m with { Entries = m.Entries.Where(e => !e.EntryName.StartsWith("definitions/", StringComparison.Ordinal)).ToList() },
            m => m with { SchemaVersion = 2, Governance = null, Definitions = null, Histories = null, IdentitiesEntryName = null },
        })
        {
            var (bad, badAuthorization, badGrant, badRecord) = await SubmittedAsync();
            using (bad)
            {
                var manifest = tamper(GovernanceManifest(bad.W, badAuthorization, badGrant, bad.Approver, badRecord));
                await RefusedAsync(() => bad.W.Service.BindPublicationAsync(ExportWorld.Actor(bad.W.Owner), badAuthorization.ExportAuthorizationId, bad.W.Bind(manifest, bad.W.Owner), Guid.CreateVersion7(), Ct), ExportErrorCodes.ManifestRejected);
                Assert.NotNull(badAuthorization.AuthorizationRevokedOn);
            }
        }
    }

    [Fact]
    public async Task DS2aAMigrationPackageWithholdsAProtectedDocumentKeepsItsLevelAndIsNeverFullFidelity()
    {
        // BL-DOCSEC-01 DS-2a (OD-DS-11c): the governance package withholds the Protected document's content and keeps its level in the
        // signed manifest; the Authority re-verifies the withheld entry with the same rule as an ordinary export (one mechanism).
        using var world = new World();
        var w = world.W;
        var record = w.AddRecord(w.FormA);
        w.AddRecord(w.FormB, parent: record.FormRecordId);
        ExportWithholdingPublicationTests.Register(w, record, "Protected", 4);
        var grant = await world.ApprovedAsync(ExportIntents.MigrationPackage, history: true);
        await w.Service.ResolveAsync(ExportWorld.Actor(w.Owner), world.Scope(ExportResolveModes.Submit, grant.DataGovernanceGrantId, ExportIntents.MigrationPackage, history: true), Guid.CreateVersion7(), Ct);
        var authorization = w.Store.ExportAuthorizations.Single();
        var full = GovernanceManifest(w, authorization, grant, world.Approver, record);

        // WP-D (C-255): the retained version 1 of the Protected document is withheld and listed too (the level is per attachment).
        var manifest = WithholdingEveryVersion(full, record, revision: 4);
        Assert.All(manifest.WithheldDocuments!, d => Assert.Equal("Protected", d.DocumentSecurityLevel));
        Assert.NotNull(ExportManifestJsonV1.Parse(ExportManifestJsonV1.Serialize(manifest)).WithheldDocuments);
        await w.Service.BindPublicationAsync(ExportWorld.Actor(w.Owner), authorization.ExportAuthorizationId, w.Bind(manifest, w.Owner), Guid.CreateVersion7(), Ct);

        Assert.Equal(2, authorization.PublishedWithheldDocumentCount);
        Assert.Equal((1, 1), (authorization.PublishedWithheldCurrentDocumentCount, authorization.PublishedWithheldRetainedDocumentCount));
        Assert.Contains("\"document_security_level\":\"Protected\"", authorization.PublishedWithheldDocumentsJson!, StringComparison.Ordinal);
        Assert.Contains("\"version_number\":1", authorization.PublishedWithheldDocumentsJson!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DS2aAGovernancePackageThatIncludesOrSilentlyOmitsAProtectedDocumentIsRefused()
    {
        foreach (var shape in new[] { "included", "omitted" })
        {
            using var world = new World();
            var w = world.W;
            var record = w.AddRecord(w.FormA);
            ExportWithholdingPublicationTests.Register(w, record, "Protected", 1);
            var grant = await world.ApprovedAsync();
            await w.Service.ResolveAsync(ExportWorld.Actor(w.Owner), world.Scope(ExportResolveModes.Submit, grant.DataGovernanceGrantId), Guid.CreateVersion7(), Ct);
            var authorization = w.Store.ExportAuthorizations.Single();
            var full = GovernanceManifest(w, authorization, grant, world.Approver);
            var manifest = shape == "included" ? full : full with
            {
                Records = full.Records.Select(r => r with { Documents = [] }).ToList(),
                Documents = [],
            };
            var refused = await RefusedAsync(() => w.Service.BindPublicationAsync(ExportWorld.Actor(w.Owner), authorization.ExportAuthorizationId, w.Bind(manifest, w.Owner), Guid.CreateVersion7(), Ct), ExportErrorCodes.ManifestRejected);
            Assert.Equal(shape == "included" ? "DOCUMENT_SECURITY_CHANGED" : "DOCUMENTS_INCOMPLETE", refused.Message);
        }
    }

    [Fact]
    public async Task GrantsNeverCrossOrganizations()
    {
        using var world = new World();
        var w = world.W;
        var outsider = Guid.CreateVersion7();
        w.AddUser(w.OtherOrg, outsider);
        w.Allow(ResourceTypeNames.Organization, w.OtherOrg, ManageConfiguration, outsider);
        var grant = await world.RequestAsync();

        // Another organization's owner cannot see, approve or approve as a target a grant that does not name that organization.
        await RefusedAsync(() => world.Grants.ApproveAsync(ExportWorld.Actor(outsider), grant.DataGovernanceGrantId, new DecideDataGovernanceGrantRequest(w.OtherOrg, HumanCommandStepUpGateEvidence), Guid.CreateVersion7(), Ct), DataGovernanceErrorCodes.NotAvailable);
        await RefusedAsync(() => world.Grants.ApproveAsTargetAsync(ExportWorld.Actor(outsider), grant.DataGovernanceGrantId, new DecideDataGovernanceGrantRequest(w.OtherOrg, HumanCommandStepUpGateEvidence), Guid.CreateVersion7(), Ct), DataGovernanceErrorCodes.NotAvailable);
        Assert.Empty((await world.Grants.ListAsync(ExportWorld.Actor(outsider), w.OtherOrg, Guid.CreateVersion7(), Ct)).Items);

        // A cross-organization MigrationPackage needs the target organization's approval before it can be executed.
        var migration = await world.Grants.RequestAsync(ExportWorld.Actor(w.Owner), new RequestDataGovernanceGrantRequest(w.Org, ExportIntents.MigrationPackage, DataGovernanceGrantScopeKinds.Organization, null, w.OtherOrg, false,
            "Migration of the organization to the new tenant", HumanCommandStepUpGateEvidence), Guid.CreateVersion7(), Ct);
        await world.Grants.ApproveAsync(ExportWorld.Actor(world.Approver), migration.DataGovernanceGrantId, new DecideDataGovernanceGrantRequest(w.Org, HumanCommandStepUpGateEvidence), Guid.CreateVersion7(), Ct);
        w.AddRecord(w.FormA);
        await RefusedAsync(() => w.Service.ResolveAsync(ExportWorld.Actor(w.Owner), world.Scope(ExportResolveModes.Submit, migration.DataGovernanceGrantId, ExportIntents.MigrationPackage), Guid.CreateVersion7(), Ct), DataGovernanceErrorCodes.Required);
        // Review C17-m8: the target organization sees the grant without the source's free-text reason, its principals or its export job.
        var asTarget = Assert.Single((await world.Grants.ListAsync(ExportWorld.Actor(outsider), w.OtherOrg, Guid.CreateVersion7(), Ct)).Items);
        Assert.Equal((string.Empty, Guid.Empty, (Guid?)null, (Guid?)null), (asTarget.GrantRequestReason, asTarget.RequestedByUserId, asTarget.ApprovedByUserId, asTarget.ExecutedExportJobId));
        Assert.True(asTarget.CanApproveAsTarget);
        var targetApproved = await world.Grants.ApproveAsTargetAsync(ExportWorld.Actor(outsider), migration.DataGovernanceGrantId, new DecideDataGovernanceGrantRequest(w.OtherOrg, HumanCommandStepUpGateEvidence), Guid.CreateVersion7(), Ct);
        Assert.Equal(outsider, targetApproved.TargetApprovedByUserId);
        Assert.Equal(string.Empty, targetApproved.GrantRequestReason);
        Assert.NotEqual(string.Empty, (await world.Grants.ListAsync(ExportWorld.Actor(w.Owner), w.Org, Guid.CreateVersion7(), Ct)).Items.Single(g => g.DataGovernanceGrantId == migration.DataGovernanceGrantId).GrantRequestReason);
        var resolution = await w.Service.ResolveAsync(ExportWorld.Actor(w.Owner), world.Scope(ExportResolveModes.Submit, migration.DataGovernanceGrantId, ExportIntents.MigrationPackage), Guid.CreateVersion7(), Ct);
        Assert.NotNull(resolution.ExportAuthorizationId);
    }

    [Fact]
    public async Task C17TheRequesterCannotApproveAsTheTargetAndAFrozenTargetReceivesNothing()
    {
        using var world = new World();
        var w = world.W;
        // The requesting owner is also an owner of the target organization (same issuer and subject).
        w.AddUser(w.OtherOrg, w.Owner);
        w.Allow(ResourceTypeNames.Organization, w.OtherOrg, ManageConfiguration, w.Owner);
        var migration = await world.Grants.RequestAsync(ExportWorld.Actor(w.Owner), new RequestDataGovernanceGrantRequest(w.Org, ExportIntents.MigrationPackage, DataGovernanceGrantScopeKinds.Organization, null, w.OtherOrg, false,
            "Migration of the organization to the new tenant", HumanCommandStepUpGateEvidence), Guid.CreateVersion7(), Ct);
        await RefusedAsync(() => world.Grants.ApproveAsTargetAsync(ExportWorld.Actor(w.Owner), migration.DataGovernanceGrantId, new DecideDataGovernanceGrantRequest(w.OtherOrg, HumanCommandStepUpGateEvidence), Guid.CreateVersion7(), Ct), DataGovernanceErrorCodes.SelfApproval);

        var outsider = Guid.CreateVersion7();
        w.AddUser(w.OtherOrg, outsider);
        w.Allow(ResourceTypeNames.Organization, w.OtherOrg, ManageConfiguration, outsider);
        w.Store.Organizations.Single(o => o.OrganizationId == w.OtherOrg).OrganizationWriteFenceEnabled = true; // the target is being offboarded
        await RefusedAsync(() => world.Grants.ApproveAsTargetAsync(ExportWorld.Actor(outsider), migration.DataGovernanceGrantId, new DecideDataGovernanceGrantRequest(w.OtherOrg, HumanCommandStepUpGateEvidence), Guid.CreateVersion7(), Ct), AuthorityErrorCodes.OrganizationWriteFrozen);
        Assert.Null(w.Store.DataGovernanceGrants.Single(g => g.DataGovernanceGrantId == migration.DataGovernanceGrantId).TargetApprovedByUserId);
    }

    [Fact]
    public async Task C17AGovernanceExportStopsWhenItsRequesterIsNoLongerAnOwner()
    {
        using var world = new World();
        var w = world.W;
        w.AddRecord(w.FormA);
        var grant = await world.ApprovedAsync();
        // The requester loses manage_configuration before executing the grant: execution is refused (C17-B1).
        w.Deny(ResourceTypeNames.Organization, w.Org, ManageConfiguration, w.Owner);
        await RefusedAsync(() => w.Service.ResolveAsync(ExportWorld.Actor(w.Owner), world.Scope(ExportResolveModes.Submit, grant.DataGovernanceGrantId), Guid.CreateVersion7(), Ct), DataGovernanceErrorCodes.Required);
        Assert.Empty(w.Store.ExportAuthorizations);
        Assert.Equal(DataGovernanceGrantStatuses.Approved, w.Store.DataGovernanceGrants.Single().GrantStatusName);
    }

    /// <summary>WP-D: withholds every listed version (current and retained) of the record's Protected attachment.</summary>
    internal static ExportManifestV1 WithholdingEveryVersion(ExportManifestV1 manifest, ExportWorld.RecordFacts record, long revision, IReadOnlyList<int>? versions = null) => manifest with
    {
        Records = manifest.Records.Select(r => r.FormRecordId == record.FormRecordId ? r with { Documents = [] } : r).ToList(),
        Documents = manifest.Documents.Where(d => d.FormRecordId != record.FormRecordId).ToList(),
        WithheldDocuments = (versions ?? [1, 2]).Select(v => new ExportManifestWithheldDocumentV1(record.FormRecordId, record.AttachmentId!.Value, v, "Protected", revision, ExportManifestJsonV1.WithheldReasonPinRequired)).ToList(),
        Fidelity = ExportManifestJsonV1.PartialFidelity,
    };

    /// <summary>A schema 3 manifest stating exactly the Authority's facts for the governance export (complete projections, definitions, history).</summary>
    internal static ExportManifestV1 GovernanceManifest(ExportWorld w, ExportAuthorization authorization, DataGovernanceGrantState grant, Guid approver, ExportWorld.RecordFacts? historyOf = null)
    {
        var resolved = System.Text.Json.JsonSerializer.Deserialize<List<ExportResolvedRecord>>(authorization.ResolvedRecordsJson, CanonicalJson.Options)!;
        var resolution = new ExportScopeResolution(ExportResolveModes.Submit, authorization.ExportAuthorizationId, authorization.ExportJobId, resolved,
            System.Text.Json.JsonSerializer.Deserialize<List<Guid>>(authorization.ExportFormDefinitionIdsJson, CanonicalJson.Options)!, [], Convert.ToHexStringLower(authorization.ScopeDigest),
            Convert.ToHexStringLower(authorization.RecordSetDigest), null, authorization.GenerationDeadlineOn, w.State.AuthorizationRevision, Guid.CreateVersion7());
        var baseline = w.Manifest(resolution, w.Owner);
        var versionOf = resolved.Select(r => r.FormDefinitionId).Distinct().ToDictionary(f => f, _ => Guid.CreateVersion7());
        // BL-DOCSEC-01 DS-2a WP-D (C-255): a governance package carries the current version of each attachment and every retained version
        // (accepted on an attachment leaf of an earlier commit of the organization, below the current one, not disposed), from Authority facts.
        var resolvedById = resolved.ToDictionary(r => r.FormRecordId);
        List<int> VersionsOf(Guid recordId, Guid attachment)
        {
            var head = w.Store.Commits.Single(c => c.OrganizationId == w.Org && c.FormRecordId == recordId && c.CommittedOperationId == resolvedById[recordId].CommittedOperationId);
            var current = w.Store.ManifestLeaves.Single(l => l.RecordManifestCommitId == head.RecordManifestCommitId && l.ManifestItemId == attachment).AttachmentVersionNumber!.Value;
            var earlier = w.Store.Commits.Where(c => c.OrganizationId == w.Org && c.FormRecordId == recordId && c.CommittedContentRevision < head.CommittedContentRevision).Select(c => c.RecordManifestCommitId).ToHashSet();
            var disposed = w.Store.RecordContentDispositions.Where(d => d.OrganizationId == w.Org && d.FormRecordId == recordId && d.DisposedFileAttachmentId == attachment).Select(d => d.DisposedAttachmentVersionNumber).ToHashSet();
            return w.Store.ManifestLeaves.Where(l => earlier.Contains(l.RecordManifestCommitId) && l.ManifestItemKindCode == (byte)ManifestItemKind.Attachment && l.ManifestItemId == attachment)
                .Select(l => l.AttachmentVersionNumber ?? 0).Where(v => v > 0 && v < current && !disposed.Contains(v)).Append(current).Distinct().Order().ToList();
        }

        var records = baseline.Records.Select(r => r with
        {
            FormVersionId = versionOf[r.FormDefinitionId],
            Documents = r.Documents.SelectMany(d => VersionsOf(r.FormRecordId, d.FileAttachmentId).Select(v => new ExportManifestDocumentReferenceV1(d.FileAttachmentId, v))).ToList(),
        }).ToList();
        var documents = baseline.Documents.SelectMany(d => VersionsOf(d.FormRecordId, d.FileAttachmentId).Select(v => d with { VersionNumber = v })).ToList();
        var definitions = resolution.FormDefinitionIds.Select(f => new ExportManifestDefinitionV3(f, $"definitions/forms/{f:D}.json",
            [new ExportManifestDefinitionVersionV3(versionOf.TryGetValue(f, out var v) ? v : Guid.CreateVersion7(), 1, $"definitions/versions/{(versionOf.TryGetValue(f, out var vv) ? vv : Guid.Empty):D}.json",
                // Review C17-m6: the version's registered layout digest.
                w.Store.PublishedVersions.Where(p => p.FormDefinitionId == f && p.FormVersionNumber == 1).Select(p => Convert.ToHexStringLower(p.LayoutDigest)).FirstOrDefault() ?? new string('e', 64))])).ToList();
        var histories = new List<ExportManifestHistoryV3>();
        if (authorization.RecordHistoryIncluded)
        {
            // WP-D: the history is exact (format §4): every record carries its newest min(N, R - 1) revisions below the exported revision R
            // (`historyOf` first).
            foreach (var recordId in resolved.Select(r => r.FormRecordId).OrderBy(id => id == historyOf?.FormRecordId ? 0 : 1))
            {
                var exported = resolvedById[recordId].CommittedContentRevision;
                var count = (int)Math.Min(w.Options.MaximumHistoryRevisionsPerRecord, exported - 1);
                var revisions = new List<ExportManifestHistoryRevisionV3>();
                for (var revision = exported - count; revision < exported; revision++)
                {
                    var earlier = w.Store.Commits.Single(c => c.OrganizationId == w.Org && c.FormRecordId == recordId && c.CommittedContentRevision == revision);
                    // Review C17-m5: the revision carries the accepted commit's leaf count and its field items.
                    var items = w.Store.ManifestLeaves.Where(l => l.RecordManifestCommitId == earlier.RecordManifestCommitId && l.ManifestItemKindCode is (byte)ManifestItemKind.FieldValue or (byte)ManifestItemKind.FieldSelection)
                        .Select(l => new ExportManifestItemV1(((ManifestItemKind)l.ManifestItemKindCode).ToString(), l.ManifestItemId, Guid.Empty, null)).ToList();
                    revisions.Add(new ExportManifestHistoryRevisionV3(revision, earlier.CommittedOperationId, $"history/{recordId:D}/{revision}.json", earlier.ManifestLeafCount, items));
                }

                if (revisions.Count > 0)
                {
                    histories.Add(new ExportManifestHistoryV3(recordId, revisions));
                }
            }
        }

        var entries = baseline.Entries.Select(e => e.EntryName).Concat(definitions.SelectMany(d => d.Versions.Select(v => v.EntryName).Prepend(d.EntryName))).Concat(histories.SelectMany(h => h.Revisions.Select(r => r.EntryName))).Append("identities/principals.json")
            .Select(name => new ExportManifestEntryV1(name, new string('d', 64), 10)).DistinctBy(e => e.EntryName).ToList();
        return baseline with
        {
            SchemaVersion = ExportManifestJsonV1.SchemaVersion3,
            Intent = authorization.ExportIntentName,
            Records = records,
            Documents = documents,
            Fields = baseline.Fields.Select(f => f with { LabelLanguage = "en" }).ToList(),
            FormVersions = records.Select(r => (r.FormDefinitionId, r.FormVersionId)).Distinct().Select(x => new ExportManifestFormVersionV1(x.FormDefinitionId, x.FormVersionId, "en")).ToList(),
            Entries = entries,
            Governance = new ExportManifestGovernanceV3(grant.DataGovernanceGrantId, grant.GrantScopeKind, grant.FormDefinitionId, approver, grant.TargetOrganizationId, null, authorization.RecordHistoryIncluded, authorization.ExcludedChallengedRecordCount, RetainedVersionsComplete: true),
            Definitions = definitions,
            Histories = histories,
            IdentitiesEntryName = "identities/principals.json",
        };
    }
}
