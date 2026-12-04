using System.Data;
using System.Data.Common;
using System.Text;
using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Features.Content;
using AuthorizationAuthority.Application.Features.PlatformOperators;
using AuthorizationAuthority.Domain.Features.Journal;
using AuthorizationAuthority.Domain.Features.PlatformOperators;
using AuthorizationAuthority.Infrastructure.Archive;
using AuthorizationAuthority.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;
using Xunit;

namespace AuthorizationAuthority.Tests;

/// <summary>
/// Platform journal replay through the real EF Core <see cref="AuthorityStore"/> (the in-memory store makes every added row visible at
/// once, so it cannot show this). Replay applies every archived event in one scope (C17 re-review R-1: flushing after each event, still in
/// one transaction); a row an earlier event in the batch added is tracked, so the next event touching the same row (a proposal created,
/// then confirmed; an operator provisioned, then suspended) must update that instance instead of adding a second one with the same key:
/// "The instance of entity type ... cannot be tracked because another instance with the same key value ... is already being tracked"
/// (C14b Stage B, AuthorityStore AddPlatformOperatorProposal). Interceptors stand in for a restored, empty AuthorityDb: every read returns
/// no rows and each save is captured instead of executed (one captured instance per tracked row, in its latest state).
/// </summary>
public sealed class PlatformJournalReplayTrackingTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 3, 9, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ReplayOfSeveralEventsChangingTheSameRowsAddsEachRowOnceWithItsFinalState()
    {
        var archive = new InMemorySecurityEventArchive();
        var (proposalId, operatorId) = await ArchiveProvisionThenSuspendAsync(archive);
        var database = new EmptyRestoredDatabase();
        var alerts = new RecordingAlerts();

        var replay = await new PlatformJournal(database.Store(), archive, alerts, new ManualClock(Start.AddHours(1))).ReplayAsync("operator-test", Guid.CreateVersion7(), Ct);

        Assert.Equal(0, replay.RevisionBefore);
        Assert.Equal(3, replay.RevisionAfter);
        Assert.Equal(3, replay.EventsReplayed);
        Assert.True(replay.GateOpen);
        var proposal = Assert.Single(database.Saved<PlatformOperatorChangeProposal>());
        Assert.Equal(proposalId, proposal.PlatformOperatorChangeProposalId);
        Assert.Equal(PlatformProposalStates.Consumed, proposal.ProposalStateName);
        var platformOperator = Assert.Single(database.Saved<PlatformOperator>());
        Assert.Equal(operatorId, platformOperator.PlatformOperatorId);
        Assert.Equal(PlatformOperatorStates.Suspended, platformOperator.OperatorStatusName);
        Assert.Equal(2, platformOperator.OperatorRowRevision);
        Assert.Equal(3, platformOperator.LastPlatformJournalRevision);
        Assert.Equal(2, database.Saved<PlatformOperatorEvidenceUse>().Count);
        Assert.Equal([1L, 2L, 3L], database.Saved<PlatformJournalEntry>().Select(e => e.PlatformJournalRevision).Order());
        Assert.Equal(3, Assert.Single(database.Saved<PlatformJournalHead>()).PlatformJournalRevision);
        Assert.Contains(alerts.Raised, a => a.AlertKind == "PlatformJournalReplayed");
    }

    [Fact]
    public async Task ATamperedArchivedEventStillQuarantinesTheJournalDuringABatchReplay()
    {
        var archive = new InMemorySecurityEventArchive();
        await ArchiveProvisionThenSuspendAsync(archive, breakChainAtRevision: 3);
        var database = new EmptyRestoredDatabase();
        var alerts = new RecordingAlerts();

        var refusal = await Assert.ThrowsAsync<AuthorityException>(() => new PlatformJournal(database.Store(), archive, alerts, new ManualClock(Start.AddHours(1))).ReplayAsync("operator-test", Guid.CreateVersion7(), Ct));

        Assert.Equal(AuthorityErrorCodes.PlatformJournalQuarantined, refusal.ErrorCode);
        var head = Assert.Single(database.Saved<PlatformJournalHead>());
        Assert.True(head.PlatformQuarantineEnabled);
        Assert.Equal(PlatformJournal.ReplayChainMismatch, head.PlatformQuarantineReasonCode);
        Assert.Equal(2, head.PlatformJournalRevision); // the verified events only; the mismatching one is never applied
        Assert.Equal(PlatformOperatorStates.Active, Assert.Single(database.Saved<PlatformOperator>()).OperatorStatusName);
        Assert.Contains(alerts.Raised, a => a.AlertKind == "PlatformJournalReplayMismatch" && a.Severity == "Critical");
    }

    /// <summary>
    /// Writes three chained platform events to the archive, as the services write them: a provision proposal (event 1), its confirmation
    /// creating the operator (event 2) and the operator's suspension (event 3). Optionally breaks the chain link of one event.
    /// </summary>
    private static async Task<(Guid ProposalId, Guid OperatorId)> ArchiveProvisionThenSuspendAsync(InMemorySecurityEventArchive archive, long? breakChainAtRevision = null)
    {
        var source = new InMemoryAuthorityStore();
        var proposalId = Guid.CreateVersion7();
        var proposer = Guid.CreateVersion7();
        var confirmer = Guid.CreateVersion7();
        var proposal = new PlatformOperatorChangeProposal
        {
            PlatformOperatorChangeProposalId = proposalId,
            ProposedChangeName = PlatformOperatorChanges.Provision,
            TargetPlatformOperatorId = proposalId,
            TargetIssuerUri = "https://operators.test/",
            TargetSubjectIdentifier = "operator-dana",
            TargetDisplayName = "Dana",
            TargetEvidenceKindName = PlatformOperatorEvidenceKinds.SyntheticDevelopmentJws,
            ProposedByPlatformOperatorId = proposer,
            ProposalJustificationText = "Second on-call operator",
            ProposalStatementSha256 = new byte[32],
            ProposalCreatedOn = Start,
            ProposalExpiresOn = Start.AddHours(24),
        };
        var platformOperator = new PlatformOperator
        {
            PlatformOperatorId = proposalId,
            OperatorIssuerUri = proposal.TargetIssuerUri,
            OperatorSubjectIdentifier = proposal.TargetSubjectIdentifier,
            OperatorDisplayName = proposal.TargetDisplayName,
            OperatorProvisionedOn = Start.AddMinutes(5),
            ProvisionedByPlatformOperatorId = confirmer,
            OperatorStatusChangedOn = Start.AddMinutes(5),
        };

        await AppendAsync(source, archive, "PlatformOperatorChangeProposed", PlatformStateDelta.Of(proposals: [proposal]), Start, breakChainAtRevision);

        proposal.ProposalStateName = PlatformProposalStates.Consumed;
        proposal.ConfirmedByPlatformOperatorId = confirmer;
        proposal.ProposalConsumedOn = Start.AddMinutes(5);
        await AppendAsync(source, archive, "PlatformOperatorChangeConfirmed", PlatformStateDelta.Of([platformOperator], [proposal], evidenceUses: [Evidence("jti-confirm", confirmer)]), Start.AddMinutes(5), breakChainAtRevision);

        platformOperator.OperatorStatusName = PlatformOperatorStates.Suspended;
        platformOperator.OperatorStatusReasonText = "Lost device";
        platformOperator.OperatorStatusChangedOn = Start.AddMinutes(10);
        platformOperator.OperatorRowRevision = 2;
        await AppendAsync(source, archive, "PlatformOperatorSuspended", PlatformStateDelta.Of([platformOperator], evidenceUses: [Evidence("jti-suspend", confirmer)]), Start.AddMinutes(10), breakChainAtRevision);
        return (proposalId, proposalId);
    }

    private static PlatformOperatorEvidenceUse Evidence(string identifier, Guid operatorId) => new()
    {
        PlatformOperatorEvidenceUseId = Guid.CreateVersion7(),
        EvidenceUseIdentifier = identifier,
        EvidenceUseSha256 = System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(identifier)),
        PlatformOperatorId = operatorId,
        EvidenceDecisionName = "Approve",
        EvidenceUsedOn = Start,
    };

    private static async Task AppendAsync(InMemoryAuthorityStore source, InMemorySecurityEventArchive archive, string eventKind, PlatformStateDelta delta, DateTimeOffset now, long? breakChainAtRevision)
    {
        await using var scope = await source.BeginScopeAsync(Ct);
        var head = await PlatformJournal.LockHeadAsync(scope, new ManualClock(now), Ct);
        if (breakChainAtRevision == head.PlatformJournalRevision + 1)
        {
            head.LatestPlatformJournalDigest = new byte[32]; // the archived event no longer chains to its predecessor
        }

        var entry = PlatformJournal.Append(scope, head, eventKind, new { note = eventKind }, delta, now);
        await scope.CommitAsync(Ct);
        await archive.AppendAsync(PlatformJournal.ArchiveScopeId, PlatformJournal.StreamName, entry.PlatformJournalRevision, Encoding.UTF8.GetBytes(entry.JournalEventBodyJson), entry.JournalEventDigest, Ct);
        if (breakChainAtRevision == entry.PlatformJournalRevision)
        {
            head.LatestPlatformJournalDigest = entry.JournalEventDigest;
        }
    }

    /// <summary>
    /// An AuthorityDb restored to before the first platform event: connections open and transactions begin without a server, every query
    /// returns no rows, and SaveChanges records the tracked rows (with their final values) instead of writing them.
    /// </summary>
    private sealed class EmptyRestoredDatabase : DbConnectionInterceptor, IDbTransactionInterceptor, IDbCommandInterceptor, ISaveChangesInterceptor
    {
        private readonly List<object> saved = [];

        public AuthorityStore Store() => new(new ContextFactory(this), ContentAcceptancePolicy.Resolve(null, null));

        public List<T> Saved<T>() => saved.OfType<T>().ToList();

        public override ValueTask<InterceptionResult> ConnectionOpeningAsync(DbConnection connection, ConnectionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(InterceptionResult.Suppress());

        public override InterceptionResult ConnectionOpening(DbConnection connection, ConnectionEventData eventData, InterceptionResult result) => InterceptionResult.Suppress();

        public ValueTask<InterceptionResult<DbTransaction>> TransactionStartingAsync(DbConnection connection, TransactionStartingEventData eventData, InterceptionResult<DbTransaction> result, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(InterceptionResult<DbTransaction>.SuppressWithResult(new FakeTransaction(connection, eventData.IsolationLevel)));

        public ValueTask<InterceptionResult> TransactionCommittingAsync(DbTransaction transaction, TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(InterceptionResult.Suppress());

        public ValueTask<InterceptionResult> TransactionRollingBackAsync(DbTransaction transaction, TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(InterceptionResult.Suppress());

        public InterceptionResult<DbCommand> CommandCreating(CommandCorrelatedEventData eventData, InterceptionResult<DbCommand> result) =>
            InterceptionResult<DbCommand>.SuppressWithResult(new EmptyCommand());

        public ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            var entries = eventData.Context!.ChangeTracker.Entries().Where(e => e.State is EntityState.Added or EntityState.Modified).ToList();
            // Each tracked instance is captured once (a later flush of the same instance is an update of that row, not a second row).
            saved.AddRange(entries.Select(e => e.Entity).Where(e => !saved.Any(s => ReferenceEquals(s, e))));
            eventData.Context.ChangeTracker.AcceptAllChanges();
            return ValueTask.FromResult(InterceptionResult<int>.SuppressWithResult(entries.Count));
        }

        private sealed class ContextFactory(EmptyRestoredDatabase database) : IDbContextFactory<AuthorityDbContext>
        {
            public AuthorityDbContext CreateDbContext() => new(new DbContextOptionsBuilder<AuthorityDbContext>()
                .UseNpgsql("Host=unused.invalid;Database=unused;Username=unused;Password=unused")
                .AddInterceptors(database)
                .Options);
        }

        private sealed class FakeTransaction(DbConnection connection, IsolationLevel isolationLevel) : DbTransaction
        {
            public override IsolationLevel IsolationLevel => isolationLevel;

            protected override DbConnection DbConnection => connection;

            public override void Commit()
            {
            }

            public override void Rollback()
            {
            }
        }

        private sealed class EmptyCommand : DbCommand
        {
            private readonly NpgsqlCommand parameters = new();

            [System.Diagnostics.CodeAnalysis.AllowNull]
            public override string CommandText { get; set; } = string.Empty;

            public override int CommandTimeout { get; set; }

            public override CommandType CommandType { get; set; }

            public override bool DesignTimeVisible { get; set; }

            public override UpdateRowSource UpdatedRowSource { get; set; }

            protected override DbConnection? DbConnection { get; set; }

            protected override DbParameterCollection DbParameterCollection => parameters.Parameters;

            protected override DbTransaction? DbTransaction { get; set; }

            public override void Cancel()
            {
            }

            public override int ExecuteNonQuery() => 0;

            public override object? ExecuteScalar() => null;

            public override void Prepare()
            {
            }

            protected override DbParameter CreateDbParameter() => parameters.CreateParameter();

            protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior)
            {
                using var table = new DataTable();
                return table.CreateDataReader();
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    parameters.Dispose();
                }

                base.Dispose(disposing);
            }
        }
    }
}
