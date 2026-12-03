using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Features.Organizations.Catalogues.Ports;
using EnterpriseForms.Application.Features.Organizations.Catalogues.Reference;
using EnterpriseForms.Application.Features.Organizations.Catalogues.State;
using EnterpriseForms.Application.Features.SecurityOperations.Incidents;
using EnterpriseForms.Domain.Features.Audit;
using EnterpriseForms.Domain.Features.Organizations;
using EnterpriseForms.Domain.Features.SecurityOperations;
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
    ISecurityIncidentRecorder incidents,
    TimeProvider clock)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>The detection source of the PD-1 store-failure incidents (nonsensitive codes only).</summary>
    public const string StoreFailureDetectionSource = "CatalogueCommandStore";

    /// <summary>PD-1 incident code prefix: staging a change failed with an unexpected (deterministic) store error; nothing took effect.</summary>
    public const string StagingFailedCode = "CATALOG_STAGING_FAILED";

    /// <summary>PD-1 incident code prefix: switching a committed change failed with an unexpected store error; recovery retries, then blocks.</summary>
    public const string SwitchFailedCode = "CATALOG_SWITCH_FAILED";

    /// <summary>
    /// PD-1: records a nonsensitive incident (organization, head key, exception type; never values, constraint details or messages) for an
    /// unexpected store failure. The recorder never throws.
    /// </summary>
    public Task RecordStoreFailureAsync(Guid organizationId, Guid? observerUserId, string code, string headKey, Exception exception, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return incidents.RecordAsync(new SecurityIncidentObservation(organizationId, observerUserId, Guid.CreateVersion7(), SecurityIncidentTypes.OperationalVerificationFailure, null,
            StoreFailureDetectionSource, SecurityIncidentClassifier.SanitizeCode($"{code}:{headKey}:{exception.GetType().Name}")), cancellationToken);
    }

    /// <summary>The idempotency digest stored with the change: the caller, organization, key and canonical request are bound together.</summary>
    public static string IdempotencyDigest(Guid organizationId, Guid userId, string idempotencyKey, string requestDigest) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\u001f", "catalog-command/v1", organizationId.ToString("N"), userId.ToString("N"), idempotencyKey, requestDigest))));

    /// <summary>SHA-256 of a canonical JSON rendering of the request (record properties in declaration order).</summary>
    public static string RequestDigest(object request) => Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(request, Json)));

    /// <summary>
    /// How many attempts one (caller, key, request) may make. An attempt ends Registered (replayed forever), Staged (outcome being resolved)
    /// or Abandoned (it never took effect; the next identical request is the next attempt). Beyond the bound the key is exhausted.
    /// </summary>
    public const int MaximumAttemptsPerKey = 16;

    /// <summary>
    /// Review M-1 (ADR-PB-006): the idempotency digest of one attempt. Attempt 0 is the request's own digest; a later attempt (made only after
    /// every earlier attempt was Abandoned, i.e. had no effect) binds its ordinal so its change and command ids differ.
    /// </summary>
    public static string AttemptDigest(string idempotencyDigest, int attempt) => attempt == 0
        ? idempotencyDigest
        : Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\u001f", "catalog-attempt/v1", idempotencyDigest, attempt.ToString(System.Globalization.CultureInfo.InvariantCulture)))));

    /// <summary>
    /// Review M-1: the change (= Authority command) id of one attempt, derived from its attempt digest so that a retry after a lost Prepare
    /// response sends a byte-identical Prepare request and the Authority replays it instead of refusing IDEMPOTENCY_CONFLICT. A deterministic
    /// name-based id (UUID version 8, the CreateFormDefinition precedent), never mistaken for an issued v7 id.
    /// </summary>
    public static Guid ChangeId(string attemptDigest) => DeterministicId("catalog-change/v1", attemptDigest);

    /// <summary>
    /// Review M-1: the deterministic id of a row a command stages (list configurations, dependencies and affinities carry their row id in the
    /// canonical body, so it must be identical on a retry). <paramref name="discriminator"/> names the row inside the change.
    /// </summary>
    public static Guid StagedRowId(Guid changeId, string table, string discriminator) => DeterministicId("catalog-row/v1", string.Join("\u001f", changeId.ToString("N"), table, discriminator));

    /// <summary>
    /// The Authority idempotency key of one attempt: bound to the caller's key (not to the request), so the same key with a different request
    /// is refused IDEMPOTENCY_CONFLICT by the Authority (non-retryable 409); the same request after an abandoned attempt is a new attempt.
    /// Hashed so any business key of 1..200 characters fits the Authority's 8..128.
    /// </summary>
    public static string AuthorityIdempotencyKey(Guid organizationId, Guid userId, string idempotencyKey, int attempt) =>
        "catalog:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\u001f", "catalog-key/v1", organizationId.ToString("N"), userId.ToString("N"), idempotencyKey))))[..48]
        + ":" + attempt.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static Guid DeterministicId(string purpose, string material)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(purpose + "\u001f" + material));
        hash[6] = (byte)((hash[6] & 0x0F) | 0x80);
        hash[8] = (byte)((hash[8] & 0x3F) | 0x80);
        return new Guid(hash.AsSpan(0, 16), bigEndian: true);
    }

    /// <summary>
    /// Review M-1 semantics of <paramref name="idempotencyKey"/>:
    /// <list type="bullet">
    /// <item>same key, same request, earlier attempt Registered → the earlier outcome is replayed;</item>
    /// <item>same key, same request, earlier attempt still Staged (its outcome is being resolved) → 409 <c>CATALOG_POLICY_PENDING</c>;</item>
    /// <item>same key, same request, every earlier attempt Abandoned (no effect) → a new attempt with its own deterministic ids;</item>
    /// <item>same key, same request, the Prepare response was lost → the identical Prepare is replayed by the Authority;</item>
    /// <item>same key, different request → the Authority refuses IDEMPOTENCY_CONFLICT → non-retryable 409 <c>IDEMPOTENCY_CONFLICT</c>.</item>
    /// </list>
    /// </summary>
    public Task<CatalogueCommandOutcome> ExecuteAsync(
        RequestContext context,
        string idempotencyKey,
        string requestDigest,
        IReadOnlyCollection<string> headsToRead,
        Func<OrganizationCatalogState, Guid, Task<CatalogueCommandPlan?>> buildPlan,
        CancellationToken cancellationToken) =>
        ExecuteCoreAsync(context, idempotencyKey, requestDigest, headsToRead, buildPlan, 0, cancellationToken);

    private async Task<CatalogueCommandOutcome> ExecuteCoreAsync(
        RequestContext context,
        string idempotencyKey,
        string requestDigest,
        IReadOnlyCollection<string> headsToRead,
        Func<OrganizationCatalogState, Guid, Task<CatalogueCommandPlan?>> buildPlan,
        int depth,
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
        var attempt = 0;
        string attemptDigest;
        await using (var lookup = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            for (; ; attempt++)
            {
                if (attempt >= MaximumAttemptsPerKey)
                {
                    throw IdempotencyExhausted();
                }

                attemptDigest = AttemptDigest(idempotency, attempt);
                var earlier = await lookup.FindChangeByIdempotencyAsync(context.OrganizationId, attemptDigest, cancellationToken).ConfigureAwait(false);
                if (earlier is null)
                {
                    break;
                }

                if (earlier.ChangeStateName != CatalogChangeStates.Abandoned)
                {
                    return await ReplayAsync(user, context.OrganizationId, earlier, cancellationToken).ConfigureAwait(false);
                }
            }
        }

        var changeId = ChangeId(attemptDigest);

        // 1. Verify before change. A pending command is refused (never superseded) unless it is this attempt's own Prepared command (a retry
        // after a lost Prepare response).
        var state = await stateProvider.GetStateAsync(user, context.OrganizationId, headsToRead, context.LocalUserId, cancellationToken).ConfigureAwait(false);
        foreach (var key in headsToRead)
        {
            state.RequireVerified(key);
            RequireNotPending(state, key, changeId);
        }

        var plan = await buildPlan(state, changeId).ConfigureAwait(false);
        if (plan is null || plan.CandidateBodies.Count == 0)
        {
            return new CatalogueCommandOutcome(changeId, headsToRead.ToDictionary(k => k, state.HeadRevision, StringComparer.Ordinal), false, true);
        }

        var validated = plan.ValidatedHeads.Concat(plan.CandidateBodies.Keys).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        foreach (var key in validated)
        {
            state.RequireVerified(key);
            RequireNotPending(state, key, changeId);
        }

        // Security review m-5: the client states the revision it saw of EVERY head the command moves (lost-update protection); the Authority's
        // multi-head CAS additionally uses the server-verified revision of every validated head.
        if (plan.CandidateBodies.Keys.Any(k => !plan.ClientExpectedRevisions.ContainsKey(k)))
        {
            throw new BusinessException("PRECONDITION_REQUIRED", 428, "the expected revision of every changed catalogue head is required");
        }

        foreach (var (key, expected) in plan.ClientExpectedRevisions)
        {
            if (!CatalogHeadKeys.IsKnown(key) || !state.IsVerified(key) || state.HeadRevision(key) != expected)
            {
                throw CatalogueErrors.HeadRevisionStale();
            }
        }

        // 2. Prepare (deterministic command id and Authority key: a retry after a lost response is replayed by the Authority).
        var expectedRevisions = validated.Select(k => new CatalogPolicyFenceEntry(k, state.HeadRevision(k))).ToList();
        var prepareRequest = new PrepareOrganizationCatalogCommandRequest(context.OrganizationId, changeId, plan.CommandKindName, expectedRevisions,
            [.. plan.CandidateBodies.OrderBy(b => b.Key, StringComparer.Ordinal).Select(b => b.Value)], plan.ReasonText, ReferenceDependencies(plan, state.Reference!));
        AuthorityCatalogCommand prepared;
        try
        {
            prepared = await authority.PrepareCommandAsync(user, prepareRequest, AuthorityIdempotencyKey(context.OrganizationId, context.LocalUserId, idempotencyKey, attempt), cancellationToken).ConfigureAwait(false);
        }
        catch (AuthorityClientException ex)
        {
            throw CatalogueErrors.FromAuthority(ex, validated.FirstOrDefault());
        }
        catch (HttpRequestException)
        {
            throw CatalogueErrors.AuthorityUnavailable();
        }

        switch (prepared.CommandStateName)
        {
            case OrganizationCatalogCommandStates.Prepared:
                break;
            case OrganizationCatalogCommandStates.Abandoned when depth == 0:
                // A replayed attempt that expired or was abandoned before it was staged: record it (no effect) and run the next attempt. Review
                // m-A: an identical concurrent request may have recorded the same attempt first (same id); that record is equally good.
                await RecordAbandonedAttemptAsync(context, plan, changeId, attemptDigest, cancellationToken).ConfigureAwait(false);
                return await ExecuteCoreAsync(context, idempotencyKey, requestDigest, headsToRead, buildPlan, depth + 1, cancellationToken).ConfigureAwait(false);
            case OrganizationCatalogCommandStates.Abandoned:
                throw CatalogueErrors.PolicyChanged();
            default:
                // Committed / Finalized / RecoveryBlocked without a business change record: only recovery decides (never guessed here).
                throw CatalogueErrors.PolicyPending(prepared.MovedHeads.Count > 0 ? prepared.MovedHeads[0].CatalogTypeKey : "UNKNOWN");
        }

        foreach (var moved in prepared.MovedHeads)
        {
            var ours = plan.CandidateBodies.TryGetValue(moved.CatalogTypeKey, out var body) ? OrganizationCatalogBodyBuilder.TryDigestHex(context.OrganizationId, body) : null;
            if (!string.Equals(ours, moved.CandidatePolicyDigestHex, StringComparison.OrdinalIgnoreCase))
            {
                await TryAbandonAsync(context.OrganizationId, changeId, "CANDIDATE_DIGEST_DISAGREES", cancellationToken).ConfigureAwait(false);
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
            IdempotencyKeyDigest = attemptDigest,
            ChangeReasonText = string.IsNullOrWhiteSpace(plan.ReasonText) ? null : plan.ReasonText,
            ChangeStateName = CatalogChangeStates.Staged,
            ChangeStagedOn = now,
            ChangeStagedByUserId = context.LocalUserId,
            SuccessAuditEntriesJson = SuccessAuditEnvelope(context, plan.AuditEntries),
        };
        try
        {
            await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
            await scope.StageAsync(change, plan.Rows, cancellationToken).ConfigureAwait(false);
            await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (CatalogueStoreRetryableException ex)
        {
            // Review m-A: an identical request with the same deterministic change id staged first (its insert won; ours waited on it and then
            // conflicted): that is the winner of the same attempt, never a failure to abandon.
            if (await ConcurrentIdenticalAttemptAsync(user, context.OrganizationId, changeId, attemptDigest, cancellationToken).ConfigureAwait(false) is { } concurrent)
            {
                return concurrent;
            }

            // Nothing was staged (the transaction failed). The Prepared command never took effect: abandon it (best effort; an identical retry
            // replays it while it is unexpired, and an orphan expires at the Authority). PD-1: only a genuine conflict (a concurrent writer, a
            // row held by another pending change) is CATALOG_POLICY_PENDING; a transient store failure is STORE_UNAVAILABLE.
            await TryAbandonAsync(context.OrganizationId, changeId, "STAGING_FAILED", cancellationToken).ConfigureAwait(false);
            throw ex.IsConflict ? CatalogueErrors.PolicyPending(FirstMoved(prepared)) : CatalogueErrors.StoreUnavailable();
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not BusinessException)
        {
            // Review m-A: a primary-key or idempotency-digest collision with an identical concurrent request (same caller, key and request, so
            // the same deterministic change and command id) is an idempotent replay of that winner: never abandon its command, never an incident.
            if (await ConcurrentIdenticalAttemptAsync(user, context.OrganizationId, changeId, attemptDigest, cancellationToken).ConfigureAwait(false) is { } concurrent)
            {
                return concurrent;
            }

            // PD-1: an unexpected (deterministic) store failure is a server failure with a nonsensitive incident, never a pending change
            // (which hid the cause and told the client to retry forever). Nothing took effect: the Prepared command is abandoned.
            await TryAbandonAsync(context.OrganizationId, changeId, "STAGING_FAILED", cancellationToken).ConfigureAwait(false);
            await RecordStoreFailureAsync(context.OrganizationId, context.LocalUserId, StagingFailedCode, FirstMoved(prepared), ex, CancellationToken.None).ConfigureAwait(false);
            throw CatalogueErrors.StoreFailure();
        }

        if (!await StagedMatchesAsync(context.OrganizationId, changeId, prepared.MovedHeads.ToDictionary(h => h.CatalogTypeKey, h => h.CandidatePolicyDigestHex, StringComparer.Ordinal), state.Reference!, cancellationToken).ConfigureAwait(false))
        {
            // Before the commit point: abandoned at the Authority first; the local change is abandoned only when the Authority confirms
            // (otherwise it stays Staged and the recovery reconciler abandons it from the Authority's command state).
            if ((await TryAbandonAsync(context.OrganizationId, changeId, "STAGED_ROWS_UNVERIFIED", cancellationToken).ConfigureAwait(false))?.CommandStateName == OrganizationCatalogCommandStates.Abandoned)
            {
                await AbandonLocallyAsync(context.OrganizationId, changeId, context.LocalUserId, cancellationToken).ConfigureAwait(false);
            }

            throw CatalogueErrors.IntegrityUnverified(prepared.MovedHeads[0].CatalogTypeKey);
        }

        // 4. Commit — the only commit point. Review B-2: an unknown outcome is NEVER resolved by abandoning locally.
        var committed = await CommitAsync(context, user, plan, changeId, prepared, cancellationToken).ConfigureAwait(false);

        // 5. Switch (marker) + audit, verifying the switched rows against the committed digests before the business commit.
        var revisions = committed.MovedHeads.ToDictionary(h => h.CatalogTypeKey, h => h.CandidateHeadRevision, StringComparer.Ordinal);
        IReadOnlyList<CatalogPolicyDigestEntry>? observed;
        try
        {
            observed = await SwitchAsync(context, change.OrganizationCatalogChangeId, committed, state.Reference!, plan.AuditEntries, cancellationToken).ConfigureAwait(false);
        }
        catch (CatalogueStoreRetryableException)
        {
            // Review minor 11: the worker switched the same committed change concurrently (repeatable-read conflict) or the store was briefly
            // unavailable: the change is committed; recovery (or that concurrent switch) completes it — it genuinely is still being applied.
            // Retryable; the identical request then replays. Not a refusal (the change took effect): never audited as Denied.
            var pending = CatalogueErrors.PolicyPending(committed.MovedHeads[0].CatalogTypeKey);
            pending.Data[RefusalAuditedKey] = true;
            throw pending;
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not BusinessException)
        {
            // PD-1: an unexpected store failure of the switch (for example a constraint violation) is a server failure with a nonsensitive
            // incident — never CATALOG_POLICY_PENDING, which hid the cause while the head stayed wedged. The change is committed at the
            // Authority and stays Staged locally: the recovery reconciler retries the switch a bounded number of times and then blocks it
            // (RecoveryBlocked, reason SWITCH_FAILED), so it is never silently wedged.
            await RecordStoreFailureAsync(context.OrganizationId, context.LocalUserId, SwitchFailedCode, committed.MovedHeads[0].CatalogTypeKey, ex, CancellationToken.None).ConfigureAwait(false);
            var failure = CatalogueErrors.StoreFailure();
            failure.Data[RefusalAuditedKey] = true;
            throw failure;
        }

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
    /// Step 4 (review B-2). The commit's outcome is decided only by the Authority:
    /// <list type="bullet">
    /// <item>Committed / Finalized (read back after a lost response) → continue with the switch;</item>
    /// <item>Abandoned (the Authority refused and abandoned it) → abandon locally, audit the refusal, refuse;</item>
    /// <item>still Prepared → ask the Authority to abandon it: only a confirmed Abandoned abandons locally (a commit that raced the abandon
    /// is followed instead);</item>
    /// <item>anything else (the command cannot be read) → the outcome is unknown: the change stays Staged, the caller gets a retryable 503
    /// and the recovery reconciler resolves it from the Authority's command state.</item>
    /// </list>
    /// </summary>
    private async Task<AuthorityCatalogCommand> CommitAsync(RequestContext context, DelegatedUserContext user, CatalogueCommandPlan plan, Guid changeId, AuthorityCatalogCommand prepared, CancellationToken cancellationToken)
    {
        AuthorityClientException? refusal;
        try
        {
            return await authority.CommitCommandAsync(user, context.OrganizationId, changeId, cancellationToken).ConfigureAwait(false);
        }
        catch (AuthorityClientException ex)
        {
            refusal = ex;
        }
        catch (HttpRequestException)
        {
            refusal = null;
        }

        var read = await TryGetCommandAsync(user, context.OrganizationId, changeId, cancellationToken).ConfigureAwait(false);
        if (read?.CommandStateName == OrganizationCatalogCommandStates.Prepared)
        {
            read = await TryAbandonAsync(context.OrganizationId, changeId, "COMMIT_NOT_COMPLETED", cancellationToken).ConfigureAwait(false)
                   ?? await TryGetCommandAsync(user, context.OrganizationId, changeId, cancellationToken).ConfigureAwait(false);
        }

        switch (read?.CommandStateName)
        {
            case OrganizationCatalogCommandStates.Committed or OrganizationCatalogCommandStates.Finalized:
                return read;
            case OrganizationCatalogCommandStates.Abandoned:
                await AbandonLocallyAsync(context.OrganizationId, changeId, context.LocalUserId, cancellationToken).ConfigureAwait(false);
                var refused = refusal is not null && !IsTransportFailure(refusal)
                    ? CatalogueErrors.FromAuthority(refusal, prepared.MovedHeads.Count > 0 ? prepared.MovedHeads[0].CatalogTypeKey : null)
                    : CatalogueErrors.PolicyChanged();
                await RecordRefusalAsync(context, plan, refused.ErrorCode, cancellationToken).ConfigureAwait(false);
                refused.Data[RefusalAuditedKey] = true;
                throw refused;
            default:
                // Unknown outcome: never abandon locally (the Authority may have committed). Retryable; recovery decides.
                throw CatalogueErrors.CommitOutcomeUnknown();
        }
    }

    /// <summary>Review m-A: how long a request that lost a staging race to an identical concurrent request waits for that winner's outcome.</summary>
    public static readonly TimeSpan ConcurrentAttemptPollInterval = TimeSpan.FromMilliseconds(200);

    /// <summary>Review m-A: the bound of that wait (polls); a winner still being resolved afterwards is answered as pending (retryable).</summary>
    public const int ConcurrentAttemptPolls = 5;

    /// <summary>
    /// Review m-A: after a staging failure, decides whether it was a collision with an identical concurrent request — a change record with
    /// this attempt's deterministic id and digest now exists (the same caller, key and request staged first). Then this request is an
    /// idempotent replay of that winner: it waits (bounded) for the winner's outcome and returns it — the winner's outcome replayed when it is
    /// Registered, a retryable 409 <c>CATALOG_POLICY_PENDING</c> while it is still being resolved, <c>CATALOG_POLICY_CHANGED</c> when it
    /// took no effect (the next identical request is the next attempt). It never abandons the winner's command and never records an incident.
    /// Null when no such record exists (a genuine failure of this request), or when the store cannot be read (the caller's handling stands).
    /// </summary>
    private async Task<CatalogueCommandOutcome?> ConcurrentIdenticalAttemptAsync(DelegatedUserContext user, Guid organizationId, Guid changeId, string attemptDigest, CancellationToken cancellationToken)
    {
        for (var poll = 0; ; poll++)
        {
            var winner = await FindChangeOrNullAsync(organizationId, changeId, cancellationToken).ConfigureAwait(false);
            if (winner is null || !string.Equals(winner.IdempotencyKeyDigest, attemptDigest, StringComparison.Ordinal))
            {
                return null;
            }

            if (winner.ChangeStateName != CatalogChangeStates.Staged || poll >= ConcurrentAttemptPolls)
            {
                BusinessException answer;
                switch (winner.ChangeStateName)
                {
                    case CatalogChangeStates.Registered:
                        return await ReplayAsync(user, organizationId, winner, cancellationToken).ConfigureAwait(false);
                    case CatalogChangeStates.Abandoned:
                        answer = CatalogueErrors.PolicyChanged();
                        break;
                    case CatalogChangeStates.Staged:
                        answer = CatalogueErrors.PolicyPending("UNKNOWN");
                        break;
                    default:
                        answer = CatalogueErrors.IntegrityUnverified("UNKNOWN");
                        break;
                }

                // The winner's request audits the command's outcome; this replay of it is not a second refusal.
                answer.Data[RefusalAuditedKey] = true;
                throw answer;
            }

            await Task.Delay(ConcurrentAttemptPollInterval, clock, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Reads a change record in a fresh snapshot; null when it does not exist or the store cannot be read.</summary>
    private async Task<OrganizationCatalogChange?> FindChangeOrNullAsync(Guid organizationId, Guid changeId, CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
            return await scope.FindChangeAsync(organizationId, changeId, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null;
        }
    }

    private static string FirstMoved(AuthorityCatalogCommand command) => command.MovedHeads.Count > 0 ? command.MovedHeads[0].CatalogTypeKey : "UNKNOWN";

    private static bool IsTransportFailure(AuthorityClientException exception) =>
        exception.HttpStatusCode is 0 or 408 or >= 500 || exception.ErrorCode is "AUTHORITY_UNAVAILABLE";

    private static void RequireNotPending(OrganizationCatalogState state, string key, Guid changeId)
    {
        if (state.HasPendingCommand(key) && state.PendingCommandId(key) != changeId)
        {
            throw CatalogueErrors.PolicyPending(key);
        }
    }

    private static BusinessException IdempotencyExhausted() =>
        new("IDEMPOTENCY_CONFLICT", 409, "this idempotency key cannot be used for further attempts; use a new key");

    /// <summary>
    /// Records an attempt the Authority reports Abandoned before anything was staged (no rows, no effect). Review m-A: when an identical
    /// concurrent request recorded the same attempt first (a primary-key collision on the same deterministic id), its record stands.
    /// </summary>
    private async Task RecordAbandonedAttemptAsync(RequestContext context, CatalogueCommandPlan plan, Guid changeId, string attemptDigest, CancellationToken cancellationToken)
    {
        try
        {
            await RecordAbandonedAttemptCoreAsync(context, plan, changeId, attemptDigest, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not BusinessException)
        {
            if (await FindChangeOrNullAsync(context.OrganizationId, changeId, cancellationToken).ConfigureAwait(false) is not { } recorded
                || !string.Equals(recorded.IdempotencyKeyDigest, attemptDigest, StringComparison.Ordinal))
            {
                throw;
            }
        }
    }

    private async Task RecordAbandonedAttemptCoreAsync(RequestContext context, CatalogueCommandPlan plan, Guid changeId, string attemptDigest, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        await scope.StageAsync(new OrganizationCatalogChange
        {
            OrganizationCatalogChangeId = changeId,
            TenantId = context.OrganizationId,
            CatalogChangeKindName = plan.ChangeKindName,
            CandidateHeadEntriesJson = JsonSerializer.Serialize(plan.CandidateBodies.Keys.Order(StringComparer.Ordinal).Select(k => new { headKey = k, expectedHeadRevision = 0L, candidateDigestHex = string.Empty })),
            IdempotencyKeyDigest = attemptDigest,
            ChangeStateName = CatalogChangeStates.Staged,
            ChangeStagedOn = now,
            ChangeStagedByUserId = context.LocalUserId,
        }, new OrganizationCatalogStagedRows([], [], [], [], null, [], [], [], []), cancellationToken).ConfigureAwait(false);
        await scope.FlushAsync(cancellationToken).ConfigureAwait(false);
        await scope.AbandonAsync(context.OrganizationId, changeId, context.LocalUserId, now, cancellationToken).ConfigureAwait(false);
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Finalize, abandon, block and mismatch reports are business-workload calls (no delegated user): they record what the business
    /// observed, never a user's decision.
    /// The switch of a committed command: in one business transaction, make its staged rows current, set the marker, add the audit
    /// entries, and verify every moved head's rows against the committed digest before committing. Returns the observed digests, or null
    /// when the rows do not verify (the command is then blocked at the Authority and marked RecoveryBlocked locally).
    /// <para>
    /// Review m-D: the business success audit events are added only by the switch that makes the change current (its record or rows were
    /// still Staged in this transaction's snapshot; a concurrent switch of the same change conflicts on those rows), so they are written
    /// exactly once — by the request (<paramref name="auditEntries"/>, with its own correlation) or, when <paramref name="auditEntries"/> is
    /// null (the recovery reconciler), from the envelope stored with the change at staging, attributed to the user who staged it.
    /// </para>
    /// </summary>
    public async Task<IReadOnlyList<CatalogPolicyDigestEntry>?> SwitchAsync(RequestContext? context, Guid changeId, AuthorityCatalogCommand committed, ReferenceCatalogSnapshot reference, IReadOnlyList<CatalogueAuditEntry>? auditEntries, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(committed);
        ArgumentNullException.ThrowIfNull(reference);
        var organizationId = committed.OrganizationId;
        var now = clock.GetUtcNow();
        var observed = new List<CatalogPolicyDigestEntry>();
        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            var before = await scope.LoadChangeRowsAsync(organizationId, changeId, cancellationToken).ConfigureAwait(false);
            var makesCurrent = before is not null && MakesCurrent(before);
            var stagedBy = before?.Change.ChangeStagedByUserId;
            var stored = before?.Change.SuccessAuditEntriesJson;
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
                if (makesCurrent)
                {
                    foreach (var audit in SuccessAuditEvents(context, organizationId, auditEntries, stored, stagedBy, now))
                    {
                        scope.AddAuditEvent(audit);
                    }
                }

                await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
                return observed;
            }
        }

        // Neither the staged candidate nor the switched rows reproduce the committed digest: RecoveryBlocked (CM-1), never repaired.
        AuthorityCatalogCommand? blocked = null;
        try
        {
            blocked = await authority.BlockCommandAsync(changeId, new BlockOrganizationCatalogCommandRequest(organizationId, "SWITCH_UNVERIFIED", observed), cancellationToken).ConfigureAwait(false);
        }
        catch (AuthorityClientException)
        {
        }
        catch (HttpRequestException)
        {
        }

        await MarkRecoveryBlockedAsync(organizationId, changeId, blocked?.CommandStateName == OrganizationCatalogCommandStates.RecoveryBlocked, cancellationToken).ConfigureAwait(false);

        return null;
    }

    /// <summary>Review m-D: the change is not yet current in this snapshot (its record, a row version or its settings candidate is still Staged).</summary>
    private static bool MakesCurrent(OrganizationCatalogChangeRows change) =>
        change.Change.ChangeStateName == CatalogChangeStates.Staged
        || change.StagedPolicies.Any(r => r.RowVersionStateName == CatalogRowVersionStates.Staged)
        || change.StagedListConfigurations.Any(r => r.RowVersionStateName == CatalogRowVersionStates.Staged)
        || change.StagedDependencies.Any(r => r.RowVersionStateName == CatalogRowVersionStates.Staged)
        || change.StagedAffinities.Any(r => r.RowVersionStateName == CatalogRowVersionStates.Staged)
        || change.SettingCandidate?.CandidateStateName == OrganizationSettingCandidateStates.Staged;

    /// <summary>Review m-D: the stored success audit envelope (codes, ids and counts only, as the entries themselves).</summary>
    private sealed record StoredAuditEnvelope(Guid CorrelationIdentifier, IReadOnlyList<StoredAuditEntry> Entries);

    private sealed record StoredAuditEntry(string EventAction, string Description, JsonElement Metadata, string? TargetEntityType, Guid? TargetEntityId);

    private static string? SuccessAuditEnvelope(RequestContext context, IReadOnlyList<CatalogueAuditEntry> entries) => entries.Count == 0
        ? null
        : JsonSerializer.Serialize(new StoredAuditEnvelope(context.CorrelationId, [.. entries.Select(e => new StoredAuditEntry(e.EventAction, e.Description, JsonSerializer.SerializeToElement(e.Metadata, Json), e.TargetEntityType, e.TargetEntityId))]), Json);

    private static IEnumerable<AuditEvent> SuccessAuditEvents(RequestContext? context, Guid organizationId, IReadOnlyList<CatalogueAuditEntry>? entries, string? stored, Guid? stagedBy, DateTimeOffset now)
    {
        if (entries is not null)
        {
            return entries.Select(entry => Audit(context, organizationId, entry, "Success", now));
        }

        StoredAuditEnvelope? envelope = null;
        try
        {
            envelope = stored is null ? null : JsonSerializer.Deserialize<StoredAuditEnvelope>(stored, Json);
        }
        catch (JsonException)
        {
            // An unreadable envelope (a hostile edit of an untrusted business row) is not audited from: the change itself is verified
            // against the Authority's committed digests independently of it.
        }

        // Attributed to the user who staged the change, with the request's correlation: the event records that user's change taking effect.
        return envelope?.Entries is not { } stagedEntries
            ? []
            : stagedEntries.Select(e => Audit(context, organizationId, new CatalogueAuditEntry(e.EventAction, e.Description, e.Metadata, e.TargetEntityType, e.TargetEntityId), "Success", now,
                stagedBy is { } user && user != Guid.Empty ? user : null, envelope.CorrelationIdentifier));
    }

    /// <summary>
    /// Marks a change RecoveryBlocked locally. PD-1 follow-up (AC-02): when <paramref name="confirmedByAuthority"/> (the Authority holds its
    /// command RecoveryBlocked), its Staged rows are tombstoned and its retirement marks released in the same transaction, so the operator
    /// reconciliation rebuild of the same rows cannot collide with them. Without confirmation the rows stay for the next switch attempt.
    /// </summary>
    public async Task MarkRecoveryBlockedAsync(Guid organizationId, Guid changeId, bool confirmedByAuthority, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        await scope.MarkRecoveryBlockedAsync(organizationId, changeId, now, cancellationToken).ConfigureAwait(false);
        if (confirmedByAuthority)
        {
            await scope.ReleaseBlockedChangeRowsAsync(organizationId, changeId, now, cancellationToken).ConfigureAwait(false);
        }

        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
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
        if (earlier.ChangeStateName == CatalogChangeStates.Registered)
        {
            var command = await TryGetCommandAsync(user, organizationId, earlier.OrganizationCatalogChangeId, cancellationToken).ConfigureAwait(false)
                          ?? throw CatalogueErrors.AuthorityUnavailable();
            return new CatalogueCommandOutcome(earlier.OrganizationCatalogChangeId, command.MovedHeads.ToDictionary(h => h.CatalogTypeKey, h => h.CandidateHeadRevision, StringComparer.Ordinal), true, false);
        }

        // Still Staged: its outcome is being resolved (commit outcome unknown, or interrupted and awaiting the recovery reconciler, which
        // decides from the Authority's command state). RecoveryBlocked: the change cannot be verified.
        throw earlier.ChangeStateName == CatalogChangeStates.Staged
            ? CatalogueErrors.PolicyPending("UNKNOWN")
            : CatalogueErrors.IntegrityUnverified("UNKNOWN");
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

    /// <summary>Abandons a Prepared command at the Authority; returns the Authority's resulting command, or null when that is unknown.</summary>
    private async Task<AuthorityCatalogCommand?> TryAbandonAsync(Guid organizationId, Guid commandId, string reasonCode, CancellationToken cancellationToken)
    {
        try
        {
            return await authority.AbandonCommandAsync(commandId, new AbandonOrganizationCatalogCommandRequest(organizationId, reasonCode), cancellationToken).ConfigureAwait(false);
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
            try
            {
                await using var scope = await store.BeginScopeAsync(CancellationToken.None).ConfigureAwait(false);
                scope.AddAuditEvent(Audit(context, context.OrganizationId, new CatalogueAuditEntry(auditAction, "organization catalogue change refused", new { refusalCode = ex.ErrorCode, refusalReasonCode = ex.Reason?.ReasonCode, httpStatus = ex.HttpStatusCode }), "Denied", clock.GetUtcNow()));
                await scope.CommitAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception auditFailure)
            {
                // Review m-D: a store failure while writing the refusal audit never hides the refusal itself (the client still gets the 4xx it
                // caused); the missing audit event is recorded as a nonsensitive incident (organization, action, exception type only).
                await RecordStoreFailureAsync(context.OrganizationId, context.LocalUserId, RefusalAuditFailedCode, auditAction, auditFailure, CancellationToken.None).ConfigureAwait(false);
            }

            throw;
        }
    }

    /// <summary>Review m-D incident code prefix: the refusal audit event of a refused catalogue command could not be written.</summary>
    public const string RefusalAuditFailedCode = "CATALOG_REFUSAL_AUDIT_FAILED";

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

    private static AuditEvent Audit(RequestContext? context, Guid organizationId, CatalogueAuditEntry entry, string outcome, DateTimeOffset now, Guid? stagedByUserId = null, Guid? stagedCorrelation = null) => new()
    {
        AuditEventId = Guid.CreateVersion7(),
        TenantId = organizationId,
        EventOccurredOn = now,
        EventCategory = "Organization",
        EventAction = entry.EventAction,
        EventOutcome = outcome,
        ActorUserId = context?.LocalUserId ?? stagedByUserId,
        ActorType = context is not null || stagedByUserId is not null ? "User" : "Service",
        TargetEntityType = entry.TargetEntityType ?? "organization_catalog",
        TargetEntityId = entry.TargetEntityId,
        CorrelationIdentifier = context?.CorrelationId ?? stagedCorrelation ?? Guid.CreateVersion7(),
        EventDescription = entry.Description.Length > 500 ? entry.Description[..500] : entry.Description,
        EventMetadataJson = JsonSerializer.Serialize(entry.Metadata, Json),
        EventSchemaVersion = 1,
    };
}
