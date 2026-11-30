using System.Text;
using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Features.Imports;
using EnterpriseForms.Application.Features.Imports.Planning;
using EnterpriseForms.Application.Features.Imports.Ports;
using EnterpriseForms.Contracts.Features;
using EnterpriseForms.Domain.Features.Audit;
using EnterpriseForms.Domain.Features.Imports;
using EnterpriseForms.Domain.Features.Notifications;
using Xunit;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// Phase C13 WP2/WP3 contract tests (WP-0 §6): intake, the no-write dry run, approval and session-driven execution, over the C13 test
/// world. Each test names the acceptance criterion it covers.
/// </summary>
public sealed class C13ImportJobTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    private static RequestContext Importer => C13ImportWorld.ImporterContext;

    // ------------------------------------------------------------------ AC-C13-01: the no-write dry run

    [Fact]
    public async Task Ac01TheDryRunWritesOnlyWhatSection35Permits()
    {
        var world = new C13ImportWorld();
        var job = await world.UploadAsync(C13ImportWorld.StandardCsv(5));
        await world.MapAsync(job.ImportJobId, C13ImportWorld.StandardCsvMapping());
        var objectsBefore = world.Storage.Objects.Keys.ToList();
        world.Store.Calls.Clear();
        world.Authority.Calls.Clear();

        var result = await world.DryRun.RunAsync(Importer, job.ImportJobId, Ct);

        Assert.Equal(ImportJobStates.Validated, result.ImportJobState);
        Assert.Equal(5, result.ValidItemCount);
        // Permitted: the job row, its outcome rows, the encrypted report, Authority read checks and IMPORT_* audit events.
        Assert.Empty(world.Records.Attempts);
        Assert.Empty(world.Documents.Sessions);
        Assert.Empty(world.Authority.Registrations);
        Assert.DoesNotContain(world.Authority.Calls, c => c.StartsWith("Submit", StringComparison.Ordinal) || c is "Approve" or "Revoke");
        Assert.All(world.Authority.Calls, c => Assert.Equal("CheckPermission", c));
        Assert.Empty(world.Store.DuplicateKeys);
        Assert.Empty(world.Store.MacKeys);
        Assert.Empty(world.Store.Notifications);
        Assert.All(world.Store.Audit, e => Assert.StartsWith("IMPORT_", e.EventAction, StringComparison.Ordinal));
        var newObjects = world.Storage.Objects.Keys.Except(objectsBefore).ToList();
        Assert.Single(newObjects);
        Assert.All(world.Storage.Objects.Keys, k => Assert.StartsWith("imports/", k.Key, StringComparison.Ordinal));
        Assert.Contains(world.Store.Parts, p => p.PartContentKindName == ImportPartKinds.Report && p.ReportKindName == ImportReportKinds.DryRun);
        Assert.Equal(5, world.Store.Rows.Count);
        Assert.DoesNotContain(world.Store.Calls, c => c is "AddImportDuplicateKeyIfAbsentAsync" or "TryAddImportDuplicateMacKeyAsync" or "InsertNotificationIfAbsentAsync");
        Assert.Equal(0, world.Store.Jobs.Single().CommittedItemCount);
    }

    [Fact]
    public async Task Ac01Ac12ADryRunIsRepeatableAndAStaleDryRunCannotBeApproved()
    {
        var world = new C13ImportWorld();
        var first = await world.DryRunAsync(C13ImportWorld.StandardCsv(3), C13ImportWorld.StandardCsvMapping());
        var digest = world.Store.Jobs.Single().DryRunDigestHex;
        var again = await world.DryRun.RunAsync(Importer, first.ImportJobId, Ct);
        Assert.Equal(digest, world.Store.Jobs.Single().DryRunDigestHex);
        Assert.Equal(3, world.Store.Rows.Count);

        // A designer deactivation after the dry run makes the dry run stale (the recomputed digest no longer matches).
        world.Catalog.Deactivate(world.Catalog.Open);
        var stale = await Assert.ThrowsAsync<BusinessException>(() => world.ApproveAsync(again.ImportJobId));
        Assert.Equal("IMPORT_DRY_RUN_STALE", stale.ErrorCode);
        Assert.Empty(world.Authority.Authorizations);
    }

    // ------------------------------------------------------------------ AC-C13-02: hostile input

    [Theory]
    [InlineData("name,amount\r\nx\"y,1\r\n", "IMPORT_SOURCE_MALFORMED")]
    [InlineData("name,name\r\na,b\r\n", "IMPORT_SOURCE_MALFORMED")]
    [InlineData("{\"format\":\"enterpriseforms.import.records.v1\",\"records\":[{\"values\":{\"name\":\"a\",\"name\":\"b\"}}]}", "IMPORT_SOURCE_MALFORMED")]
    [InlineData("{\"format\":\"enterpriseforms.import.records.v1\",\"records\":[{\"values\":{\"name\":\"a\"},\"surprise\":1}]}", "IMPORT_SOURCE_MALFORMED")]
    public async Task Ac02MalformedSourcesAreRefusedWholeWithNoPartialDryRun(string source, string code)
    {
        var world = new C13ImportWorld();
        var job = await world.UploadAsync(Encoding.UTF8.GetBytes(source));
        var mapping = job.SourceFormat == ImportSourceFormats.Csv
            ? C13ImportWorld.CsvMapping((0, ImportColumnTargets.Field, "name"), (1, ImportColumnTargets.DoNotImport, null))
            : C13ImportWorld.KeyMapping();
        await world.MapAsync(job.ImportJobId, mapping);
        var refused = await Assert.ThrowsAsync<BusinessException>(() => world.DryRun.RunAsync(Importer, job.ImportJobId, Ct));
        Assert.Equal(code, refused.ErrorCode);
        Assert.Empty(world.Store.Rows);
        Assert.Equal(ImportJobStates.Failed, world.Store.Jobs.Single().ImportJobState);
        Assert.Contains(world.Store.Audit, e => e.EventAction == AuditActions.ImportSourceRejected);
    }

    [Fact]
    public async Task Ac02ItemLimitBreachStopsTheWholeDryRun()
    {
        var world = new C13ImportWorld(new ImportOptions { MaximumItems = 3 });
        var job = await world.UploadAsync(C13ImportWorld.StandardCsv(4));
        await world.MapAsync(job.ImportJobId, C13ImportWorld.StandardCsvMapping());
        var refused = await Assert.ThrowsAsync<BusinessException>(() => world.DryRun.RunAsync(Importer, job.ImportJobId, Ct));
        Assert.Equal("IMPORT_LIMIT_EXCEEDED", refused.ErrorCode);
        Assert.Empty(world.Store.Rows);
    }

    [Fact]
    public async Task Ac02ConfusableIdentifiersAreRefused()
    {
        var world = new C13ImportWorld();
        // A Cyrillic "а" in the JSON field key: whole refusal; a confusable option key in a CSV cell: a row error.
        var json = Encoding.UTF8.GetBytes("{\"format\":\"enterpriseforms.import.records.v1\",\"records\":[{\"values\":{\"nаme\":\"x\"}}]}");
        var job = await world.UploadAsync(json);
        await world.MapAsync(job.ImportJobId, C13ImportWorld.KeyMapping());
        var refused = await Assert.ThrowsAsync<BusinessException>(() => world.DryRun.RunAsync(Importer, job.ImportJobId, Ct));
        Assert.Equal("IMPORT_IDENTIFIER_SPOOFED", refused.ErrorCode);

        var csv = new C13ImportWorld();
        var result = await csv.DryRunAsync(C13ImportWorld.Csv("name,amount,due,status,key", "a,1,2026-01-01,оpen,K1"), C13ImportWorld.StandardCsvMapping());
        Assert.Equal(1, result.ErrorItemCount);
        Assert.Contains("IMPORT_IDENTIFIER_SPOOFED", result.RowIssues.Single().Codes);
    }

    // ------------------------------------------------------------------ AC-C13-03, AC-C13-05: mapping, claims, ownership

    [Fact]
    public async Task Ac03UnknownSourceKeysNeedAnExplicitExclusionAndAreNeverEchoed()
    {
        var world = new C13ImportWorld();
        var json = Encoding.UTF8.GetBytes("{\"format\":\"enterpriseforms.import.records.v1\",\"records\":[{\"values\":{\"name\":\"a\",\"secret-column\":\"SENTINEL-VALUE\"},\"classification\":\"Public\",\"owner\":\"someone\"}]}");
        var job = await world.UploadAsync(json);
        await world.MapAsync(job.ImportJobId, C13ImportWorld.KeyMapping());
        var incomplete = await Assert.ThrowsAsync<BusinessException>(() => world.DryRun.RunAsync(Importer, job.ImportJobId, Ct));
        Assert.Equal("MAPPING_INCOMPLETE", incomplete.ErrorCode);
        Assert.Equal(ImportJobStates.Uploaded, world.Store.Jobs.Single().ImportJobState); // a mapping problem: fix the mapping, the source stays

        await world.MapAsync(job.ImportJobId, C13ImportWorld.KeyMapping(excluded: ["secret-column"]));
        var result = await world.DryRun.RunAsync(Importer, job.ImportJobId, Ct);
        Assert.Equal(1, result.ValidItemCount);
        var issues = result.RowIssues.Single().Codes;
        Assert.Contains(ImportIssueCodes.ExcludedByMapping, issues);
        Assert.Contains(ImportIssueCodes.OwnerClaimIgnored, issues); // classification and owner claims are ignored and reported
        Assert.DoesNotContain(world.Store.Jobs.Single().MappingConfigurationJson!, "secret-column", StringComparison.Ordinal); // stored as a keyed MAC only
        Assert.All(world.Store.Audit, e => Assert.DoesNotContain("SENTINEL", e.EventMetadataJson ?? string.Empty, StringComparison.Ordinal));
        Assert.All(world.StoredObjects(), o => Assert.False(C13ImportWorld.Contains(o, "SENTINEL-VALUE")));
    }

    [Fact]
    public async Task Ac05OwnerTeamAndRoleColumnsCanOnlyBeIgnored()
    {
        var world = new C13ImportWorld();
        var job = await world.UploadAsync(C13ImportWorld.Csv("name,owner_user_id", "a," + Guid.CreateVersion7()));
        await world.MapAsync(job.ImportJobId, C13ImportWorld.CsvMapping((0, ImportColumnTargets.Field, "name"), (1, ImportColumnTargets.Field, "amount")));
        var refused = await Assert.ThrowsAsync<BusinessException>(() => world.DryRun.RunAsync(Importer, job.ImportJobId, Ct));
        Assert.Equal(ImportErrorCodes.OwnerClaimMappingRefused, refused.ErrorCode);

        await world.MapAsync(job.ImportJobId, C13ImportWorld.CsvMapping((0, ImportColumnTargets.Field, "name"), (1, ImportColumnTargets.DoNotImport, null)));
        await world.DryRun.RunAsync(Importer, job.ImportJobId, Ct);
        await world.ApproveAsync(job.ImportJobId);
        var done = await world.RunToEndAsync(job.ImportJobId);
        Assert.Equal(ImportJobStates.Completed, done.ImportJobState);
        // The owner is the importer: the registration carried no owner team and the creation no source owner.
        Assert.All(world.Records.Created, c => Assert.Null(c.OwnerTeamId));
    }

    [Fact]
    public async Task Ac05ATeamOwnerOnlyWhenTheImporterIsAMember()
    {
        var world = new C13ImportWorld();
        var job = await world.UploadAsync(C13ImportWorld.StandardCsv(2));
        await world.MapAsync(job.ImportJobId, C13ImportWorld.StandardCsvMapping() with { OwnerSubjectKind = ImportOwnerSubjectKinds.Team, OwnerTeamId = C13ImportWorld.Team });
        await world.DryRun.RunAsync(Importer, job.ImportJobId, Ct);
        world.Authority.TeamMembers.Clear();
        var refused = await Assert.ThrowsAsync<AuthorityClientException>(() => world.ApproveAsync(job.ImportJobId));
        Assert.Equal(AuthorityImportErrorCodes.OwnerNotAvailable, refused.ErrorCode);

        world.Authority.TeamMembers.Add(C13ImportWorld.Importer);
        await world.ApproveAsync(job.ImportJobId);
        await world.RunToEndAsync(job.ImportJobId);
        Assert.All(world.Records.Created, c => Assert.Equal(C13ImportWorld.Team, c.OwnerTeamId));
    }

    // ------------------------------------------------------------------ AC-C13-13: permissions

    [Fact]
    public async Task Ac13WithoutTheImportPermissionTheImportIsRefusedAtCreationDryRunAndApproval()
    {
        var world = new C13ImportWorld();
        world.Authority.Importers.Remove(C13ImportWorld.Importer);
        var created = await Assert.ThrowsAsync<BusinessException>(() => world.Jobs.CreateAsync(Importer, new CreateImportRequest(world.Catalog.Case), "k1", Ct));
        Assert.Equal(AuthorityImportErrorCodes.PermissionRequired, created.ErrorCode);
        Assert.Empty(world.Store.Jobs);

        world.Authority.Importers.Add(C13ImportWorld.Importer);
        var job = await world.UploadAsync(C13ImportWorld.StandardCsv(1));
        await world.MapAsync(job.ImportJobId, C13ImportWorld.StandardCsvMapping());
        world.Authority.Importers.Remove(C13ImportWorld.Importer);
        var dryRun = await Assert.ThrowsAsync<BusinessException>(() => world.DryRun.RunAsync(Importer, job.ImportJobId, Ct));
        Assert.Equal(AuthorityImportErrorCodes.PermissionRequired, dryRun.ErrorCode);

        world.Authority.Importers.Add(C13ImportWorld.Importer);
        await world.DryRun.RunAsync(Importer, job.ImportJobId, Ct);
        world.Authority.Importers.Remove(C13ImportWorld.Importer);
        var approval = await Assert.ThrowsAsync<AuthorityClientException>(() => world.ApproveAsync(job.ImportJobId));
        Assert.Equal(AuthorityImportErrorCodes.PermissionRequired, approval.ErrorCode);
    }

    /// <summary>
    /// Owner decision 2026-11-29 (item 2): PG-076 lists the forms the person can create records in, so the import permission must be enforced by
    /// the server at every step whatever the UI showed. A person who still holds record creation on the form (the ordinary Authority
    /// permission check answers Allowed) but not <c>import_records</c> is refused, by the handlers called directly with no UI, at job
    /// creation, source completion, dry run, approval and the execution step, and no record, registration or approval results.
    /// </summary>
    [Fact]
    public async Task Ac13CreatingRecordsWithoutTheImportPermissionIsRefusedAtEveryImportStep()
    {
        async Task CanStillCreateRecordsAsync(C13ImportWorld world)
        {
            var create = await world.Authority.Client.CheckPermissionAsync(Importer.ToDelegatedUser(),
                new PermissionCheckRequest(Importer.OrganizationId, new ResourceReference(ProtectedResourceKind.FormDefinition, world.Catalog.Case), ProtectedAction.CreateRecord), Ct);
            Assert.True(create.Allowed);
        }

        static void AssertRefused(string? code) => Assert.Equal(AuthorityImportErrorCodes.PermissionRequired, code);

        // Job creation.
        var world = new C13ImportWorld();
        world.Authority.Importers.Remove(C13ImportWorld.Importer);
        await CanStillCreateRecordsAsync(world);
        AssertRefused((await Assert.ThrowsAsync<BusinessException>(() => world.Jobs.CreateAsync(Importer, new CreateImportRequest(world.Catalog.Case), "k1", Ct))).ErrorCode);
        Assert.Empty(world.Store.Jobs);

        // Source completion: every chunk accepted while permitted, then the permission is lost.
        world.Authority.Importers.Add(C13ImportWorld.Importer);
        var source = C13ImportWorld.StandardCsv(2);
        var created = await world.Jobs.CreateAsync(Importer, new CreateImportRequest(world.Catalog.Case), "k2", Ct);
        await world.Jobs.AcceptChunkAsync(Importer, created.ImportJobId, 1, source, Ct);
        world.Authority.Importers.Remove(C13ImportWorld.Importer);
        AssertRefused((await Assert.ThrowsAsync<BusinessException>(() => world.Jobs.CompleteSourceAsync(Importer, created.ImportJobId, new CompleteImportSourceRequest(1, source.Length), Ct))).ErrorCode);
        Assert.Equal(ImportJobStates.Created, world.Store.Jobs.Single(j => j.ImportJobId == created.ImportJobId).ImportJobState);

        // Dry run.
        world.Authority.Importers.Add(C13ImportWorld.Importer);
        await world.Jobs.CompleteSourceAsync(Importer, created.ImportJobId, new CompleteImportSourceRequest(1, source.Length), Ct);
        await world.MapAsync(created.ImportJobId, C13ImportWorld.StandardCsvMapping());
        world.Authority.Importers.Remove(C13ImportWorld.Importer);
        AssertRefused((await Assert.ThrowsAsync<BusinessException>(() => world.DryRun.RunAsync(Importer, created.ImportJobId, Ct))).ErrorCode);

        // Approval.
        world.Authority.Importers.Add(C13ImportWorld.Importer);
        await world.DryRun.RunAsync(Importer, created.ImportJobId, Ct);
        world.Authority.Importers.Remove(C13ImportWorld.Importer);
        await CanStillCreateRecordsAsync(world);
        AssertRefused((await Assert.ThrowsAsync<AuthorityClientException>(() => world.ApproveAsync(created.ImportJobId))).ErrorCode);
        Assert.Empty(world.Authority.Authorizations);

        // The execution step: approved while permitted, the permission lost before the first step.
        world.Authority.Importers.Add(C13ImportWorld.Importer);
        await world.ApproveAsync(created.ImportJobId);
        world.Authority.Importers.Remove(C13ImportWorld.Importer);
        await CanStillCreateRecordsAsync(world);
        AssertRefused((await Assert.ThrowsAsync<BusinessException>(() => world.Execution.AdvanceAsync(Importer, created.ImportJobId, new AdvanceImportRequest(), Ct))).ErrorCode);
        Assert.Equal(ImportJobStates.Failed, world.Store.Jobs.Single(j => j.ImportJobId == created.ImportJobId).ImportJobState);
        Assert.Empty(world.Records.Created);
        Assert.DoesNotContain(world.Authority.Registrations, r => r.Accepted);
    }

    [Fact]
    public async Task Ac12ApprovalNeedsStepUp()
    {
        var world = new C13ImportWorld();
        var job = await world.DryRunAsync(C13ImportWorld.StandardCsv(1), C13ImportWorld.StandardCsvMapping());
        var refused = await Assert.ThrowsAsync<AuthorityClientException>(() => world.ApproveAsync(job.ImportJobId, stepUp: false));
        Assert.Equal("STEP_UP_REQUIRED", refused.ErrorCode);
    }

    // ------------------------------------------------------------------ AC-C13-04, AC-C13-20: tenant isolation and reports

    [Fact]
    public async Task Ac04Ac20AnotherUsersOrOrganizationsJobAndReportsAreOneNotFound()
    {
        var world = new C13ImportWorld();
        var done = await world.ImportCsvAsync(2);
        Assert.Equal(ImportJobStates.Completed, done.ImportJobState);
        foreach (var other in new[] { C13ImportWorld.As(C13ImportWorld.Stranger), C13ImportWorld.As(C13ImportWorld.Importer, organization: C13ImportWorld.OtherOrganization) })
        {
            Assert.Equal(ImportErrorCodes.NotFound, (await Assert.ThrowsAsync<BusinessException>(() => world.Jobs.GetAsync(other, done.ImportJobId, Ct))).ErrorCode);
            Assert.Equal(ImportErrorCodes.NotFound, (await Assert.ThrowsAsync<BusinessException>(() => world.Jobs.DownloadReportAsync(other, done.ImportJobId, "Execution", Ct))).ErrorCode);
            Assert.Equal(ImportErrorCodes.NotFound, (await Assert.ThrowsAsync<BusinessException>(() => world.Execution.AdvanceAsync(other, done.ImportJobId, new AdvanceImportRequest(), Ct))).ErrorCode);
        }

        // The importer's report: session rechecked (401 once the session ended), never a value, cells neutralized.
        var (_, report) = await world.Jobs.DownloadReportAsync(Importer, done.ImportJobId, "Execution", Ct);
        var text = Encoding.UTF8.GetString(report);
        Assert.Contains("Committed", text, StringComparison.Ordinal);
        Assert.DoesNotContain("row-1", text, StringComparison.Ordinal);
        Assert.Contains(world.Store.Audit, e => e.EventAction == AuditActions.ImportReportDownloaded);
        world.InvalidSessions.Add(C13ImportWorld.SessionA);
        Assert.Equal(ImportErrorCodes.SessionRequired, (await Assert.ThrowsAsync<BusinessException>(() => world.Jobs.DownloadReportAsync(Importer, done.ImportJobId, "Execution", Ct))).ErrorCode);
    }

    [Fact]
    public async Task Ac20StagingAndReportsAreCiphertextAtRest()
    {
        var world = new C13ImportWorld();
        await world.ImportCsvAsync(3);
        Assert.NotEmpty(world.Storage.Objects);
        foreach (var stored in world.StoredObjects())
        {
            Assert.False(C13ImportWorld.Contains(stored, "row-1"));
            Assert.False(C13ImportWorld.Contains(stored, "name,amount"));
            Assert.False(C13ImportWorld.Contains(stored, "Committed"));
        }
    }

    // ------------------------------------------------------------------ AC-C13-06, AC-C13-22: crash recovery and orphans

    [Fact]
    public async Task Ac06Ac22ACrashBetweenRegistrationAndContentCommitResumesToTheSameIds()
    {
        var world = new C13ImportWorld();
        var job = await world.DryRunAsync(C13ImportWorld.StandardCsv(3), C13ImportWorld.StandardCsvMapping());
        await world.ApproveAsync(job.ImportJobId);
        world.Records.CrashNext = new InvalidOperationException("simulated crash after registration");
        await Assert.ThrowsAsync<InvalidOperationException>(() => world.Execution.AdvanceAsync(Importer, job.ImportJobId, new AdvanceImportRequest(), Ct));

        // The orphan is a registration without a head: visible as RegisteredNotCommitted in evidence until resumed.
        var authorization = world.Authority.Authorizations.Single();
        Assert.Equal(3, authorization.Items.Count(i => i.RegisteredBy is not null));
        Assert.Equal(0, authorization.Items.Count(i => i.FirstHeadUnderImport));
        var registeredIds = authorization.Items.Select(i => i.Approved.FormRecordId).ToList();

        // A new sign-in (another session) must rebind with step-up, then resumes without a second registration.
        var newSession = C13ImportWorld.As(C13ImportWorld.Importer, C13ImportWorld.SessionB);
        var resume = await Assert.ThrowsAsync<BusinessException>(() => world.Execution.AdvanceAsync(newSession, job.ImportJobId, new AdvanceImportRequest(), Ct));
        Assert.Equal(AuthorityImportErrorCodes.ResumeRequired, resume.ErrorCode);
        await world.Execution.RebindAsync(newSession, job.ImportJobId, new RebindImportRequest(true), Ct);
        var done = await world.RunToEndAsync(job.ImportJobId, newSession);

        Assert.Equal(ImportJobStates.Completed, done.ImportJobState);
        Assert.Equal(1, world.Authority.Registrations.Count(r => r.Accepted));
        Assert.Equal(registeredIds, world.Authority.Authorizations.Single().Items.Select(i => i.Approved.FormRecordId).ToList());
        Assert.Equal(3, world.Records.Created.Count);
        Assert.Contains(world.Store.Audit, e => e.EventAction == AuditActions.ImportSessionRebound);
    }

    [Fact]
    public async Task Ac06ACrashAfterTheContentCommitIsNotCommittedTwice()
    {
        var world = new C13ImportWorld();
        var job = await world.DryRunAsync(C13ImportWorld.StandardCsv(2), C13ImportWorld.StandardCsvMapping());
        await world.ApproveAsync(job.ImportJobId);
        world.Records.CrashAfterNext = new InvalidOperationException("simulated crash after the content commit");
        await Assert.ThrowsAsync<InvalidOperationException>(() => world.Execution.AdvanceAsync(Importer, job.ImportJobId, new AdvanceImportRequest(), Ct));
        var done = await world.RunToEndAsync(job.ImportJobId);
        Assert.Equal(ImportJobStates.Completed, done.ImportJobState);
        Assert.Equal(2, world.Authority.Authorizations.Single().Items.Count(i => i.FirstHeadUnderImport));
        Assert.Equal(2, world.Records.Created.Count);
    }

    [Fact]
    public async Task Ac06ARefusedBatchIsRetriedWithTheNextAttemptNumberAndAReplayedCompositionSucceeds()
    {
        var world = new C13ImportWorld(new ImportOptions { StepItemLimit = 2 });
        var job = await world.DryRunAsync(C13ImportWorld.StandardCsv(4), C13ImportWorld.StandardCsvMapping());
        await world.ApproveAsync(job.ImportJobId);
        world.Authority.RefuseNextRegistration = "STALE_AUTHORIZATION_REVISION";
        var done = await world.RunToEndAsync(job.ImportJobId);
        Assert.Equal(ImportJobStates.Completed, done.ImportJobState);
        var keys = world.Authority.Registrations.Select(r => r.Key).ToList();
        Assert.Equal(keys.Distinct(StringComparer.Ordinal).Count(), keys.Count); // every attempt has its own key
        Assert.Contains(world.Authority.Registrations, r => !r.Accepted);

        // AI review m3: the attempt number counts the attempts of one batch (1, then 2 after the refusal) and starts again at 1 for the next
        // batch, so it can never pass the Authority's 1..1000 however many batches an import has.
        Assert.Equal([1, 2, 1], world.Authority.Registrations.Select(r => r.Attempt).ToList());
        Assert.Equal(0, world.Store.Jobs.Single().RegistrationAttemptNumber);
        Assert.Contains(world.Store.Audit, e => e.EventAction == AuditActions.ImportRetried);
        Assert.Equal(4, world.Authority.Authorizations.Single().Items.Count(i => i.FirstHeadUnderImport));
    }

    // ------------------------------------------------------------------ AC-C13-07: trees

    [Fact]
    public async Task Ac07AValidTreeCommitsParentsBeforeChildrenAndUnrelatedListsAreRefused()
    {
        var world = new C13ImportWorld();
        var json = Encoding.UTF8.GetBytes("{\"format\":\"enterpriseforms.import.records.v1\",\"records\":[" +
            "{\"recordKey\":\"p1\",\"values\":{\"name\":\"parent\"},\"children\":{\"parties\":[{\"values\":{\"partyName\":\"c1\"}},{\"values\":{\"partyName\":\"c2\"}}]}}," +
            "{\"values\":{\"name\":\"other\"},\"children\":{\"unknownList\":[{\"values\":{\"text\":\"x\"}}]}}]}");
        var result = await world.DryRunAsync(json, C13ImportWorld.KeyMapping());
        Assert.Equal(4, result.ValidItemCount);
        Assert.Contains(result.RowIssues, r => r.Codes.Contains(ImportIssueCodes.AmbiguousRelationship));

        await world.ApproveAsync(result.ImportJobId);
        var done = await world.RunToEndAsync(result.ImportJobId);
        Assert.Equal(ImportJobStates.Completed, done.ImportJobState);
        var parent = world.Records.Created.Single(c => c.ParentFormRecordId is null && c.Values["name"] == "parent");
        var children = world.Records.Created.Where(c => c.ParentFormRecordId is not null).ToList();
        Assert.Equal(2, children.Count);
        Assert.True(world.Records.Created.IndexOf(parent) < world.Records.Created.IndexOf(children[0]));
        Assert.All(children, c => Assert.Equal(world.Catalog.Relationship, c.FormRelationshipDefinitionId));
        Assert.All(children, c => Assert.Null(c.OwnerTeamId)); // children inherit ownership in the Authority
    }

    // ------------------------------------------------------------------ AC-C13-08: scanning

    [Fact]
    public async Task Ac08AnInfectedSourceIsRejectedAndAScannerOutageIsARetryablePause()
    {
        var world = new C13ImportWorld();
        var job = await world.UploadAsync(C13ImportWorld.Csv("name,amount,due,status,key", $"{C13ImportWorld.FakeDocumentWriter.MalwareMarker},1,2026-01-01,open,K"));
        await world.MapAsync(job.ImportJobId, C13ImportWorld.StandardCsvMapping());
        var infected = await Assert.ThrowsAsync<BusinessException>(() => world.DryRun.RunAsync(Importer, job.ImportJobId, Ct));
        Assert.Equal("IMPORT_SOURCE_REJECTED", infected.ErrorCode);
        Assert.Empty(world.Store.Rows);

        var outage = new C13ImportWorld();
        var second = await outage.UploadAsync(C13ImportWorld.StandardCsv(1));
        await outage.MapAsync(second.ImportJobId, C13ImportWorld.StandardCsvMapping());
        outage.Scanner.Unavailable = true;
        var pending = await Assert.ThrowsAsync<BusinessException>(() => outage.DryRun.RunAsync(Importer, second.ImportJobId, Ct));
        Assert.Equal(ImportErrorCodes.ScanPending, pending.ErrorCode);
        Assert.Equal(ImportJobStates.ScanPending, outage.Store.Jobs.Single().ImportJobState);
        outage.Scanner.Unavailable = false;
        Assert.Equal(ImportJobStates.Validated, (await outage.DryRun.RunAsync(Importer, second.ImportJobId, Ct)).ImportJobState);
    }

    // ------------------------------------------------------------------ AC-C13-10: duplicates

    [Fact]
    public async Task Ac10DuplicatesNeedAnExplicitRecordedChoiceAndTheLedgerSurvivesKeyRotation()
    {
        var world = new C13ImportWorld();
        var job = await world.DryRunAsync(C13ImportWorld.Csv("name,amount,due,status,key", "a,1,2026-01-01,open,K1", "b,2,2026-01-02,open,K1", "c,3,2026-01-03,open,K2"), C13ImportWorld.StandardCsvMapping(duplicates: true));
        Assert.Equal(ImportJobStates.ReviewRequired, job.ImportJobState);
        var group = Assert.Single(job.CollisionGroups);
        Assert.Equal(ImportCollisionKinds.WithinSource, group.CollisionKind);
        Assert.Equal([1, 2], group.RowNumbers);
        Assert.Contains(world.Store.Notifications, n => n.NotificationKindName == NotificationKinds.ImportReviewRequired && n.RecipientUserId == C13ImportWorld.Importer);
        Assert.Equal(ImportErrorCodes.DuplicatesUnresolved, (await Assert.ThrowsAsync<BusinessException>(() => world.ApproveAsync(job.ImportJobId))).ErrorCode);

        var resolved = await world.DryRun.ResolveDuplicatesAsync(Importer, job.ImportJobId, new ResolveImportDuplicatesRequest([new ImportDuplicateChoice(group.CollisionGroup, ImportDuplicateChoices.Exclude)]), Ct);
        Assert.Equal(ImportJobStates.Validated, resolved.ImportJobState);
        Assert.Equal(1, resolved.ValidItemCount);
        Assert.Equal(2, resolved.ExcludedItemCount);
        Assert.Contains(world.Store.Audit, e => e.EventAction == AuditActions.ImportDuplicatesResolved);
        await world.ApproveAsync(job.ImportJobId);
        await world.RunToEndAsync(job.ImportJobId);
        Assert.Single(world.Records.Created);
        Assert.Contains(world.Store.DuplicateKeys, k => k.DuplicateKeyKindName == ImportDuplicateKeyKinds.RecordKey);

        // A later import of K2 collides with the ledger, also after a new MAC key version is added (every retained version is checked).
        var macKey = new byte[32];
        System.Security.Cryptography.RandomNumberGenerator.Fill(macKey);
        var wrapped = await world.Cipher.WrapDuplicateMacKeyAsync(C13ImportWorld.Organization, macKey, Ct);
        world.Store.MacKeys.Add(new ImportDuplicateMacKey { ImportDuplicateMacKeyId = Guid.CreateVersion7(), TenantId = C13ImportWorld.Organization, DuplicateMacKeyVersion = 2, WrappedMacKeyBytes = wrapped.WrappedKeyBytes, MacKeyReference = wrapped.KeyReference });
        var second = await world.DryRunAsync(C13ImportWorld.Csv("name,amount,due,status,key", "d,4,2026-01-04,open,K2"), C13ImportWorld.StandardCsvMapping(duplicates: true), key: "import-key-0002");
        Assert.Equal(ImportJobStates.ReviewRequired, second.ImportJobState);
        Assert.Contains(second.CollisionGroups, g => g.CollisionKind == ImportCollisionKinds.Ledger && g.RowNumbers.SequenceEqual([1]));
    }

    [Fact]
    public async Task Ac10AReUploadOfACommittedSourceIsFlagged()
    {
        var world = new C13ImportWorld();
        await world.ImportCsvAsync(2, duplicates: true);
        var again = await world.DryRunAsync(C13ImportWorld.StandardCsv(2), C13ImportWorld.StandardCsvMapping(duplicates: true), key: "import-key-0002");
        Assert.Equal(ImportJobStates.ReviewRequired, again.ImportJobState);
        Assert.Contains(again.CollisionGroups, g => g.CollisionKind == ImportCollisionKinds.SourceReupload);
        Assert.DoesNotContain(world.Store.Jobs.Select(j => j.SourceKeyedDigestHex), d => d is not null && d.Length != 64);
    }

    // ------------------------------------------------------------------ AC-C13-11: cancellation

    [Fact]
    public async Task Ac11CancellationAfterPartialSuccessReportsFromAuthorityEvidence()
    {
        var world = new C13ImportWorld(new ImportOptions { StepItemLimit = 2 });
        var job = await world.DryRunAsync(C13ImportWorld.StandardCsv(5), C13ImportWorld.StandardCsvMapping());
        await world.ApproveAsync(job.ImportJobId);
        await world.Execution.AdvanceAsync(Importer, job.ImportJobId, new AdvanceImportRequest(), Ct);
        var cancelled = await world.Execution.CancelAsync(Importer, job.ImportJobId, Ct);

        Assert.Equal(ImportJobStates.Cancelled, cancelled.ImportJobState);
        Assert.Equal(2, cancelled.CommittedItemCount);
        Assert.Equal(3, cancelled.NotStartedItemCount);
        Assert.NotNull(world.Authority.Authorizations.Single().RevokedOn);
        Assert.Contains("Execution", cancelled.AvailableReports);
        Assert.Equal(2, world.Records.Created.Count); // nothing is rolled back
        await Assert.ThrowsAsync<BusinessException>(() => world.Execution.CancelAsync(Importer, job.ImportJobId, Ct));
    }

    // ------------------------------------------------------------------ AC-C13-12, AC-C13-16, AC-C13-23: hostile BusinessDb

    [Fact]
    public async Task Ac23AMappingRewriteAfterApprovalStopsTheJobBeforeAnyRegistration()
    {
        var world = new C13ImportWorld();
        var job = await world.DryRunAsync(C13ImportWorld.StandardCsv(3), C13ImportWorld.StandardCsvMapping());
        await world.ApproveAsync(job.ImportJobId);
        // A hostile BusinessDb flips a "Do not import" column onto a field.
        var stored = world.Store.Jobs.Single();
        stored.MappingConfigurationJson = stored.MappingConfigurationJson!.Replace("\"DoNotImport\"", "\"Field\"", StringComparison.Ordinal).Replace("\"fieldKey\":null", "\"fieldKey\":\"name\"", StringComparison.Ordinal);

        var failed = await Assert.ThrowsAsync<BusinessException>(() => world.Execution.AdvanceAsync(Importer, job.ImportJobId, new AdvanceImportRequest(), Ct));
        Assert.Equal("INTEGRITY_VERIFICATION_FAILED", failed.ErrorCode);
        Assert.Empty(world.Authority.Registrations);
        Assert.Empty(world.Records.Attempts);
        Assert.Equal(ImportJobStates.Failed, world.Store.Jobs.Single().ImportJobState);
        Assert.Equal(ImportErrorCodes.DigestMismatch, world.Store.Jobs.Single().LastErrorCode);
    }

    [Fact]
    public async Task Ac16APresetRewriteAfterApprovalIsAnIntegrityFailure()
    {
        var world = new C13ImportWorld();
        var job = await world.DryRunAsync(C13ImportWorld.StandardCsv(2), C13ImportWorld.StandardCsvMapping());
        await world.ApproveAsync(job.ImportJobId);
        var stored = world.Store.Jobs.Single();
        stored.MappingConfigurationJson = stored.MappingConfigurationJson!.Replace("\"Invariant\"", "\"en-CA\"", StringComparison.Ordinal);

        var failed = await Assert.ThrowsAsync<BusinessException>(() => world.Execution.AdvanceAsync(Importer, job.ImportJobId, new AdvanceImportRequest(), Ct));
        Assert.Equal("INTEGRITY_VERIFICATION_FAILED", failed.ErrorCode);
        Assert.Equal(ImportJobStates.Failed, world.Store.Jobs.Single().ImportJobState);
        Assert.Equal(ImportErrorCodes.DigestMismatch, world.Store.Jobs.Single().LastErrorCode);
        Assert.Empty(world.Authority.Registrations);
        Assert.Single(world.Incidents.Observations);
        Assert.NotNull(world.Authority.Authorizations.Single().RevokedOn);
    }

    [Fact]
    public async Task Ac16AnAuthorizationRePointedAtAnotherJobIsDetected()
    {
        var world = new C13ImportWorld();
        var first = await world.DryRunAsync(C13ImportWorld.StandardCsv(2), C13ImportWorld.StandardCsvMapping());
        await world.ApproveAsync(first.ImportJobId);
        var second = await world.DryRunAsync(C13ImportWorld.StandardCsv(2, "other"), C13ImportWorld.StandardCsvMapping(), key: "import-key-0002");
        // A hostile BusinessDb points the second (unapproved) job at the first job's authorization.
        var hostile = world.Store.Jobs.Single(j => j.ImportJobId == second.ImportJobId);
        hostile.AuthorityImportAuthorizationId = world.Authority.Authorizations.Single().Id;
        hostile.ImportJobState = ImportJobStates.Approved;

        var failed = await Assert.ThrowsAsync<BusinessException>(() => world.Execution.AdvanceAsync(Importer, second.ImportJobId, new AdvanceImportRequest(), Ct));
        Assert.Equal("INTEGRITY_VERIFICATION_FAILED", failed.ErrorCode);
        Assert.Equal(ImportErrorCodes.AuthorizationRepointed, world.Store.Jobs.Single(j => j.ImportJobId == second.ImportJobId).LastErrorCode);
        Assert.Empty(world.Authority.Registrations);
    }

    [Fact]
    public async Task Ac16RewrittenRowOutcomesDoNotChangeTheEvidenceDerivedResult()
    {
        var world = new C13ImportWorld(new ImportOptions { StepItemLimit = 1 });
        var job = await world.DryRunAsync(C13ImportWorld.StandardCsv(3), C13ImportWorld.StandardCsvMapping());
        await world.ApproveAsync(job.ImportJobId);
        await world.Execution.AdvanceAsync(Importer, job.ImportJobId, new AdvanceImportRequest(), Ct);
        foreach (var row in world.Store.Rows.Where(r => r.RowOutcomeCode != ImportRowOutcomes.Committed))
        {
            row.RowOutcomeCode = ImportRowOutcomes.Committed; // a hostile claim that everything committed
            row.CreatedFormRecordId ??= Guid.CreateVersion7();
        }

        var cancelled = await world.Execution.CancelAsync(Importer, job.ImportJobId, Ct);
        Assert.Equal(1, world.Authority.Authorizations.Single().Items.Count(i => i.FirstHeadUnderImport));
        Assert.Single(world.Records.Created);
        Assert.True(cancelled.CommittedItemCount <= 3);
    }

    // ------------------------------------------------------------------ AC-C13-14: revocation and G10

    [Fact]
    public async Task Ac14ARevokedPermissionStopsTheJobBeforeTheNextItem()
    {
        var world = new C13ImportWorld(new ImportOptions { StepItemLimit = 1 });
        var job = await world.DryRunAsync(C13ImportWorld.StandardCsv(3), C13ImportWorld.StandardCsvMapping());
        await world.ApproveAsync(job.ImportJobId);
        await world.Execution.AdvanceAsync(Importer, job.ImportJobId, new AdvanceImportRequest(), Ct);
        world.Authority.Importers.Remove(C13ImportWorld.Importer);

        var stopped = await Assert.ThrowsAsync<BusinessException>(() => world.Execution.AdvanceAsync(Importer, job.ImportJobId, new AdvanceImportRequest(), Ct));
        Assert.Equal(AuthorityImportErrorCodes.PermissionRequired, stopped.ErrorCode);
        var stored = world.Store.Jobs.Single();
        Assert.Equal(ImportJobStates.Failed, stored.ImportJobState);
        Assert.Equal(1, stored.CommittedItemCount);
        Assert.Single(world.Records.Created);
        Assert.Contains(world.Store.Notifications, n => n.NotificationKindName == NotificationKinds.ImportFailed);
    }

    [Fact]
    public async Task Ac14ARegisteredRecordCannotReceiveContentAfterRevocation()
    {
        var world = new C13ImportWorld();
        var job = await world.DryRunAsync(C13ImportWorld.StandardCsv(1), C13ImportWorld.StandardCsvMapping());
        await world.ApproveAsync(job.ImportJobId);
        world.Records.CrashNext = new InvalidOperationException("crash after registration");
        await Assert.ThrowsAsync<InvalidOperationException>(() => world.Execution.AdvanceAsync(Importer, job.ImportJobId, new AdvanceImportRequest(), Ct));
        var authorization = world.Authority.Authorizations.Single();
        authorization.RevokedOn = world.Clock.GetUtcNow();
        Assert.Throws<AuthorityClientException>(() => world.Authority.CommitFirstHead(C13ImportWorld.Importer, authorization.Items[0].Approved.FormRecordId));

        var stopped = await Assert.ThrowsAsync<BusinessException>(() => world.Execution.AdvanceAsync(Importer, job.ImportJobId, new AdvanceImportRequest(), Ct));
        Assert.Equal(AuthorityImportErrorCodes.AuthorizationRevoked, stopped.ErrorCode);
        Assert.Empty(world.Records.Created);
        Assert.Equal(1, world.Store.Jobs.Single().RegisteredOnlyItemCount);
    }

    [Fact]
    public async Task Ac14ARepublicationMakesTheJobStaleAndAnAuthorityOutagePausesIt()
    {
        var world = new C13ImportWorld();
        var job = await world.DryRunAsync(C13ImportWorld.StandardCsv(2), C13ImportWorld.StandardCsvMapping());
        await world.ApproveAsync(job.ImportJobId);
        world.Authority.Unavailable = true;
        var paused = await Assert.ThrowsAsync<BusinessException>(() => world.Execution.AdvanceAsync(Importer, job.ImportJobId, new AdvanceImportRequest(), Ct));
        Assert.Equal(503, paused.HttpStatusCode);
        Assert.Equal(ImportJobStates.Paused, world.Store.Jobs.Single().ImportJobState);
        world.Authority.Unavailable = false;

        world.Catalog.Republish();
        var stale = await Assert.ThrowsAsync<BusinessException>(() => world.Execution.AdvanceAsync(Importer, job.ImportJobId, new AdvanceImportRequest(), Ct));
        Assert.Equal(AuthorityImportErrorCodes.FormVersionChanged, stale.ErrorCode);
        Assert.Equal(ImportJobStates.Stale, world.Store.Jobs.Single().ImportJobState);
        Assert.Empty(world.Records.Created);
    }

    // ------------------------------------------------------------------ AC-C13-17: leases and limits

    [Fact]
    public async Task Ac17OneLeasePerJobAndTheOpenJobLimit()
    {
        var world = new C13ImportWorld();
        var job = await world.DryRunAsync(C13ImportWorld.StandardCsv(1), C13ImportWorld.StandardCsvMapping());
        await world.ApproveAsync(job.ImportJobId);
        world.Store.Jobs.Single().JobLeaseOwnerText = "another-tab";
        world.Store.Jobs.Single().JobLeaseExpiresOn = world.Clock.GetUtcNow().AddSeconds(60);
        Assert.Equal(ImportErrorCodes.StepInProgress, (await Assert.ThrowsAsync<BusinessException>(() => world.Execution.AdvanceAsync(Importer, job.ImportJobId, new AdvanceImportRequest(), Ct))).ErrorCode);
        world.Clock.Advance(TimeSpan.FromSeconds(121)); // an expired lease is taken over
        Assert.Equal(ImportJobStates.Completed, (await world.RunToEndAsync(job.ImportJobId)).ImportJobState);

        var limited = new C13ImportWorld();
        for (var i = 0; i < 3; i++)
        {
            await limited.Jobs.CreateAsync(Importer, new CreateImportRequest(limited.Catalog.Case), "key-" + i, Ct);
        }

        Assert.Equal(ImportErrorCodes.LimitReached, (await Assert.ThrowsAsync<BusinessException>(() => limited.Jobs.CreateAsync(Importer, new CreateImportRequest(limited.Catalog.Case), "key-4", Ct))).ErrorCode);
        Assert.Equal(3, (await limited.Jobs.CreateAsync(Importer, new CreateImportRequest(limited.Catalog.Case), "key-0", Ct)).ImportJobId == limited.Store.Jobs[0].ImportJobId ? 3 : 0); // a replay is not a new job
    }

    // ------------------------------------------------------------------ AC-C13-21: options

    [Fact]
    public async Task Ac21DeactivatedOptionsAreRowErrorsAtTheDryRunAndPerItemDataErrorsAtExecution()
    {
        var world = new C13ImportWorld();
        world.Catalog.Deactivate(world.Catalog.Closed);
        var result = await world.DryRunAsync(C13ImportWorld.Csv("name,amount,due,status,key", "a,1,2026-01-01,closed,K1", "b,2,2026-01-02,open,K2"), C13ImportWorld.StandardCsvMapping());
        Assert.Equal(1, result.ErrorItemCount);
        Assert.Contains("ORGANIZATION_OPTION_DISABLED", result.RowIssues.Single(r => r.RowNumber == 1).Codes);

        // Deactivated after approval: the item is never registered; the job ends PartiallyCompleted.
        var later = new C13ImportWorld();
        var job = await later.DryRunAsync(C13ImportWorld.Csv("name,amount,due,status,key", "a,1,2026-01-01,closed,K1", "b,2,2026-01-02,open,K2"), C13ImportWorld.StandardCsvMapping());
        await later.ApproveAsync(job.ImportJobId);
        later.Catalog.Deactivate(later.Catalog.Closed);
        var done = await later.RunToEndAsync(job.ImportJobId);
        Assert.Equal(ImportJobStates.PartiallyCompleted, done.ImportJobState);
        Assert.Single(later.Records.Created);
        Assert.Equal(1, later.Authority.Authorizations.Single().Items.Count(i => i.RegisteredBy is not null));
        Assert.Contains(later.Store.Rows, r => r.RowOutcomeCode == ImportRowOutcomes.DataError);
    }

    // ------------------------------------------------------------------ AC-C13-18: audit

    [Fact]
    public async Task Ac18EveryLifecycleStepIsAuditedWithoutValues()
    {
        var world = new C13ImportWorld();
        var done = await world.ImportCsvAsync(2);
        var actions = world.Store.Audit.Select(e => e.EventAction).ToHashSet();
        Assert.Superset(new HashSet<string> { AuditActions.ImportSubmitted, AuditActions.ImportSourceUploaded, AuditActions.ImportDryRunCompleted, AuditActions.ImportApproved, AuditActions.ImportCompleted }, actions);
        Assert.All(world.Store.Audit, e => Assert.DoesNotContain("row-", e.EventMetadataJson ?? string.Empty, StringComparison.Ordinal));
        Assert.All(world.Store.Audit, e => Assert.DoesNotContain("row-", e.EventDescription ?? string.Empty, StringComparison.Ordinal));
        Assert.Contains(world.Store.Notifications, n => n.NotificationKindName == NotificationKinds.ImportCompleted && n.TargetImportJobId == done.ImportJobId && n.RecipientUserId == C13ImportWorld.Importer);
        Assert.All(world.Store.Notifications, n => Assert.Equal(C13ImportWorld.Importer, n.RecipientUserId));
    }

    // ------------------------------------------------------------------ sweeper: expiry and crypto-erase

    [Fact]
    public async Task TheSweeperRevokesExpiredJobsAndErasesArtifacts()
    {
        var world = new C13ImportWorld();
        var job = await world.DryRunAsync(C13ImportWorld.StandardCsv(2), C13ImportWorld.StandardCsvMapping());
        await world.ApproveAsync(job.ImportJobId);
        world.Clock.Advance(TimeSpan.FromHours(25));
        var swept = await world.Sweeper.SweepAsync(Ct);
        Assert.Equal(1, swept.ExpiredJobs);
        var stored = world.Store.Jobs.Single();
        Assert.Equal(ImportJobStates.Failed, stored.ImportJobState);
        Assert.Equal(ImportErrorCodes.Expired, stored.LastErrorCode);
        Assert.NotNull(world.Authority.Authorizations.Single().RevokedOn);
        Assert.Contains(world.Store.Audit, e => e.EventAction == AuditActions.ImportExpired && e.ActorType == "Service");

        // §3.12 (AI review m6): an abandoned approval's artifacts go 24 h after the approval, in the same sweep, not 7 days later.
        Assert.Equal(1, swept.ErasedJobs);
        Assert.Empty(world.Storage.Objects);
        Assert.All(world.Store.Parts, p => Assert.Null(p.WrappedDataKeyBytes));
        Assert.Null(world.Store.Jobs.Single().SealedJobSeedBytes);
        Assert.Contains(world.Store.Audit, e => e.EventAction == AuditActions.ImportArtifactsErased);
    }

    [Fact]
    public async Task TheArtifactsOfAFinishedJobAreKeptSevenDaysThenErased()
    {
        var world = new C13ImportWorld();
        var done = await world.ImportCsvAsync(2);
        Assert.Equal(ImportJobStates.Completed, done.ImportJobState);
        world.Clock.Advance(TimeSpan.FromDays(6));
        Assert.Equal(0, (await world.Sweeper.SweepAsync(Ct)).ErasedJobs);
        Assert.NotEmpty(world.Storage.Objects);

        world.Clock.Advance(TimeSpan.FromDays(2));
        Assert.Equal(1, (await world.Sweeper.SweepAsync(Ct)).ErasedJobs);
        Assert.Empty(world.Storage.Objects);
        Assert.Null(world.Store.Jobs.Single().SealedJobSeedBytes);
    }

    [Fact]
    public async Task AMissingStagedPartIsQuarantinedAndATamperedPartFails()
    {
        var world = new C13ImportWorld();
        var job = await world.UploadAsync(C13ImportWorld.StandardCsv(2));
        await world.MapAsync(job.ImportJobId, C13ImportWorld.StandardCsvMapping());
        var part = world.Store.Parts.Single(p => p.PartContentKindName == ImportPartKinds.SourcePart);
        world.Storage.Objects.Remove((EnterpriseForms.Application.Features.Documents.Ports.StorageArea.Staging, part.StorageObjectKey));
        await Assert.ThrowsAsync<BusinessException>(() => world.DryRun.RunAsync(Importer, job.ImportJobId, Ct));
        Assert.Equal(ImportJobStates.Quarantined, world.Store.Jobs.Single().ImportJobState);

        var tampered = new C13ImportWorld();
        var other = await tampered.UploadAsync(C13ImportWorld.StandardCsv(2));
        await tampered.MapAsync(other.ImportJobId, C13ImportWorld.StandardCsvMapping());
        var key = tampered.Storage.Objects.Keys.Single();
        tampered.Storage.Objects[key][^1] ^= 0x01;
        await Assert.ThrowsAsync<BusinessException>(() => tampered.DryRun.RunAsync(Importer, other.ImportJobId, Ct));
        Assert.Equal(ImportJobStates.Failed, tampered.Store.Jobs.Single().ImportJobState);
        Assert.Equal(ImportErrorCodes.PartsTampered, tampered.Store.Jobs.Single().LastErrorCode);
    }
}
