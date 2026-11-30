using System.Text;
using System.Text.Json.Nodes;
using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Features.FormDefinitions.Layout;
using EnterpriseForms.Application.Features.Imports;
using EnterpriseForms.Application.Features.Imports.Planning;
using EnterpriseForms.Application.Features.Imports.Ports;
using EnterpriseForms.Application.Features.Imports.Reports;
using EnterpriseForms.Contracts.Features;
using EnterpriseForms.Domain.Features.Documents;
using EnterpriseForms.Domain.Features.Imports;
using Xunit;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// Phase C13: regression tests for the second AI review of the Import Center backend (B1 integrity refusals of the upload path, B2 duplicate
/// ledger backfill, B3 rewritten creations and parents, B4 a rewritten published layout, B5 the upload window size, B6 pacing short-circuit,
/// B7 an unreadable saved mapping), over the C13 test world.
/// </summary>
public sealed class C13ImportSecondReviewTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    private static RequestContext Importer => C13ImportWorld.ImporterContext;

    private static Task<ImportJobResponse> AdvanceAsync(C13ImportWorld world, Guid importJobId) => world.Execution.AdvanceAsync(Importer, importJobId, new AdvanceImportRequest(), Ct);

    private static BusinessException IntegrityRefusal() => new("INTEGRITY_VERIFICATION_FAILED", 423, "record content failed integrity verification");

    private static List<ImportDuplicateKey> RecordKeys(C13ImportWorld world, Guid importJobId) =>
        world.Store.DuplicateKeys.Where(k => k.DuplicateKeyKindName == ImportDuplicateKeyKinds.RecordKey && k.ImportJobId == importJobId).ToList();

    // ------------------------------------------------------------------ B1: a 423 of the upload path stops the job

    [Fact]
    public async Task B1AnIntegrityRefusalOfBeginStopsTheJobInsteadOfOnlyTheDocumentChain()
    {
        using var archive = new C13ImportArchiveTests.Archive();
        var (world, job) = await C13ImportArchiveTests.DryRunAsync(archive);
        await world.ApproveAsync(job.ImportJobId);
        world.Documents.RefuseNextBegin = IntegrityRefusal();

        var failed = await Assert.ThrowsAsync<BusinessException>(() => world.RunToEndAsync(job.ImportJobId, maximumSteps: 20));
        Assert.Equal(423, failed.HttpStatusCode);
        var stored = world.Store.Jobs.Single();
        Assert.Equal(ImportJobStates.Failed, stored.ImportJobState);
        Assert.Equal("INTEGRITY_VERIFICATION_FAILED", stored.LastErrorCode);
        Assert.Empty(world.Documents.Sessions);
        Assert.DoesNotContain(world.Store.Rows, r => ImportRowIssues.Parse(r.RowIssueCodesJson).Codes.Contains("DocumentChainStopped"));
    }

    [Theory]
    [InlineData("Chunk")]
    [InlineData("Complete")]
    [InlineData("Commit")]
    public async Task B1AnIntegrityRefusalOfAChunkCompleteOrCommitFailsTheJobAtOnce(string operation)
    {
        using var archive = new C13ImportArchiveTests.Archive();
        var (world, job) = await C13ImportArchiveTests.DryRunAsync(archive);
        await world.ApproveAsync(job.ImportJobId);
        world.Documents.RefuseOperation = name => name == operation ? IntegrityRefusal() : null;

        var failed = await Assert.ThrowsAsync<BusinessException>(() => world.RunToEndAsync(job.ImportJobId, maximumSteps: 20));
        Assert.Equal(423, failed.HttpStatusCode);
        var stored = world.Store.Jobs.Single();
        Assert.Equal(ImportJobStates.Failed, stored.ImportJobState); // never left Processing until its expiry
        Assert.Equal("INTEGRITY_VERIFICATION_FAILED", stored.LastErrorCode);
        Assert.NotNull(stored.TerminalOn);
        Assert.Equal(0, Assert.Single(world.Documents.Sessions).Commits);
    }

    // ------------------------------------------------------------------ B2: duplicate-ledger backfill

    [Fact]
    public async Task B2ACrashAfterTheCreateBeforeTheLedgerIsBackfilledAndASecondImportDetectsTheKey()
    {
        var world = new C13ImportWorld();
        var job = await world.DryRunAsync(C13ImportWorld.StandardCsv(3), C13ImportWorld.StandardCsvMapping(duplicates: true));
        await world.ApproveAsync(job.ImportJobId);

        // The first record commits at the Authority, then the process loses its connection before the ledger entry is written.
        world.Records.CrashAfterNext = new HttpRequestException("connection lost");
        var paused = await Assert.ThrowsAsync<BusinessException>(() => AdvanceAsync(world, job.ImportJobId));
        Assert.Equal(503, paused.HttpStatusCode);
        Assert.Single(world.Records.Created);
        Assert.Contains(world.Authority.Authorizations.Single().Items, i => i.FirstHeadUnderImport);
        Assert.Empty(RecordKeys(world, job.ImportJobId));

        var done = await world.RunToEndAsync(job.ImportJobId);
        Assert.Equal(ImportJobStates.Completed, done.ImportJobState);
        Assert.Equal(3, done.CommittedItemCount);
        var keys = RecordKeys(world, job.ImportJobId);
        Assert.Equal(3, keys.Count);
        Assert.Contains(keys, k => k.FormRecordId == world.Authority.Authorizations.Single().Items.Single(i => i.Approved.RowNumber == 1).Approved.FormRecordId);
        Assert.Single(world.Store.DuplicateKeys, k => k.DuplicateKeyKindName == ImportDuplicateKeyKinds.SourceDigest && k.ImportJobId == job.ImportJobId);

        // A later import of the same record key sees the backfilled entry at its dry run.
        var second = await world.DryRunAsync(C13ImportWorld.Csv("name,amount,due,status,key", "again,9,2026-02-01,open,K1"), C13ImportWorld.StandardCsvMapping(duplicates: true), key: "import-key-0002");
        Assert.Equal(ImportJobStates.ReviewRequired, second.ImportJobState);
        Assert.Contains(second.CollisionGroups, g => g.CollisionKind == ImportCollisionKinds.Ledger && g.RowNumbers.SequenceEqual([1]));
    }

    /// <summary>
    /// Owner decision 2026-11-29 (item 4) changed this scenario: the MAC key is created at approval and the ledger entry is written after a
    /// commit from the MAC stored at approval, so an unavailable MAC key can no longer fail a ledger write after a create. It now pauses the
    /// step at the pre-commit duplicate check, before anything is created, and nothing is created while it stays unavailable.
    /// </summary>
    [Fact]
    public async Task B2AnUnavailableMacKeyPausesTheStepBeforeAnyCreationAndNothingIsCommittedUntilItReturns()
    {
        var world = new C13ImportWorld();
        var job = await world.DryRunAsync(C13ImportWorld.StandardCsv(3), C13ImportWorld.StandardCsvMapping(duplicates: true));
        await world.ApproveAsync(job.ImportJobId);
        Assert.Single(world.Store.MacKeys);
        var outage = true;
        world.MacKeyUnavailable = () => outage;

        var paused = await Assert.ThrowsAsync<BusinessException>(() => AdvanceAsync(world, job.ImportJobId));
        Assert.Equal(ImportErrorCodes.EncryptionUnavailable, paused.ErrorCode);
        Assert.Empty(world.Records.Created);
        Assert.Equal(ImportJobStates.Paused, world.Store.Jobs.Single().ImportJobState);

        var again = await Assert.ThrowsAsync<BusinessException>(() => AdvanceAsync(world, job.ImportJobId));
        Assert.Equal(ImportErrorCodes.EncryptionUnavailable, again.ErrorCode);
        Assert.Empty(world.Records.Created);
        Assert.Empty(RecordKeys(world, job.ImportJobId));

        outage = false;
        var done = await world.RunToEndAsync(job.ImportJobId);
        Assert.Equal(ImportJobStates.Completed, done.ImportJobState);
        Assert.Equal(3, world.Records.Created.Count);
        Assert.Equal(3, RecordKeys(world, job.ImportJobId).Count);
    }

    /// <summary>
    /// Item 4: a record committed before a crash gets its ledger entry at the next step even while the MAC key is unavailable (the entry is
    /// written from the MAC stored at approval); the step then pauses at the next item's duplicate check and creates nothing further.
    /// </summary>
    [Fact]
    public async Task B2ACrashThenAnUnavailableMacKeyStillBackfillsTheCommittedRecordAndCreatesNothingFurther()
    {
        var world = new C13ImportWorld();
        var job = await world.DryRunAsync(C13ImportWorld.StandardCsv(3), C13ImportWorld.StandardCsvMapping(duplicates: true));
        await world.ApproveAsync(job.ImportJobId);
        world.Records.CrashAfterNext = new HttpRequestException("connection lost");
        await Assert.ThrowsAsync<BusinessException>(() => AdvanceAsync(world, job.ImportJobId));
        Assert.Single(world.Records.Created);
        Assert.Empty(RecordKeys(world, job.ImportJobId));

        world.MacKeyUnavailable = () => true;
        var paused = await Assert.ThrowsAsync<BusinessException>(() => AdvanceAsync(world, job.ImportJobId));
        Assert.Equal(ImportErrorCodes.EncryptionUnavailable, paused.ErrorCode);
        Assert.Single(world.Records.Created);
        var entry = Assert.Single(RecordKeys(world, job.ImportJobId));
        Assert.Equal(world.Authority.Authorizations.Single().Items.Single(i => i.FirstHeadUnderImport).Approved.FormRecordId, entry.FormRecordId);
    }

    [Fact]
    public async Task B2AnImportApprovedEarlierDetectsTheBackfilledKeyAtItsCommit()
    {
        var world = new C13ImportWorld();
        var first = await world.DryRunAsync(C13ImportWorld.Csv("name,amount,due,status,key", "a,1,2026-01-01,open,K1", "b,2,2026-01-02,open,K2"), C13ImportWorld.StandardCsvMapping(duplicates: true));
        await world.ApproveAsync(first.ImportJobId);
        world.Records.CrashAfterNext = new HttpRequestException("connection lost");
        await Assert.ThrowsAsync<BusinessException>(() => AdvanceAsync(world, first.ImportJobId));

        // The crash left K1 committed without a ledger entry, so a second import's dry run does not see it and the second is approved
        // before the first job's backfill (the second's commit check meets the first job's stored MAC or, after the backfill, its entry).
        var second = await world.DryRunAsync(C13ImportWorld.Csv("name,amount,due,status,key", "c,3,2026-01-03,open,K1"), C13ImportWorld.StandardCsvMapping(duplicates: true), key: "import-key-0002");
        Assert.Equal(ImportJobStates.Validated, second.ImportJobState);
        await world.ApproveAsync(second.ImportJobId);
        Assert.Equal(ImportJobStates.Completed, (await world.RunToEndAsync(first.ImportJobId)).ImportJobState);

        var done = await world.RunToEndAsync(second.ImportJobId);
        Assert.Equal(ImportJobStates.PartiallyCompleted, done.ImportJobState);
        Assert.Equal(0, done.CommittedItemCount);
        Assert.Contains(done.RowIssues, r => r.RowNumber == 1 && r.Codes.Contains(ImportErrorCodes.DuplicateDetectedAtCommit));
        Assert.DoesNotContain(world.Records.Created, c => c.Values["name"] == "c"); // K1 exists once
        Assert.Empty(world.Incidents.Observations);
    }

    // ------------------------------------------------------------------ B3: rewritten creations and parents are integrity failures

    [Fact]
    public async Task B3AnIdempotencyConflictOfTheDeterministicCreationIsAnIntegrityFailure()
    {
        var world = new C13ImportWorld();
        var job = await world.DryRunAsync(C13ImportWorld.StandardCsv(2), C13ImportWorld.StandardCsvMapping());
        await world.ApproveAsync(job.ImportJobId);
        world.Records.Refuse = _ => new BusinessException("IDEMPOTENCY_CONFLICT", 409, "this idempotency key was already used for a different record-creation request");

        var failed = await Assert.ThrowsAsync<BusinessException>(() => AdvanceAsync(world, job.ImportJobId));
        Assert.Equal("INTEGRITY_VERIFICATION_FAILED", failed.ErrorCode);
        var stored = world.Store.Jobs.Single();
        Assert.Equal(ImportJobStates.Failed, stored.ImportJobState);
        Assert.Equal(ImportErrorCodes.CreationFingerprintMismatch, stored.LastErrorCode);
        Assert.NotEmpty(world.Incidents.Observations);
        Assert.DoesNotContain(world.Store.Rows, r => r.RowOutcomeCode == ImportRowOutcomes.DataError);
    }

    [Fact]
    public async Task B3AParentThisImportCommittedThatTheCreateChildPathCannotFindIsAnIntegrityFailure()
    {
        var world = new C13ImportWorld();
        var json = Encoding.UTF8.GetBytes("{\"format\":\"enterpriseforms.import.records.v1\",\"records\":[" +
            "{\"values\":{\"name\":\"parent\"},\"children\":{\"parties\":[{\"values\":{\"partyName\":\"c1\"}}]}}]}");
        var job = await world.DryRunAsync(json, C13ImportWorld.KeyMapping());
        await world.ApproveAsync(job.ImportJobId);
        world.Records.Refuse = creation => creation.ParentFormRecordId is not null ? new BusinessException("NOT_FOUND", 404, "parent record not found") : null;

        var failed = await Assert.ThrowsAsync<BusinessException>(() => world.RunToEndAsync(job.ImportJobId, maximumSteps: 20));
        Assert.Equal("INTEGRITY_VERIFICATION_FAILED", failed.ErrorCode);
        var stored = world.Store.Jobs.Single();
        Assert.Equal(ImportJobStates.Failed, stored.ImportJobState);
        Assert.Equal(ImportErrorCodes.ParentMissing, stored.LastErrorCode);
        Assert.NotEmpty(world.Incidents.Observations);
        Assert.Single(world.Records.Created); // the parent only
    }

    [Fact]
    public async Task B3ANotFoundOfARootItemStaysAPerItemOutcome()
    {
        var world = new C13ImportWorld();
        var job = await world.DryRunAsync(C13ImportWorld.StandardCsv(2), C13ImportWorld.StandardCsvMapping());
        await world.ApproveAsync(job.ImportJobId);
        world.Records.Refuse = creation => creation.Values["name"] == "row-1" ? new BusinessException("NOT_FOUND", 404, "form definition not found") : null;

        var done = await world.RunToEndAsync(job.ImportJobId);
        Assert.Equal(ImportJobStates.PartiallyCompleted, done.ImportJobState);
        Assert.Equal(1, done.CommittedItemCount);
        Assert.Empty(world.Incidents.Observations);
    }

    // ------------------------------------------------------------------ B4: a rewritten published layout

    [Fact]
    public async Task B4TheSameFormVersionWithAnotherLayoutIsAnIntegrityFailureWhileARepublicationStaysStale()
    {
        var world = new C13ImportWorld();
        var job = await world.DryRunAsync(C13ImportWorld.StandardCsv(2), C13ImportWorld.StandardCsvMapping());
        await world.ApproveAsync(job.ImportJobId);

        // A hostile BusinessDb rewrites the published version's layout in place; the Authority still holds the published digest.
        world.Authority.RegisteredLayoutDigestOverride = world.Catalog.LayoutDigest(world.Catalog.Case);
        world.Catalog.Versions.Single(v => v.FormVersionId == world.Catalog.CaseVersion).LayoutJson = FormLayoutCodec.Serialize(world.Catalog.CaseLayout(required: false));

        var failed = await Assert.ThrowsAsync<BusinessException>(() => AdvanceAsync(world, job.ImportJobId));
        Assert.Equal("INTEGRITY_VERIFICATION_FAILED", failed.ErrorCode);
        Assert.Equal(ImportJobStates.Failed, world.Store.Jobs.Single().ImportJobState);
        Assert.Equal(ImportErrorCodes.LayoutTampered, world.Store.Jobs.Single().LastErrorCode);
        Assert.NotEmpty(world.Incidents.Observations);
        Assert.Empty(world.Records.Created);

        // A new version id (a republication) is Stale, with no incident.
        var other = new C13ImportWorld();
        var otherJob = await other.DryRunAsync(C13ImportWorld.StandardCsv(2), C13ImportWorld.StandardCsvMapping());
        await other.ApproveAsync(otherJob.ImportJobId);
        other.Catalog.Republish();
        var stale = await Assert.ThrowsAsync<BusinessException>(() => AdvanceAsync(other, otherJob.ImportJobId));
        Assert.Equal(AuthorityImportErrorCodes.FormVersionChanged, stale.ErrorCode);
        Assert.Equal(ImportJobStates.Stale, other.Store.Jobs.Single().ImportJobState);
        Assert.Empty(other.Incidents.Observations);
    }

    // ------------------------------------------------------------------ B5: the upload window is the pipeline's chunk size

    [Fact]
    public async Task B5AnUploadSessionReportingAnotherChunkSizeIsAnEvidenceMismatchAndNothingIsSent()
    {
        using var archive = new C13ImportArchiveTests.Archive();
        var (world, job) = await C13ImportArchiveTests.DryRunAsync(archive);
        await world.ApproveAsync(job.ImportJobId);
        world.Documents.ReportedChunkBytes = 1 << 30; // a rewritten upload_sessions row asking for a 1 GiB window

        var failed = await Assert.ThrowsAsync<BusinessException>(() => world.RunToEndAsync(job.ImportJobId, maximumSteps: 20));
        Assert.Equal("INTEGRITY_VERIFICATION_FAILED", failed.ErrorCode);
        Assert.Equal(ImportErrorCodes.DocumentEvidenceMismatch, world.Store.Jobs.Single().LastErrorCode);
        Assert.All(world.Documents.Sessions, s => Assert.Empty(s.Chunks));
        Assert.Equal(0, world.Documents.MaximumChunkBytes);
    }

    // ------------------------------------------------------------------ B6: a paced step does no expensive work

    [Fact]
    public async Task B6AStepWithoutPacingRoomDoesNoWorkAndSaysWhenTheNextStepCanRegister()
    {
        var world = new C13ImportWorld();
        var job = await world.DryRunAsync(C13ImportWorld.StandardCsv(31), C13ImportWorld.StandardCsvMapping());
        await world.ApproveAsync(job.ImportJobId);
        var first = await AdvanceAsync(world, job.ImportJobId);
        Assert.Equal(25, world.Records.Created.Count);
        Assert.Null(first.RetryAfterMilliseconds);

        var (authorityCalls, storeCalls) = (world.Authority.Calls.Count, world.Store.Calls.Count);
        var paced = await AdvanceAsync(world, job.ImportJobId);
        Assert.Equal(authorityCalls, world.Authority.Calls.Count); // no CheckImport, no evidence read
        var touched = world.Store.Calls.Skip(storeCalls).ToList();
        Assert.DoesNotContain(nameof(EnterpriseForms.Application.Common.Persistence.IBusinessScope.TryAcquireImportJobLeaseAsync), touched);
        Assert.DoesNotContain(nameof(EnterpriseForms.Application.Common.Persistence.IBusinessScope.GetFieldDefinitionsAsync), touched); // no re-plan (the catalog is not loaded)
        Assert.DoesNotContain(nameof(EnterpriseForms.Application.Common.Persistence.IBusinessScope.CommitAsync), touched);
        Assert.Equal(ImportJobStates.Processing, paced.ImportJobState);

        // The six remaining records fit once 1.2 s of the 5-second burst is free again (5 records per second).
        Assert.Equal(1200, paced.RetryAfterMilliseconds);
        world.Clock.Advance(TimeSpan.FromMilliseconds(paced.RetryAfterMilliseconds!.Value));
        var next = await AdvanceAsync(world, job.ImportJobId);
        Assert.Null(next.RetryAfterMilliseconds);
        Assert.Equal(31, world.Records.Created.Count);
    }

    // ------------------------------------------------------------------ B7: an unreadable saved mapping

    [Theory]
    [InlineData("excludedSourceKeyMacs")]
    [InlineData("excludedFieldIds")]
    [InlineData("presets")]
    [InlineData("ownerSubjectKind")]
    public async Task B7ASavedMappingWithAMissingMemberIsAbsentOnTheJobReadNotAServerError(string member)
    {
        var world = new C13ImportWorld();
        var job = await world.UploadAsync(C13ImportWorld.StandardCsv(1));
        await world.MapAsync(job.ImportJobId, C13ImportWorld.StandardCsvMapping());
        var stored = world.Store.Jobs.Single();
        var node = JsonNode.Parse(stored.MappingConfigurationJson!)!.AsObject();
        Assert.True(node.Remove(member));
        stored.MappingConfigurationJson = node.ToJsonString();

        var read = await world.Jobs.GetAsync(Importer, job.ImportJobId, Ct);
        Assert.Null(read.SavedMapping);
        Assert.True(read.MappingConfigured);
        Assert.Equal(ImportErrorCodes.MappingInvalid, Assert.Throws<BusinessException>(() => ImportMappingConfiguration.Parse(stored.MappingConfigurationJson)).ErrorCode);
    }
}
