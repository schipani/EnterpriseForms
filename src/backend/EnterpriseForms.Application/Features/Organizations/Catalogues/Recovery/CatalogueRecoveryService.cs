using System.Collections.Concurrent;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Features.Organizations.Catalogues.Commands;
using EnterpriseForms.Application.Features.Organizations.Catalogues.Ports;
using EnterpriseForms.Application.Features.Organizations.Catalogues.Reference;
using EnterpriseForms.Application.Features.Organizations.Catalogues.State;
using EnterpriseForms.Domain.Features.Organizations;
using EnterpriseForms.Integrity.Catalogs;

namespace EnterpriseForms.Application.Features.Organizations.Catalogues.Recovery;

/// <summary>What one recovery pass did (counts only; for logs and tests).</summary>
public sealed record CatalogueRecoveryReport(int Organizations, int Bootstrapped, int BootstrapRefused, int Finalized, int Switched, int Abandoned, int Blocked, int SettingsMaterialized, int Failures);

/// <summary>
/// Phase C14b (WP-0 §3.7.4, §3.7.6; re-review CM-1, CM-2, X-1; m13): the business workload's catalogue reconciler, run at startup and
/// periodically. It never decides an outcome from BusinessDb rows: every decision starts from the Authority's head and command state.
/// <list type="bullet">
/// <item><b>Bootstrap</b> (CM-2): an organization the Authority reports as not bootstrapped gets <c>BootstrapOrganizationCatalogueHeads</c>
/// (workload identity) with its ORGANIZATION_DEFAULTS body and, when organization rows exist, LIST_DEPENDENCY / OPTION_AFFINITY bodies; the
/// nine policy heads are registered empty by the Authority without reading BusinessDb. A refusal (production:
/// <c>CATALOG_BOOTSTRAP_NOT_PERMITTED</c>) leaves the organization unbootstrapped and every catalogue use fails closed.</item>
/// <item><b>New organizations</b>: when the Authority's committed ORGANIZATION_DEFAULTS body (registered at onboarding) carries defaults and
/// the business has no settings row, the row is created from that body (the Authority's journaled body, never guessed).</item>
/// <item><b>Committed commands</b> (CM-1): if the switched rows (marker present) reproduce the committed digests → finalize without operator
/// action; else if the staged candidate reproduces them → switch, then finalize; else → RecoveryBlocked (never repaired, never re-signed).
/// Operator reconciliation of RecoveryBlocked heads is the Authority's recovery path (step-up, two approvers), not this service.</item>
/// <item><b>Uncommitted local changes</b>: the Authority's command state decides — Abandoned or unknown → abandon locally; a Prepared command
/// older than <see cref="PreparedStaleAfter"/> → abandon at the Authority, then locally (C14b recovery always abandons before the commit point).</item>
/// </list>
/// Serialized per organization within this process (the Authority serializes per head).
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

    public async Task<CatalogueRecoveryReport> RunOnceAsync(CancellationToken cancellationToken)
    {
        var reference = await referenceProvider.GetAsync(cancellationToken).ConfigureAwait(false);
        if (reference is null)
        {
            return new CatalogueRecoveryReport(0, 0, 0, 0, 0, 0, 0, 0, 1);
        }

        var organizations = await store.ListOrganizationIdsAsync(cancellationToken).ConfigureAwait(false);
        var report = new CatalogueRecoveryReport(organizations.Count, 0, 0, 0, 0, 0, 0, 0, 0);
        foreach (var organizationId in organizations)
        {
            var gate = locks.GetOrAdd(organizationId, _ => new SemaphoreSlim(1, 1));
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                report = await ReconcileOrganizationAsync(organizationId, reference, report, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is AuthorityClientException or HttpRequestException or InvalidOperationException)
            {
                report = report with { Failures = report.Failures + 1 };
            }
            finally
            {
                gate.Release();
            }
        }

        return report;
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

        report = await MaterializeSettingsAsync(organizationId, heads, report, cancellationToken).ConfigureAwait(false);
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
                command = null;
            }

            switch (command?.CommandStateName)
            {
                case null or OrganizationCatalogCommandStates.Abandoned:
                    await AbandonLocallyAsync(organizationId, change.OrganizationCatalogChangeId, cancellationToken).ConfigureAwait(false);
                    report = report with { Abandoned = report.Abandoned + 1 };
                    break;
                case OrganizationCatalogCommandStates.Prepared when clock.GetUtcNow() - command.PreparedOn > PreparedStaleAfter:
                    await authority.AbandonCommandAsync(change.OrganizationCatalogChangeId, new AbandonOrganizationCatalogCommandRequest(organizationId, "RECOVERY_ABANDONED_STALE"), cancellationToken).ConfigureAwait(false);
                    await AbandonLocallyAsync(organizationId, change.OrganizationCatalogChangeId, cancellationToken).ConfigureAwait(false);
                    report = report with { Abandoned = report.Abandoned + 1 };
                    break;
                case OrganizationCatalogCommandStates.Committed:
                    report = await ReconcileCommittedAsync(organizationId, change.OrganizationCatalogChangeId, reference, report, cancellationToken).ConfigureAwait(false);
                    break;
            }
        }

        return report;
    }

    /// <summary>CM-1 recovery of one committed command (decided from the Authority's committed digests).</summary>
    public async Task<CatalogueRecoveryReport> ReconcileCommittedAsync(Guid organizationId, Guid commandId, ReferenceCatalogSnapshot reference, CatalogueRecoveryReport report, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(report);
        var command = await authority.GetCommandAsync(null, organizationId, commandId, cancellationToken).ConfigureAwait(false);
        if (command.CommandStateName != OrganizationCatalogCommandStates.Committed)
        {
            return report;
        }

        var rows = await store.LoadOrganizationRowsAsync(organizationId, [commandId], cancellationToken).ConfigureAwait(false);
        if (rows.RegisteredChangeIds.Contains(commandId))
        {
            // Switched before a crash: the current rows must reproduce the committed digests; then finalize without operator action.
            var observed = command.MovedHeads.Select(h => new CatalogPolicyDigestEntry(h.CatalogTypeKey, OrganizationCatalogBodyBuilder.TryDigestHex(h.CatalogTypeKey, rows, reference) ?? string.Empty)).ToList();
            if (command.MovedHeads.All(h => string.Equals(observed.First(o => o.CatalogTypeKey == h.CatalogTypeKey).PolicyDigestHex, h.CandidatePolicyDigestHex, StringComparison.OrdinalIgnoreCase)))
            {
                await authority.FinalizeCommandAsync(commandId, new FinalizeOrganizationCatalogCommandRequest(organizationId, observed, commandId), cancellationToken).ConfigureAwait(false);
                return report with { Finalized = report.Finalized + 1 };
            }

            await authority.BlockCommandAsync(commandId, new BlockOrganizationCatalogCommandRequest(organizationId, "SWITCHED_ROWS_UNVERIFIED", observed), cancellationToken).ConfigureAwait(false);
            return report with { Blocked = report.Blocked + 1 };
        }

        bool hasChange;
        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            hasChange = await scope.FindChangeAsync(organizationId, commandId, cancellationToken).ConfigureAwait(false) is not null;
        }

        if (!hasChange)
        {
            return await ReconcileWithoutChangeRecordAsync(organizationId, command, rows, reference, report, cancellationToken).ConfigureAwait(false);
        }

        // Not switched: the executor's switch verifies the switched rows against the committed digests before committing, and blocks
        // (RecoveryBlocked) when neither the staged candidate nor the current rows reproduce them.
        var switched = await executor.SwitchAsync(null, commandId, command, reference, [], cancellationToken).ConfigureAwait(false);
        if (switched is null)
        {
            return report with { Blocked = report.Blocked + 1 };
        }

        await authority.FinalizeCommandAsync(commandId, new FinalizeOrganizationCatalogCommandRequest(organizationId, switched, commandId), cancellationToken).ConfigureAwait(false);
        return report with { Switched = report.Switched + 1, Finalized = report.Finalized + 1 };
    }

    /// <summary>
    /// A Committed command with NO business change record: either the Authority's operator reconciliation (a RECONCILIATION command that
    /// re-registered a blocked head from its journaled body) or a hostile edit that removed the record. Decided from Authority state only:
    /// <list type="number">
    /// <item>the current rows already reproduce the committed digests → finalize (the marker names the committed command);</item>
    /// <item>a RECONCILIATION command → rebuild the head's rows from the Authority's committed body (never from business data), stage them
    /// under a change record whose id is the command id, switch (verified against the committed digests) and finalize; a body that cannot be
    /// reproduced, or rows that still do not verify, block again;</item>
    /// <item>otherwise → block with the observed digests (the Authority journals the incident). Each pass acts once; nothing loops.</item>
    /// </list>
    /// </summary>
    private async Task<CatalogueRecoveryReport> ReconcileWithoutChangeRecordAsync(Guid organizationId, AuthorityCatalogCommand command, OrganizationCatalogRows rows, ReferenceCatalogSnapshot reference, CatalogueRecoveryReport report, CancellationToken cancellationToken)
    {
        var commandId = command.OrganizationCatalogCommandId;
        var observed = command.MovedHeads.Select(h => new CatalogPolicyDigestEntry(h.CatalogTypeKey, OrganizationCatalogBodyBuilder.TryDigestHex(h.CatalogTypeKey, rows, reference) ?? State.OrganizationCatalogStateProvider.UnencodableDigest)).ToList();
        if (command.MovedHeads.All(h => string.Equals(observed.First(o => o.CatalogTypeKey == h.CatalogTypeKey).PolicyDigestHex, h.CandidatePolicyDigestHex, StringComparison.OrdinalIgnoreCase)))
        {
            await authority.FinalizeCommandAsync(commandId, new FinalizeOrganizationCatalogCommandRequest(organizationId, observed, commandId), cancellationToken).ConfigureAwait(false);
            return report with { Finalized = report.Finalized + 1 };
        }

        if (string.Equals(command.CommandKindName, CatalogueRebuild.ReconciliationCommandKind, StringComparison.Ordinal))
        {
            var bodies = new Dictionary<string, OrganizationCatalogBodyV1>(StringComparer.Ordinal);
            foreach (var head in command.MovedHeads)
            {
                var body = await authority.GetHeadBodyAsync(null, new OrganizationCatalogHeadBodyQuery(organizationId, head.CatalogTypeKey, commandId), cancellationToken).ConfigureAwait(false);
                bodies[head.CatalogTypeKey] = body.Body;
            }

            var now = clock.GetUtcNow();
            var staged = CatalogueRebuild.Plan(organizationId, commandId, rows, bodies, now);
            if (staged is not null)
            {
                var stagedOk = true;
                try
                {
                    await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
                    await scope.StageAsync(CatalogueRebuild.Change(organizationId, commandId, bodies.Keys, [.. command.MovedHeads.Select(h => (h.CatalogTypeKey, h.PreviousHeadRevision, h.CandidatePolicyDigestHex))], now), staged, cancellationToken).ConfigureAwait(false);
                    await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // A body row id collides with a retained business row version: the body cannot be reproduced by new versions.
                    stagedOk = false;
                }

                if (stagedOk)
                {
                    var switched = await executor.SwitchAsync(null, commandId, command, reference, [], cancellationToken).ConfigureAwait(false);
                    if (switched is null)
                    {
                        return report with { Blocked = report.Blocked + 1 };
                    }

                    await authority.FinalizeCommandAsync(commandId, new FinalizeOrganizationCatalogCommandRequest(organizationId, switched, commandId), cancellationToken).ConfigureAwait(false);
                    return report with { Switched = report.Switched + 1, Finalized = report.Finalized + 1 };
                }
            }
        }

        await authority.BlockCommandAsync(commandId, new BlockOrganizationCatalogCommandRequest(organizationId, "CHANGE_RECORD_MISSING", observed), cancellationToken).ConfigureAwait(false);
        return report with { Blocked = report.Blocked + 1 };
    }

    private async Task<CatalogueRecoveryReport> BootstrapAsync(Guid organizationId, ReferenceCatalogSnapshot reference, CatalogueRecoveryReport report, CancellationToken cancellationToken)
    {
        var rows = await store.LoadOrganizationRowsAsync(organizationId, [], cancellationToken).ConfigureAwait(false);
        return await CatalogueBootstrap.TryBootstrapAsync(authority, organizationId, rows, reference, cancellationToken).ConfigureAwait(false) == CatalogueBootstrapOutcome.Refused
            ? report with { BootstrapRefused = report.BootstrapRefused + 1 }
            : report with { Bootstrapped = report.Bootstrapped + 1 };
    }

    private async Task<CatalogueRecoveryReport> MaterializeSettingsAsync(Guid organizationId, AuthorityCatalogHeads heads, CatalogueRecoveryReport report, CancellationToken cancellationToken)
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

        var body = await authority.GetHeadBodyAsync(null, new OrganizationCatalogHeadBodyQuery(organizationId, CatalogHeadKeys.OrganizationDefaults), cancellationToken).ConfigureAwait(false);
        if (body.Body.OrganizationDefaults is not { } d || (body.Body.ListConfigurations?.Count ?? 0) > 0 || body.HeadRevision != defaultsHead.HeadRevision)
        {
            return report;
        }

        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var inserted = await scope.InsertOrganizationSettingIfAbsentAsync(organizationId, d.DefaultCountryCode, d.DefaultRegionId, d.DefaultIanaTimeZoneId, d.DefaultLanguageCode, d.DefaultDateFormatPresetKey, d.DefaultNumberFormatPresetKey, clock.GetUtcNow(), cancellationToken).ConfigureAwait(false);
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        return inserted ? report with { SettingsMaterialized = report.SettingsMaterialized + 1 } : report;
    }

    private async Task AbandonLocallyAsync(Guid organizationId, Guid changeId, CancellationToken cancellationToken)
    {
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        await scope.AbandonAsync(organizationId, changeId, null, clock.GetUtcNow(), cancellationToken).ConfigureAwait(false);
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
    }
}
