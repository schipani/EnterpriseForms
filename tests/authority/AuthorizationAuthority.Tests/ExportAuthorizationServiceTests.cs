using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Features.Audit;
using AuthorizationAuthority.Application.Features.Exports;
using AuthorizationAuthority.Application.Features.SecurityCommands;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.Journal;
using AuthorizationAuthority.Domain.Features.Organizations;
using Xunit;

namespace AuthorizationAuthority.Tests;

/// <summary>
/// Phase C12 WP1 (WP-0 §3.3, §3.4; AC-C12-01, 06, 08, 09, 12, 14): scope resolution from Authority facts only, the single non-enumerating
/// answer and the check order, bounds, child-form permission, step-up, session binding and resume, Check refusals, revocation, the journal,
/// and no authorization-revision change for any call.
/// </summary>
public sealed class ExportAuthorizationServiceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<AuthorityException> RefusedAsync(Func<Task> action, string code)
    {
        var ex = await Assert.ThrowsAsync<AuthorityException>(action);
        Assert.Equal(code, ex.ErrorCode);
        return ex;
    }

    private static List<SecurityJournalEntry> ExportJournal(ExportWorld w) => w.Store.Journal.Where(j => j.JournalEventKind.StartsWith("Export", StringComparison.Ordinal)).ToList();

    [Fact]
    public async Task C17AFrozenOrganizationAuthorizesNoExportOutsideItsOffboardingExportStage()
    {
        using var w = new ExportWorld();
        w.AddRecord(w.FormA);
        w.AllowExport(w.FormA, w.Owner);
        w.State.OrganizationWriteFenceEnabled = true; // the offboarding freeze of this organization
        await RefusedAsync(() => w.Service.ResolveAsync(ExportWorld.Actor(w.Owner), w.FormScope(ExportResolveModes.Submit), Guid.CreateVersion7(), Ct), AuthorityErrorCodes.OrganizationWriteFrozen);
        Assert.Empty(w.Store.ExportAuthorizations);
        // C17 review C17-B1: while frozen nothing else is authorized, previews included; only the Organization-scope full export of a case that
        // awaits its Export stage passes (OrganizationOffboardingTests), never a MigrationPackage or a Form-scope export.
        await RefusedAsync(() => w.Service.ResolveAsync(ExportWorld.Actor(w.Owner), w.FormScope(ExportResolveModes.Preview), Guid.CreateVersion7(), Ct), AuthorityErrorCodes.OrganizationWriteFrozen);
        foreach (var intent in new[] { "FullTenantAuthorized", "MigrationPackage" })
        {
            var refusal = await Record.ExceptionAsync(() => w.Service.ResolveAsync(ExportWorld.Actor(w.Owner), w.FormScope(ExportResolveModes.Submit) with { ExportIntent = intent }, Guid.CreateVersion7(), Ct));
            Assert.True(refusal is AuthorityException, intent);
            Assert.Empty(w.Store.ExportAuthorizations);
        }

        // Another organization's freeze leaves this organization's exports alone.
        w.State.OrganizationWriteFenceEnabled = false;
        w.Store.Organizations.Single(o => o.OrganizationId == w.OtherOrg).OrganizationWriteFenceEnabled = true;
        Assert.NotNull((await w.Service.ResolveAsync(ExportWorld.Actor(w.Owner), w.FormScope(ExportResolveModes.Submit), Guid.CreateVersion7(), Ct)).ExportAuthorizationId);
    }

    [Fact]
    public async Task PreviewResolvesTheFormFromAuthorityFactsAndPersistsNothing()
    {
        using var w = new ExportWorld();
        var a = w.AddRecord(w.FormA);
        var b = w.AddRecord(w.FormA);
        var foreignForm = w.AddRecord(w.FormB); // discoverable, but bound to another form by the registry
        w.AddRecord(w.FormA, withContent: false); // a pending creation: nothing to export
        var hidden = w.AddRecord(w.FormA);
        w.Deny(ResourceTypeNames.FormRecord, hidden.FormRecordId, "discover", w.Owner);
        w.AllowExport(w.FormA, w.Owner);
        var before = w.Revisions();

        var preview = await w.Service.ResolveAsync(ExportWorld.Actor(w.Owner), w.FormScope(ExportResolveModes.Preview), Guid.CreateVersion7(), Ct);

        Assert.Null(preview.ExportAuthorizationId);
        Assert.Equal(new[] { a.FormRecordId, b.FormRecordId }.Order(), preview.Records.Select(r => r.FormRecordId).Order());
        Assert.All(preview.Records, r => Assert.Equal(w.FormA, r.FormDefinitionId));
        Assert.DoesNotContain(preview.Records, r => r.FormRecordId == foreignForm.FormRecordId);
        Assert.Equal(w.Records[a.FormRecordId].Head!.CommittedOperationId, preview.Records.Single(r => r.FormRecordId == a.FormRecordId).CommittedOperationId);
        Assert.Equal([w.FormA], preview.FormDefinitionIds);
        Assert.Contains(preview.Fields, f => f.FieldDefinitionId == w.FieldA2 && f.FieldClassification == "Confidential");
        Assert.Equal(64, preview.RecordSetDigestHex.Length);
        Assert.Empty(w.Store.ExportAuthorizations);
        Assert.Empty(ExportJournal(w));
        Assert.Equal(before, w.Revisions());
    }

    [Fact]
    public async Task RecordListFormsComeFromTheRegistryAndChildrenOnlyFromAuthorityParentEdges()
    {
        using var w = new ExportWorld();
        var parent = w.AddRecord(w.FormA);
        var child = w.AddRecord(w.FormB, parent: parent.FormRecordId);
        var unlinked = w.AddRecord(w.FormB); // a "child" only a business row could claim: no Authority parent edge
        var grandchild = w.AddRecord(w.FormB, parent: child.FormRecordId);
        w.AllowExport(w.FormA, w.Owner);
        w.AllowExport(w.FormB, w.Owner);

        var resolution = await w.Service.ResolveAsync(ExportWorld.Actor(w.Owner), w.ListScope(ExportResolveModes.Preview, [parent.FormRecordId], related: true), Guid.CreateVersion7(), Ct);

        Assert.Equal(new[] { parent.FormRecordId, child.FormRecordId, grandchild.FormRecordId }.Order(), resolution.Records.Select(r => r.FormRecordId).Order());
        Assert.DoesNotContain(resolution.Records, r => r.FormRecordId == unlinked.FormRecordId);
        Assert.Equal(parent.FormRecordId, resolution.Records.Single(r => r.FormRecordId == child.FormRecordId).ParentFormRecordId);
        Assert.Equal(w.FormB, resolution.Records.Single(r => r.FormRecordId == child.FormRecordId).FormDefinitionId);
        Assert.Equal(new[] { w.FormA, w.FormB }.Order(), resolution.FormDefinitionIds.Order());

        // A child the caller cannot discover is not part of the projection (and its own children are not reached through it).
        w.Deny(ResourceTypeNames.FormRecord, child.FormRecordId, "discover", w.Owner);
        var narrowed = await w.Service.ResolveAsync(ExportWorld.Actor(w.Owner), w.ListScope(ExportResolveModes.Preview, [parent.FormRecordId], related: true), Guid.CreateVersion7(), Ct);
        Assert.Equal([parent.FormRecordId], narrowed.Records.Select(r => r.FormRecordId));
    }

    [Fact]
    public async Task OneInaccessibleIdGivesTheSameAnswerWhateverTheCause()
    {
        using var w = new ExportWorld();
        var visible = w.AddRecord(w.FormA);
        var undiscoverable = w.AddRecord(w.FormA);
        w.Deny(ResourceTypeNames.FormRecord, undiscoverable.FormRecordId, "discover", w.Owner);
        var pending = w.AddRecord(w.FormA, withContent: false);
        var revoked = w.AddRecord(w.FormA);
        w.Store.Resources.Single(r => r.ResourceEntityId == revoked.FormRecordId).ResourceLifecycleState = ResourceLifecycleStates.Revoked;
        var foreign = w.AddRecord(w.FormA, organizationId: w.OtherOrg);
        w.Allow(ResourceTypeNames.FormRecord, foreign.FormRecordId, "discover", w.Owner);
        w.AllowExport(w.FormA, w.Owner);

        var answers = new List<(int Status, string Message)>();
        foreach (var bad in new[] { undiscoverable.FormRecordId, pending.FormRecordId, revoked.FormRecordId, foreign.FormRecordId, Guid.CreateVersion7() })
        {
            var ex = await RefusedAsync(() => w.Service.ResolveAsync(ExportWorld.Actor(w.Owner), w.ListScope(ExportResolveModes.Preview, [visible.FormRecordId, bad]), Guid.CreateVersion7(), Ct), ExportErrorCodes.ScopeNotAvailable);
            answers.Add((ex.HttpStatusCode, ex.Message));
        }

        Assert.Single(answers.Distinct());
        Assert.Equal(404, answers[0].Status);
        var form = await RefusedAsync(() => w.Service.ResolveAsync(ExportWorld.Actor(w.Owner), w.FormScope(ExportResolveModes.Preview, form: Guid.CreateVersion7()), Guid.CreateVersion7(), Ct), ExportErrorCodes.ScopeNotAvailable);
        Assert.Equal(answers[0].Message, form.Message);
    }

    [Fact]
    public async Task ExportPermissionIsCheckedOnlyAfterDiscoverabilityAndRequiredOnEveryForm()
    {
        using var w = new ExportWorld();
        var parent = w.AddRecord(w.FormA);
        w.AddRecord(w.FormB, parent: parent.FormRecordId);
        var hidden = w.AddRecord(w.FormA);
        w.Deny(ResourceTypeNames.FormRecord, hidden.FormRecordId, "discover", w.Owner);

        // Undiscoverable id and no export permission anywhere: 404, and export_records was never evaluated.
        await RefusedAsync(() => w.Service.ResolveAsync(ExportWorld.Actor(w.Owner), w.ListScope(ExportResolveModes.Preview, [parent.FormRecordId, hidden.FormRecordId]), Guid.CreateVersion7(), Ct), ExportErrorCodes.ScopeNotAvailable);
        Assert.DoesNotContain(w.SpiceDb.Checks, c => c.Permission == ExportAuthorizationService.ExportRecordsPermission);

        // Read does not confer export.
        await RefusedAsync(() => w.Service.ResolveAsync(ExportWorld.Actor(w.Owner), w.ListScope(ExportResolveModes.Preview, [parent.FormRecordId]), Guid.CreateVersion7(), Ct), ExportErrorCodes.PermissionRequired);

        // export_records on the parent form only: a child form without it refuses the export (DR-5).
        w.AllowExport(w.FormA, w.Owner);
        Assert.Single((await w.Service.ResolveAsync(ExportWorld.Actor(w.Owner), w.ListScope(ExportResolveModes.Preview, [parent.FormRecordId]), Guid.CreateVersion7(), Ct)).Records);
        var child = await RefusedAsync(() => w.Service.ResolveAsync(ExportWorld.Actor(w.Owner), w.ListScope(ExportResolveModes.Preview, [parent.FormRecordId], related: true), Guid.CreateVersion7(), Ct), ExportErrorCodes.PermissionRequired);
        Assert.Equal(403, child.HttpStatusCode);
        w.AllowExport(w.FormB, w.Owner);
        Assert.Equal(2, (await w.Service.ResolveAsync(ExportWorld.Actor(w.Owner), w.ListScope(ExportResolveModes.Preview, [parent.FormRecordId], related: true), Guid.CreateVersion7(), Ct)).Records.Count);
    }

    [Fact]
    public async Task OrganizationRolesGiveNoExportOrRecordsBeyondTheProjection()
    {
        using var w = new ExportWorld();
        var record = w.AddRecord(w.FormA);
        w.Store.Edges.Add(new() { AuthorityRelationshipEdgeId = Guid.CreateVersion7(), OrganizationId = w.Org, ResourceTypeName = ResourceTypeNames.Organization, ResourceEntityId = w.Org, RelationshipName = OrganizationRoleNames.OrganizationOwner, SubjectTypeName = ResourceTypeNames.User, SubjectEntityId = w.Other });
        w.Store.Edges.Add(new() { AuthorityRelationshipEdgeId = Guid.CreateVersion7(), OrganizationId = w.Org, ResourceTypeName = ResourceTypeNames.Organization, ResourceEntityId = w.Org, RelationshipName = OrganizationRoleNames.SystemAdministrator, SubjectTypeName = ResourceTypeNames.User, SubjectEntityId = w.Other });
        w.AllowExport(w.FormA, w.Other);

        // An Organization Owner and System Administrator with export permission but no record read finds nothing to export.
        await RefusedAsync(() => w.Service.ResolveAsync(ExportWorld.Actor(w.Other), w.FormScope(ExportResolveModes.Preview, user: w.Other), Guid.CreateVersion7(), Ct), ExportErrorCodes.ScopeNotAvailable);
        await RefusedAsync(() => w.Service.ResolveAsync(ExportWorld.Actor(w.Other), w.ListScope(ExportResolveModes.Preview, [record.FormRecordId], user: w.Other), Guid.CreateVersion7(), Ct), ExportErrorCodes.ScopeNotAvailable);
    }

    [Fact]
    public async Task BoundsAndUnavailableIntentsAndFormatsAreRefusedAndCreateNothing()
    {
        using var w = new ExportWorld();
        w.Options.MaximumRecords = 2;
        for (var i = 0; i < 3; i++)
        {
            w.AddRecord(w.FormA);
        }

        w.AllowExport(w.FormA, w.Owner);
        var job = Guid.CreateVersion7();
        var tooLarge = await RefusedAsync(() => w.Service.ResolveAsync(ExportWorld.Actor(w.Owner), w.FormScope(ExportResolveModes.Submit, job), Guid.CreateVersion7(), Ct), ExportErrorCodes.ScopeTooLarge);
        Assert.Equal(422, tooLarge.HttpStatusCode);
        Assert.Empty(w.Store.ExportAuthorizations);
        var refused = Assert.Single(ExportJournal(w));
        Assert.Equal(ExportJournalKinds.Refused, refused.JournalEventKind);
        Assert.Contains(ExportErrorCodes.ScopeTooLarge, refused.JournalEventBodyJson, StringComparison.Ordinal);
        Assert.Matches("\"scope_digest\":\"[0-9a-f]{64}\"", refused.JournalEventBodyJson);
        Assert.DoesNotContain(w.SpiceDb.Checks, c => c.Permission == ExportAuthorizationService.ExportRecordsPermission);

        await RefusedAsync(() => w.Service.ResolveAsync(ExportWorld.Actor(w.Owner), w.ListScope(ExportResolveModes.Preview, Enumerable.Range(0, 501).Select(_ => Guid.CreateVersion7()).ToList()), Guid.CreateVersion7(), Ct), ExportErrorCodes.ScopeTooLarge);
        // Phase C17 (OD-AI-15, PB13-12): the governance intents exist now but need a data-governance grant; any other intent is unavailable.
        foreach (var intent in new[] { "FullTenantAuthorized", "MigrationPackage" })
        {
            await RefusedAsync(() => w.Service.ResolveAsync(ExportWorld.Actor(w.Owner), w.FormScope(ExportResolveModes.Preview) with { ExportIntent = intent }, Guid.CreateVersion7(), Ct), DataGovernanceErrorCodes.Required);
        }

        await RefusedAsync(() => w.Service.ResolveAsync(ExportWorld.Actor(w.Owner), w.FormScope(ExportResolveModes.Preview) with { ExportIntent = "Everything" }, Guid.CreateVersion7(), Ct), ExportErrorCodes.IntentNotAvailable);

        await RefusedAsync(() => w.Service.ResolveAsync(ExportWorld.Actor(w.Owner), w.FormScope(ExportResolveModes.Preview, format: ExportFormatsNames.Csv, documents: true), Guid.CreateVersion7(), Ct), ExportErrorCodes.FormatNotAvailable);
        await RefusedAsync(() => w.Service.ResolveAsync(ExportWorld.Actor(w.Owner), w.FormScope(ExportResolveModes.Preview) with { ExportFormat = "Xml" }, Guid.CreateVersion7(), Ct), ExportErrorCodes.FormatNotAvailable);
    }

    [Fact]
    public async Task SubmissionNeedsStepUpAndIsIdempotentPerJob()
    {
        using var w = new ExportWorld();
        w.AddRecord(w.FormA);
        w.AllowExport(w.FormA, w.Owner);
        var job = Guid.CreateVersion7();
        await RefusedAsync(() => w.Service.ResolveAsync(ExportWorld.Actor(w.Owner), w.FormScope(ExportResolveModes.Submit, job) with { StepUpEvidence = null }, Guid.CreateVersion7(), Ct), AuthorityErrorCodes.StepUpRequired);
        w.StepUp = HumanCommandStepUpGate.Unavailable;
        await RefusedAsync(() => w.Service.ResolveAsync(ExportWorld.Actor(w.Owner), w.FormScope(ExportResolveModes.Submit, job), Guid.CreateVersion7(), Ct), HumanCommandStepUpGate.UnavailableReasonCode);
        Assert.Empty(w.Store.ExportAuthorizations);
        Assert.Equal(2, ExportJournal(w).Count(j => j.JournalEventKind == ExportJournalKinds.Refused));

        w.StepUp = HumanCommandStepUpGate.Create(HumanCommandStepUpGate.SyntheticMode, "Testing", "TestIdentityProvider");
        var first = await w.Service.ResolveAsync(ExportWorld.Actor(w.Owner), w.FormScope(ExportResolveModes.Submit, job), Guid.CreateVersion7(), Ct);
        var replay = await w.Service.ResolveAsync(ExportWorld.Actor(w.Owner), w.FormScope(ExportResolveModes.Submit, job), Guid.CreateVersion7(), Ct);
        Assert.NotNull(first.ExportAuthorizationId);
        Assert.Equal(first.ExportAuthorizationId, replay.ExportAuthorizationId);
        Assert.Single(w.Store.ExportAuthorizations);
        Assert.Single(ExportJournal(w), j => j.JournalEventKind == ExportJournalKinds.Authorized);
        var row = w.Store.ExportAuthorizations.Single();
        Assert.Equal(w.Owner, row.RequestedByAuthorityUserId);
        Assert.Equal(job, row.ExportJobId);
        Assert.Equal(first.RecordSetDigestHex, Convert.ToHexStringLower(row.RecordSetDigest));

        // Another user's submission for the same job id: the same answer as an unknown authorization.
        w.AllowExport(w.FormA, w.Reader);
        foreach (var record in w.Records.Keys)
        {
            w.Allow(ResourceTypeNames.FormRecord, record, "discover", w.Reader);
        }

        await RefusedAsync(() => w.Service.ResolveAsync(ExportWorld.Actor(w.Reader), w.FormScope(ExportResolveModes.Submit, job, user: w.Reader), Guid.CreateVersion7(), Ct), ExportErrorCodes.AuthorizationNotAvailable);
        Assert.Equal(w.Owner, w.Store.ExportAuthorizations.Single().RequestedByAuthorityUserId);
    }

    [Fact]
    public async Task ResumeRebindsTheSessionAtomicallyAndRequiresAnUnchangedRecordSet()
    {
        using var w = new ExportWorld();
        w.AddRecord(w.FormA);
        w.AllowExport(w.FormA, w.Owner);
        var job = Guid.CreateVersion7();
        var submitted = await w.Service.ResolveAsync(ExportWorld.Actor(w.Owner), w.FormScope(ExportResolveModes.Submit, job), Guid.CreateVersion7(), Ct);
        var id = submitted.ExportAuthorizationId!.Value;
        var oldSession = w.SessionOf(w.Owner);
        var newSession = w.NewSession(w.Owner);

        // Another session neither advances nor re-submits; it must resume (with step-up).
        await RefusedAsync(() => w.Service.CheckGenerationAsync(ExportWorld.Actor(w.Owner), id, new(w.Org, newSession), Guid.CreateVersion7(), Ct), ExportErrorCodes.ResumeRequired);
        await RefusedAsync(() => w.Service.ResolveAsync(ExportWorld.Actor(w.Owner), w.FormScope(ExportResolveModes.Submit, job) with { SessionDigestBase64 = newSession }, Guid.CreateVersion7(), Ct), ExportErrorCodes.ResumeRequired);
        await RefusedAsync(() => w.Service.ResolveAsync(ExportWorld.Actor(w.Owner), w.FormScope(ExportResolveModes.Resume, job) with { SessionDigestBase64 = newSession, StepUpEvidence = null }, Guid.CreateVersion7(), Ct), AuthorityErrorCodes.StepUpRequired);

        var resumed = await w.Service.ResolveAsync(ExportWorld.Actor(w.Owner), w.FormScope(ExportResolveModes.Resume, job) with { SessionDigestBase64 = newSession }, Guid.CreateVersion7(), Ct);
        Assert.Equal(id, resumed.ExportAuthorizationId);
        Assert.Single(ExportJournal(w), j => j.JournalEventKind == ExportJournalKinds.Rebound);
        await w.Service.CheckGenerationAsync(ExportWorld.Actor(w.Owner), id, new(w.Org, newSession), Guid.CreateVersion7(), Ct);
        await RefusedAsync(() => w.Service.CheckGenerationAsync(ExportWorld.Actor(w.Owner), id, new(w.Org, oldSession), Guid.CreateVersion7(), Ct), ExportErrorCodes.ResumeRequired);

        // The record set moved (a new discoverable record of the form): resume refuses and the authorization is revoked.
        w.AddRecord(w.FormA);
        var third = w.NewSession(w.Owner);
        await RefusedAsync(() => w.Service.ResolveAsync(ExportWorld.Actor(w.Owner), w.FormScope(ExportResolveModes.Resume, job) with { SessionDigestBase64 = third }, Guid.CreateVersion7(), Ct), ExportErrorCodes.ScopeChanged);
        Assert.Equal(ExportRevocationReasonsNames.ScopeChanged, w.Store.ExportAuthorizations.Single().AuthorizationRevocationReasonCode);
        await RefusedAsync(() => w.Service.CheckGenerationAsync(ExportWorld.Actor(w.Owner), id, new(w.Org, newSession), Guid.CreateVersion7(), Ct), ExportErrorCodes.AuthorizationRevoked);
    }

    [Fact]
    public async Task CheckRefusesAnotherUserSessionRevocationExpiryAndLostPermission()
    {
        using var w = new ExportWorld();
        w.AddRecord(w.FormA);
        w.AllowExport(w.FormA, w.Owner);
        var submitted = await w.Service.ResolveAsync(ExportWorld.Actor(w.Owner), w.FormScope(ExportResolveModes.Submit), Guid.CreateVersion7(), Ct);
        var id = submitted.ExportAuthorizationId!.Value;
        var row = w.Store.ExportAuthorizations.Single();
        ExportAuthorizationCheckRequest Generation(string? session = null) => new(w.Org, session ?? w.SessionOf(w.Owner));

        var ok = await w.Service.CheckGenerationAsync(ExportWorld.Actor(w.Owner), id, Generation(), Guid.CreateVersion7(), Ct);
        Assert.Equal(submitted.RecordSetDigestHex, ok.RecordSetDigestHex);
        Assert.Null(ok.Publication);

        await RefusedAsync(() => w.Service.CheckGenerationAsync(ExportWorld.Actor(w.Reader), id, Generation(w.SessionOf(w.Reader)), Guid.CreateVersion7(), Ct), ExportErrorCodes.AuthorizationNotAvailable);
        await RefusedAsync(() => w.Service.CheckGenerationAsync(ExportWorld.Actor(w.Owner), id, Generation(w.SessionOf(w.Reader)), Guid.CreateVersion7(), Ct), ExportErrorCodes.SessionInvalid);
        await RefusedAsync(() => w.Service.CheckGenerationAsync(ExportWorld.Actor(w.Owner), id, Generation(w.NewSession(w.Owner)), Guid.CreateVersion7(), Ct), ExportErrorCodes.ResumeRequired);

        w.Deny(ResourceTypeNames.FormDefinition, w.FormA, ExportAuthorizationService.ExportRecordsPermission, w.Owner);
        await RefusedAsync(() => w.Service.CheckGenerationAsync(ExportWorld.Actor(w.Owner), id, Generation(), Guid.CreateVersion7(), Ct), ExportErrorCodes.PermissionRequired);
        w.AllowExport(w.FormA, w.Owner);

        row.ScopeExpiresOn = DateTimeOffset.UtcNow.AddSeconds(-1);
        await RefusedAsync(() => w.Service.CheckGenerationAsync(ExportWorld.Actor(w.Owner), id, Generation(), Guid.CreateVersion7(), Ct), ExportErrorCodes.Expired);
        row.ScopeExpiresOn = null;
        row.GenerationDeadlineOn = DateTimeOffset.UtcNow.AddSeconds(-1);
        await RefusedAsync(() => w.Service.CheckGenerationAsync(ExportWorld.Actor(w.Owner), id, Generation(), Guid.CreateVersion7(), Ct), ExportErrorCodes.Expired);
        row.GenerationDeadlineOn = DateTimeOffset.UtcNow.AddHours(1);

        w.Store.Sessions.Single(s => s.SessionSecretDigest.AsSpan().SequenceEqual(w.Sessions[w.Owner])).SessionRevokedOn = DateTimeOffset.UtcNow;
        await RefusedAsync(() => w.Service.CheckGenerationAsync(ExportWorld.Actor(w.Owner), id, Generation(), Guid.CreateVersion7(), Ct), ExportErrorCodes.SessionInvalid);
    }

    [Fact]
    public async Task RevokeIsRevokeOnlyForTheRequesterOrTheWorkload()
    {
        using var w = new ExportWorld();
        w.AddRecord(w.FormA);
        w.AllowExport(w.FormA, w.Owner);
        var job = Guid.CreateVersion7();
        var submitted = await w.Service.ResolveAsync(ExportWorld.Actor(w.Owner), w.FormScope(ExportResolveModes.Submit, job), Guid.CreateVersion7(), Ct);
        var id = submitted.ExportAuthorizationId!.Value;

        await RefusedAsync(() => w.Service.RevokeAsync(ExportWorld.Actor(w.Reader), new(w.Org, id, null, "CANCELLED"), Guid.CreateVersion7(), Ct), ExportErrorCodes.AuthorizationNotAvailable);
        var revoked = await w.Service.RevokeAsync(ExportWorld.Actor(w.Owner), new(w.Org, id, null, "CANCELLED"), Guid.CreateVersion7(), Ct);
        Assert.False(revoked.AlreadyRevoked);
        var again = await w.Service.RevokeAsync(null, new(w.Org, null, job, "EXPIRED"), Guid.CreateVersion7(), Ct);
        Assert.True(again.AlreadyRevoked);
        Assert.Equal("CANCELLED", again.ReasonCode);
        var row = w.Store.ExportAuthorizations.Single();
        Assert.Equal(ExportRevokersNames.Requester, row.AuthorizationRevokedByName);
        Assert.Single(ExportJournal(w), j => j.JournalEventKind == ExportJournalKinds.Revoked);
        await RefusedAsync(() => w.Service.CheckGenerationAsync(ExportWorld.Actor(w.Owner), id, new(w.Org, w.SessionOf(w.Owner)), Guid.CreateVersion7(), Ct), ExportErrorCodes.AuthorizationRevoked);
        await RefusedAsync(() => w.Service.ResolveAsync(ExportWorld.Actor(w.Owner), w.FormScope(ExportResolveModes.Submit, job), Guid.CreateVersion7(), Ct), ExportErrorCodes.AuthorizationRevoked);
    }

    [Fact]
    public async Task NoExportAuthorizationCallChangesAnyRevisionOrIssuesASecurityCommand()
    {
        using var w = new ExportWorld();
        w.AddRecord(w.FormA);
        w.AllowExport(w.FormA, w.Owner);
        var before = w.Revisions();
        var actor = ExportWorld.Actor(w.Owner);
        var job = Guid.CreateVersion7();
        await w.Service.ResolveAsync(actor, w.FormScope(ExportResolveModes.Preview), Guid.CreateVersion7(), Ct);
        var submitted = await w.Service.ResolveAsync(actor, w.FormScope(ExportResolveModes.Submit, job), Guid.CreateVersion7(), Ct);
        var id = submitted.ExportAuthorizationId!.Value;
        var session = w.NewSession(w.Owner);
        await w.Service.ResolveAsync(actor, w.FormScope(ExportResolveModes.Resume, job) with { SessionDigestBase64 = session }, Guid.CreateVersion7(), Ct);
        w.Sessions[w.Owner] = Convert.FromBase64String(session);
        await w.Service.CheckGenerationAsync(actor, id, new(w.Org, session), Guid.CreateVersion7(), Ct);
        await w.Service.BindPublicationAsync(actor, id, w.Bind(w.Manifest(submitted, w.Owner), w.Owner), Guid.CreateVersion7(), Ct);
        var download = await w.Service.IssueDownloadAuthorizationAsync(actor, id, new(w.Org, session, HumanCommandStepUpGate.SyntheticStepUpEvidence), Guid.CreateVersion7(), Ct);
        await w.Service.ConsumeDownloadAuthorizationAsync(actor, id, download.ExportDownloadAuthorizationId, new(w.Org, session), Guid.CreateVersion7(), Ct);
        await w.Service.CheckDownloadAsync(actor, id, new(w.Org, session, download.ExportDownloadAuthorizationId), Guid.CreateVersion7(), Ct);
        await w.Service.RevokeAsync(actor, new(w.Org, id, null, "CANCELLED"), Guid.CreateVersion7(), Ct);
        _ = w.Service.GetSigningKeys();

        Assert.Equal(before, w.Revisions());
        Assert.Empty(w.Store.Commands);
        Assert.Equal(
            [ExportJournalKinds.Authorized, ExportJournalKinds.Rebound, ExportJournalKinds.Published, ExportJournalKinds.DownloadAuthorized, ExportJournalKinds.DownloadStarted, ExportJournalKinds.Revoked],
            ExportJournal(w).Select(j => j.JournalEventKind));
        Assert.All(ExportJournal(w), j => Assert.Equal(JournalStreamNames.Audit, j.JournalStreamName));
    }

    [Fact]
    public async Task TheJournalHoldsDigestsAndIdentifiersButNoRecordIdsValuesOrNames()
    {
        using var w = new ExportWorld();
        var record = w.AddRecord(w.FormA);
        w.AllowExport(w.FormA, w.Owner);
        var actor = ExportWorld.Actor(w.Owner);
        var submitted = await w.Service.ResolveAsync(actor, w.FormScope(ExportResolveModes.Submit), Guid.CreateVersion7(), Ct);
        var manifest = w.Manifest(submitted, w.Owner);
        var publication = await w.Service.BindPublicationAsync(actor, submitted.ExportAuthorizationId!.Value, w.Bind(manifest, w.Owner), Guid.CreateVersion7(), Ct);
        var bodies = string.Join('\n', ExportJournal(w).Select(j => j.JournalEventBodyJson));

        Assert.Contains(submitted.RecordSetDigestHex, bodies, StringComparison.Ordinal);
        Assert.Contains(submitted.ScopeDigestHex, bodies, StringComparison.Ordinal);
        Assert.Contains(publication.ManifestSha256Hex, bodies, StringComparison.Ordinal);
        Assert.DoesNotContain(record.FormRecordId.ToString("D"), bodies, StringComparison.Ordinal);
        Assert.DoesNotContain("Surname", bodies, StringComparison.Ordinal);
        Assert.DoesNotContain("records/", bodies, StringComparison.Ordinal);
        Assert.DoesNotContain(record.Items[0].ItemId.ToString("D"), bodies, StringComparison.Ordinal);

        // Every export journal kind is allowlisted (shape-checked) on the audit timeline, and an export is never journaled as a search.
        foreach (var kind in typeof(ExportJournalKinds).GetFields().Select(f => (string)f.GetValue(null)!))
        {
            Assert.True(SecurityCommandTimelineCatalog.AuditKinds.ContainsKey(kind), kind);
        }

        Assert.DoesNotContain(w.Store.Journal, j => j.JournalEventKind is "FieldSearchExecuted" or "SearchCatalogueIssued");
        Assert.True(SecurityCommandTimelineCatalog.CommandKinds.ContainsKey(nameof(SecurityCommandKind.UpdateRecordExporters)));
    }
}

internal static class ExportRevocationReasonsNames
{
    public const string ScopeChanged = "SCOPE_CHANGED";
}

internal static class ExportRevokersNames
{
    public const string Requester = "Requester";
}
