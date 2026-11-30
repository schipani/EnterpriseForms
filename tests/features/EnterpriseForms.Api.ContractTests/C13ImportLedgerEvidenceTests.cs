using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Features.Imports;
using EnterpriseForms.Contracts.Features;
using EnterpriseForms.Domain.Features.Imports;
using Xunit;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// Phase C13, owner decision 2026-11-29 (item 4; WP-0 §3.9, §3.14): durable duplicate-prevention evidence of committed records, independent of
/// whether the job resumes. A record commits at the Authority and the process crashes before its duplicate-ledger entry is written; the job is
/// then cancelled, or expires (sweeper), or ends without readable Authority evidence. The entry is written from the keyed source-key MAC stored
/// on the item's row at approval and the Authority's evidence (<c>FirstContentCommittedUnderImport</c>, the deterministic derived record id):
/// no source, seed or MAC key is needed, nothing is created, the sweeper uses only the workload evidence path, and erasure neither waits for
/// it nor prevents it. A later import of the same record key is flagged.
/// </summary>
public sealed class C13ImportLedgerEvidenceTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    private static RequestContext Importer => C13ImportWorld.ImporterContext;

    private static List<ImportDuplicateKey> Entries(C13ImportWorld world, Guid importJobId, string kind = ImportDuplicateKeyKinds.RecordKey) =>
        world.Store.DuplicateKeys.Where(k => k.DuplicateKeyKindName == kind && k.ImportJobId == importJobId).ToList();

    /// <summary>A three-row CSV import with duplicate detection, approved; the first record commits, then the process crashes before its ledger entry.</summary>
    private static async Task<(C13ImportWorld World, Guid JobId, Guid CommittedRecordId)> CrashAfterTheFirstCommitAsync()
    {
        var world = new C13ImportWorld();
        var job = await world.DryRunAsync(C13ImportWorld.StandardCsv(3), C13ImportWorld.StandardCsvMapping(duplicates: true));
        await world.ApproveAsync(job.ImportJobId);

        // The approval stored the keyed MAC of every approved keyed item (never the key or the source key) and the keyed source digest.
        var rows = world.Store.Rows.Where(r => r.ImportJobId == job.ImportJobId).ToList();
        Assert.Equal(3, rows.Count(r => r.SourceKeyMacHex is { Length: 64 } && r.DuplicateMacKeyVersion == 1));
        Assert.All(rows, r => Assert.DoesNotContain("K", r.SourceKeyMacHex!, StringComparison.Ordinal));
        Assert.NotNull(world.Store.Jobs.Single().SourceKeyedDigestHex);

        world.Records.CrashAfterNext = new HttpRequestException("connection lost");
        await Assert.ThrowsAsync<BusinessException>(() => world.Execution.AdvanceAsync(Importer, job.ImportJobId, new AdvanceImportRequest(), Ct));
        Assert.Single(world.Records.Created);
        Assert.Empty(Entries(world, job.ImportJobId));
        var committed = world.Authority.Authorizations.Single().Items.Single(i => i.FirstHeadUnderImport).Approved.FormRecordId;
        return (world, job.ImportJobId, committed);
    }

    /// <summary>A later import of record key K1 (the crashed first record's) is flagged at its dry run against the ledger.</summary>
    private static async Task ALaterImportOfTheKeyIsFlaggedAsync(C13ImportWorld world)
    {
        var later = await world.DryRunAsync(C13ImportWorld.Csv("name,amount,due,status,key", "again,9,2026-02-01,open,K1"), C13ImportWorld.StandardCsvMapping(duplicates: true), key: "import-key-0002");
        Assert.Equal(ImportJobStates.ReviewRequired, later.ImportJobState);
        Assert.Contains(later.CollisionGroups, g => g.CollisionKind == ImportCollisionKinds.Ledger && g.RowNumbers.SequenceEqual([1]));
    }

    [Fact]
    public async Task ACrashAfterTheCreateThenACancellationKeepsTheLedgerEntryAndALaterImportDetectsIt()
    {
        var (world, jobId, committed) = await CrashAfterTheFirstCommitAsync();
        var created = world.Records.Created.Count;

        var cancelled = await world.Execution.CancelAsync(Importer, jobId, Ct);

        Assert.Equal(ImportJobStates.Cancelled, cancelled.ImportJobState);
        Assert.Equal(1, cancelled.CommittedItemCount);
        var entry = Assert.Single(Entries(world, jobId));
        Assert.Equal(committed, entry.FormRecordId);
        Assert.Single(Entries(world, jobId, ImportDuplicateKeyKinds.SourceDigest));
        Assert.NotNull(world.Store.Jobs.Single(j => j.ImportJobId == jobId).LedgerReconciledOn);
        Assert.Equal(created, world.Records.Created.Count); // the cleanup created nothing

        // The source is erased 7 days later; the entry stays and still flags the key.
        world.Clock.Advance(TimeSpan.FromDays(8));
        Assert.Equal(1, (await world.Sweeper.SweepAsync(Ct)).ErasedJobs);
        Assert.Null(world.Store.Jobs.Single(j => j.ImportJobId == jobId).SealedJobSeedBytes);
        Assert.Single(Entries(world, jobId));
        await ALaterImportOfTheKeyIsFlaggedAsync(world);
    }

    [Fact]
    public async Task ACrashAfterTheCreateThenTheSweepersExpiryKeepsTheLedgerEntryAndALaterImportDetectsIt()
    {
        var (world, jobId, committed) = await CrashAfterTheFirstCommitAsync();
        var created = world.Records.Created.Count;

        world.Clock.Advance(TimeSpan.FromHours(25));
        var swept = await world.Sweeper.SweepAsync(Ct);

        Assert.Equal(1, swept.ExpiredJobs);
        Assert.Equal(1, swept.ErasedJobs); // an expired approval's artifacts go in the same sweep (§3.12); the ledger did not wait for it
        var stored = world.Store.Jobs.Single(j => j.ImportJobId == jobId);
        Assert.Equal(ImportJobStates.Failed, stored.ImportJobState);
        Assert.Equal(ImportErrorCodes.Expired, stored.LastErrorCode);
        Assert.NotNull(stored.ArtifactsErasedOn);
        Assert.NotNull(stored.LedgerReconciledOn);
        Assert.Equal(committed, Assert.Single(Entries(world, jobId)).FormRecordId);
        Assert.Single(Entries(world, jobId, ImportDuplicateKeyKinds.SourceDigest));
        Assert.Equal(created, world.Records.Created.Count);
        await ALaterImportOfTheKeyIsFlaggedAsync(world);
    }

    [Fact]
    public async Task TheCleanupNeedsNoMacKeySoAnUnavailableKeyLosesNothing()
    {
        // Cancellation while the MAC key service is down.
        var (world, jobId, committed) = await CrashAfterTheFirstCommitAsync();
        world.MacKeyUnavailable = () => true;
        await world.Execution.CancelAsync(Importer, jobId, Ct);
        Assert.Equal(committed, Assert.Single(Entries(world, jobId)).FormRecordId);
        Assert.NotNull(world.Store.Jobs.Single().LedgerReconciledOn);

        // The sweeper's expiry while the MAC key service is down.
        var (expiring, expiringJob, expiringRecord) = await CrashAfterTheFirstCommitAsync();
        expiring.MacKeyUnavailable = () => true;
        expiring.Clock.Advance(TimeSpan.FromHours(25));
        Assert.Equal(1, (await expiring.Sweeper.SweepAsync(Ct)).ExpiredJobs);
        Assert.Equal(expiringRecord, Assert.Single(Entries(expiring, expiringJob)).FormRecordId);

        // The key returns: later imports of the key are flagged in both organizations' ledgers.
        world.MacKeyUnavailable = null;
        expiring.MacKeyUnavailable = null;
        await ALaterImportOfTheKeyIsFlaggedAsync(world);
        await ALaterImportOfTheKeyIsFlaggedAsync(expiring);
    }

    [Fact]
    public async Task AJobThatEndedWithoutReadableEvidenceIsReconciledByTheSweeperBeforeOrAfterErasure()
    {
        var (world, jobId, committed) = await CrashAfterTheFirstCommitAsync();
        var job = world.Store.Jobs.Single(j => j.ImportJobId == jobId);

        // A stop whose evidence read failed (StopAsync then finalizes with no evidence): the job ends, the ledger is not reconciled yet.
        await world.Reconciler.FinalizeAsync(Importer, jobId, job.TenantId, job.RequestedByUserId, [], ImportJobStates.Failed, ImportErrorCodes.AuthorityUnavailable, Ct);
        Assert.Equal(ImportJobStates.Failed, world.Store.Jobs.Single(j => j.ImportJobId == jobId).ImportJobState);
        Assert.Null(world.Store.Jobs.Single(j => j.ImportJobId == jobId).LedgerReconciledOn);
        Assert.Empty(Entries(world, jobId));

        // While the Authority stays unavailable the sweeper retries; erasure 7 days later does not wait for it.
        world.Authority.Unavailable = true;
        Assert.Equal(0, (await world.Sweeper.SweepAsync(Ct)).LedgerReconciledJobs);
        world.Clock.Advance(TimeSpan.FromDays(8));
        var erased = await world.Sweeper.SweepAsync(Ct);
        Assert.Equal(1, erased.ErasedJobs);
        Assert.Equal(0, erased.LedgerReconciledJobs);
        Assert.NotNull(world.Store.Jobs.Single(j => j.ImportJobId == jobId).ArtifactsErasedOn);
        Assert.Empty(Entries(world, jobId));

        // The Authority returns: the next sweep writes the entry from the stored MAC and the workload's evidence, once.
        world.Authority.Unavailable = false;
        var created = world.Records.Created.Count;
        Assert.Equal(1, (await world.Sweeper.SweepAsync(Ct)).LedgerReconciledJobs);
        Assert.Equal(committed, Assert.Single(Entries(world, jobId)).FormRecordId);
        Assert.NotNull(world.Store.Jobs.Single(j => j.ImportJobId == jobId).LedgerReconciledOn);
        Assert.Equal(0, (await world.Sweeper.SweepAsync(Ct)).LedgerReconciledJobs);
        Assert.Equal(created, world.Records.Created.Count);
        await ALaterImportOfTheKeyIsFlaggedAsync(world);
    }

    [Fact]
    public async Task AStoredMacRemovedOrRewrittenOutsideTheRuntimeRoleStopsTheJobBeforeAnyCreation()
    {
        // Removed (a database administrator; the runtime role cannot clear it once set).
        var world = new C13ImportWorld();
        var job = await world.DryRunAsync(C13ImportWorld.StandardCsv(2), C13ImportWorld.StandardCsvMapping(duplicates: true));
        await world.ApproveAsync(job.ImportJobId);
        var row = world.Store.Rows.First(r => r.ImportJobId == job.ImportJobId);
        row.SourceKeyMacHex = null;
        row.DuplicateMacKeyVersion = null;
        var removed = await Assert.ThrowsAsync<BusinessException>(() => world.Execution.AdvanceAsync(Importer, job.ImportJobId, new AdvanceImportRequest(), Ct));
        Assert.Equal(423, removed.HttpStatusCode);
        Assert.Equal(ImportJobStates.Failed, world.Store.Jobs.Single().ImportJobState);
        Assert.Equal(ImportErrorCodes.DigestMismatch, world.Store.Jobs.Single().LastErrorCode);
        Assert.Empty(world.Records.Created);

        // Rewritten to another value.
        var other = new C13ImportWorld();
        var second = await other.DryRunAsync(C13ImportWorld.StandardCsv(2), C13ImportWorld.StandardCsvMapping(duplicates: true));
        await other.ApproveAsync(second.ImportJobId);
        other.Store.Rows.First(r => r.ImportJobId == second.ImportJobId).SourceKeyMacHex = new string('a', 64);
        var rewritten = await Assert.ThrowsAsync<BusinessException>(() => other.Execution.AdvanceAsync(Importer, second.ImportJobId, new AdvanceImportRequest(), Ct));
        Assert.Equal(423, rewritten.HttpStatusCode);
        Assert.Equal(ImportErrorCodes.DigestMismatch, other.Store.Jobs.Single().LastErrorCode);
        Assert.Empty(other.Records.Created);
    }

    [Fact]
    public async Task WithoutDuplicateDetectionNoMacIsStoredAndNoLedgerIsKept()
    {
        var world = new C13ImportWorld();
        var done = await world.ImportCsvAsync(2);
        Assert.Equal(ImportJobStates.Completed, done.ImportJobState);
        Assert.All(world.Store.Rows, r => Assert.Null(r.SourceKeyMacHex));
        Assert.Empty(world.Store.DuplicateKeys);
        Assert.Empty(world.Store.MacKeys);
        Assert.Null(world.Store.Jobs.Single().LedgerReconciledOn);
    }
}
