using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Features.Organizations.Catalogues.Abstractions;
using EnterpriseForms.Application.Features.Organizations.Catalogues.Commands;
using EnterpriseForms.Application.Features.Organizations.Catalogues.Ports;
using EnterpriseForms.Application.Features.Organizations.Catalogues.Recovery;
using EnterpriseForms.Contracts.Features;
using EnterpriseForms.Domain.Features.FormDefinitions;
using EnterpriseForms.Domain.Features.Organizations;
using EnterpriseForms.Domain.Features.Organizations.ReferenceCatalog;
using EnterpriseForms.Infrastructure.Features.Organizations;
using Microsoft.EntityFrameworkCore;
using Xunit;
using W = EnterpriseForms.Api.ContractTests.C14bCatalogueWorld;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// Phase C14b product defect PD-1: re-saving organization list dependencies (a reorder in PG-045) wedged the LIST_DEPENDENCY head. The switch
/// activated the staged replacement in the same flush as it superseded the row it replaced, so PostgreSQL's per-statement partial unique index
/// <c>uq_list_option_dependencies_effective</c> refused it whenever the activation ran first; the executor reported the failure as
/// CATALOG_POLICY_PENDING and the recovery worker retried the same failing switch every minute, forever. The in-memory store models the
/// per-statement index with the worst-case statement order inside one flush (see <c>CheckUniqueness</c> in the world), so these tests fail
/// on the single-flush switch. The real PostgreSQL behaviour is proven by the Stage B class <c>C14bDependentMappingTests</c>.
/// </summary>
public sealed class C14bSwitchOrderingTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    private static readonly string[] ParentKeys = ["north", "south"];
    private static readonly string[] ChildKeys = ["office-a", "office-b", "office-c"];

    private static RequestContext OwnerContext => W.Context(W.Owner);

    private static ListDependencyEntryRequest D(Guid parent, Guid child, int sortOrder) => new(parent, child, sortOrder);

    private static (Guid ParentList, Guid[] Parents, Guid ChildList, Guid[] Children) AddOrganizationLists(W world)
    {
        static OptionList List(string name) => new()
        {
            OptionListId = Guid.CreateVersion7(), TenantId = W.Organization, ListScopeName = OptionListScopes.Organization, OptionListName = name, OptionListDescription = name,
            CreatedOn = DateTimeOffset.UtcNow, CreatedByUserId = W.Owner, ModifiedOn = DateTimeOffset.UtcNow, ModifiedByUserId = W.Owner,
        };

        static OptionListItem Item(Guid list, string key, int order) => new()
        {
            OptionListItemId = Guid.CreateVersion7(), OptionListId = list, OptionKey = key, OptionDisplayText = key, OptionSortOrder = order,
            CreatedOn = DateTimeOffset.UtcNow, CreatedByUserId = W.Owner, ModifiedOn = DateTimeOffset.UtcNow, ModifiedByUserId = W.Owner,
        };

        var parent = List("Regions of service");
        var child = List("Offices");
        Guid[] parents = [.. ParentKeys.Select((k, i) => Item(parent.OptionListId, k, i + 1)).Select(i => { world.State.Items.Add(i); return i.OptionListItemId; })];
        Guid[] children = [.. ChildKeys.Select((k, i) => Item(child.OptionListId, k, i + 1)).Select(i => { world.State.Items.Add(i); return i.OptionListItemId; })];
        world.State.Lists.Add(parent);
        world.State.Lists.Add(child);
        return (parent.OptionListId, parents, child.OptionListId, children);
    }

    private static Task<ListDependenciesResponse> SaveDependenciesAsync(W world, Guid parentList, Guid childList, string key, params ListDependencyEntryRequest[] entries) =>
        world.Dependencies.HandleAsync(OwnerContext, new UpdateListDependenciesRequest(parentList, childList, entries, "reorder"), world.Revision(CatalogHeadKeys.ListDependency), key, None);

    private static void AssertFinalizedAndNotWedged(W world, string head)
    {
        Assert.Equal(OrganizationCatalogHeadStates.Finalized, world.Authority.Heads(W.Organization)[head].State);
        Assert.DoesNotContain(world.State.Changes, c => c.ChangeStateName == CatalogChangeStates.Staged);
        Assert.DoesNotContain(world.State.Dependencies, d => d.RowVersionStateName == CatalogRowVersionStates.Staged);
    }

    [Fact]
    public async Task ReorderingAndResavingDependenciesTwiceSwitchesAndFinalizesWithoutAWedge()
    {
        var world = new W();
        var (parentList, p, childList, c) = AddOrganizationLists(world);
        await SaveDependenciesAsync(world, parentList, childList, "pd1-1", D(p[0], c[0], 1), D(p[0], c[1], 2), D(p[1], c[2], 1));
        var start = world.Revision(CatalogHeadKeys.ListDependency);

        // Reorder (same natural keys, new sort orders): the staged replacements share the natural key of the rows they supersede.
        var reordered = await SaveDependenciesAsync(world, parentList, childList, "pd1-2", D(p[0], c[0], 2), D(p[0], c[1], 1), D(p[1], c[2], 1));
        Assert.Equal((2, 1), (reordered.Dependencies.Single(d => d.ChildOptionListItemId == c[0]).DependencySortOrder, reordered.Dependencies.Single(d => d.ChildOptionListItemId == c[1]).DependencySortOrder));
        AssertFinalizedAndNotWedged(world, CatalogHeadKeys.ListDependency);

        // Re-save again (reorder back): still no wedge.
        await SaveDependenciesAsync(world, parentList, childList, "pd1-3", D(p[0], c[0], 1), D(p[0], c[1], 2), D(p[1], c[2], 1));
        AssertFinalizedAndNotWedged(world, CatalogHeadKeys.ListDependency);
        Assert.Equal(start + 2, world.Revision(CatalogHeadKeys.ListDependency));
        Assert.Equal(3, world.State.Dependencies.Count(d => d.RowVersionStateName == CatalogRowVersionStates.Effective));
        Assert.Equal(4, world.State.Dependencies.Count(d => d.RowVersionStateName == CatalogRowVersionStates.Superseded));
        Assert.Empty(world.IncidentLog);

        // A later save on the same head (a change of membership) is accepted, never CATALOG_POLICY_PENDING.
        await SaveDependenciesAsync(world, parentList, childList, "pd1-4", D(p[0], c[0], 1), D(p[1], c[2], 1));
        AssertFinalizedAndNotWedged(world, CatalogHeadKeys.ListDependency);
        var report = await world.Recovery.RunOnceAsync(None);
        Assert.Equal((0, 0), (report.Failures, report.Blocked));
    }

    [Fact]
    public async Task ResavingAListConfigurationTwiceSwitchesAndFinalizes()
    {
        var world = new W();
        var provinces = ReferenceCatalogSeed.GlobalLists.Single(l => l.GlobalListKey == "administrative_divisions_ca").OptionListId;
        var items = ReferenceCatalogSeed.GlobalListItems.Where(i => i.OptionListId == provinces).OrderBy(i => i.OptionSortOrder).Select(i => i.OptionListItemId).ToList();
        foreach (var (item, key) in new[] { (items[0], "pd1-l1"), (items[1], "pd1-l2"), (items[0], "pd1-l3") })
        {
            var lists = await world.Lists.HandleAsync(OwnerContext, None);
            var updated = await world.Lists.HandleAsync(OwnerContext, new UpdateListConfigurationRequest(provinces, true, item, null, new Dictionary<string, long> { [CatalogTypeKeys.ListOption] = lists.ListOptionPolicyRevision }),
                lists.PolicyRevision, key, None);
            Assert.Equal(item, updated.Lists.Single(l => l.OptionListId == provinces).DefaultOptionListItemId);
            Assert.Equal(OrganizationCatalogHeadStates.Finalized, world.Authority.Heads(W.Organization)[CatalogHeadKeys.OrganizationDefaults].State);
        }

        Assert.Single(world.State.Configurations, c => c.RowVersionStateName == CatalogRowVersionStates.Effective);
        Assert.Equal(2, world.State.Configurations.Count(c => c.RowVersionStateName == CatalogRowVersionStates.Superseded));
    }

    [Fact]
    public async Task ChangingAnAffinityPriorityTwiceSwitchesAndFinalizes()
    {
        var world = new W();
        var halifax = W.ZoneId("America/Halifax");
        foreach (var (priority, key) in new[] { (1, "pd1-a1"), (2, "pd1-a2"), (3, "pd1-a3") })
        {
            await world.Dependencies.HandleAsync(OwnerContext, new UpdateOptionAffinitiesRequest(CatalogTypeKeys.TimeZone, [new OptionAffinityEntryRequest(halifax, "CA", null, priority)], "priority"),
                world.Revision(CatalogHeadKeys.OptionAffinity), key, None);
            Assert.Equal(OrganizationCatalogHeadStates.Finalized, world.Authority.Heads(W.Organization)[CatalogHeadKeys.OptionAffinity].State);
        }

        Assert.Equal(3, world.State.Affinities.Single(a => a.RowVersionStateName == CatalogRowVersionStates.Effective).AffinityPriority);
        Assert.Equal(2, world.State.Affinities.Count(a => a.RowVersionStateName == CatalogRowVersionStates.Superseded));
    }

    [Fact]
    public async Task ReTogglingAPolicyKeepsTheHeadFinalized()
    {
        var world = new W();
        var germany = ReferenceCatalogSeed.Countries.Single(c => c.CountryCode == "DE").CountryId;
        foreach (var (enabled, key) in new[] { (false, "pd1-p1"), (true, "pd1-p2"), (false, "pd1-p3") })
        {
            await world.Policies.HandleAsync(OwnerContext, CatalogTypeKeys.Country, new UpdateCatalogOptionPoliciesRequest([new CatalogOptionPolicyChange(germany, enabled)], "toggle"),
                world.Revision(CatalogTypeKeys.Country), key, None);
            Assert.Equal(OrganizationCatalogHeadStates.Finalized, world.Authority.Heads(W.Organization)[CatalogTypeKeys.Country].State);
        }
    }

    [Fact]
    public async Task AnUnexpectedSwitchFailureIsAServerFailureWithAnIncidentAndRecoveryFinalizesIt()
    {
        var world = new W();
        var (parentList, p, childList, c) = AddOrganizationLists(world);
        await SaveDependenciesAsync(world, parentList, childList, "pd1-f1", D(p[0], c[0], 1));

        world.Store.FailNextSwitches = 1;
        var failure = await Assert.ThrowsAsync<BusinessException>(() => SaveDependenciesAsync(world, parentList, childList, "pd1-f2", D(p[0], c[0], 2)));
        Assert.Equal((500, "INTERNAL_ERROR"), (failure.HttpStatusCode, failure.ErrorCode));
        Assert.NotEqual("CATALOG_POLICY_PENDING", failure.ErrorCode);
        var incident = Assert.Single(world.IncidentLog);
        Assert.StartsWith(CatalogueCommandExecutor.SwitchFailedCode + ":" + CatalogHeadKeys.ListDependency, incident.VerificationErrorCode, StringComparison.Ordinal);
        Assert.Equal(CatalogueCommandExecutor.StoreFailureDetectionSource, incident.DetectionSourceName);
        Assert.DoesNotContain(world.State.Audit, a => a.EventOutcome == "Denied");
        Assert.Equal(OrganizationCatalogHeadStates.Committed, world.Authority.Heads(W.Organization)[CatalogHeadKeys.ListDependency].State);

        // The change is committed and still being applied: recovery switches and finalizes it on its next pass.
        var report = await world.Recovery.RunOnceAsync(None);
        Assert.Equal((1, 1, 0), (report.Switched, report.Finalized, report.Failures));
        AssertFinalizedAndNotWedged(world, CatalogHeadKeys.ListDependency);
        Assert.Equal(2, world.State.Dependencies.Single(d => d.RowVersionStateName == CatalogRowVersionStates.Effective).DependencySortOrder);
        await SaveDependenciesAsync(world, parentList, childList, "pd1-f3", D(p[0], c[0], 3));
        AssertFinalizedAndNotWedged(world, CatalogHeadKeys.ListDependency);
    }

    [Fact]
    public async Task ADeterministicSwitchFailureIsRetriedABoundedNumberOfTimesThenBlockedNeverLooped()
    {
        var world = new W();
        var (parentList, p, childList, c) = AddOrganizationLists(world);
        await SaveDependenciesAsync(world, parentList, childList, "pd1-b1", D(p[0], c[0], 1));
        world.Store.FailNextSwitches = 100;
        await Assert.ThrowsAsync<BusinessException>(() => SaveDependenciesAsync(world, parentList, childList, "pd1-b2", D(p[0], c[0], 2)));

        for (var pass = 1; pass < CatalogueRecoveryService.MaximumSwitchFailures; pass++)
        {
            var failing = await world.Recovery.RunOnceAsync(None);
            Assert.Equal((1, 0), (failing.Failures, failing.Blocked));
            Assert.Equal(OrganizationCatalogHeadStates.Committed, world.Authority.Heads(W.Organization)[CatalogHeadKeys.ListDependency].State);
        }

        var blocked = await world.Recovery.RunOnceAsync(None);
        Assert.Equal((0, 1), (blocked.Failures, blocked.Blocked));
        Assert.Equal([CatalogueRecoveryService.SwitchFailedReason], world.Authority.BlockReasons);
        Assert.Equal(OrganizationCatalogHeadStates.RecoveryBlocked, world.Authority.Heads(W.Organization)[CatalogHeadKeys.ListDependency].State);
        Assert.Single(world.State.Changes, ch => ch.ChangeStateName == CatalogChangeStates.RecoveryBlocked);
        Assert.Equal(2, world.IncidentLog.Count(i => i.VerificationErrorCode.StartsWith(CatalogueCommandExecutor.SwitchFailedCode, StringComparison.Ordinal)));

        // Fail closed for the type, and never retried again (bounded): no more switch attempts, failures or blocks.
        var remaining = world.Store.FailNextSwitches;
        var after = await world.Recovery.RunOnceAsync(None);
        Assert.Equal((0, 0), (after.Failures, after.Blocked));
        Assert.Equal(remaining, world.Store.FailNextSwitches);
        Assert.Single(world.Authority.BlockReasons);
        Assert.Equal("CATALOG_INTEGRITY_UNVERIFIED", (await Assert.ThrowsAsync<BusinessException>(() => SaveDependenciesAsync(world, parentList, childList, "pd1-b3", D(p[0], c[0], 3)))).ErrorCode);
    }

    [Fact]
    public async Task AnUnexpectedStagingFailureIsAServerFailureAndLeavesNothingPending()
    {
        var world = new W();
        var (parentList, p, childList, c) = AddOrganizationLists(world);
        world.Store.FailNextStagingWith = new InvalidOperationException("simulated check violation");
        var failure = await Assert.ThrowsAsync<BusinessException>(() => SaveDependenciesAsync(world, parentList, childList, "pd1-s1", D(p[0], c[0], 1)));
        Assert.Equal((500, "INTERNAL_ERROR"), (failure.HttpStatusCode, failure.ErrorCode));
        Assert.StartsWith(CatalogueCommandExecutor.StagingFailedCode, Assert.Single(world.IncidentLog).VerificationErrorCode, StringComparison.Ordinal);
        Assert.Equal(OrganizationCatalogHeadStates.Finalized, world.Authority.Heads(W.Organization)[CatalogHeadKeys.ListDependency].State);

        // Nothing took effect and nothing is pending: the next save goes through.
        await SaveDependenciesAsync(world, parentList, childList, "pd1-s2", D(p[0], c[0], 1));
        AssertFinalizedAndNotWedged(world, CatalogHeadKeys.ListDependency);
    }

    [Fact]
    public async Task AGenuineStagingConflictIsStillPolicyPendingAndATransientFailureIsStoreUnavailable()
    {
        var world = new W();
        var (parentList, p, childList, c) = AddOrganizationLists(world);
        world.Store.FailNextStagingWith = new CatalogueStoreRetryableException("ROW_RETIRED_BY_PENDING_CHANGE", true);
        Assert.Equal((409, "CATALOG_POLICY_PENDING"), await StatusOf(SaveDependenciesAsync(world, parentList, childList, "pd1-g1", D(p[0], c[0], 1))));
        world.Store.FailNextStagingWith = new CatalogueStoreRetryableException("STORE_TRANSIENT", false);
        Assert.Equal((503, "STORE_UNAVAILABLE"), await StatusOf(SaveDependenciesAsync(world, parentList, childList, "pd1-g2", D(p[0], c[0], 1))));
        Assert.Empty(world.IncidentLog);
        await SaveDependenciesAsync(world, parentList, childList, "pd1-g3", D(p[0], c[0], 1));
        AssertFinalizedAndNotWedged(world, CatalogHeadKeys.ListDependency);

        static async Task<(int, string)> StatusOf(Task task)
        {
            var refused = await Assert.ThrowsAsync<BusinessException>(() => task);
            return (refused.HttpStatusCode, refused.ErrorCode);
        }
    }

    /// <summary>The three block paths of a committed reorder of the LIST_DEPENDENCY head (PD-1 follow-up, AC-02).</summary>
    public enum BlockPath
    {
        SwitchFailed,
        ChangeRecordMissing,
        Mismatch,
    }

    /// <summary>
    /// PD-1 follow-up (AC-02): whichever way a committed change becomes RecoveryBlocked, its Staged rows are tombstoned and its retirement marks
    /// released once the Authority confirms the block, so the operator reconciliation rebuild of the SAME rows (same natural keys) succeeds:
    /// it never hits <c>uq_*_staged</c> or the "already retired by another pending change" refusal, and the head ends Finalized on the
    /// Authority's journaled body.
    /// </summary>
    [Theory]
    [InlineData(BlockPath.SwitchFailed)]
    [InlineData(BlockPath.ChangeRecordMissing)]
    [InlineData(BlockPath.Mismatch)]
    public async Task AfterABlockTheOperatorReconciliationRebuildsTheSameRowsAndFinalizes(BlockPath path)
    {
        var world = new W();
        var (parentList, p, childList, c) = AddOrganizationLists(world);
        await SaveDependenciesAsync(world, parentList, childList, "pd1-r1", D(p[0], c[0], 1), D(p[0], c[1], 2));
        if (path == BlockPath.SwitchFailed)
        {
            world.Store.FailNextSwitches = 100;
        }
        else
        {
            world.Store.CrashAtNextSwitch = true;
        }

        await Assert.ThrowsAsync<BusinessException>(() => SaveDependenciesAsync(world, parentList, childList, "pd1-r2", D(p[0], c[0], 2), D(p[0], c[1], 1)));
        var change = world.State.Changes.Single(ch => ch.ChangeStateName == CatalogChangeStates.Staged).OrganizationCatalogChangeId;
        Assert.Equal(2, world.State.Dependencies.Count(d => d.RowVersionStateName == CatalogRowVersionStates.Staged));
        Assert.Equal(2, world.State.Dependencies.Count(d => d.RetiredByOrganizationCatalogChangeId == change));

        string expectedReason;
        switch (path)
        {
            case BlockPath.SwitchFailed:
                for (var pass = 0; pass < CatalogueRecoveryService.MaximumSwitchFailures; pass++)
                {
                    await world.Recovery.RunOnceAsync(None);
                }

                world.Store.FailNextSwitches = 0;
                expectedReason = CatalogueRecoveryService.SwitchFailedReason;
                break;
            case BlockPath.ChangeRecordMissing:
                // A hostile edit makes the record unusable (the restricting foreign keys keep a referenced record from being deleted).
                world.State.Changes.Single(ch => ch.OrganizationCatalogChangeId == change).ChangeStateName = CatalogChangeStates.Abandoned;
                await world.Recovery.RunOnceAsync(None);
                expectedReason = "CHANGE_RECORD_MISSING";
                break;
            default:
                // A hostile edit of a staged row: neither the staged candidate nor the current rows verify against the committed digest.
                world.State.Dependencies.First(d => d.RowVersionStateName == CatalogRowVersionStates.Staged).DependencySortOrder = 9;
                await world.Recovery.RunOnceAsync(None);
                expectedReason = "SWITCH_UNVERIFIED";
                break;
        }

        Assert.Equal(expectedReason, world.Authority.BlockReasons.Last());
        Assert.Equal(OrganizationCatalogHeadStates.RecoveryBlocked, world.Authority.Heads(W.Organization)[CatalogHeadKeys.ListDependency].State);
        // Released: no Staged row and no retirement mark of the blocked change remains (tombstoned, never deleted).
        Assert.Contains(change, world.Store.ReleasedChanges);
        Assert.DoesNotContain(world.State.Dependencies, d => d.RowVersionStateName == CatalogRowVersionStates.Staged);
        Assert.DoesNotContain(world.State.Dependencies, d => d.RetiredByOrganizationCatalogChangeId == change);
        Assert.Equal(2, world.State.Dependencies.Count(d => d.StagedByOrganizationCatalogChangeId == change && d.RowVersionStateName == CatalogRowVersionStates.Abandoned));
        Assert.Equal("CATALOG_INTEGRITY_UNVERIFIED", (await Assert.ThrowsAsync<BusinessException>(() => SaveDependenciesAsync(world, parentList, childList, "pd1-r3", D(p[0], c[0], 3)))).ErrorCode);

        // The operator reconciliation re-registers the committed body; the rebuild stages the same natural keys again and succeeds.
        world.Authority.Reconcile(W.Organization, CatalogHeadKeys.ListDependency);
        var rebuilt = await world.Recovery.RunOnceAsync(None);
        Assert.Equal((1, 1, 0), (rebuilt.Switched, rebuilt.Finalized, rebuilt.Failures));
        AssertFinalizedAndNotWedged(world, CatalogHeadKeys.ListDependency);
        var effective = world.State.Dependencies.Where(d => d.RowVersionStateName == CatalogRowVersionStates.Effective).ToDictionary(d => d.ChildOptionListItemId, d => d.DependencySortOrder);
        Assert.Equal((2, 1), (effective[c[0]], effective[c[1]]));

        // Service resumes: the next owner command on the head is accepted.
        await SaveDependenciesAsync(world, parentList, childList, "pd1-r4", D(p[0], c[0], 1), D(p[0], c[1], 2));
        AssertFinalizedAndNotWedged(world, CatalogHeadKeys.ListDependency);
    }

    [Fact]
    public void TheBusinessStoreSupersedesAndFlushesBeforeItActivates()
    {
        // Source-level guard of the PostgreSQL adapter (the in-memory store cannot run it): the switch supersedes the retired rows, flushes
        // them, and only then activates the staged rows.
        var source = File.ReadAllText(Path.Combine(RepositoryPaths.Root, "src", "backend", "EnterpriseForms.Infrastructure", "Features", "Organizations", "OrganizationCatalogueStore.cs"));
        var body = source[source.IndexOf("private async Task SwitchCoreAsync(", StringComparison.Ordinal)..];
        body = body[..body.IndexOf("public async Task AbandonAsync(", StringComparison.Ordinal)];
        var supersede = body.IndexOf("CatalogRowVersions.SupersedeRetired(", StringComparison.Ordinal);
        var flush = body.IndexOf("await context.SaveChangesAsync(cancellationToken)", supersede, StringComparison.Ordinal);
        var activate = body.IndexOf("CatalogRowVersions.ActivateStaged(", StringComparison.Ordinal);
        Assert.True(supersede > 0 && flush > supersede && activate > flush, "the switch must persist the superseded rows before it activates the staged rows");
        Assert.DoesNotContain("RowVersionStateName = CatalogRowVersionStates.Effective", body, StringComparison.Ordinal);
    }

    [Fact]
    public void OnlyConflictsAndTransientFailuresAreRetryableStoreFailures()
    {
        static Npgsql.PostgresException Postgres(string sqlState) => new("simulated", "ERROR", "ERROR", sqlState);

        Assert.True(OrganizationCatalogueStore.Retryable(new DbUpdateException("x", Postgres("40001")))?.IsConflict);
        Assert.True(OrganizationCatalogueStore.Retryable(new DbUpdateException("x", Postgres("40P01")))?.IsConflict);
        Assert.True(OrganizationCatalogueStore.Retryable(Postgres("55P03"))?.IsConflict);
        Assert.True(OrganizationCatalogueStore.Retryable(new DbUpdateConcurrencyException("x"))?.IsConflict);
        // A unique, check or foreign key violation or a guard trigger refusal is deterministic: never a pending change.
        Assert.Null(OrganizationCatalogueStore.Retryable(new DbUpdateException("x", Postgres("23505"))));
        Assert.Null(OrganizationCatalogueStore.Retryable(new DbUpdateException("x", Postgres("23514"))));
        Assert.Null(OrganizationCatalogueStore.Retryable(new DbUpdateException("x", Postgres("23503"))));
        Assert.Null(OrganizationCatalogueStore.Retryable(new InvalidOperationException("x")));
    }
}
