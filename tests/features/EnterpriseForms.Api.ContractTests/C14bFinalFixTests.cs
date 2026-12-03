using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Features.Organizations.Catalogues.Abstractions;
using EnterpriseForms.Application.Features.Organizations.Catalogues.Commands;
using EnterpriseForms.Application.Features.Organizations.Catalogues.Ports;
using EnterpriseForms.Application.Features.Organizations.Catalogues.Recovery;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Contracts.Features;
using EnterpriseForms.Domain.Features.Audit;
using EnterpriseForms.Domain.Features.Organizations;
using EnterpriseForms.Domain.Features.Organizations.ReferenceCatalog;
using EnterpriseForms.Infrastructure.Features.Organizations;
using Microsoft.EntityFrameworkCore;
using Xunit;
using W = EnterpriseForms.Api.ContractTests.C14bCatalogueWorld;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// Phase C14b lane L-FINAL-FIX: the corrections of the AI re-review of the C14b corrections (N-1, m-A, m-C, m-D, m-E), over the in-memory
/// catalogue world. The world models the interleavings: another transaction committing between the recovery reconciler's snapshot and its
/// next step (<see cref="MemoryCatalogueStore.AfterNextMarkedRowsRead"/>) and an identical request winning a staging race
/// (<see cref="MemoryCatalogueStore.BeforeNextStage"/>; primary keys and the idempotency index are checked against concurrently committed rows,
/// as PostgreSQL does). No Docker; the PostgreSQL behaviour is Stage B's.
/// </summary>
public sealed class C14bFinalFixTests
{
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly CatalogLookupQuery Lookup = new(null, true, false, null, null);

    private static RequestContext OwnerContext => W.Context(W.Owner);

    private static RequestContext MemberContext => W.Context(W.Member);

    private static Guid Country(string code) => ReferenceCatalogSeed.Countries.Single(c => c.CountryCode == code).CountryId;

    private static UpdateCatalogOptionPoliciesRequest Disable(Guid country) => new([new CatalogOptionPolicyChange(country, false)], "reason");

    private static Task<CatalogPolicyUpdateResponse> DisableCountryAsync(W world, string code, string key, long? revision = null) =>
        world.Policies.HandleAsync(OwnerContext, CatalogTypeKeys.Country, Disable(Country(code)), revision ?? world.Revision(CatalogTypeKeys.Country), key, None);

    private static string HeadState(W world, string head) => world.Authority.Heads(W.Organization)[head].State;

    private static int SuccessEvents(W world, string action) => world.State.Audit.Count(a => a.EventOutcome == "Success" && a.EventAction == action);

    // ---- N-1: rows and change record from ONE snapshot ------------------------------------------------------------------------------

    [Fact]
    public async Task AnApiSwitchCommittingBetweenTheRecoverySnapshotAndItsNextStepIsFinalizedNeverBlocked()
    {
        var world = new W();
        world.Store.CrashAtNextSwitch = true;
        Assert.Equal("CATALOG_POLICY_PENDING", (await Assert.ThrowsAsync<BusinessException>(() => DisableCountryAsync(world, "DE", "n1-1"))).ErrorCode);
        var changeId = world.State.Changes.Single(c => c.ChangeStateName == CatalogChangeStates.Staged).OrganizationCatalogChangeId;
        var reference = (await world.Reference.GetAsync(None))!;

        // The request's own switch commits right after the reconciler took its snapshot (rows still previous, record still Staged) and before
        // the reconciler's next step; the request's Finalize has not arrived.
        world.Store.AfterNextMarkedRowsRead = async () =>
        {
            var committed = await world.Authority.GetCommandAsync(null, W.Organization, changeId, None);
            Assert.NotNull(await world.Executor.SwitchAsync(OwnerContext, changeId, committed, reference, null, None));
            Assert.Equal(CatalogChangeStates.Registered, world.State.Changes.Single(c => c.OrganizationCatalogChangeId == changeId).ChangeStateName);
        };

        var report = await world.Recovery.RunOnceAsync(None);
        Assert.Null(world.Store.AfterNextMarkedRowsRead);
        Assert.Equal((0, 1, 0), (report.Blocked, report.Finalized, report.Failures));
        Assert.Empty(world.Authority.BlockReasons);
        Assert.DoesNotContain("block", world.Authority.Calls);
        Assert.Equal(OrganizationCatalogHeadStates.Finalized, HeadState(world, CatalogTypeKeys.Country));
        Assert.Empty(world.IncidentLog);

        // m-D: the change's success audit event exists exactly once (the switch that made it current wrote it; the reconciler's re-switch did not).
        Assert.Equal(1, SuccessEvents(world, AuditActions.OrganizationCatalogOptionDisabled));
        var after = await ((IGetCountryCatalogHandler)world.Lookups).HandleAsync(MemberContext, Lookup, None);
        Assert.DoesNotContain(after.EffectiveOptions!, o => o.Key == "DE");
    }

    [Fact]
    public async Task TwoWorkerReplicasFinishingTheSameReconciliationRebuildDoNotBlockIt()
    {
        var world = new W();
        await world.Policies.HandleAsync(OwnerContext, CatalogTypeKeys.TimeZone,
            new UpdateCatalogOptionPoliciesRequest([new CatalogOptionPolicyChange(W.ZoneId("America/Halifax"), false)], "reason"), world.Revision(CatalogTypeKeys.TimeZone), "n1-r1", None);
        world.State.Policies.Single(p => p.RowVersionStateName == CatalogRowVersionStates.Effective).IsOptionEnabled = true;
        world.StateProvider.Invalidate(W.Organization);
        await Assert.ThrowsAsync<BusinessException>(() => ((IGetTimeZoneCatalogHandler)world.Lookups).HandleAsync(MemberContext, Lookup, None));
        world.Authority.Reconcile(W.Organization, CatalogTypeKeys.TimeZone);

        // Replica B takes its snapshot (no record of the reconciliation command, tampered rows); replica A then rebuilds, switches and commits
        // the same reconciliation, and A's Finalize does not arrive.
        var replicaB = new CatalogueRecoveryService(world.Authority, world.Store, world.Reference, world.Executor, world.Clock);
        world.Store.AfterNextMarkedRowsRead = async () =>
        {
            world.Authority.FailNextFinalize = true;
            var replicaA = await world.Recovery.RunOnceAsync(None);
            Assert.Equal(1, replicaA.Failures);
        };

        var report = await replicaB.RunOnceAsync(None);
        Assert.Null(world.Store.AfterNextMarkedRowsRead);
        Assert.Equal((0, 1, 0), (report.Blocked, report.Finalized, report.Failures));
        Assert.DoesNotContain("RECONCILIATION_UNVERIFIED", world.Authority.BlockReasons);
        Assert.Equal(OrganizationCatalogHeadStates.Finalized, HeadState(world, CatalogTypeKeys.TimeZone));
        Assert.Single(world.State.Changes, c => c.CatalogChangeKindName == CatalogChangeKinds.OptionPolicies && c.ChangeStagedByUserId == Guid.Empty);
        var zones = await ((IGetTimeZoneCatalogHandler)world.Lookups).HandleAsync(MemberContext, Lookup, None);
        Assert.DoesNotContain(zones.EffectiveOptions!, o => o.Key == "America/Halifax");
    }

    // ---- m-A: identical concurrent requests ---------------------------------------------------------------------------------------

    [Fact]
    public async Task AnIdenticalConcurrentRequestThatLosesTheStagingRaceReplaysTheWinnerWithoutAbandoningItOrAnIncident()
    {
        var world = new W();
        var revision = world.Revision(CatalogTypeKeys.Country);
        CatalogPolicyUpdateResponse? winner = null;
        world.Store.BeforeNextStage = async () => winner = await DisableCountryAsync(world, "DE", "m-a-1", revision);

        var loser = await DisableCountryAsync(world, "DE", "m-a-1", revision);
        Assert.NotNull(winner);
        Assert.Equal(winner!.HeadRevisions[CatalogTypeKeys.Country], loser.HeadRevisions[CatalogTypeKeys.Country]);
        Assert.Equal(revision + 1, world.Revision(CatalogTypeKeys.Country));
        Assert.Equal(1, world.Authority.Prepares);
        Assert.DoesNotContain("abandon", world.Authority.Calls);
        Assert.Empty(world.IncidentLog);
        Assert.Equal(OrganizationCatalogHeadStates.Finalized, HeadState(world, CatalogTypeKeys.Country));
        Assert.Single(world.State.Changes);
        Assert.DoesNotContain(world.State.Audit, a => a.EventOutcome == "Denied");
        Assert.Equal(1, SuccessEvents(world, AuditActions.OrganizationCatalogOptionDisabled));
    }

    [Fact]
    public async Task AnIdenticalConcurrentRequestWhoseWinnerIsStillBeingResolvedIsPendingAndLeavesTheWinnerToRecovery()
    {
        var world = new W();
        var revision = world.Revision(CatalogTypeKeys.Country);
        world.Store.BeforeNextStage = async () =>
        {
            // The winner's commit outcome is unknown: its change stays Staged (B-2) while the loser collides with it.
            world.Authority.LoseNextCommitResponse = true;
            world.Authority.FailCommandReads = 1;
            Assert.Equal("AUTHORITY_UNAVAILABLE", (await Assert.ThrowsAsync<BusinessException>(() => DisableCountryAsync(world, "DE", "m-a-2", revision))).ErrorCode);
        };

        var pending = await Assert.ThrowsAsync<BusinessException>(() => DisableCountryAsync(world, "DE", "m-a-2", revision));
        Assert.Equal((409, "CATALOG_POLICY_PENDING"), (pending.HttpStatusCode, pending.ErrorCode));
        Assert.DoesNotContain("abandon", world.Authority.Calls);
        Assert.Empty(world.IncidentLog);
        Assert.DoesNotContain(world.State.Audit, a => a.EventOutcome == "Denied");
        Assert.Equal(OrganizationCatalogHeadStates.Committed, HeadState(world, CatalogTypeKeys.Country));

        // Recovery completes the winner (switched, audited once, finalized); the identical request then replays it.
        var report = await world.Recovery.RunOnceAsync(None);
        Assert.Equal((1, 1), (report.Switched, report.Finalized));
        Assert.Equal(1, SuccessEvents(world, AuditActions.OrganizationCatalogOptionDisabled));
        var replay = await DisableCountryAsync(world, "DE", "m-a-2", revision);
        Assert.Equal(revision + 1, replay.HeadRevisions[CatalogTypeKeys.Country]);
    }

    // ---- m-C: transient server-side store failures -----------------------------------------------------------------------------------

    [Fact]
    public void TransientServerSideFailuresAreRetryableNotDeterministic()
    {
        static Npgsql.PostgresException Postgres(string sqlState) => new("simulated", "FATAL", "FATAL", sqlState);

        foreach (var state in new[] { "57P01", "57P02", "57P03", "57P05", "53300", "53000", "08000", "08003", "08006", "08001", "08P01" })
        {
            var retryable = OrganizationCatalogueStore.Retryable(new DbUpdateException("x", Postgres(state)));
            Assert.NotNull(retryable);
            Assert.False(retryable!.IsConflict);
            Assert.Equal("STORE_TRANSIENT", retryable.ReasonCode);
            Assert.False(OrganizationCatalogueStore.Retryable(Postgres(state))!.IsConflict);
        }

        // Still deterministic: integrity and guard refusals, syntax and privilege errors.
        foreach (var state in new[] { "23505", "23514", "23503", "42601", "42501", "P0001" })
        {
            Assert.Null(OrganizationCatalogueStore.Retryable(new DbUpdateException("x", Postgres(state))));
        }
    }

    [Fact]
    public async Task TransientSwitchFailuresNeverCountTowardTheSwitchFailedBlockNorRaiseIncidents()
    {
        var world = new W();
        world.Store.TransientSwitchFailures = CatalogueRecoveryService.MaximumSwitchFailures + 2;
        var pending = await Assert.ThrowsAsync<BusinessException>(() => DisableCountryAsync(world, "DE", "m-c-1"));
        Assert.Equal("CATALOG_POLICY_PENDING", pending.ErrorCode);

        for (var pass = 0; pass <= CatalogueRecoveryService.MaximumSwitchFailures; pass++)
        {
            var failing = await world.Recovery.RunOnceAsync(None);
            Assert.Equal((1, 0), (failing.Failures, failing.Blocked));
            Assert.Equal([nameof(CatalogueStoreRetryableException)], failing.FailureKinds);
            Assert.Equal(OrganizationCatalogHeadStates.Committed, HeadState(world, CatalogTypeKeys.Country));
        }

        Assert.Equal(0, world.Store.TransientSwitchFailures);
        var report = await world.Recovery.RunOnceAsync(None);
        Assert.Equal((1, 1, 0), (report.Switched, report.Finalized, report.Blocked));
        Assert.Empty(world.Authority.BlockReasons);
        Assert.Empty(world.IncidentLog);
        Assert.Equal(OrganizationCatalogHeadStates.Finalized, HeadState(world, CatalogTypeKeys.Country));
    }

    // ---- m-D: refusal audit failures and recovery-switched success audit -----------------------------------------------------------

    [Fact]
    public async Task AStoreFailureWhileAuditingARefusalReturnsTheOriginalRefusalAndRecordsANonsensitiveIncident()
    {
        var world = new W();
        world.Store.FailScopesWith = new TimeoutException("simulated store outage with sensitive detail");
        var refused = await Assert.ThrowsAsync<BusinessException>(() => world.Policies.HandleAsync(MemberContext, CatalogTypeKeys.Country, Disable(Country("DE")), world.Revision(CatalogTypeKeys.Country), "m-d-1", None));
        Assert.Equal(403, refused.HttpStatusCode);
        var incident = Assert.Single(world.IncidentLog);
        Assert.Equal(CatalogueCommandExecutor.RefusalAuditFailedCode + ":" + AuditActions.OrganizationOptionPolicyUpdated + ":" + nameof(TimeoutException), incident.VerificationErrorCode);
        Assert.DoesNotContain("sensitive", incident.VerificationErrorCode, StringComparison.OrdinalIgnoreCase);
        world.Store.FailScopesWith = null;
        Assert.DoesNotContain(world.State.Audit, a => a.EventOutcome == "Denied");
    }

    [Fact]
    public async Task AChangeSwitchedByRecoveryGetsItsSuccessAuditEventExactlyOnceAttributedToTheUserWhoMadeIt()
    {
        var world = new W();
        world.Store.CrashAtNextSwitch = true;
        await Assert.ThrowsAsync<BusinessException>(() => DisableCountryAsync(world, "DE", "m-d-2"));
        Assert.Equal(0, SuccessEvents(world, AuditActions.OrganizationCatalogOptionDisabled));
        var stored = Assert.Single(world.State.Changes).SuccessAuditEntriesJson;
        Assert.NotNull(stored);
        Assert.DoesNotContain("reason", stored!, StringComparison.Ordinal);

        Assert.Equal(1, (await world.Recovery.RunOnceAsync(None)).Switched);
        await world.Recovery.RunOnceAsync(None);
        var events = world.State.Audit.Where(a => a.EventOutcome == "Success").ToList();
        var disabled = Assert.Single(events, a => a.EventAction == AuditActions.OrganizationCatalogOptionDisabled);
        Assert.Single(events, a => a.EventAction == AuditActions.OrganizationOptionPolicyUpdated);
        Assert.Equal((W.Owner, "User"), (disabled.ActorUserId!.Value, disabled.ActorType));
        Assert.Contains("\"catalogOptionKey\":\"DE\"", disabled.EventMetadataJson, StringComparison.Ordinal);
        Assert.Single(events.Select(e => e.CorrelationIdentifier).Distinct());
    }

    // ---- m-E: rebuild retries and release after a later confirmed block -------------------------------------------------------------

    [Fact]
    public async Task ARetryableStoreFailureDuringAReconciliationRebuildIsRetriedNextPassNeverBlockedAgain()
    {
        var world = new W();
        await world.Policies.HandleAsync(OwnerContext, CatalogTypeKeys.TimeZone,
            new UpdateCatalogOptionPoliciesRequest([new CatalogOptionPolicyChange(W.ZoneId("America/Halifax"), false)], "reason"), world.Revision(CatalogTypeKeys.TimeZone), "m-e-1", None);
        world.State.Policies.Single(p => p.RowVersionStateName == CatalogRowVersionStates.Effective).IsOptionEnabled = true;
        world.StateProvider.Invalidate(W.Organization);
        await Assert.ThrowsAsync<BusinessException>(() => ((IGetTimeZoneCatalogHandler)world.Lookups).HandleAsync(MemberContext, Lookup, None));
        world.Authority.Reconcile(W.Organization, CatalogTypeKeys.TimeZone);

        world.Store.FailNextStagingWith = new CatalogueStoreRetryableException("CONCURRENT_UPDATE", true);
        var failing = await world.Recovery.RunOnceAsync(None);
        Assert.Equal((1, 0), (failing.Failures, failing.Blocked));
        Assert.Empty(world.Authority.BlockReasons);
        Assert.Equal(OrganizationCatalogHeadStates.Committed, HeadState(world, CatalogTypeKeys.TimeZone));

        var report = await world.Recovery.RunOnceAsync(None);
        Assert.Equal((1, 1, 0), (report.Switched, report.Finalized, report.Blocked));
        Assert.Equal(OrganizationCatalogHeadStates.Finalized, HeadState(world, CatalogTypeKeys.TimeZone));
    }

    [Fact]
    public async Task AnUnconfirmedLocalBlockLaterConfirmedByAMismatchReportReleasesItsRowsSoTheRebuildSucceeds()
    {
        var world = new W();
        await DisableCountryAsync(world, "FR", "m-e-2a");

        // A committed change whose switch does not verify (a hostile edit of its staged row), while the Authority block does not arrive:
        // the change is marked RecoveryBlocked locally and keeps its rows.
        world.Store.CrashAtNextSwitch = true;
        await Assert.ThrowsAsync<BusinessException>(() => DisableCountryAsync(world, "DE", "m-e-2b"));
        var blocked = world.State.Changes.Single(c => c.ChangeStateName == CatalogChangeStates.Staged).OrganizationCatalogChangeId;
        world.State.Policies.Single(p => p.RowVersionStateName == CatalogRowVersionStates.Staged).IsOptionEnabled = true;
        world.Authority.FailBlock = true;
        Assert.Equal(1, (await world.Recovery.RunOnceAsync(None)).Blocked);
        Assert.Equal(CatalogChangeStates.RecoveryBlocked, world.State.Changes.Single(c => c.OrganizationCatalogChangeId == blocked).ChangeStateName);
        Assert.Contains(world.State.Policies, p => p.StagedByOrganizationCatalogChangeId == blocked && p.RowVersionStateName == CatalogRowVersionStates.Staged);
        Assert.DoesNotContain(blocked, world.Store.ReleasedChanges);
        Assert.Equal(OrganizationCatalogHeadStates.Committed, HeadState(world, CatalogTypeKeys.Country));

        // Before the next pass, a hostile edit of an Effective row is reported by a reader: the Authority blocks the head and its Committed
        // command. Nothing else revisits the local change (it is neither Staged nor on a Committed head).
        world.Authority.FailBlock = false;
        world.State.Policies.Single(p => p.RowVersionStateName == CatalogRowVersionStates.Effective).IsOptionEnabled = true;
        world.StateProvider.Invalidate(W.Organization);
        await Assert.ThrowsAsync<BusinessException>(() => ((IGetCountryCatalogHandler)world.Lookups).HandleAsync(MemberContext, Lookup, None));
        Assert.Equal(OrganizationCatalogCommandStates.RecoveryBlocked, (await world.Authority.GetCommandAsync(null, W.Organization, blocked, None)).CommandStateName);

        // The operator reconciliation: the reconciler first releases the confirmed block's rows, then rebuilds the same natural keys.
        world.Authority.Reconcile(W.Organization, CatalogTypeKeys.Country);
        var report = await world.Recovery.RunOnceAsync(None);
        Assert.Contains(blocked, world.Store.ReleasedChanges);
        Assert.Equal((1, 1, 0, 0), (report.Switched, report.Finalized, report.Blocked, report.Failures));
        Assert.Equal(OrganizationCatalogHeadStates.Finalized, HeadState(world, CatalogTypeKeys.Country));
        Assert.DoesNotContain(world.State.Policies, p => p.RowVersionStateName == CatalogRowVersionStates.Staged);
        Assert.Empty(await world.Store.FindUnreleasedBlockedChangesAsync(W.Organization, None));
        var countries = await ((IGetCountryCatalogHandler)world.Lookups).HandleAsync(MemberContext, Lookup, None);
        Assert.DoesNotContain(countries.EffectiveOptions!, o => o.Key is "DE" or "FR");

        // Bounded: a released change is not revisited.
        var calls = world.Authority.Calls.Count;
        await world.Recovery.RunOnceAsync(None);
        Assert.Equal(calls, world.Authority.Calls.Count);
    }
}
