using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Features.Organizations.Catalogues.Ports;
using EnterpriseForms.Application.Features.Organizations.Catalogues.Reference;
using EnterpriseForms.Application.Features.Organizations.Catalogues.State;
using EnterpriseForms.Domain.Features.Audit;
using EnterpriseForms.Domain.Features.Organizations;
using EnterpriseForms.Integrity.Catalogs;

namespace EnterpriseForms.Application.Features.Organizations.Catalogues.Commands;

/// <summary>One audit event of a committed (or refused) catalogue command: ids, codes and counts only (§3.8).</summary>
public sealed record CatalogueAuditEntry(string EventAction, string Description, object Metadata, string? TargetEntityType = null, Guid? TargetEntityId = null);

/// <summary>
/// What a catalogue command changes, built by a use case from VERIFIED current rows plus the validated request (G21 review B2: a legitimate
/// edit never re-anchors earlier tampering). <see cref="ValidatedHeads"/> names every head the command validated against, moved or not
/// (multi-head CAS, M6); <see cref="CandidateBodies"/> the complete post-change body of each moved head; <see cref="Rows"/> the row versions to
/// stage. <see cref="ClientExpectedRevisions"/> are the revisions the client saw (If-Match and expectedHeadRevisions): a difference is 412.
/// </summary>
public sealed record CatalogueCommandPlan(
    string CommandKindName,
    string ChangeKindName,
    IReadOnlyCollection<string> ValidatedHeads,
    IReadOnlyDictionary<string, OrganizationCatalogBodyV1> CandidateBodies,
    OrganizationCatalogStagedRows Rows,
    string? ReasonText,
    IReadOnlyDictionary<string, long> ClientExpectedRevisions,
    IReadOnlyList<CatalogueAuditEntry> AuditEntries);

/// <summary>The outcome of a command: the committed head revisions (head key → revision), or a replay of an earlier identical request.</summary>
public sealed record CatalogueCommandOutcome(Guid OrganizationCatalogChangeId, IReadOnlyDictionary<string, long> HeadRevisions, bool Replayed, bool NoChange);

/// <summary>
/// Phase C14b (WP-0 §3.7.2; delta review M6, M7; re-review CM-1, X-1): runs one Authority-anchored catalogue command in the fixed order
/// <list type="number">
/// <item>verify before change (the heads it validates against, with their rows) — a pending command on any of them refuses with
/// <c>CATALOG_POLICY_PENDING</c> (never superseding, C-191);</item>
/// <item>Authority prepare (bodies and the expected revision of every validated head; the Authority checks permissions, the FIELD_OPTION read
/// condition and the cross-head invariants, computes and journals the digests);</item>
/// <item>stage the candidate rows invisibly and verify them against the Authority's candidate digests (a staging failure abandons the
/// command: nothing was ever in force);</item>
/// <item>Authority commit — the only commit point (a refusal abandons; a lost response is decided by reading the command);</item>
/// <item>business switch: make the staged rows current and write the untrusted finalize marker in one transaction, verifying the switched
/// rows against the committed digests first (a mismatch blocks: RecoveryBlocked);</item>
/// <item>Authority finalize (a failure here is left to the recovery reconciler, which finalizes from the switched rows, CM-1).</item>
/// </list>
/// A committed change is never undone; nothing is ever inferred from BusinessDb after the commit point.
/// </summary>
public sealed class CatalogueCommandExecutor(
    IOrganizationCatalogAuthority authority,
    IOrganizationCatalogueStore store,
    OrganizationCatalogStateProvider stateProvider,
    TimeProvider clock)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>The idempotency digest stored with the change: the caller, organization, key and canonical request are bound together.</summary>
    public static string IdempotencyDigest(Guid organizationId, Guid userId, string idempotencyKey, string requestDigest) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\u001f", "catalog-command/v1", organizationId.ToString("N"), userId.ToString("N"), idempotencyKey, requestDigest))));

    /// <summary>SHA-256 of a canonical JSON rendering of the request (record properties in declaration order).</summary>
    public static string RequestDigest(object request) => Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(request, Json)));

    public async Task<CatalogueCommandOutcome> ExecuteAsync(
        RequestContext context,
        string idempotencyKey,
        string requestDigest,
        IReadOnlyCollection<string> headsToRead,
        Func<OrganizationCatalogState, Guid, Task<CatalogueCommandPlan?>> buildPlan,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(buildPlan);
        if (string.IsNullOrWhiteSpace(idempotencyKey) || idempotencyKey.Length > 200)
        {
            throw new BusinessException("INVALID_REQUEST", 422, "an Idempotency-Key of 1..200 characters is required") { Reason = ErrorReason.Of("IDEMPOTENCY_KEY_INVALID") };
        }

        var user = context.ToDelegatedUser();
        var idempotency = IdempotencyDigest(context.OrganizationId, context.LocalUserId, idempotencyKey, requestDigest);
        await using (var lookup = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            if (await lookup.FindChangeByIdempotencyAsync(context.OrganizationId, idempotency, cancellationToken).ConfigureAwait(false) is { } earlier)
            {
                return await ReplayAsync(user, context.OrganizationId, earlier, cancellationToken).ConfigureAwait(false);
            }
        }

        // 1. Verify before change.
        var state = await stateProvider.GetStateAsync(user, context.OrganizationId, headsToRead, context.LocalUserId, cancellationToken).ConfigureAwait(false);
        foreach (var key in headsToRead)
        {
            state.RequireVerified(key);
            if (state.HasPendingCommand(key))
            {
                throw CatalogueErrors.PolicyPending(key);
            }
        }

        var changeId = Guid.CreateVersion7();
        var plan = await buildPlan(state, changeId).ConfigureAwait(false);
        if (plan is null || plan.CandidateBodies.Count == 0)
        {
            return new CatalogueCommandOutcome(changeId, headsToRead.ToDictionary(k => k, state.HeadRevision, StringComparer.Ordinal), false, true);
        }

        var validated = plan.ValidatedHeads.Concat(plan.CandidateBodies.Keys).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        foreach (var key in validated)
        {
            state.RequireVerified(key);
            if (state.HasPendingCommand(key))
            {
                throw CatalogueErrors.PolicyPending(key);
            }
        }

        foreach (var (key, expected) in plan.ClientExpectedRevisions)
        {
            if (!CatalogHeadKeys.IsKnown(key) || !state.IsVerified(key) || state.HeadRevision(key) != expected)
            {
                throw CatalogueErrors.HeadRevisionStale();
            }
        }

        // 2. Prepare.
        var expectedRevisions = validated.Select(k => new CatalogPolicyFenceEntry(k, state.HeadRevision(k))).ToList();
        var prepareRequest = new PrepareOrganizationCatalogCommandRequest(context.OrganizationId, changeId, plan.CommandKindName, expectedRevisions,
            [.. plan.CandidateBodies.OrderBy(b => b.Key, StringComparer.Ordinal).Select(b => b.Value)], plan.ReasonText, ReferenceDependencies(plan, state.Reference!));
        AuthorityCatalogCommand prepared;
        try
        {
            prepared = await authority.PrepareCommandAsync(user, prepareRequest, "catalog:" + idempotencyKey, cancellationToken).ConfigureAwait(false);
        }
        catch (AuthorityClientException ex)
        {
            throw CatalogueErrors.FromAuthority(ex, validated.FirstOrDefault());
        }

        foreach (var moved in prepared.MovedHeads)
        {
            var ours = OrganizationCatalogBodyBuilder.TryDigestHex(context.OrganizationId, plan.CandidateBodies[moved.CatalogTypeKey]);
            if (!string.Equals(ours, moved.CandidatePolicyDigestHex, StringComparison.OrdinalIgnoreCase))
            {
                await AbandonQuietlyAsync(user, context.OrganizationId, changeId, "CANDIDATE_DIGEST_DISAGREES", cancellationToken).ConfigureAwait(false);
                throw CatalogueErrors.IntegrityUnverified(moved.CatalogTypeKey);
            }
        }

        // 3. Stage (invisible) and verify against the Authority's candidate digests.
        var now = clock.GetUtcNow();
        var change = new OrganizationCatalogChange
        {
            OrganizationCatalogChangeId = changeId,
            TenantId = context.OrganizationId,
            CatalogChangeKindName = plan.ChangeKindName,
            CandidateHeadEntriesJson = JsonSerializer.Serialize(prepared.MovedHeads.OrderBy(h => h.CatalogTypeKey, StringComparer.Ordinal)
                .Select(h => new { headKey = h.CatalogTypeKey, expectedHeadRevision = h.PreviousHeadRevision, candidateDigestHex = h.CandidatePolicyDigestHex })),
            IdempotencyKeyDigest = idempotency,
            ChangeReasonText = string.IsNullOrWhiteSpace(plan.ReasonText) ? null : plan.ReasonText,
            ChangeStateName = CatalogChangeStates.Staged,
            ChangeStagedOn = now,
            ChangeStagedByUserId = context.LocalUserId,
        };
        try
        {
            await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
            await scope.StageAsync(change, plan.Rows, cancellationToken).ConfigureAwait(false);
            await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not BusinessException)
        {
            await AbandonQuietlyAsync(user, context.OrganizationId, changeId, "STAGING_FAILED", cancellationToken).ConfigureAwait(false);
            throw CatalogueErrors.PolicyPending((prepared.MovedHeads.Count > 0 ? prepared.MovedHeads[0].CatalogTypeKey : "UNKNOWN"));
        }

        if (!await StagedMatchesAsync(context.OrganizationId, changeId, prepared.MovedHeads.ToDictionary(h => h.CatalogTypeKey, h => h.CandidatePolicyDigestHex, StringComparer.Ordinal), state.Reference!, cancellationToken).ConfigureAwait(false))
        {
            await AbandonQuietlyAsync(user, context.OrganizationId, changeId, "STAGED_ROWS_UNVERIFIED", cancellationToken).ConfigureAwait(false);
            await AbandonLocallyAsync(context.OrganizationId, changeId, context.LocalUserId, cancellationToken).ConfigureAwait(false);
            throw CatalogueErrors.IntegrityUnverified(prepared.MovedHeads[0].CatalogTypeKey);
        }

        // 4. Commit — the only commit point.
        AuthorityCatalogCommand committed;
        try
        {
            committed = await authority.CommitCommandAsync(user, context.OrganizationId, changeId, cancellationToken).ConfigureAwait(false);
        }
        catch (AuthorityClientException ex)
        {
            // A refusal abandons the command at the Authority; read it back so a lost response is never guessed.
            var read = await TryGetCommandAsync(user, context.OrganizationId, changeId, cancellationToken).ConfigureAwait(false);
            if (read?.CommandStateName is OrganizationCatalogCommandStates.Committed or OrganizationCatalogCommandStates.Finalized)
            {
                committed = read;
            }
            else
            {
                if (read is null || read.CommandStateName == OrganizationCatalogCommandStates.Prepared)
                {
                    await AbandonQuietlyAsync(user, context.OrganizationId, changeId, "COMMIT_REFUSED", cancellationToken).ConfigureAwait(false);
                }

                await AbandonLocallyAsync(context.OrganizationId, changeId, context.LocalUserId, cancellationToken).ConfigureAwait(false);
                await RecordRefusalAsync(context, plan, ex.ErrorCode, cancellationToken).ConfigureAwait(false);
                var refusal = CatalogueErrors.FromAuthority(ex, (prepared.MovedHeads.Count > 0 ? prepared.MovedHeads[0].CatalogTypeKey : null));
                refusal.Data[RefusalAuditedKey] = true;
                throw refusal;
            }
        }

        // 5. Switch (marker) + audit, verifying the switched rows against the committed digests before the business commit.
        var revisions = committed.MovedHeads.ToDictionary(h => h.CatalogTypeKey, h => h.CandidateHeadRevision, StringComparer.Ordinal);
        var observed = await SwitchAsync(context, change.OrganizationCatalogChangeId, committed, state.Reference!, plan.AuditEntries, cancellationToken).ConfigureAwait(false);
        if (observed is null)
        {
            throw CatalogueErrors.IntegrityUnverified(committed.MovedHeads[0].CatalogTypeKey);
        }

        // 6. Finalize (left to recovery on failure; the change is committed and switched).
        try
        {
            await authority.FinalizeCommandAsync(changeId, new FinalizeOrganizationCatalogCommandRequest(context.OrganizationId, observed, changeId), cancellationToken).ConfigureAwait(false);
        }
        catch (AuthorityClientException)
        {
        }
        catch (HttpRequestException)
        {
        }

        return new CatalogueCommandOutcome(changeId, revisions, false, false);
    }

    /// <summary>
    /// Finalize, abandon, block and mismatch reports are business-workload calls (no delegated user): they record what the business
    /// observed, never a user's decision.
    /// The switch of a committed command: in one business transaction, make its staged rows current, set the marker, add the audit
    /// entries, and verify every moved head's rows against the committed digest before committing. Returns the observed digests, or null
    /// when the rows do not verify (the command is then blocked at the Authority and marked RecoveryBlocked locally).
    /// </summary>
    public async Task<IReadOnlyList<CatalogPolicyDigestEntry>?> SwitchAsync(RequestContext? context, Guid changeId, AuthorityCatalogCommand committed, ReferenceCatalogSnapshot reference, IReadOnlyList<CatalogueAuditEntry> auditEntries, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(committed);
        ArgumentNullException.ThrowIfNull(reference);
        var organizationId = committed.OrganizationId;
        var now = clock.GetUtcNow();
        var observed = new List<CatalogPolicyDigestEntry>();
        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            await scope.SwitchAsync(organizationId, changeId, context?.LocalUserId, now, cancellationToken).ConfigureAwait(false);
            // Flush the switch inside the transaction, then read the rows as readers will see them.
            var rows = await scope.LoadOrganizationRowsAsync(organizationId, cancellationToken).ConfigureAwait(false);
            var ok = true;
            foreach (var head in committed.MovedHeads)
            {
                var digest = OrganizationCatalogBodyBuilder.TryDigestHex(head.CatalogTypeKey, rows, reference);
                observed.Add(new CatalogPolicyDigestEntry(head.CatalogTypeKey, digest ?? string.Empty));
                ok &= string.Equals(digest, head.CandidatePolicyDigestHex, StringComparison.OrdinalIgnoreCase);
            }

            if (ok)
            {
                foreach (var entry in auditEntries)
                {
                    scope.AddAuditEvent(Audit(context, organizationId, entry, "Success", now));
                }

                await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
                return observed;
            }
        }

        // Neither the staged candidate nor the switched rows reproduce the committed digest: RecoveryBlocked (CM-1), never repaired.
        try
        {
            await authority.BlockCommandAsync(changeId, new BlockOrganizationCatalogCommandRequest(organizationId, "SWITCH_UNVERIFIED", observed), cancellationToken).ConfigureAwait(false);
        }
        catch (AuthorityClientException)
        {
        }
        catch (HttpRequestException)
        {
        }

        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            await scope.MarkRecoveryBlockedAsync(organizationId, changeId, now, cancellationToken).ConfigureAwait(false);
            await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        }

        return null;
    }

    /// <summary>
    /// Review m-12: the global (verified reference) dependency edges touching the list items of a LIST_DEPENDENCY candidate, so the
    /// Authority's cycle check spans organization and global edges. Null for commands that do not move LIST_DEPENDENCY.
    /// </summary>
    public static IReadOnlyList<ReferenceListDependency>? ReferenceDependencies(CatalogueCommandPlan plan, ReferenceCatalogSnapshot reference)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(reference);
        if (!plan.CandidateBodies.TryGetValue(CatalogHeadKeys.ListDependency, out var body))
        {
            return null;
        }

        var items = (body.ListDependencies ?? []).SelectMany(d => new[] { d.ParentOptionListItemId, d.ChildOptionListItemId }).ToHashSet();
        var lists = items.Select(i => reference.GlobalListItemsById.TryGetValue(i, out var g) ? g.OptionListId : (Guid?)null).OfType<Guid>().ToHashSet();
        return [.. reference.GlobalDependencies
            .Where(d => items.Contains(d.ParentOptionListItemId) || items.Contains(d.ChildOptionListItemId)
                || (reference.GlobalListItemsById.TryGetValue(d.ParentOptionListItemId, out var p) && lists.Contains(p.OptionListId))
                || (reference.GlobalListItemsById.TryGetValue(d.ChildOptionListItemId, out var c) && lists.Contains(c.OptionListId)))
            .Select(d => new ReferenceListDependency(d.ParentOptionListItemId, d.ChildOptionListItemId))];
    }

    /// <summary>The rows that would be current if the change were switched (Effective rows it does not retire, plus its staged rows).</summary>
    public static OrganizationCatalogRows ComposeAsIfSwitched(OrganizationCatalogRows current, OrganizationCatalogChangeRows change)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(change);
        var id = change.Change.OrganizationCatalogChangeId;
        var setting = current.Setting;
        if (change.SettingCandidate is { } candidate)
        {
            setting = new OrganizationSetting
            {
                OrganizationSettingId = setting?.OrganizationSettingId ?? Guid.Empty,
                TenantId = current.OrganizationId,
                DefaultCountryCode = candidate.DefaultCountryCode,
                DefaultRegionId = candidate.DefaultRegionId,
                DefaultIanaTimeZoneId = candidate.DefaultIanaTimeZoneId,
                DefaultLanguageCode = candidate.DefaultLanguageCode,
                DefaultDateFormatPresetKey = candidate.DefaultDateFormatPresetKey,
                DefaultNumberFormatPresetKey = candidate.DefaultNumberFormatPresetKey,
            };
        }

        return current with
        {
            Policies = [.. current.Policies.Where(p => p.RetiredByOrganizationCatalogChangeId != id), .. change.StagedPolicies],
            ListConfigurations = [.. current.ListConfigurations.Where(c => c.RetiredByOrganizationCatalogChangeId != id), .. change.StagedListConfigurations],
            Dependencies = [.. current.Dependencies.Where(d => d.RetiredByOrganizationCatalogChangeId != id), .. change.StagedDependencies],
            Affinities = [.. current.Affinities.Where(a => a.RetiredByOrganizationCatalogChangeId != id), .. change.StagedAffinities],
            Setting = setting,
        };
    }

    private async Task<bool> StagedMatchesAsync(Guid organizationId, Guid changeId, IReadOnlyDictionary<string, string> candidateDigests, ReferenceCatalogSnapshot reference, CancellationToken cancellationToken)
    {
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var changeRows = await scope.LoadChangeRowsAsync(organizationId, changeId, cancellationToken).ConfigureAwait(false);
        if (changeRows is null)
        {
            return false;
        }

        var rows = await scope.LoadOrganizationRowsAsync(organizationId, cancellationToken).ConfigureAwait(false);
        var withFieldOptions = await EnsureFieldOptionsAsync(rows, changeRows, cancellationToken).ConfigureAwait(false);
        var composed = ComposeAsIfSwitched(withFieldOptions, changeRows);
        return candidateDigests.All(d => string.Equals(OrganizationCatalogBodyBuilder.TryDigestHex(d.Key, composed, reference), d.Value, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>FIELD_OPTION bodies need each staged option's form; load the facts of staged field options the current rows do not hold.</summary>
    public async Task<OrganizationCatalogRows> EnsureFieldOptionsAsync(OrganizationCatalogRows rows, OrganizationCatalogChangeRows change, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(change);
        var missing = change.StagedPolicies.Where(p => p.FieldOptionId is { } id && !rows.PolicyFieldOptions.ContainsKey(id)).Select(p => p.FieldOptionId!.Value).ToList();
        if (missing.Count == 0)
        {
            return rows;
        }

        var facts = await store.FindFieldOptionsAsync(rows.OrganizationId, missing, cancellationToken).ConfigureAwait(false);
        return rows with { PolicyFieldOptions = rows.PolicyFieldOptions.Concat(facts.Where(f => !rows.PolicyFieldOptions.ContainsKey(f.Key))).ToDictionary(f => f.Key, f => f.Value) };
    }

    private async Task<CatalogueCommandOutcome> ReplayAsync(DelegatedUserContext user, Guid organizationId, OrganizationCatalogChange earlier, CancellationToken cancellationToken)
    {
        var command = await TryGetCommandAsync(user, organizationId, earlier.OrganizationCatalogChangeId, cancellationToken).ConfigureAwait(false);
        if (earlier.ChangeStateName == CatalogChangeStates.Registered && command is not null)
        {
            return new CatalogueCommandOutcome(earlier.OrganizationCatalogChangeId, command.MovedHeads.ToDictionary(h => h.CatalogTypeKey, h => h.CandidateHeadRevision, StringComparer.Ordinal), true, false);
        }

        // Still in progress (or interrupted and awaiting the recovery reconciler) or abandoned: the request did not take effect under this key.
        throw earlier.ChangeStateName == CatalogChangeStates.Staged
            ? CatalogueErrors.PolicyPending("UNKNOWN")
            : CatalogueErrors.PolicyChanged();
    }

    private async Task<AuthorityCatalogCommand?> TryGetCommandAsync(DelegatedUserContext? user, Guid organizationId, Guid commandId, CancellationToken cancellationToken)
    {
        try
        {
            return await authority.GetCommandAsync(user, organizationId, commandId, cancellationToken).ConfigureAwait(false);
        }
        catch (AuthorityClientException)
        {
            return null;
        }
        catch (HttpRequestException)
        {
            return null;
        }
    }

    private async Task AbandonQuietlyAsync(DelegatedUserContext? user, Guid organizationId, Guid commandId, string reasonCode, CancellationToken cancellationToken)
    {
        try
        {
            await authority.AbandonCommandAsync(commandId, new AbandonOrganizationCatalogCommandRequest(organizationId, reasonCode), cancellationToken).ConfigureAwait(false);
        }
        catch (AuthorityClientException)
        {
        }
        catch (HttpRequestException)
        {
        }
    }

    private async Task AbandonLocallyAsync(Guid organizationId, Guid changeId, Guid? userId, CancellationToken cancellationToken)
    {
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        await scope.AbandonAsync(organizationId, changeId, userId, clock.GetUtcNow(), cancellationToken).ConfigureAwait(false);
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Marks a refusal that is already audited (no second refusal event).</summary>
    public const string RefusalAuditedKey = "CatalogueRefusalAudited";

    /// <summary>
    /// Register #47 / AC-C14b-10: every refusal of a catalogue command — the business permission pre-check (403), request and rule
    /// validation (422), revision and pending conflicts (409/412/428) — is audited as a refusal outcome of the command's action with codes
    /// only (no values, labels or reason text). Server failures (5xx: integrity, outages) are not refusals; they raise incidents instead.
    /// </summary>
    public async Task<T> AuditRefusalsAsync<T>(RequestContext context, string auditAction, Func<Task<T>> body)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(body);
        try
        {
            return await body().ConfigureAwait(false);
        }
        catch (BusinessException ex) when (ex.HttpStatusCode is >= 400 and < 500 && !ex.Data.Contains(RefusalAuditedKey))
        {
            ex.Data[RefusalAuditedKey] = true;
            await using (var scope = await store.BeginScopeAsync(CancellationToken.None).ConfigureAwait(false))
            {
                scope.AddAuditEvent(Audit(context, context.OrganizationId, new CatalogueAuditEntry(auditAction, "organization catalogue change refused", new { refusalCode = ex.ErrorCode, refusalReasonCode = ex.Reason?.ReasonCode, httpStatus = ex.HttpStatusCode }), "Denied", clock.GetUtcNow()));
                await scope.CommitAsync(CancellationToken.None).ConfigureAwait(false);
            }

            throw;
        }
    }

    /// <summary>Refused changes are audited as refusal outcomes (register #47), with codes and counts only.</summary>
    public async Task RecordRefusalAsync(RequestContext context, CatalogueCommandPlan plan, string refusalCode, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var now = clock.GetUtcNow();
        foreach (var entry in plan.AuditEntries.Take(1))
        {
            scope.AddAuditEvent(Audit(context, context.OrganizationId, entry with { Metadata = new { refusalCode, request = entry.Metadata } }, "Denied", now));
        }

        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    private static AuditEvent Audit(RequestContext? context, Guid organizationId, CatalogueAuditEntry entry, string outcome, DateTimeOffset now) => new()
    {
        AuditEventId = Guid.CreateVersion7(),
        TenantId = organizationId,
        EventOccurredOn = now,
        EventCategory = "Organization",
        EventAction = entry.EventAction,
        EventOutcome = outcome,
        ActorUserId = context?.LocalUserId,
        ActorType = context is null ? "Service" : "User",
        TargetEntityType = entry.TargetEntityType ?? "organization_catalog",
        TargetEntityId = entry.TargetEntityId,
        CorrelationIdentifier = context?.CorrelationId ?? Guid.CreateVersion7(),
        EventDescription = entry.Description.Length > 500 ? entry.Description[..500] : entry.Description,
        EventMetadataJson = JsonSerializer.Serialize(entry.Metadata, Json),
        EventSchemaVersion = 1,
    };
}
