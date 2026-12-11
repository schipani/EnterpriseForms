using System.Security.Cryptography;
using System.Text;
using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Features.Imports;
using EnterpriseForms.Application.Features.Imports.Execution;
using EnterpriseForms.Application.Features.Imports.Planning;
using EnterpriseForms.Application.Features.Imports.Ports;
using EnterpriseForms.Application.Features.Imports.Reports;
using EnterpriseForms.Application.Features.Imports.Sources;
using EnterpriseForms.Contracts.Features;
using EnterpriseForms.Domain.Features.Documents;
using EnterpriseForms.Domain.Features.Imports;
using Xunit;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// Phase C13: regression tests for the AI review of the Import Center backend (B1, M1–M8, m1–m8), over the C13 test world whose fake
/// Authority validates the import requests exactly as the real Authority does.
/// </summary>
public sealed class C13ImportReviewFixTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    private static RequestContext Importer => C13ImportWorld.ImporterContext;

    private static Task<ImportJobResponse> AdvanceAsync(C13ImportWorld world, Guid importJobId) => world.Execution.AdvanceAsync(Importer, importJobId, new AdvanceImportRequest(), Ct);

    private static async Task<(C13ImportWorld World, ImportJobResponse Job)> ApprovedCsvAsync(int rows, ImportOptions? options = null, bool duplicates = false)
    {
        var world = new C13ImportWorld(options);
        var job = await world.DryRunAsync(C13ImportWorld.StandardCsv(rows), C13ImportWorld.StandardCsvMapping(duplicates));
        await world.ApproveAsync(job.ImportJobId);
        return (world, job);
    }

    // ------------------------------------------------------------------ B1: evidence by job

    [Fact]
    public async Task B1EvidenceIsAskedForByJobAtEveryStepCancellationAndExpiry()
    {
        var (world, job) = await ApprovedCsvAsync(3, new ImportOptions { StepItemLimit = 1 });
        await AdvanceAsync(world, job.ImportJobId);
        var cancelled = await world.Execution.CancelAsync(Importer, job.ImportJobId, Ct);
        Assert.Equal(ImportJobStates.Cancelled, cancelled.ImportJobState);
        Assert.Equal(1, cancelled.CommittedItemCount);

        var (expiring, approved) = await ApprovedCsvAsync(1);
        expiring.Clock.Advance(TimeSpan.FromHours(25));
        var swept = await expiring.Sweeper.SweepAsync(Ct);
        Assert.Equal(1, swept.ExpiredJobs);
        Assert.NotNull(expiring.Store.Jobs.Single(j => j.ImportJobId == approved.ImportJobId).ArtifactsErasedOn);

        var requests = world.Authority.EvidenceRequests.Concat(expiring.Authority.EvidenceRequests).ToList();
        Assert.NotEmpty(requests);
        Assert.All(requests, r => Assert.NotEqual(Guid.Empty, r.ImportJobId));

        // The fake refuses what the real Authority refuses (ImportAuthorizationService.GetEvidenceAsync).
        var badPage = new AuthorityImportEvidenceRequest(C13ImportWorld.Organization, job.ImportJobId, 0, 251);
        Assert.Equal("INVALID_COMMAND", (await Assert.ThrowsAsync<AuthorityClientException>(() => world.Authority.GetEvidenceAsWorkloadAsync(badPage, Ct))).ErrorCode);
    }

    // ------------------------------------------------------------------ M1: the approved duplicate resolution and catalog drift

    [Fact]
    public async Task M1ALedgerEntryOfAnotherImportAfterApprovalIsAPerItemOutcomeNotAnIntegrityFailure()
    {
        var world = new C13ImportWorld();
        var first = await world.DryRunAsync(C13ImportWorld.Csv("name,amount,due,status,key", "a,1,2026-01-01,open,K1", "b,2,2026-01-02,open,K2"), C13ImportWorld.StandardCsvMapping(duplicates: true));
        Assert.Equal(ImportJobStates.Validated, first.ImportJobState);
        await world.ApproveAsync(first.ImportJobId);

        // Another import of K2 is approved after the first and reaches K2 first. Duplicate-ledger review M2 (a): the first import is still open
        // and its approved row of K2 may yet commit (or may have committed before a crash), so the second does not import K2: a per-item outcome.
        var second = await world.DryRunAsync(C13ImportWorld.Csv("name,amount,due,status,key", "c,3,2026-01-03,open,K2"), C13ImportWorld.StandardCsvMapping(duplicates: true), key: "import-key-0002");
        Assert.Equal(ImportJobStates.Validated, second.ImportJobState);
        await world.ApproveAsync(second.ImportJobId);
        var yielded = await world.RunToEndAsync(second.ImportJobId);
        Assert.Equal(ImportJobStates.PartiallyCompleted, yielded.ImportJobState);
        Assert.Equal(0, yielded.CommittedItemCount);
        Assert.Contains(yielded.RowIssues, r => r.RowNumber == 1 && r.Codes.Contains(ImportErrorCodes.DuplicateInActiveImport));

        // The second import ended without committing K2, so the first imports it; K2 exists once.
        var done = await world.RunToEndAsync(first.ImportJobId);
        Assert.Equal(ImportJobStates.Completed, done.ImportJobState);
        Assert.Equal(2, done.CommittedItemCount);
        Assert.Empty(world.Incidents.Observations);
        Assert.Single(world.Records.Created, c => c.Values["name"] == "b"); // K2 exists once
        Assert.DoesNotContain(world.Records.Created, c => c.Values["name"] == "c");

        // A third import of K2 approved now meets the first import's ledger entry, written after its approval: a per-item outcome too.
        var third = await world.DryRunAsync(C13ImportWorld.Csv("name,amount,due,status,key", "d,4,2026-01-04,open,K2"), C13ImportWorld.StandardCsvMapping(duplicates: true), key: "import-key-0003");
        Assert.Equal(ImportJobStates.ReviewRequired, third.ImportJobState); // the dry run sees the ledger entry
    }

    [Fact]
    public async Task M1AReUploadOfTheSameSourceAfterApprovalNeverImportsItTwice()
    {
        var world = new C13ImportWorld();
        var first = await world.DryRunAsync(C13ImportWorld.StandardCsv(2), C13ImportWorld.StandardCsvMapping(duplicates: true));
        await world.ApproveAsync(first.ImportJobId);
        var second = await world.DryRunAsync(C13ImportWorld.StandardCsv(2), C13ImportWorld.StandardCsvMapping(duplicates: true), key: "import-key-0002");
        await world.ApproveAsync(second.ImportJobId);

        // Review M2 (a): the re-upload reaches the keys while the first import, which approved them, is still open: it imports none of them.
        var yielded = await world.RunToEndAsync(second.ImportJobId);
        Assert.Equal(ImportJobStates.PartiallyCompleted, yielded.ImportJobState);
        Assert.Equal(0, yielded.CommittedItemCount);
        Assert.All(yielded.RowIssues, r => Assert.Contains(ImportErrorCodes.DuplicateInActiveImport, r.Codes));
        Assert.DoesNotContain(world.Authority.Authorizations.Single(a => a.JobId == second.ImportJobId).Items, i => i.RegisteredBy is not null); // never registered

        var done = await world.RunToEndAsync(first.ImportJobId);
        Assert.Equal(ImportJobStates.Completed, done.ImportJobState);
        Assert.Equal(2, done.CommittedItemCount);
        Assert.Empty(world.Incidents.Observations);
        Assert.Equal(2, world.Records.Created.Count); // each key once
    }

    [Fact]
    public async Task M1ARelationshipDeactivatedAfterApprovalMakesTheJobStaleWithoutAnIncident()
    {
        var world = new C13ImportWorld();
        var json = Encoding.UTF8.GetBytes("{\"format\":\"enterpriseforms.import.records.v1\",\"records\":[" +
            "{\"values\":{\"name\":\"parent\"},\"children\":{\"parties\":[{\"values\":{\"partyName\":\"c1\"}}]}}]}");
        var job = await world.DryRunAsync(json, C13ImportWorld.KeyMapping());
        Assert.Equal(2, job.ValidItemCount);
        await world.ApproveAsync(job.ImportJobId);
        world.Catalog.Relationships.Single().LifecycleStatus = "Inactive";

        var stale = await Assert.ThrowsAsync<BusinessException>(() => AdvanceAsync(world, job.ImportJobId));
        Assert.Equal(ImportErrorCodes.CatalogChanged, stale.ErrorCode);
        Assert.Equal(ImportJobStates.Stale, world.Store.Jobs.Single().ImportJobState);
        Assert.Empty(world.Incidents.Observations);
        Assert.Empty(world.Authority.Registrations);
    }

    [Fact]
    public async Task M1ARewriteOfTheApprovedDuplicateResolutionIsStillAnIntegrityFailure()
    {
        var world = new C13ImportWorld();
        var job = await world.DryRunAsync(C13ImportWorld.Csv("name,amount,due,status,key", "a,1,2026-01-01,open,K1", "b,2,2026-01-02,open,K1", "c,3,2026-01-03,open,K2"), C13ImportWorld.StandardCsvMapping(duplicates: true));
        var group = Assert.Single(job.CollisionGroups);
        await world.DryRun.ResolveDuplicatesAsync(Importer, job.ImportJobId, new ResolveImportDuplicatesRequest([new ImportDuplicateChoice(group.CollisionGroup, ImportDuplicateChoices.Exclude)]), Ct);
        await world.ApproveAsync(job.ImportJobId);

        // A hostile BusinessDb flips the recorded choice to import the excluded rows as new records.
        var stored = world.Store.Jobs.Single();
        stored.DuplicateResolutionJson = stored.DuplicateResolutionJson!.Replace(ImportDuplicateChoices.Exclude, ImportDuplicateChoices.ImportAsNew, StringComparison.Ordinal);

        var failed = await Assert.ThrowsAsync<BusinessException>(() => AdvanceAsync(world, job.ImportJobId));
        Assert.Equal("INTEGRITY_VERIFICATION_FAILED", failed.ErrorCode);
        Assert.Equal(ImportErrorCodes.DigestMismatch, world.Store.Jobs.Single().LastErrorCode);
        Assert.Empty(world.Authority.Registrations);
        Assert.NotEmpty(world.Incidents.Observations);
    }

    // ------------------------------------------------------------------ M2, M3: documents from Authority evidence, bounded per step

    [Fact]
    public async Task M2SettledDocumentVersionsCostNoCallAndEachVersionIsBegunOnce()
    {
        using var archive = new C13ImportArchiveTests.Archive { Versions = Enumerable.Range(1, 8).Select(i => Encoding.UTF8.GetBytes("%PDF-1.7 version " + i)).ToList() };
        var (world, job) = await C13ImportArchiveTests.DryRunAsync(archive);
        await world.ApproveAsync(job.ImportJobId);
        var checksPerStep = new List<int>();
        var findsAfterSettled = new List<int>();
        var response = job;
        for (var i = 0; i < 100 && !ImportJobStates.IsTerminal(response.ImportJobState); i++)
        {
            world.Documents.ProcessPending();
            var root = world.Store.Rows.Single(r => r.ParentItemPath is null);
            var settledBefore = ImportRowIssues.Parse(root.RowIssueCodesJson).DocumentsSettled;
            var (checks, finds) = (world.Authority.Calls.Count(c => c == "Check"), world.Documents.FindCalls);
            response = await AdvanceAsync(world, job.ImportJobId);
            checksPerStep.Add(world.Authority.Calls.Count(c => c == "Check") - checks);
            if (settledBefore)
            {
                findsAfterSettled.Add(world.Documents.FindCalls - finds);
            }
        }

        Assert.Equal(ImportJobStates.Completed, response.ImportJobState);
        Assert.Equal(8, Assert.Single(world.Authority.Authorizations.Single().Items.Single(i => i.Approved.ParentItemPath is null).Attachments).AttachmentVersionNumber);
        Assert.Equal(8, world.Documents.BeginCalls); // one Begin per version: no replay of committed versions
        Assert.Equal(8, world.Documents.Sessions.Count);
        // C-253 N-2: every version's import binding names the approved manifest document (the archive's only document, ordinal 0).
        Assert.All(world.Documents.Bindings, b => Assert.Equal(0, b.ImportBinding!.AttachmentOrdinal));

        // A step does a bounded number of Authority checks whatever the number of committed versions: the step check, one before a commit and
        // one before a new Begin (plus the record commits of a registration step).
        Assert.All(checksPerStep, c => Assert.InRange(c, 0, 3));

        // Once settled at the evidence total, the documents are skipped without a lookup (the child's registration and the final steps).
        var settled = world.Store.Rows.Single(r => r.ParentItemPath is null);
        Assert.True(ImportRowIssues.Parse(settled.RowIssueCodesJson).DocumentsSettled);
        Assert.Equal(8, settled.CommittedDocumentVersionCount);
        Assert.NotEmpty(findsAfterSettled);
        Assert.All(findsAfterSettled, f => Assert.Equal(0, f));
    }

    [Fact]
    public async Task M3AHostileDeleteOfACommittedUploadSessionCannotDuplicateTheDocument()
    {
        using var archive = new C13ImportArchiveTests.Archive();
        var (world, job) = await C13ImportArchiveTests.DryRunAsync(archive);
        await world.ApproveAsync(job.ImportJobId);
        for (var i = 0; i < 20 && !world.Documents.Sessions.Any(s => s.State == UploadSessionStates.Committed); i++)
        {
            world.Documents.ProcessPending();
            await AdvanceAsync(world, job.ImportJobId);
        }

        // A hostile BusinessDb deletes the committed version-1 upload session (and whatever followed it).
        var committed = world.Documents.Sessions.Single(s => s.State == UploadSessionStates.Committed);
        world.Documents.Sessions.Clear();
        var failed = await Assert.ThrowsAsync<BusinessException>(() => world.RunToEndAsync(job.ImportJobId));
        Assert.Equal("INTEGRITY_VERIFICATION_FAILED", failed.ErrorCode);
        Assert.Equal(ImportErrorCodes.DocumentEvidenceMismatch, world.Store.Jobs.Single().LastErrorCode);
        Assert.Empty(world.Documents.Sessions); // no new session: nothing begun again under the deleted key

        var leaf = Assert.Single(world.Authority.Authorizations.Single().Items.Single(i => i.Approved.ParentItemPath is null).Attachments);
        Assert.Equal(committed.AttachmentId, leaf.AttachmentVersionItemId);
        Assert.Equal(1, leaf.AttachmentVersionNumber);
    }

    [Fact]
    public async Task M3ARewrittenUploadSessionCannotMisdirectAVersion()
    {
        using var archive = new C13ImportArchiveTests.Archive();
        var (world, job) = await C13ImportArchiveTests.DryRunAsync(archive);
        await world.ApproveAsync(job.ImportJobId);
        for (var i = 0; i < 20 && world.Documents.Sessions.Count < 2; i++)
        {
            world.Documents.ProcessPending();
            await AdvanceAsync(world, job.ImportJobId);
        }

        // Version 2 is processed, then a hostile BusinessDb points its produced version at another attachment.
        world.Documents.ProcessPending();
        var second = world.Documents.Sessions[1];
        Assert.Equal(UploadSessionStates.Processed, second.State);
        second.AttachmentId = Guid.CreateVersion7();

        var failed = await Assert.ThrowsAsync<BusinessException>(() => AdvanceAsync(world, job.ImportJobId));
        Assert.Equal("INTEGRITY_VERIFICATION_FAILED", failed.ErrorCode);
        Assert.Equal(0, second.Commits);
        Assert.Equal(1, Assert.Single(world.Authority.Authorizations.Single().Items.Single(i => i.Approved.ParentItemPath is null).Attachments).AttachmentVersionNumber);
    }

    [Fact]
    public async Task M3AResumedDocumentContinuesAtTheCommittedVersionFromEvidence()
    {
        using var archive = new C13ImportArchiveTests.Archive { Versions = Enumerable.Range(1, 3).Select(i => Encoding.UTF8.GetBytes("%PDF-1.7 version " + i)).ToList() };
        var (world, job) = await C13ImportArchiveTests.DryRunAsync(archive);
        await world.ApproveAsync(job.ImportJobId);
        for (var i = 0; i < 30 && world.Documents.Sessions.Count(s => s.State == UploadSessionStates.Committed) < 2; i++)
        {
            world.Documents.ProcessPending();
            await AdvanceAsync(world, job.ImportJobId);
        }

        // The business lost the commit of version 2 (a crash after the Authority accepted it): the session still says Processed.
        world.Documents.Sessions[1].State = UploadSessionStates.Processed;
        var done = await world.RunToEndAsync(job.ImportJobId);
        Assert.Equal(ImportJobStates.Completed, done.ImportJobState);
        Assert.Equal(3, world.Documents.Sessions.Count);
        Assert.Equal(3, Assert.Single(world.Authority.Authorizations.Single().Items.Single(i => i.Approved.ParentItemPath is null).Attachments).AttachmentVersionNumber);
        Assert.Equal(3, done.CommittedDocumentVersionCount);
    }

    // ------------------------------------------------------------------ M4, M5: archive document bytes, bounded memory

    [Fact]
    public async Task M4TamperedDocumentBytesInTheArchiveAreRefusedAtTheDryRunBeforeAnyRow()
    {
        using var archive = new C13ImportArchiveTests.Archive();
        var world = new C13ImportWorld { SigningKeys = archive.Keys() };
        var zip = await archive.BuildAsync(world.Catalog);
        var at = zip.AsSpan().IndexOf(archive.Version2);
        Assert.True(at > 0);
        zip[at + 3] ^= 0x20; // same length, same headers: only the SHA-256 of the entry can tell

        var job = await world.UploadAsync(zip);
        await world.MapAsync(job.ImportJobId, C13ImportWorld.KeyMapping(excludeNotInVersion: true));
        var refused = await Assert.ThrowsAsync<BusinessException>(() => world.DryRun.RunAsync(Importer, job.ImportJobId, Ct));
        Assert.Equal(ImportSourceErrorCodes.ArchiveInvalid, refused.ErrorCode);
        Assert.Empty(world.Store.Rows);
        Assert.Null(world.Store.Jobs.Single().DryRunDigestHex);
    }

    [Fact]
    public async Task M5DocumentBytesAreVerifiedAndSentOneChunkAtATime()
    {
        var bytes = RandomNumberGenerator.GetBytes((9 * 1024 * 1024) + 123);
        var source = new CountingSource(bytes);
        var sha = Convert.ToHexStringLower(SHA256.HashData(bytes));
        const int Window = 4 * 1024 * 1024;

        Assert.True(await ImportDocumentTransfer.MatchesAsync(source, 0, bytes.Length, sha, Window, Ct));
        Assert.Equal(1, source.MaximumOpen);
        Assert.True(source.MaximumRead <= Window);
        Assert.False(await ImportDocumentTransfer.MatchesAsync(source, 0, bytes.Length, new string('0', 64), Window, Ct));

        // Window 0 is already held (a resumed upload): it is hashed, not sent; each window is sent before the next one is read.
        var events = new List<string>();
        source.Opened = offset => events.Add("read:" + (offset / Window));
        var received = new List<byte[]>();
        var hash = await ImportDocumentTransfer.SendAsync(source, 0, bytes.Length, Window, new HashSet<int> { 0 }, (index, window) =>
        {
            events.Add("send:" + index);
            received.Add(window.ToArray());
            return Task.CompletedTask;
        }, null, Ct);
        Assert.Equal(sha, hash);
        Assert.Equal(["read:0", "read:1", "send:1", "read:2", "send:2"], events);
        Assert.All(received, r => Assert.True(r.Length <= Window));
        Assert.Equal(bytes.AsSpan(Window).ToArray(), received.SelectMany(r => r).ToArray());
        Assert.Equal(1, source.MaximumOpen);
    }

    [Fact]
    public async Task M5ALargeArchiveDocumentStreamsInChunksThroughThePipeline()
    {
        var large = RandomNumberGenerator.GetBytes((9 * 1024 * 1024) + 17);
        "%PDF-1.7"u8.CopyTo(large);
        using var archive = new C13ImportArchiveTests.Archive { Versions = [large] };
        var (world, job) = await C13ImportArchiveTests.DryRunAsync(archive);
        await world.ApproveAsync(job.ImportJobId);
        var done = await world.RunToEndAsync(job.ImportJobId);

        Assert.Equal(ImportJobStates.Completed, done.ImportJobState);
        var session = Assert.Single(world.Documents.Sessions);
        Assert.Equal(3, session.Chunks.Count);
        Assert.True(world.Documents.MaximumChunkBytes <= C13ImportWorld.FakeDocumentWriter.ChunkBytes);
        Assert.Equal(large, C13ImportWorld.FakeDocumentWriter.Bytes(session));
    }

    // ------------------------------------------------------------------ M6: per-item refusals of the existing paths never loop

    [Fact]
    public async Task M6AChildRefusedByTheCreatePathIsAPerItemOutcomeAndTheJobEnds()
    {
        var world = new C13ImportWorld();
        var json = Encoding.UTF8.GetBytes("{\"format\":\"enterpriseforms.import.records.v1\",\"records\":[" +
            "{\"values\":{\"name\":\"parent\"},\"children\":{\"parties\":[{\"values\":{\"partyName\":\"c1\"}},{\"values\":{\"partyName\":\"c2\"}}]}}]}");
        var job = await world.DryRunAsync(json, C13ImportWorld.KeyMapping());
        await world.ApproveAsync(job.ImportJobId);

        // A team member submitted the imported parent meanwhile: the create-child path refuses with 409 RECORD_NOT_EDITABLE.
        world.Records.Refuse = creation => creation.ParentFormRecordId is not null ? new BusinessException("RECORD_NOT_EDITABLE", 409, "the parent record is not editable") : null;
        var done = await world.RunToEndAsync(job.ImportJobId, maximumSteps: 20);

        Assert.Equal(ImportJobStates.PartiallyCompleted, done.ImportJobState);
        Assert.Equal(1, done.CommittedItemCount);
        Assert.Equal(2, done.RowIssues.Count(r => r.Codes.Contains("RECORD_NOT_EDITABLE")));
        Assert.Equal(2, done.RegisteredOnlyItemCount); // registered before the refusal: reported honestly
    }

    [Fact]
    public async Task M6ADocumentRefusedByTheUploadPathStopsItsChainAndTheJobEnds()
    {
        using var archive = new C13ImportArchiveTests.Archive();
        var (world, job) = await C13ImportArchiveTests.DryRunAsync(archive);
        await world.ApproveAsync(job.ImportJobId);
        world.Documents.RefuseNextBegin = new BusinessException("RECORD_NOT_EDITABLE", 409, "the record is not editable");
        var done = await world.RunToEndAsync(job.ImportJobId, maximumSteps: 20);

        Assert.Equal(ImportJobStates.PartiallyCompleted, done.ImportJobState);
        Assert.Empty(world.Documents.Sessions);
        var root = done.RowIssues.Single(r => r.RowNumber == 1);
        Assert.Contains("DocumentChainStopped", root.Codes);
        Assert.Contains("RECORD_NOT_EDITABLE", root.Codes);
        Assert.Contains(ImportEvidenceReconciler.DocumentVersionsNotImported, root.Codes);
        Assert.Equal(0, done.CommittedDocumentVersionCount);
    }

    // ------------------------------------------------------------------ M7: failed and expired upload sessions

    [Fact]
    public async Task M7APermanentlyFailedDocumentFailsTheJobAndIsNeverAPartialSuccess()
    {
        using var archive = new C13ImportArchiveTests.Archive();
        var (world, job) = await C13ImportArchiveTests.DryRunAsync(archive);
        await world.ApproveAsync(job.ImportJobId);
        world.Documents.NextProcessingOutcome = UploadSessionStates.Failed;
        var failed = await Assert.ThrowsAsync<BusinessException>(() => world.RunToEndAsync(job.ImportJobId, maximumSteps: 20));

        Assert.Equal(ImportErrorCodes.DocumentProcessingFailed, failed.ErrorCode);
        var stored = world.Store.Jobs.Single();
        Assert.Equal(ImportJobStates.Failed, stored.ImportJobState);
        Assert.Equal(ImportErrorCodes.DocumentProcessingFailed, stored.LastErrorCode);
        Assert.Equal(0, stored.RejectedDocumentCount);
    }

    [Fact]
    public async Task M7AnExpiredUploadSessionIsBegunAgainUnderTheNextAttemptKey()
    {
        using var archive = new C13ImportArchiveTests.Archive();
        var (world, job) = await C13ImportArchiveTests.DryRunAsync(archive);
        await world.ApproveAsync(job.ImportJobId);
        for (var i = 0; i < 20 && world.Documents.Sessions.Count == 0; i++)
        {
            await AdvanceAsync(world, job.ImportJobId);
        }

        // The importer closed every tab long enough for the document sweeper to expire the open session.
        world.Documents.Sessions[0].State = UploadSessionStates.Expired;
        var done = await world.RunToEndAsync(job.ImportJobId);

        Assert.Equal(ImportJobStates.Completed, done.ImportJobState);
        Assert.Equal(3, world.Documents.Sessions.Count);
        Assert.Equal(3, world.Documents.Sessions.Select(s => s.Key).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(UploadSessionStates.Expired, world.Documents.Sessions[0].State);
        Assert.Equal(2, Assert.Single(world.Authority.Authorizations.Single().Items.Single(i => i.Approved.ParentItemPath is null).Attachments).AttachmentVersionNumber);
    }

    // ------------------------------------------------------------------ M8: organization pacing

    [Fact]
    public async Task M8AnOrganizationImportsAtMostFiveRecordsPerSecondAfterOneBatch()
    {
        var world = new C13ImportWorld();
        var job = await world.DryRunAsync(C13ImportWorld.StandardCsv(31), C13ImportWorld.StandardCsvMapping());
        await world.ApproveAsync(job.ImportJobId);
        var other = await world.DryRunAsync(C13ImportWorld.StandardCsv(2, "other"), C13ImportWorld.StandardCsvMapping(), key: "import-key-0002");
        await world.ApproveAsync(other.ImportJobId);

        await AdvanceAsync(world, job.ImportJobId);
        Assert.Equal(25, world.Records.Created.Count);

        // The burst is spent: neither this job nor another job of the organization registers anything until time passes.
        await AdvanceAsync(world, job.ImportJobId);
        await AdvanceAsync(world, other.ImportJobId);
        Assert.Equal(25, world.Records.Created.Count);

        world.Clock.Advance(TimeSpan.FromSeconds(1));
        await AdvanceAsync(world, job.ImportJobId);
        Assert.Equal(30, world.Records.Created.Count);
        await AdvanceAsync(world, other.ImportJobId);
        Assert.Equal(30, world.Records.Created.Count);

        world.Clock.Advance(TimeSpan.FromSeconds(1));
        await AdvanceAsync(world, other.ImportJobId);
        Assert.Equal(32, world.Records.Created.Count);
        Assert.NotNull(world.Store.Jobs.Single(j => j.ImportJobId == other.ImportJobId).PacingReservedUntil);
    }

    // ------------------------------------------------------------------ m1: quarantine before approval

    [Fact]
    public async Task M1MinorAMissingStagedPartOnADryRunReRunOrApprovalQuarantinesTheJob()
    {
        var world = new C13ImportWorld();
        var job = await world.DryRunAsync(C13ImportWorld.StandardCsv(2), C13ImportWorld.StandardCsvMapping());
        Assert.Equal(ImportJobStates.Validated, job.ImportJobState);
        var part = world.Store.Parts.Single(p => p.PartContentKindName == ImportPartKinds.SourcePart);
        world.Storage.Objects.Remove((Application.Features.Documents.Ports.StorageArea.Staging, part.StorageObjectKey));
        await Assert.ThrowsAsync<BusinessException>(() => world.DryRun.RunAsync(Importer, job.ImportJobId, Ct));
        Assert.Equal(ImportJobStates.Quarantined, world.Store.Jobs.Single().ImportJobState);

        var approving = new C13ImportWorld();
        var second = await approving.DryRunAsync(C13ImportWorld.StandardCsv(2), C13ImportWorld.StandardCsvMapping());
        var missing = approving.Store.Parts.Single(p => p.PartContentKindName == ImportPartKinds.SourcePart);
        approving.Storage.Objects.Remove((Application.Features.Documents.Ports.StorageArea.Staging, missing.StorageObjectKey));
        var refused = await Assert.ThrowsAsync<BusinessException>(() => approving.ApproveAsync(second.ImportJobId));
        Assert.Equal("INTEGRITY_VERIFICATION_FAILED", refused.ErrorCode);
        Assert.Equal(ImportJobStates.Quarantined, approving.Store.Jobs.Single().ImportJobState);
    }

    // ------------------------------------------------------------------ m2: the approval's final write

    [Fact]
    public async Task M2MinorAConcurrentRemapWhileApprovingEndsStaleWithoutAnIncident()
    {
        var world = new C13ImportWorld();
        var job = await world.DryRunAsync(C13ImportWorld.StandardCsv(2), C13ImportWorld.StandardCsvMapping());
        world.Authority.DuringNextApproval = () =>
        {
            var stored = world.Store.Jobs.Single();
            stored.DryRunDigestHex = null;
            stored.ImportJobState = ImportJobStates.Uploaded;
            stored.ImportJobRevision++;
        };

        var stale = await Assert.ThrowsAsync<BusinessException>(() => world.ApproveAsync(job.ImportJobId));
        Assert.Equal("IMPORT_DRY_RUN_STALE", stale.ErrorCode);
        var after = world.Store.Jobs.Single();
        Assert.Equal(ImportJobStates.Stale, after.ImportJobState);
        Assert.Null(after.AuthorityImportAuthorizationId);
        Assert.NotNull(world.Authority.Authorizations.Single().RevokedOn);
        Assert.Empty(world.Incidents.Observations);
    }

    [Fact]
    public async Task M2MinorAnUnrelatedChangeWhileApprovingIsAConflictAndApprovingAgainBinds()
    {
        var world = new C13ImportWorld();
        var job = await world.DryRunAsync(C13ImportWorld.StandardCsv(2), C13ImportWorld.StandardCsvMapping());
        world.Authority.DuringNextApproval = () => world.Store.Jobs.Single().ImportJobRevision++;
        var conflict = await Assert.ThrowsAsync<BusinessException>(() => world.ApproveAsync(job.ImportJobId));
        Assert.Equal(ImportErrorCodes.StepConflict, conflict.ErrorCode);
        Assert.Null(world.Store.Jobs.Single().AuthorityImportAuthorizationId);

        var approved = await world.ApproveAsync(job.ImportJobId);
        Assert.Equal(ImportJobStates.Approved, approved.ImportJobState);
        Assert.Single(world.Authority.Authorizations);
        Assert.Equal(ImportJobStates.Completed, (await world.RunToEndAsync(job.ImportJobId)).ImportJobState);
    }

    // ------------------------------------------------------------------ m4: documents and quarantined heads from evidence

    [Fact]
    public async Task M4MinorAQuarantinedContentHeadIsReportedAndTheJobIsNotCompleted()
    {
        var (world, job) = await ApprovedCsvAsync(2);
        await AdvanceAsync(world, job.ImportJobId);
        world.Authority.Authorizations.Single().Items[1].HeadQuarantined = true;
        var done = await world.RunToEndAsync(job.ImportJobId);

        Assert.Equal(ImportJobStates.Quarantined, done.ImportJobState);
        Assert.Equal(ImportEvidenceReconciler.ContentHeadQuarantined, done.LastErrorCode);
        Assert.Contains(done.RowIssues, r => r.RowNumber == 2 && r.Codes.Contains(ImportEvidenceReconciler.ContentHeadQuarantined));
    }

    [Fact]
    public async Task M4MinorDocumentCompletenessComesFromEvidenceNotFromRowHints()
    {
        using var archive = new C13ImportArchiveTests.Archive { Version1 = Encoding.UTF8.GetBytes("%PDF " + C13ImportWorld.FakeDocumentWriter.MalwareMarker) };
        var (world, job) = await C13ImportArchiveTests.DryRunAsync(archive);
        await world.ApproveAsync(job.ImportJobId);
        for (var i = 0; i < 20 && !(world.Store.Rows.Single(r => r.RowNumber == 1).RowIssueCodesJson ?? string.Empty).Contains("DocumentRejected", StringComparison.Ordinal); i++)
        {
            world.Documents.ProcessPending();
            await AdvanceAsync(world, job.ImportJobId);
        }

        // A hostile BusinessDb erases the rejection from the row hints.
        var row = world.Store.Rows.Single(r => r.RowNumber == 1);
        row.RowIssueCodesJson = new ImportRowIssues([], [], [], DocumentsSettled: true).Serialize();
        var done = await world.RunToEndAsync(job.ImportJobId);

        Assert.Equal(ImportJobStates.PartiallyCompleted, done.ImportJobState);
        Assert.Equal(0, done.CommittedDocumentVersionCount);
        Assert.Contains(done.RowIssues, r => r.RowNumber == 1 && r.Codes.Contains(ImportEvidenceReconciler.DocumentVersionsNotImported));
    }

    // ------------------------------------------------------------------ m5, m8: report integrity

    [Fact]
    public async Task M5MinorAMissingReportBlobIsAClassifiedIntegrityFailureNotAServerError()
    {
        var world = new C13ImportWorld();
        var job = await world.ImportCsvAsync(2);
        var report = world.Store.Parts.Single(p => p.PartContentKindName == ImportPartKinds.Report && p.ReportKindName == ImportReportKinds.Execution);
        world.Storage.Objects.Remove((Application.Features.Documents.Ports.StorageArea.Staging, report.StorageObjectKey));

        var refused = await Assert.ThrowsAsync<BusinessException>(() => world.Jobs.DownloadReportAsync(Importer, job.ImportJobId, ImportReportKinds.Execution, Ct));
        Assert.Equal(423, refused.HttpStatusCode);
        Assert.Equal(ImportJobHandlers.ReportIntegrityFailedCode, refused.ErrorCode);
        Assert.NotEmpty(world.Incidents.Observations);
    }

    [Fact]
    public async Task M8MinorADryRunAndAnExecutionReportCannotBeSwappedByRelabellingTheirRows()
    {
        var world = new C13ImportWorld();
        var job = await world.ImportCsvAsync(2);
        Assert.NotEmpty((await world.Jobs.DownloadReportAsync(Importer, job.ImportJobId, ImportReportKinds.DryRun, Ct)).Content);

        // A hostile BusinessDb hides the dry-run report and relabels the execution report as the dry-run one.
        var dryRun = world.Store.Parts.Single(p => p.PartContentKindName == ImportPartKinds.Report && p.ReportKindName == ImportReportKinds.DryRun);
        var execution = world.Store.Parts.Single(p => p.PartContentKindName == ImportPartKinds.Report && p.ReportKindName == ImportReportKinds.Execution);
        dryRun.PartPurgedOn = world.Clock.GetUtcNow();
        execution.ReportKindName = ImportReportKinds.DryRun;

        var refused = await Assert.ThrowsAsync<BusinessException>(() => world.Jobs.DownloadReportAsync(Importer, job.ImportJobId, ImportReportKinds.DryRun, Ct));
        Assert.Equal(ImportJobHandlers.ReportIntegrityFailedCode, refused.ErrorCode);
    }

    /// <summary>Plaintext source bytes that record how they are read (open streams at once, the largest read, the offsets).</summary>
    private sealed class CountingSource(byte[] bytes) : IImportSourceBytes
    {
        private int open;


        public long Length => bytes.Length;

        public int MaximumOpen { get; private set; }

        public long MaximumRead { get; private set; }

        public Action<long>? Opened { get; set; }

        public Task<Stream> OpenAsync(long offset, long length, CancellationToken cancellationToken)
        {
            open++;
            MaximumOpen = Math.Max(MaximumOpen, open);
            MaximumRead = Math.Max(MaximumRead, length);
            Opened?.Invoke(offset);
            return Task.FromResult<Stream>(new Tracked(bytes.AsMemory((int)offset, (int)length).ToArray(), () => open--));
        }

        private sealed class Tracked(byte[] data, Action disposed) : MemoryStream(data, writable: false)
        {
            private bool released;

            protected override void Dispose(bool disposing)
            {
                if (disposing && !released)
                {
                    released = true;
                    disposed();
                }

                base.Dispose(disposing);
            }

            public override async ValueTask DisposeAsync()
            {
                Dispose(true);
                await base.DisposeAsync().ConfigureAwait(false);
            }
        }
    }
}
