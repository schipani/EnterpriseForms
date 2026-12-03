using System.Collections.Concurrent;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Features.Organizations.Catalogues.Commands;
using EnterpriseForms.Application.Features.Organizations.Catalogues.Ports;
using EnterpriseForms.Application.Features.Organizations.Catalogues.Reference;
using EnterpriseForms.Application.Features.Organizations.Catalogues.State;
using EnterpriseForms.Domain.Features.Organizations;
using EnterpriseForms.Integrity.Catalogs;

namespace EnterpriseForms.Application.Features.Organizations.Catalogues.Recovery;

/// <summary>What one recovery pass did (counts and exception type names only; for logs and tests).</summary>
public sealed record CatalogueRecoveryReport(int Organizations, int Bootstrapped, int BootstrapRefused, int Finalized, int Switched, int Abandoned, int Blocked, int SettingsMaterialized, int Failures)
{
    /// <summary>The exception type of each organization whose reconciliation failed this pass (nonsensitive; review M-3).</summary>
    public IReadOnlyList<string> FailureKinds { get; init; } = [];
}

/// <summary>
/// Phase C14b (WP-0 §3.7.4, §3.7.6; re-review CM-1, CM-2, X-1; m13; AI reviews B-1, B-2, B-3, M-3): the business workload's catalogue
/// reconciler, run at startup and periodically by the Worker. It never decides an outcome from BusinessDb rows: every decision starts from
/// the Authority's head and command state.
/// <list type="bullet">
/// <item><b>Bootstrap</b> (CM-2): an organization the Authority reports as not bootstrapped gets <c>BootstrapOrganizationCatalogueHeads</c>
/// (workload identity); a refusal (production: <c>CATALOG_BOOTSTRAP_NOT_PERMITTED</c>) leaves it fail closed.</item>
/// <item><b>New organizations</b> (B-1): a Finalized ORGANIZATION_DEFAULTS head whose committed body carries defaults while the business has
/// no settings row is materialized from that body (validated against the reference snapshot, staged, switched and verified in one
/// transaction; <see cref="CatalogueMaterialization"/>).</item>
/// <item><b>Committed commands</b> (CM-1): switched rows (marker present) reproducing the committed digests → finalize; a Staged change →
/// switch (verified) then finalize; a RECONCILIATION command (operator recovery, m13) → rebuild the head's rows from the Authority's
/// committed body as fresh row versions (B-3), switch, verify, finalize; no (usable) change record otherwise → finalize when the current rows
/// already reproduce the committed digests, else block with the observed digests — once (security m-4; no loop).</item>
/// <item><b>Staged local changes</b> (B-2): decided by the Authority's command state only — never prepared (404) or Abandoned → abandon
/// locally; Prepared and stale → abandon at the Authority and locally only when the Authority confirms Abandoned (a commit that won the race
/// is reconciled instead); Committed → as above; RecoveryBlocked → mark the local change RecoveryBlocked.</item>
/// </list>
/// Per organization: serialized within this process and isolated — one organization's failure is counted and the pass continues (M-3).
/// </summary>
public sealed class CatalogueRecoveryService(
    IOrganizationCatalogAuthority authority,
    IOrganizationCatalogueStore store,
    IReferenceCatalogSnapshotProvider referenceProvider,
    CatalogueCommandExecutor executor,
    TimeProvider clock)
{
    public static readonly TimeSpan PreparedStaleAfter = TimeSpan.FromMinutes(2);

    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> locks = new();

    /// <summary>Committed commands without a usable change record whose block the Authority kept as is (previous digest): never retried.</summary>
    private readonly ConcurrentDictionary<Guid, byte> settledWithoutRecord = new();

    /// <summary>
    /// PD-1 (§3.7.4): how many consecutive recovery passes may fail to switch one committed change with an unexpected (deterministic) store
    /// error before recovery blocks it (reason <see cref="SwitchFailedReason"/>). Retryable store failures (a concurrent writer, a transient
    /// outage) are not counted. Counted per process: a restarted worker gets the same bound again, so the loop is always bounded.
    /// </summary>
    public const int MaximumSwitchFailures = 3;

    /// <summary>PD-1: the block reason for a committed change whose switch fails deterministically (the Authority blocks even on the previous digest).</summary>
    public const string SwitchFailedReason = "SWITCH_FAILED";

    private readonly ConcurrentDictionary<Guid, int> switchFailures = new();

    public async Task<CatalogueRecoveryReport> RunOnceAsync(CancellationToken cancellationToken)
    {
        var reference = await referenceProvider.GetAsync(cancellationToken).ConfigureAwait(false);
        if (reference is null)
        {
            return new CatalogueRecoveryReport(0, 0, 0, 0, 0, 0, 0, 0, 1) { FailureKinds = ["ReferenceCatalogUnavailable"] };
        }

        // Residual (security m-6): organizations are enumerated from BusinessDb tenants; hiding one only denies its service (fail closed).
        var organizations = await store.ListOrganizationIdsAsync(cancellationToken).ConfigureAwait(false);
        var report = new CatalogueRecoveryReport(organizations.Count, 0, 0, 0, 0, 0, 0, 0, 0);
        var failures = new List<string>();
        foreach (var organizationId in organizations)
        {
            var gate = locks.GetOrAdd(organizationId, _ => new SemaphoreSlim(1, 1));
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                report = await ReconcileOrganizationAsync(organizationId, reference, report, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                // Review M-3: isolate the organization (database, Authority, unexpected); the pass continues with the next one.
                report = report with { Failures = report.Failures + 1 };
                failures.Add(ex.GetType().Name);
            }
            finally
            {
                gate.Release();
            }
        }

        return report with { FailureKinds = failures };
    }

    public async Task<CatalogueRecoveryReport> ReconcileOrganizationAsync(Guid organizationId, ReferenceCatalogSnapshot reference, CatalogueRecoveryReport report, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reference);
        ArgumentNullException.ThrowIfNull(report);
        var heads = await authority.GetHeadsAsync(null, new OrganizationCatalogHeadsQuery(organizationId), cancellationToken).ConfigureAwait(false);
        if (!heads.Bootstrapped)
        {
            return await BootstrapAsync(organizationId, reference, report, cancellationToken).ConfigureAwait(false);
        }

        report = await MaterializeSettingsAsync(organizationId, heads, reference, report, cancellationToken).ConfigureAwait(false);

        // Review m-E: before any reconciliation rebuild, release the rows of local RecoveryBlocked changes the Authority has since blocked.
        await ReleaseConfirmedBlocksAsync(organizationId, cancellationToken).ConfigureAwait(false);
        var handled = new HashSet<Guid>();
        foreach (var commandId in heads.Heads.Where(h => h.HeadStateName == OrganizationCatalogHeadStates.Committed && h.CommittedCommandId is not null).Select(h => h.CommittedCommandId!.Value).Distinct())
        {
            handled.Add(commandId);
            report = await ReconcileCommittedAsync(organizationId, commandId, reference, report, cancellationToken).ConfigureAwait(false);
        }

        foreach (var change in await store.FindStagedChangesAsync(organizationId, cancellationToken).ConfigureAwait(false))
        {
            if (handled.Contains(change.OrganizationCatalogChangeId))
            {
                continue;
            }

            AuthorityCatalogCommand? command;
            try
            {
                command = await authority.GetCommandAsync(null, organizationId, change.OrganizationCatalogChangeId, cancellationToken).ConfigureAwait(false);
            }
            catch (AuthorityClientException ex) when (ex.HttpStatusCode == 404)
            {
                // Never prepared at the Authority: it never took effect.
                command = null;
            }

            switch (command?.CommandStateName)
            {
                case null or OrganizationCatalogCommandStates.Abandoned:
                    await AbandonLocallyAsync(organizationId, change.OrganizationCatalogChangeId, cancellationToken).ConfigureAwait(false);
                    report = report with { Abandoned = report.Abandoned + 1 };
                    break;
                case OrganizationCatalogCommandStates.Prepared when clock.GetUtcNow() - command.PreparedOn > PreparedStaleAfter:
                    var abandoned = await authority.AbandonCommandAsync(change.OrganizationCatalogChangeId, new AbandonOrganizationCatalogCommandRequest(organizationId, "RECOVERY_ABANDONED_STALE"), cancellationToken).ConfigureAwait(false);
                    if (abandoned.CommandStateName == OrganizationCatalogCommandStates.Abandoned)
                    {
                        await AbandonLocallyAsync(organizationId, change.OrganizationCatalogChangeId, cancellationToken).ConfigureAwait(false);
                        report = report with { Abandoned = report.Abandoned + 1 };
                    }
                    else if (abandoned.CommandStateName == OrganizationCatalogCommandStates.Committed)
                    {
                        report = await ReconcileCommittedAsync(organizationId, change.OrganizationCatalogChangeId, reference, report, cancellationToken).ConfigureAwait(false);
                    }

                    break;
                case OrganizationCatalogCommandStates.Committed:
                    report = await ReconcileCommittedAsync(organizationId, change.OrganizationCatalogChangeId, reference, report, cancellationToken).ConfigureAwait(false);
                    break;
                case OrganizationCatalogCommandStates.RecoveryBlocked:
                    // Blocked at the Authority (for example by an integrity report on its head): mark it and release its rows (AC-02).
                    await executor.MarkRecoveryBlockedAsync(organizationId, change.OrganizationCatalogChangeId, confirmedByAuthority: true, cancellationToken).ConfigureAwait(false);
                    break;
            }
        }

        return report;
    }

    /// <summary>
    /// CM-1 recovery of one committed command (decided from the Authority's committed digests). Review N-1: the rows AND the state of the
    /// command's change record are taken from ONE snapshot (<see cref="OrganizationCatalogRows.ChangeStates"/>), never from two reads: the
    /// request's own switch may commit at any moment, and rows read before it next to a record read after it would look like a committed
    /// change whose record was removed (a false CHANGE_RECORD_MISSING block of a correct change).
    /// </summary>
    public async Task<CatalogueRecoveryReport> ReconcileCommittedAsync(Guid organizationId, Guid commandId, ReferenceCatalogSnapshot reference, CatalogueRecoveryReport report, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(report);
        var command = await authority.GetCommandAsync(null, organizationId, commandId, cancellationToken).ConfigureAwait(false);
        if (command.CommandStateName != OrganizationCatalogCommandStates.Committed || settledWithoutRecord.ContainsKey(commandId))
        {
            return report;
        }

        var rows = await store.LoadOrganizationRowsAsync(organizationId, [commandId], cancellationToken).ConfigureAwait(false);
        switch (rows.ChangeStates.TryGetValue(commandId, out var changeState) ? changeState : null)
        {
            case CatalogChangeStates.Registered:
                // Switched (before a crash, or by the request concurrently): verify against the committed digests, then finalize.
                return await ReconcileSwitchedAsync(organizationId, command, rows, reference, report, cancellationToken).ConfigureAwait(false);
            case CatalogChangeStates.Staged or CatalogChangeStates.RecoveryBlocked:
                // Not switched in this snapshot (Staged, or marked RecoveryBlocked locally while the Authority block did not arrive): the
                // executor's switch re-reads the change in its own transaction — a switch the request committed meanwhile is verified and
                // finalized, never mistaken for a missing record — verifies the switched rows against the committed digests before committing,
                // and blocks (RecoveryBlocked) when they do not reproduce them.
                break;
            default:
                // No record in this snapshot (operator reconciliation, or a hostile removal), or a record that can no longer be switched (an
                // Abandoned record of a committed command — never produced by the executor, which abandons locally only after the Authority
                // confirms Abandoned). A legitimate request's record is staged before its Authority commit, so it is in every snapshot taken
                // after the command was read Committed.
                return await ReconcileWithoutChangeRecordAsync(organizationId, command, rows, reference, report, cancellationToken).ConfigureAwait(false);
        }

        IReadOnlyList<CatalogPolicyDigestEntry>? switched;
        try
        {
            // Review m-D: no entries passed — the switch that makes the change current emits the success audit envelope stored with it.
            switched = await executor.SwitchAsync(null, commandId, command, reference, null, cancellationToken).ConfigureAwait(false);
            switchFailures.TryRemove(commandId, out _);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not CatalogueStoreRetryableException)
        {
            // PD-1: an unexpected store failure of the switch (deterministic: retrying every pass would loop forever while every later command
            // on the head is refused as pending). Bounded: after MaximumSwitchFailures passes the change is blocked with an incident.
            var failures = switchFailures.AddOrUpdate(commandId, 1, (_, count) => count + 1);
            if (failures < MaximumSwitchFailures)
            {
                throw;
            }

            return await BlockSwitchFailureAsync(organizationId, command, rows, reference, ex, report, cancellationToken).ConfigureAwait(false);
        }

        if (switched is null)
        {
            return report with { Blocked = report.Blocked + 1 };
        }

        await authority.FinalizeCommandAsync(commandId, new FinalizeOrganizationCatalogCommandRequest(organizationId, switched, commandId), cancellationToken).ConfigureAwait(false);
        return report with { Switched = report.Switched + 1, Finalized = report.Finalized + 1 };
    }

    /// <summary>A committed change whose record is Registered (switched): finalize when the rows reproduce the committed digests, else block.</summary>
    private async Task<CatalogueRecoveryReport> ReconcileSwitchedAsync(Guid organizationId, AuthorityCatalogCommand command, OrganizationCatalogRows rows, ReferenceCatalogSnapshot reference, CatalogueRecoveryReport report, CancellationToken cancellationToken)
    {
        var commandId = command.OrganizationCatalogCommandId;
        var observed = Observed(command, rows, reference);
        if (Reproduces(command, observed))
        {
            await authority.FinalizeCommandAsync(commandId, new FinalizeOrganizationCatalogCommandRequest(organizationId, observed, commandId), cancellationToken).ConfigureAwait(false);
            return report with { Finalized = report.Finalized + 1 };
        }

        var blockedSwitched = await authority.BlockCommandAsync(commandId, new BlockOrganizationCatalogCommandRequest(organizationId, "SWITCHED_ROWS_UNVERIFIED", observed), cancellationToken).ConfigureAwait(false);
        if (blockedSwitched.CommandStateName == OrganizationCatalogCommandStates.RecoveryBlocked)
        {
            await executor.MarkRecoveryBlockedAsync(organizationId, commandId, confirmedByAuthority: true, cancellationToken).ConfigureAwait(false);
        }

        return report with { Blocked = report.Blocked + 1 };
    }

    /// <summary>
    /// A Committed command with NO usable business change record, decided from Authority state only:
    /// <list type="number">
    /// <item>the current rows already reproduce the committed digests → finalize (the marker names the committed command);</item>
    /// <item>a RECONCILIATION command (operator recovery, m13; review B-3) → rebuild the heads' rows from the Authority's committed bodies (never
    /// from business data) as fresh row versions carrying the canonical identifiers, switched and verified against the committed digests in one
    /// transaction under a change record whose id is the command id, then finalize; rows that still do not verify block again with reason
    /// RECONCILIATION_UNVERIFIED (the Authority blocks on it even when the rows show the previous digest);</item>
    /// <item>otherwise (a hostile removal of the record, security m-4) → block with the observed digests and reason CHANGE_RECORD_MISSING: the
    /// Authority then blocks the command and its heads (RecoveryBlocked, incident journalled on its audit stream) even when the rows show the
    /// previous digest, which it otherwise treats as a benign race. Should the Authority still keep the command as is, this process does not
    /// retry it: writes on the head stay fail closed (CATALOG_POLICY_PENDING) and reads serve the previous verified state.</item>
    /// </list>
    /// </summary>
    private async Task<CatalogueRecoveryReport> ReconcileWithoutChangeRecordAsync(Guid organizationId, AuthorityCatalogCommand command, OrganizationCatalogRows rows, ReferenceCatalogSnapshot reference, CatalogueRecoveryReport report, CancellationToken cancellationToken)
    {
        var commandId = command.OrganizationCatalogCommandId;
        var observed = Observed(command, rows, reference);
        if (Reproduces(command, observed))
        {
            await authority.FinalizeCommandAsync(commandId, new FinalizeOrganizationCatalogCommandRequest(organizationId, observed, commandId), cancellationToken).ConfigureAwait(false);
            return report with { Finalized = report.Finalized + 1 };
        }

        var reason = "CHANGE_RECORD_MISSING";
        if (string.Equals(command.CommandKindName, OrganizationCatalogCommandKinds.Reconciliation, StringComparison.Ordinal))
        {
            var bodies = new Dictionary<string, OrganizationCatalogBodyV1>(StringComparer.Ordinal);
            foreach (var head in command.MovedHeads)
            {
                var body = await authority.GetHeadBodyAsync(null, new OrganizationCatalogHeadBodyQuery(organizationId, head.CatalogTypeKey, commandId), cancellationToken).ConfigureAwait(false);
                bodies[head.CatalogTypeKey] = body.Body;
            }

            CatalogueRebuildOutcome rebuilt;
            var rebuildFailed = false;
            try
            {
                rebuilt = await CatalogueRebuild.RebuildAndSwitchAsync(store, organizationId, commandId, CatalogueRebuild.KindOf(bodies.Keys), bodies,
                    command.MovedHeads.ToDictionary(h => h.CatalogTypeKey, h => h.CandidatePolicyDigestHex, StringComparer.Ordinal), reference, clock.GetUtcNow(), cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException and not CatalogueStoreRetryableException)
            {
                // The schema refused the rebuilt rows (for example an unknown referenced list item): the head stays blocked, never repaired —
                // unless (below) another worker replica's rebuild of the same command committed meanwhile. Review m-E: a retryable store failure
                // (a concurrent writer, a transient outage) is not caught here: the pass counts it and the rebuild is retried on the next pass,
                // never blocked again (which would cost another dual-approved reconciliation).
                rebuilt = new CatalogueRebuildOutcome(false, observed);
                rebuildFailed = true;
            }

            if (!rebuilt.Switched && (rebuildFailed || rebuilt.ChangeRecordExisted))
            {
                // Review N-1 (two worker replicas): a change record with the command id may have appeared after this pass's snapshot — another
                // replica rebuilt, switched and committed the same reconciliation (the rebuild found its record, or collided with its insert).
                // Decide from one fresh snapshot of the rows and the record together.
                var fresh = await store.LoadOrganizationRowsAsync(organizationId, [commandId], cancellationToken).ConfigureAwait(false);
                if (fresh.ChangeStates.TryGetValue(commandId, out var freshState) && freshState == CatalogChangeStates.Registered)
                {
                    return await ReconcileSwitchedAsync(organizationId, command, fresh, reference, report, cancellationToken).ConfigureAwait(false);
                }

                if (rebuilt.ChangeRecordExisted)
                {
                    // A record with the command id that is not Registered (never written by a rebuild, which stages and switches it in one
                    // transaction): the rows are not trusted; block with what they show now.
                    rebuilt = new CatalogueRebuildOutcome(false, Observed(command, fresh, reference));
                }
            }

            if (rebuilt.Switched)
            {
                await authority.FinalizeCommandAsync(commandId, new FinalizeOrganizationCatalogCommandRequest(organizationId, rebuilt.ObservedDigests, commandId), cancellationToken).ConfigureAwait(false);
                return report with { Switched = report.Switched + 1, Finalized = report.Finalized + 1 };
            }

            reason = "RECONCILIATION_UNVERIFIED";
            observed = [.. command.MovedHeads.Select(h => rebuilt.ObservedDigests.FirstOrDefault(o => o.CatalogTypeKey == h.CatalogTypeKey) ?? observed.First(o => o.CatalogTypeKey == h.CatalogTypeKey))];
        }

        var after = await authority.BlockCommandAsync(commandId, new BlockOrganizationCatalogCommandRequest(organizationId, reason, observed), cancellationToken).ConfigureAwait(false);
        if (after.CommandStateName == OrganizationCatalogCommandStates.Committed)
        {
            settledWithoutRecord.TryAdd(commandId, 0);
        }
        else if (after.CommandStateName == OrganizationCatalogCommandStates.RecoveryBlocked)
        {
            // AC-02: rows that still reference the command (a record set to Abandoned or Registered by a hostile edit, or rows left behind)
            // are tombstoned and released, so the operator reconciliation rebuild of the same rows succeeds.
            await executor.MarkRecoveryBlockedAsync(organizationId, commandId, confirmedByAuthority: true, cancellationToken).ConfigureAwait(false);
        }

        return report with { Blocked = report.Blocked + 1 };
    }

    /// <summary>
    /// PD-1 (§3.7.4, §3.7.5): blocks a committed change whose switch failed deterministically: the Authority blocks the command and its heads
    /// (RecoveryBlocked, journalled on its audit stream with a security alert — the independent intake), the local change is marked
    /// RecoveryBlocked, and a nonsensitive business incident is recorded. Never repaired, never re-signed; the operator reconciliation path
    /// rebuilds the rows from the Authority's journaled body. Should the Authority keep the command as is, it is not retried by this process.
    /// </summary>
    private async Task<CatalogueRecoveryReport> BlockSwitchFailureAsync(Guid organizationId, AuthorityCatalogCommand command, OrganizationCatalogRows rows, ReferenceCatalogSnapshot reference, Exception failure, CatalogueRecoveryReport report, CancellationToken cancellationToken)
    {
        var commandId = command.OrganizationCatalogCommandId;
        await executor.RecordStoreFailureAsync(organizationId, null, CatalogueCommandExecutor.SwitchFailedCode, command.MovedHeads.Count > 0 ? command.MovedHeads[0].CatalogTypeKey : "UNKNOWN", failure, CancellationToken.None).ConfigureAwait(false);
        var after = await authority.BlockCommandAsync(commandId, new BlockOrganizationCatalogCommandRequest(organizationId, SwitchFailedReason, Observed(command, rows, reference)), cancellationToken).ConfigureAwait(false);
        if (after.CommandStateName == OrganizationCatalogCommandStates.RecoveryBlocked)
        {
            await executor.MarkRecoveryBlockedAsync(organizationId, commandId, confirmedByAuthority: true, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            settledWithoutRecord.TryAdd(commandId, 0);
        }

        switchFailures.TryRemove(commandId, out _);
        return report with { Blocked = report.Blocked + 1 };
    }

    private static List<CatalogPolicyDigestEntry> Observed(AuthorityCatalogCommand command, OrganizationCatalogRows rows, ReferenceCatalogSnapshot reference) =>
        [.. command.MovedHeads.Select(h => new CatalogPolicyDigestEntry(h.CatalogTypeKey, OrganizationCatalogBodyBuilder.TryDigestHex(h.CatalogTypeKey, rows, reference) ?? OrganizationCatalogStateProvider.UnencodableDigest))];

    private static bool Reproduces(AuthorityCatalogCommand command, IReadOnlyList<CatalogPolicyDigestEntry> observed) =>
        command.MovedHeads.All(h => string.Equals(observed.First(o => o.CatalogTypeKey == h.CatalogTypeKey).PolicyDigestHex, h.CandidatePolicyDigestHex, StringComparison.OrdinalIgnoreCase));

    private async Task<CatalogueRecoveryReport> BootstrapAsync(Guid organizationId, ReferenceCatalogSnapshot reference, CatalogueRecoveryReport report, CancellationToken cancellationToken)
    {
        var rows = await store.LoadOrganizationRowsAsync(organizationId, [], cancellationToken).ConfigureAwait(false);
        return await CatalogueBootstrap.TryBootstrapAsync(authority, organizationId, rows, reference, cancellationToken).ConfigureAwait(false) == CatalogueBootstrapOutcome.Refused
            ? report with { BootstrapRefused = report.BootstrapRefused + 1 }
            : report with { Bootstrapped = report.Bootstrapped + 1 };
    }

    /// <summary>Review B-1 / M-3: a new organization's settings row from the Authority's committed body (validated, staged, switched, verified).</summary>
    private async Task<CatalogueRecoveryReport> MaterializeSettingsAsync(Guid organizationId, AuthorityCatalogHeads heads, ReferenceCatalogSnapshot reference, CatalogueRecoveryReport report, CancellationToken cancellationToken)
    {
        var defaultsHead = heads.Heads.FirstOrDefault(h => h.CatalogTypeKey == CatalogHeadKeys.OrganizationDefaults);
        if (defaultsHead?.HeadStateName != OrganizationCatalogHeadStates.Finalized)
        {
            return report;
        }

        var rows = await store.LoadOrganizationRowsAsync(organizationId, [], cancellationToken).ConfigureAwait(false);
        if (rows.Setting is not null)
        {
            return report;
        }

        return await CatalogueMaterialization.MaterializeDefaultsAsync(authority, store, organizationId, defaultsHead, reference, clock.GetUtcNow(), cancellationToken).ConfigureAwait(false) == CatalogueMaterializationOutcome.Materialized
            ? report with { SettingsMaterialized = report.SettingsMaterialized + 1 }
            : report;
    }

    /// <summary>
    /// Review m-E: a change marked RecoveryBlocked locally while the Authority block did not arrive keeps its Staged rows and retirement marks
    /// (the next switch attempt needs them). When its command is later blocked at the Authority by another path (an integrity mismatch report
    /// on its head blocks the head's Committed command), it is neither Staged nor on a Committed head, so nothing else revisits it: its rows
    /// are released here once the Authority confirms RecoveryBlocked, so the operator reconciliation rebuild of the same rows succeeds.
    /// </summary>
    private async Task ReleaseConfirmedBlocksAsync(Guid organizationId, CancellationToken cancellationToken)
    {
        foreach (var change in await store.FindUnreleasedBlockedChangesAsync(organizationId, cancellationToken).ConfigureAwait(false))
        {
            AuthorityCatalogCommand command;
            try
            {
                command = await authority.GetCommandAsync(null, organizationId, change.OrganizationCatalogChangeId, cancellationToken).ConfigureAwait(false);
            }
            catch (AuthorityClientException ex) when (ex.HttpStatusCode == 404)
            {
                // No such command: not a block the Authority confirms; the rows stay as they are.
                continue;
            }

            if (command.CommandStateName == OrganizationCatalogCommandStates.RecoveryBlocked)
            {
                await executor.MarkRecoveryBlockedAsync(organizationId, change.OrganizationCatalogChangeId, confirmedByAuthority: true, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private async Task AbandonLocallyAsync(Guid organizationId, Guid changeId, CancellationToken cancellationToken)
    {
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        await scope.AbandonAsync(organizationId, changeId, null, clock.GetUtcNow(), cancellationToken).ConfigureAwait(false);
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
    }
}
