using System.Text.RegularExpressions;
using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Common.Ports;
using AuthorizationAuthority.Application.Features.Journal;
using AuthorizationAuthority.Application.Features.SecurityCommands;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.OrganizationCatalogs;
using AuthorizationAuthority.Domain.Features.Organizations;
using EnterpriseForms.Integrity.Catalogs;

namespace AuthorizationAuthority.Application.Features.OrganizationCatalogs;

/// <summary>Deployment configuration of the catalogue heads, owned by the Authority host (never by a request).</summary>
/// <param name="TrustOnFirstUseBootstrapPermitted">CM-2: true only when the Authority runs in Development or Testing.</param>
public sealed record OrganizationCatalogOptions(bool TrustOnFirstUseBootstrapPermitted)
{
    /// <summary>Fail closed: no trust-on-first-use bootstrap.</summary>
    public static OrganizationCatalogOptions Production { get; } = new(false);

    public static OrganizationCatalogOptions ForEnvironment(string environmentName) => new(environmentName is "Development" or "Testing");
}

/// <summary>
/// Phase C14b (design §3.7, §3.8; OD-C14b-4 A; G21 §4.10; delta-review M5–M8, m4, m13; re-review CM-1, CM-2, X-1, m-1, m-2): the
/// Authority-held organization catalogue heads.
/// <list type="bullet">
/// <item><b>Prepare</b> (<see cref="PrepareAsync"/>): under the organization lock, the multi-head CAS over every head the change validated
/// against, at most one pending command per head (never superseded; an expired Prepared command is abandoned first), the caller's
/// permission per moved head from the desired-state graph, FIELD_OPTION readability (direct grants; create_record-only callers limited to
/// options of the latest registered published version), the Authority's own digests of the complete candidate bodies and the cross-head
/// invariants. The candidate bodies are stored; no head moves.</item>
/// <item><b>Commit</b> (<see cref="CommitAsync"/>, the commit point): everything is re-checked under the lock (a revocation, a moved
/// validated head or a broken invariant abandons the command); then every moved head advances atomically to <c>Committed</c> (the previous
/// digest is kept for readers without the finalize marker) and the bodies are journalled (replayable, G14).</item>
/// <item><b>Finalize</b> (<see cref="FinalizeAsync"/>): the business switched and its visible rows reproduce the committed digests.
/// <b>Abandon</b> only a Prepared command. <b>RecoveryBlocked</b> when the switched rows verify against neither digest, or on a reported
/// mismatch: the head fails closed until the separately authorized operator recovery (m13).</item>
/// </list>
/// No outcome after the commit point is ever derived from business rows: the Authority's head is the commit point. No call is a security
/// command, none advances the authorization revision, none signs anything. Decisions and refusals are journalled on the Authority audit
/// stream (the independent intake) with identifiers, codes and bodies only — never record values.
/// </summary>
public sealed partial class OrganizationCatalogService(IAuthorityStore store, TimeProvider clock, OrganizationCatalogOptions? options = null, IFaultInjector? faults = null, ISecurityAlertSink? alerts = null)
{
    public const string PreparedEvent = "OrganizationCatalogCommandPrepared";
    public const string CommittedEvent = "OrganizationCatalogCommandCommitted";
    public const string FinalizedEvent = "OrganizationCatalogCommandFinalized";
    public const string AbandonedEvent = "OrganizationCatalogCommandAbandoned";
    public const string RejectedEvent = "OrganizationCatalogCommandRejected";
    public const string RecoveryBlockedEvent = "OrganizationCatalogRecoveryBlocked";
    public const string BootstrappedEvent = "OrganizationCatalogHeadsRegistered";

    /// <summary>
    /// The block reason the business recovery sends when the change record of a Committed command is missing (a hostile removal, security
    /// m-4). Without the record the command can never be switched, so rows still showing the previous digest are no benign race: the block
    /// is applied (design §3.7.3/§3.7.4).
    /// </summary>
    public const string ChangeRecordMissingReason = "CHANGE_RECORD_MISSING";

    /// <summary>
    /// The block reason the business recovery sends when the rows it rebuilt for an operator RECONCILIATION command did not verify. After an
    /// operator reconciliation, rows still showing the previous digest are no benign race either: the block is applied.
    /// </summary>
    public const string ReconciliationUnverifiedReason = "RECONCILIATION_UNVERIFIED";

    /// <summary>
    /// C14b PD-1: the block reason the business recovery sends when the switch of a Committed command failed deterministically for a bounded
    /// number of recovery passes (an unexpected store error). Its rows still show the previous digest because the switch never committed:
    /// no benign race, the block is applied (design §3.7.4: a committed change is never undone; the operator reconciliation path follows).
    /// </summary>
    public const string SwitchFailedReason = "SWITCH_FAILED";

    /// <summary>Testing-only crash point after the commit transaction (fault injection; no-op elsewhere).</summary>
    public const string CrashAfterCommandCommit = FaultNames.CrashAfterCatalogCommandCommit;

    /// <summary>How long a Prepared command may wait for its commit.</summary>
    public static readonly TimeSpan PreparedLifetime = TimeSpan.FromMinutes(15);

    private const int MaximumReasonLength = 500;

    private readonly OrganizationCatalogOptions effectiveOptions = options ?? OrganizationCatalogOptions.Production;

    /// <summary>The deployment configuration this service runs with (onboarding reads it for review M-4 b).</summary>
    public OrganizationCatalogOptions Options => effectiveOptions;

    public const string StaleCommittedEvent = "OrganizationCatalogCommittedCommandStale";

    [GeneratedRegex("^[A-Z][A-Z0-9_]{0,63}$", RegexOptions.CultureInvariant)]
    private static partial Regex ReasonCodePattern();

    [GeneratedRegex("^[0-9a-f]{64}$", RegexOptions.CultureInvariant)]
    private static partial Regex DigestHexPattern();

    // ---- reads ----

    /// <summary>Batched head read (any bound member, or the business workload alone when <paramref name="actor"/> is null). Read-only.</summary>
    public async Task<OrganizationCatalogHeads> GetHeadsAsync(VerifiedActor? actor, OrganizationCatalogHeadsQuery query, Guid correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var keys = query.CatalogTypeKeys ?? OrganizationCatalogTypeKeys.All;
        if (keys.Count == 0 || keys.Any(k => !OrganizationCatalogTypeKeys.IsKnown(k)) || keys.Distinct(StringComparer.Ordinal).Count() != keys.Count)
        {
            throw Invalid("catalog_type_keys must be distinct known head keys");
        }

        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var state = await scope.ReadOrganizationAsync(query.OrganizationId, cancellationToken).ConfigureAwait(false)
                    ?? throw AuthorityException.NotRegistered("organization is not registered");
        if (actor is not null)
        {
            await ActorResolver.BindAsync(scope, state.OrganizationId, actor, cancellationToken).ConfigureAwait(false);
        }

        var heads = await scope.OrganizationCatalogs.GetHeadsAsync(state.OrganizationId, cancellationToken).ConfigureAwait(false);
        var views = new List<OrganizationCatalogHeadView>();
        foreach (var key in keys)
        {
            views.Add(await ViewAsync(scope, heads.FirstOrDefault(h => h.CatalogTypeKey == key), key, cancellationToken).ConfigureAwait(false));
        }

        // BL-LANG-01 (C-245): the language entitlement rides the same batched read (null: no row, unrestricted).
        var entitlement = OrganizationLanguageEntitlementService.ForHeads(await scope.OrganizationCatalogs.GetLanguageEntitlementAsync(state.OrganizationId, cancellationToken).ConfigureAwait(false));
        return new OrganizationCatalogHeads(state.OrganizationId, OrganizationCatalogDigestV1.SchemeName, heads.Count == OrganizationCatalogTypeKeys.All.Count, views, correlationId, entitlement);
    }

    /// <summary>The committed body of a head, or the body a named command wrote for it. Read-only.</summary>
    public async Task<OrganizationCatalogHeadBody> GetHeadBodyAsync(VerifiedActor? actor, OrganizationCatalogHeadBodyQuery query, Guid correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        RequireKnown(query.CatalogTypeKey);
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var state = await scope.ReadOrganizationAsync(query.OrganizationId, cancellationToken).ConfigureAwait(false)
                    ?? throw AuthorityException.NotRegistered("organization is not registered");
        if (actor is not null)
        {
            // Review m-3: bodies (FIELD_OPTION lists form and option ids) are read by the business workload or by a holder of the head's
            // manage permission only, never by an ordinary member.
            var bound = await ActorResolver.BindAsync(scope, state.OrganizationId, actor, cancellationToken).ConfigureAwait(false);
            var graph = new DesiredStateGraph(await scope.GetActiveEdgesAsync(state.OrganizationId, cancellationToken).ConfigureAwait(false));
            if (!OrganizationCatalogPermissions.Holds(graph, state.OrganizationId, bound.AuthorityUserId, OrganizationCatalogPermissions.ReadPermission(query.CatalogTypeKey)))
            {
                throw new AuthorityException(OrganizationCatalogErrorCodes.PermissionRequired, 403, false, "the head's manage permission is required to read its body");
            }
        }

        var head = (await scope.OrganizationCatalogs.GetHeadsAsync(state.OrganizationId, cancellationToken).ConfigureAwait(false)).FirstOrDefault(h => h.CatalogTypeKey == query.CatalogTypeKey)
                   ?? throw HeadMissing();
        var commandId = query.OrganizationCatalogCommandId ?? head.CommittedCatalogCommandId;
        var command = await scope.OrganizationCatalogs.FindCommandAsync(commandId, cancellationToken).ConfigureAwait(false);
        var revision = command is null || command.OrganizationId != state.OrganizationId
            ? null
            : await scope.OrganizationCatalogs.FindRevisionAsync(commandId, query.CatalogTypeKey, cancellationToken).ConfigureAwait(false);
        if (revision is null || command is null)
        {
            throw new AuthorityException(AuthorityErrorCodes.NotFound, 404, false, "no such head body");
        }

        return new OrganizationCatalogHeadBody(revision.CatalogTypeKey, revision.HeadRevision, Convert.ToHexStringLower(revision.PolicyDigest),
            OrganizationCatalogBodies.Normalize(OrganizationCatalogBodies.Parse(revision.PolicyBodyJson)), commandId, command.CommandStateName, correlationId);
    }

    public async Task<OrganizationCatalogCommandView> GetCommandAsync(VerifiedActor? actor, Guid organizationId, Guid commandId, Guid correlationId, CancellationToken cancellationToken)
    {
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var state = await scope.ReadOrganizationAsync(organizationId, cancellationToken).ConfigureAwait(false)
                    ?? throw AuthorityException.NotRegistered("organization is not registered");
        var command = await RequireOwnCommandAsync(scope, state, actor, commandId, cancellationToken).ConfigureAwait(false);
        return await CommandViewAsync(scope, command, correlationId, cancellationToken).ConfigureAwait(false);
    }

    // ---- Prepare ----

    /// <summary>Prepares one command (delegated user, idempotency key 8..128 bound to the canonical request and the actor). No head moves.</summary>
    public async Task<OrganizationCatalogCommandView> PrepareAsync(VerifiedActor actor, PrepareOrganizationCatalogCommandRequest request, string idempotencyKey, Guid correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(idempotencyKey) || idempotencyKey.Length is < 8 or > 128)
        {
            throw AuthorityException.Invalid("Idempotency-Key must be 8..128 characters");
        }

        var requestDigest = CanonicalJson.Digest(CanonicalJson.SerializeBytes(request));
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var state = await scope.LockOrganizationAsync(request.OrganizationId, cancellationToken).ConfigureAwait(false)
                    ?? throw AuthorityException.NotRegistered("organization is not registered");
        // C17 (ADR-PB-013 "freeze new writes"): an offboarding organization accepts no catalogue or settings change.
        OrganizationOffboarding.OrganizationWriteFence.Require(state);
        var bound = await ActorResolver.BindAsync(scope, state.OrganizationId, actor, cancellationToken).ConfigureAwait(false);

        var existing = await scope.OrganizationCatalogs.FindCommandByIdempotencyKeyAsync(state.OrganizationId, idempotencyKey, cancellationToken).ConfigureAwait(false);
        if (existing is not null)
        {
            if (!existing.CommandRequestDigest.AsSpan().SequenceEqual(requestDigest) || existing.ActorIdentityBindingId != bound.Binding.IdentityBindingId)
            {
                throw new AuthorityException(AuthorityErrorCodes.IdempotencyConflict, 409, false, "idempotency key reused with a different request or actor");
            }

            return await CommandViewAsync(scope, existing, correlationId, cancellationToken).ConfigureAwait(false);
        }

        var now = clock.GetUtcNow();
        try
        {
            var (expected, candidates) = ValidateShape(request);
            if (await scope.OrganizationCatalogs.FindCommandAsync(request.OrganizationCatalogCommandId, cancellationToken).ConfigureAwait(false) is not null)
            {
                throw new AuthorityException(AuthorityErrorCodes.IdempotencyConflict, 409, false, "organization_catalog_command_id is already used");
            }

            RequireNotQuarantined(state);
            OrganizationGate.RequireOpen(await OrganizationGate.EvaluateAsync(scope, state, cancellationToken).ConfigureAwait(false));
            var heads = (await scope.OrganizationCatalogs.GetHeadsAsync(state.OrganizationId, cancellationToken).ConfigureAwait(false)).ToDictionary(h => h.CatalogTypeKey, StringComparer.Ordinal);
            await AbandonExpiredAsync(scope, state, heads.Values.Where(h => expected.ContainsKey(h.CatalogTypeKey)), now, correlationId, cancellationToken).ConfigureAwait(false);
            RequireExpected(heads, expected, ownCommand: null);

            // Review m-4: validate and digest every body before any authorization decision reads its rows.
            var digests = Digests(state.OrganizationId, heads, candidates);
            var graph = new DesiredStateGraph(await scope.GetActiveEdgesAsync(state.OrganizationId, cancellationToken).ConfigureAwait(false));
            var committed = await CommittedBodiesAsync(scope, heads, cancellationToken).ConfigureAwait(false);
            await AuthorizeAsync(scope, state.OrganizationId, graph, bound.AuthorityUserId, committed, candidates, cancellationToken).ConfigureAwait(false);
            RequireInvariants(heads, committed, candidates, request.ReferenceListDependencies, await scope.OrganizationCatalogs.GetLanguageEntitlementAsync(state.OrganizationId, cancellationToken).ConfigureAwait(false));

            var command = new OrganizationCatalogCommand
            {
                OrganizationCatalogCommandId = request.OrganizationCatalogCommandId,
                OrganizationId = state.OrganizationId,
                ActorIdentityBindingId = bound.Binding.IdentityBindingId,
                ActorAuthorityUserId = bound.AuthorityUserId,
                CommandKindName = request.CommandKindName,
                CommandIdempotencyKey = idempotencyKey,
                CommandRequestDigest = requestDigest,
                CommandStateName = OrganizationCatalogCommandStates.Prepared,
                ValidatedHeadRevisionsJson = CanonicalJson.Serialize(expected.OrderBy(e => e.Key, StringComparer.Ordinal).Select(e => new CatalogPolicyFenceEntry(e.Key, e.Value)).ToList()),
                CommandReasonText = request.ChangeReason,
                ReferenceListDependenciesJson = request.ReferenceListDependencies is { Count: > 0 } references
                    ? CanonicalJson.Serialize(references.Where(r => r is not null).Select(r => new ReferenceListDependency(r.ParentOptionListItemId, r.ChildOptionListItemId))
                        .Distinct().OrderBy(r => r.ParentOptionListItemId.ToString("D"), StringComparer.Ordinal).ThenBy(r => r.ChildOptionListItemId.ToString("D"), StringComparer.Ordinal).ToList())
                    : null,
                CorrelationIdentifier = correlationId,
                CommandPreparedOn = now,
                CommandExpiresOn = now.Add(PreparedLifetime),
            };
            scope.OrganizationCatalogs.AddCommand(command);
            foreach (var (key, candidate) in candidates.OrderBy(c => c.Key, StringComparer.Ordinal))
            {
                var head = heads[key];
                scope.OrganizationCatalogs.AddRevision(new OrganizationCatalogHeadRevision
                {
                    OrganizationCatalogHeadRevisionId = Guid.CreateVersion7(),
                    OrganizationId = state.OrganizationId,
                    CatalogTypeKey = key,
                    HeadRevision = head.HeadRevision + 1,
                    OrganizationCatalogCommandId = command.OrganizationCatalogCommandId,
                    PolicyDigest = digests[key],
                    PolicyBodyJson = CanonicalJson.Serialize(OrganizationCatalogBodies.Normalize(candidate)),
                    DigestSchemeName = OrganizationCatalogDigestV1.SchemeName,
                    RevisionCreatedOn = now,
                });
                head.PendingCatalogCommandId = command.OrganizationCatalogCommandId;
                head.HeadModifiedOn = now;
            }

            AuditJournal.Append(scope, state, PreparedEvent, new
            {
                organization_catalog_command_id = command.OrganizationCatalogCommandId,
                command_kind = command.CommandKindName,
                actor_identity_binding_id = bound.Binding.IdentityBindingId,
                validated_head_revisions = expected.OrderBy(e => e.Key, StringComparer.Ordinal).Select(e => new { catalog_type_key = e.Key, head_revision = e.Value }),
                candidate_heads = candidates.Keys.OrderBy(k => k, StringComparer.Ordinal).Select(k => new { catalog_type_key = k, candidate_head_revision = heads[k].HeadRevision + 1, candidate_policy_digest = Convert.ToHexStringLower(digests[k]) }),
                expires_on = command.CommandExpiresOn,
                correlation_id = correlationId,
            }, clock);
            await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
            return await CommandViewAsync(scope, command, correlationId, cancellationToken).ConfigureAwait(false);
        }
        catch (AuthorityException refused) when (refused.ErrorCode is not AuthorityErrorCodes.IdempotencyConflict)
        {
            if (refused.ErrorCode == OrganizationCatalogErrorCodes.CommandPending)
            {
                await ReportStaleCommittedAsync(scope, state, request.ExpectedHeadRevisions?.Where(e => e is not null).Select(e => e.CatalogTypeKey).ToList() ?? [], now, correlationId, cancellationToken).ConfigureAwait(false);
            }

            // Refused changes are audited (register #47): identifiers and the code only; nothing of the command was staged.
            AuditJournal.Append(scope, state, RejectedEvent, new
            {
                organization_catalog_command_id = request.OrganizationCatalogCommandId,
                command_kind = request.CommandKindName,
                step = "Prepare",
                actor_identity_binding_id = bound.Binding.IdentityBindingId,
                moved_head_keys = (request.CandidateBodies ?? []).Where(b => b is not null).Select(b => b.CatalogTypeKey).Where(OrganizationCatalogTypeKeys.IsKnown).Distinct(StringComparer.Ordinal).ToList(),
                rejection_reason = refused.ErrorCode,
                correlation_id = correlationId,
            }, clock);
            await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
            throw;
        }
    }

    // ---- Commit: the commit point ----

    /// <summary>
    /// Commits a Prepared command (its issuing user or the business workload). Idempotent: a Committed or Finalized command is returned as is.
    /// Every Prepare check is repeated under the lock against the issuing user's CURRENT permissions; any refusal abandons the command.
    /// </summary>
    public async Task<OrganizationCatalogCommandView> CommitAsync(VerifiedActor? actor, Guid organizationId, Guid commandId, Guid correlationId, CancellationToken cancellationToken)
    {
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var state = await scope.LockOrganizationAsync(organizationId, cancellationToken).ConfigureAwait(false)
                    ?? throw AuthorityException.NotRegistered("organization is not registered");
        // C17 (ADR-PB-013 "freeze new writes"): an offboarding organization accepts no catalogue or settings change.
        OrganizationOffboarding.OrganizationWriteFence.Require(state);
        var command = await RequireOwnCommandAsync(scope, state, actor, commandId, cancellationToken).ConfigureAwait(false);
        if (command.CommandStateName is OrganizationCatalogCommandStates.Committed or OrganizationCatalogCommandStates.Finalized)
        {
            return await CommandViewAsync(scope, command, correlationId, cancellationToken).ConfigureAwait(false);
        }

        if (command.CommandStateName != OrganizationCatalogCommandStates.Prepared)
        {
            throw new AuthorityException(OrganizationCatalogErrorCodes.CommandStateInvalid, 409, false, $"the command is {command.CommandStateName}");
        }

        var now = clock.GetUtcNow();
        var revisions = await scope.OrganizationCatalogs.GetRevisionsOfCommandAsync(command.OrganizationCatalogCommandId, cancellationToken).ConfigureAwait(false);
        var heads = (await scope.OrganizationCatalogs.GetHeadsAsync(state.OrganizationId, cancellationToken).ConfigureAwait(false)).ToDictionary(h => h.CatalogTypeKey, StringComparer.Ordinal);
        if (command.CommandExpiresOn > now)
        {
            // Review m-7: a transient gate closure (projection or archive catching up) is retryable and abandons nothing while the
            // command has not expired.
            RequireNotQuarantined(state);
            OrganizationGate.RequireOpen(await OrganizationGate.EvaluateAsync(scope, state, cancellationToken).ConfigureAwait(false));
        }

        try
        {
            if (command.CommandExpiresOn <= now)
            {
                throw new AuthorityException(OrganizationCatalogErrorCodes.CommandExpired, 409, false, "the prepared command expired; prepare a new one");
            }

            // Review m-7: the issuing identity binding is still enabled (whoever commits: the issuing user or the business workload).
            var issuer = (await scope.GetIdentityBindingsAsync(state.OrganizationId, cancellationToken).ConfigureAwait(false)).FirstOrDefault(b => b.IdentityBindingId == command.ActorIdentityBindingId);
            if (issuer is null || !issuer.IdentityBindingEnabled)
            {
                throw new AuthorityException(OrganizationCatalogErrorCodes.PermissionRequired, 403, false, "the issuing membership is no longer enabled");
            }

            var expected = (System.Text.Json.JsonSerializer.Deserialize<List<CatalogPolicyFenceEntry>>(command.ValidatedHeadRevisionsJson, CanonicalJson.Options) ?? []).ToDictionary(e => e.CatalogTypeKey, e => e.HeadRevision, StringComparer.Ordinal);
            RequireExpected(heads, expected, command.OrganizationCatalogCommandId);
            var candidates = revisions.ToDictionary(r => r.CatalogTypeKey, r => OrganizationCatalogBodies.Parse(r.PolicyBodyJson), StringComparer.Ordinal);
            var graph = new DesiredStateGraph(await scope.GetActiveEdgesAsync(state.OrganizationId, cancellationToken).ConfigureAwait(false));
            var committed = await CommittedBodiesAsync(scope, heads, cancellationToken).ConfigureAwait(false);
            await AuthorizeAsync(scope, state.OrganizationId, graph, command.ActorAuthorityUserId ?? Guid.Empty, committed, candidates, cancellationToken).ConfigureAwait(false);
            // Review m-12 (backend review): the cycle check at Commit spans the then-committed organization dependencies and the global
            // edges the command was prepared with.
            var references = command.ReferenceListDependenciesJson is null ? null : System.Text.Json.JsonSerializer.Deserialize<List<ReferenceListDependency>>(command.ReferenceListDependenciesJson, CanonicalJson.Options);
            RequireInvariants(heads, committed, candidates, references, await scope.OrganizationCatalogs.GetLanguageEntitlementAsync(state.OrganizationId, cancellationToken).ConfigureAwait(false));
        }
        catch (AuthorityException refused)
        {
            AbandonCore(scope, state, command, heads.Values, refused.ErrorCode, "Commit", correlationId, now);
            await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
            throw;
        }

        var journalHeads = new List<object>();
        foreach (var revision in revisions.OrderBy(r => r.CatalogTypeKey, StringComparer.Ordinal))
        {
            var head = heads[revision.CatalogTypeKey];
            journalHeads.Add(new
            {
                catalog_type_key = revision.CatalogTypeKey,
                previous_head_revision = head.HeadRevision,
                committed_head_revision = revision.HeadRevision,
                previous_policy_digest = Convert.ToHexStringLower(head.CommittedPolicyDigest),
                committed_policy_digest = Convert.ToHexStringLower(revision.PolicyDigest),
                committed_body = OrganizationCatalogBodies.Normalize(OrganizationCatalogBodies.Parse(revision.PolicyBodyJson)),
                baseline_provenance = head.BaselineProvenanceName,
            });
            head.PreviousPolicyDigest = head.CommittedPolicyDigest;
            head.CommittedPolicyDigest = revision.PolicyDigest;
            head.HeadRevision = revision.HeadRevision;
            head.CommittedCatalogCommandId = command.OrganizationCatalogCommandId;
            head.HeadProvenanceName = OrganizationCatalogHeadProvenances.Command;
            head.HeadStateName = OrganizationCatalogHeadStates.Committed;
            head.HeadModifiedOn = now;
        }

        command.CommandStateName = OrganizationCatalogCommandStates.Committed;
        command.CommandCommittedOn = now;
        AuditJournal.Append(scope, state, CommittedEvent, new
        {
            organization_catalog_command_id = command.OrganizationCatalogCommandId,
            command_kind = command.CommandKindName,
            actor_identity_binding_id = command.ActorIdentityBindingId,
            actor_authority_user_id = command.ActorAuthorityUserId,
            committed_by = actor is null ? "Workload" : "User",
            validated_head_revisions = System.Text.Json.JsonDocument.Parse(command.ValidatedHeadRevisionsJson).RootElement,
            moved_heads = journalHeads,
            digest_scheme = OrganizationCatalogDigestV1.SchemeName,
            change_reason = command.CommandReasonText,
            correlation_id = correlationId,
        }, clock);
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        faults?.CrashIfArmed(CrashAfterCommandCommit);
        return await CommandViewAsync(scope, command, correlationId, cancellationToken).ConfigureAwait(false);
    }

    // ---- Finalize, Abandon, RecoveryBlocked ----

    /// <summary>
    /// Finalizes a Committed command (its issuing user or the business workload) once the business's now-visible rows reproduce every
    /// committed digest. Idempotent for a Finalized command. Nothing changes on a digest mismatch (<c>CATALOG_SWITCH_UNVERIFIED</c>).
    /// </summary>
    public async Task<OrganizationCatalogCommandView> FinalizeAsync(Guid commandId, FinalizeOrganizationCatalogCommandRequest request, Guid correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var state = await scope.LockOrganizationAsync(request.OrganizationId, cancellationToken).ConfigureAwait(false)
                    ?? throw AuthorityException.NotRegistered("organization is not registered");
        var command = await RequireOwnCommandAsync(scope, state, null, commandId, cancellationToken).ConfigureAwait(false);
        if (command.CommandStateName == OrganizationCatalogCommandStates.Finalized)
        {
            return await CommandViewAsync(scope, command, correlationId, cancellationToken).ConfigureAwait(false);
        }

        if (command.CommandStateName != OrganizationCatalogCommandStates.Committed)
        {
            throw new AuthorityException(OrganizationCatalogErrorCodes.CommandStateInvalid, 409, false, $"the command is {command.CommandStateName}");
        }

        var moved = await MovedHeadsAsync(scope, state, command, cancellationToken).ConfigureAwait(false);
        var observed = request.ObservedDigests ?? [];
        if (request.FinalizeMarkerCommandId != command.OrganizationCatalogCommandId || observed.Count != moved.Count || observed.Any(o => o is null || !DigestHexPattern().IsMatch(o.PolicyDigestHex ?? string.Empty))
            || moved.Any(m => observed.Count(o => o.CatalogTypeKey == m.Revision.CatalogTypeKey && o.PolicyDigestHex == Convert.ToHexStringLower(m.Revision.PolicyDigest)) != 1))
        {
            throw new AuthorityException(OrganizationCatalogErrorCodes.SwitchUnverified, 409, false, "the finalize marker or the observed digests are not those of the committed command");
        }

        var now = clock.GetUtcNow();
        foreach (var (_, head) in moved)
        {
            head.HeadStateName = OrganizationCatalogHeadStates.Finalized;
            head.PreviousPolicyDigest = null;
            head.PendingCatalogCommandId = null;
            head.HeadModifiedOn = now;
        }

        command.CommandStateName = OrganizationCatalogCommandStates.Finalized;
        command.CommandResolvedOn = now;
        AuditJournal.Append(scope, state, FinalizedEvent, new
        {
            organization_catalog_command_id = command.OrganizationCatalogCommandId,
            finalized_heads = moved.Select(m => new { catalog_type_key = m.Revision.CatalogTypeKey, head_revision = m.Revision.HeadRevision, policy_digest = Convert.ToHexStringLower(m.Revision.PolicyDigest) }),
            finalized_by = "Workload",
            correlation_id = correlationId,
        }, clock);
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        return await CommandViewAsync(scope, command, correlationId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Abandons a Prepared command (its issuing user or the business workload): its candidate was never in force, so abandoning cannot roll
    /// anything back (m-5). A Committed command can never be abandoned. Idempotent for an Abandoned command.
    /// </summary>
    public async Task<OrganizationCatalogCommandView> AbandonAsync(Guid commandId, AbandonOrganizationCatalogCommandRequest request, Guid correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        RequireReasonCode(request.ReasonCode);
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var state = await scope.LockOrganizationAsync(request.OrganizationId, cancellationToken).ConfigureAwait(false)
                    ?? throw AuthorityException.NotRegistered("organization is not registered");
        var command = await RequireOwnCommandAsync(scope, state, null, commandId, cancellationToken).ConfigureAwait(false);
        if (command.CommandStateName == OrganizationCatalogCommandStates.Abandoned)
        {
            return await CommandViewAsync(scope, command, correlationId, cancellationToken).ConfigureAwait(false);
        }

        if (command.CommandStateName != OrganizationCatalogCommandStates.Prepared)
        {
            throw new AuthorityException(OrganizationCatalogErrorCodes.CommandStateInvalid, 409, false, $"the command is {command.CommandStateName}; only a Prepared command can be abandoned");
        }

        var heads = await scope.OrganizationCatalogs.GetHeadsAsync(state.OrganizationId, cancellationToken).ConfigureAwait(false);
        AbandonCore(scope, state, command, heads, request.ReasonCode, "AbandonedByWorkload", correlationId, clock.GetUtcNow());
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        return await CommandViewAsync(scope, command, correlationId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// A Committed command whose switched rows verify against neither the committed nor the previous digest (CM-1): the command and its heads
    /// become RecoveryBlocked (fail closed; operator recovery, m13). With reason <see cref="ChangeRecordMissingReason"/> or
    /// <see cref="ReconciliationUnverifiedReason"/> or <see cref="SwitchFailedReason"/> the previous digest is not acceptable either (the
    /// command can never be switched without its change record; a failed reconciliation rebuild or a switch that keeps failing is no race).
    /// Idempotent.
    /// </summary>
    public async Task<OrganizationCatalogCommandView> BlockAsync(Guid commandId, BlockOrganizationCatalogCommandRequest request, Guid correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        RequireReasonCode(request.ReasonCode);
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var state = await scope.LockOrganizationAsync(request.OrganizationId, cancellationToken).ConfigureAwait(false)
                    ?? throw AuthorityException.NotRegistered("organization is not registered");
        var command = await RequireOwnCommandAsync(scope, state, null, commandId, cancellationToken).ConfigureAwait(false);
        if (command.CommandStateName == OrganizationCatalogCommandStates.RecoveryBlocked)
        {
            return await CommandViewAsync(scope, command, correlationId, cancellationToken).ConfigureAwait(false);
        }

        if (command.CommandStateName != OrganizationCatalogCommandStates.Committed)
        {
            throw new AuthorityException(OrganizationCatalogErrorCodes.CommandStateInvalid, 409, false, $"the command is {command.CommandStateName}");
        }

        var moved = await MovedHeadsAsync(scope, state, command, cancellationToken).ConfigureAwait(false);
        var observed = request.ObservedDigests ?? [];
        if (observed.Count != moved.Count || observed.Any(o => o is null || !DigestHexPattern().IsMatch(o.PolicyDigestHex ?? string.Empty)) || moved.Any(m => observed.Count(o => o.CatalogTypeKey == m.Revision.CatalogTypeKey) != 1))
        {
            throw Invalid("observed_digests: one lower-case SHA-256 digest per moved head");
        }

        // Review M-2 (b, c): rows reproducing the committed or the previous digest are not an integrity failure (a switch that raced with
        // the read): nothing changes. Only a digest matching neither blocks the command. Exceptions: CHANGE_RECORD_MISSING (the command's
        // change record is gone, so it can never be switched) and RECONCILIATION_UNVERIFIED (the rows rebuilt for an operator reconciliation
        // did not verify) and SWITCH_FAILED (C14b PD-1: the business switch failed deterministically for a bounded number of recovery passes):
        // rows on the previous digest are then the unswitched state of a command stuck Committed, not a race, and only rows reproducing the
        // committed digest leave it unchanged.
        var previousAcceptable = request.ReasonCode is not (ChangeRecordMissingReason or ReconciliationUnverifiedReason or SwitchFailedReason);
        if (moved.All(m => observed.Single(o => o.CatalogTypeKey == m.Revision.CatalogTypeKey).PolicyDigestHex is var digest
                           && (digest == Convert.ToHexStringLower(m.Head.CommittedPolicyDigest)
                               || (previousAcceptable && m.Head.PreviousPolicyDigest is { } previous && digest == Convert.ToHexStringLower(previous)))))
        {
            return await CommandViewAsync(scope, command, correlationId, cancellationToken).ConfigureAwait(false);
        }

        var now = clock.GetUtcNow();
        foreach (var (_, head) in moved)
        {
            BlockHead(head, now);
        }

        command.CommandStateName = OrganizationCatalogCommandStates.RecoveryBlocked;
        command.CommandResolvedOn = now;
        command.ResolutionReasonCode = request.ReasonCode;
        AuditJournal.Append(scope, state, RecoveryBlockedEvent, new
        {
            organization_catalog_command_id = command.OrganizationCatalogCommandId,
            blocked_head_keys = moved.Select(m => m.Revision.CatalogTypeKey).ToList(),
            reason_code = request.ReasonCode,
            reported_by = "Workload",
            correlation_id = correlationId,
        }, clock);
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        alerts?.Raise(new SecurityAlert("OrganizationCatalogRecoveryBlocked", "Critical", state.OrganizationId, command.OrganizationCatalogCommandId, null, "a catalogue command could not be switched; its heads are RecoveryBlocked", correlationId));
        return await CommandViewAsync(scope, command, correlationId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The business found visible rows of a Finalized (or Committed) head that verify against no acceptable digest (orchestrator item 5: the
    /// incident goes to the Authority audit stream, the independent intake). The head becomes RecoveryBlocked, and so does its Committed
    /// command if it has one. A report naming another revision is refused as stale and changes nothing.
    /// </summary>
    public async Task<OrganizationCatalogHeadView> ReportMismatchAsync(ReportOrganizationCatalogMismatchRequest request, Guid correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        RequireKnown(request.CatalogTypeKey);
        RequireReasonCode(request.ReasonCode);
        if (request.ObservedPolicyDigestHex is null || !DigestHexPattern().IsMatch(request.ObservedPolicyDigestHex))
        {
            throw Invalid("observed_policy_digest_hex: a lower-case SHA-256 digest is required");
        }

        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var state = await scope.LockOrganizationAsync(request.OrganizationId, cancellationToken).ConfigureAwait(false)
                    ?? throw AuthorityException.NotRegistered("organization is not registered");
        var head = (await scope.OrganizationCatalogs.GetHeadsAsync(state.OrganizationId, cancellationToken).ConfigureAwait(false)).FirstOrDefault(h => h.CatalogTypeKey == request.CatalogTypeKey)
                   ?? throw HeadMissing();
        if (head.HeadRevision != request.ObservedHeadRevision)
        {
            throw new AuthorityException(OrganizationCatalogErrorCodes.HeadRevisionStale, 409, false, "the report names another head revision");
        }

        // Review M-2 (b): a digest equal to the committed digest, or to the previous digest while the head is Committed, is not a
        // mismatch (no block, no incident).
        var acceptable = request.ObservedPolicyDigestHex == Convert.ToHexStringLower(head.CommittedPolicyDigest)
                         || (head.HeadStateName == OrganizationCatalogHeadStates.Committed && head.PreviousPolicyDigest is { } previousDigest && request.ObservedPolicyDigestHex == Convert.ToHexStringLower(previousDigest));
        if (!acceptable && head.HeadStateName != OrganizationCatalogHeadStates.RecoveryBlocked)
        {
            var now = clock.GetUtcNow();
            if (head.HeadStateName == OrganizationCatalogHeadStates.Committed
                && await scope.OrganizationCatalogs.FindCommandAsync(head.CommittedCatalogCommandId, cancellationToken).ConfigureAwait(false) is { CommandStateName: OrganizationCatalogCommandStates.Committed } committedCommand)
            {
                // Every head of that command fails closed together.
                foreach (var (_, other) in await MovedHeadsAsync(scope, state, committedCommand, cancellationToken).ConfigureAwait(false))
                {
                    BlockHead(other, now);
                }

                committedCommand.CommandStateName = OrganizationCatalogCommandStates.RecoveryBlocked;
                committedCommand.CommandResolvedOn = now;
                committedCommand.ResolutionReasonCode = request.ReasonCode;
            }
            else
            {
                if (head.PendingCatalogCommandId is { } prepared
                    && await scope.OrganizationCatalogs.FindCommandAsync(prepared, cancellationToken).ConfigureAwait(false) is { CommandStateName: OrganizationCatalogCommandStates.Prepared } preparedCommand)
                {
                    // A Prepared command on a head now known to be inconsistent can never be committed.
                    AbandonCore(scope, state, preparedCommand, await scope.OrganizationCatalogs.GetHeadsAsync(state.OrganizationId, cancellationToken).ConfigureAwait(false), OrganizationCatalogErrorCodes.RecoveryBlocked, "MismatchReported", correlationId, now);
                }

                BlockHead(head, now);
            }

            AuditJournal.Append(scope, state, RecoveryBlockedEvent, new
            {
                catalog_type_key = head.CatalogTypeKey,
                head_revision = head.HeadRevision,
                committed_policy_digest = Convert.ToHexStringLower(head.CommittedPolicyDigest),
                observed_policy_digest = request.ObservedPolicyDigestHex,
                reason_code = request.ReasonCode,
                reported_by = "Workload",
                correlation_id = correlationId,
            }, clock);
            await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
            alerts?.Raise(new SecurityAlert("OrganizationCatalogIntegrityMismatch", "Critical", state.OrganizationId, head.OrganizationCatalogHeadId, null, "visible catalogue rows reproduce no acceptable digest; the head is RecoveryBlocked", correlationId));
        }

        return await ViewAsync(scope, head, head.CatalogTypeKey, cancellationToken).ConfigureAwait(false);
    }

    // ---- bootstrap and onboarding ----

    /// <summary>
    /// CM-2: registers all twelve heads of an existing organization (business workload identity only), accepted only while the Authority has
    /// no head for it. The nine policy heads are the empty set (provenance Command, no business data). ORGANIZATION_DEFAULTS, and
    /// LIST_DEPENDENCY / OPTION_AFFINITY when rows are supplied, are TrustOnFirstUse and accepted only where the deployment permits it
    /// (Development/Testing); otherwise <c>CATALOG_BOOTSTRAP_NOT_PERMITTED</c> and the organization stays unbootstrapped (fail closed). An
    /// identical replay returns the heads.
    /// </summary>
    public async Task<OrganizationCatalogHeads> BootstrapAsync(BootstrapOrganizationCatalogueHeadsRequest request, Guid correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.OrganizationDefaultsBody?.CatalogTypeKey != OrganizationCatalogTypeKeys.OrganizationDefaults
            || (request.ListDependencyBody is { } ld && ld.CatalogTypeKey != OrganizationCatalogTypeKeys.ListDependency)
            || (request.OptionAffinityBody is { } oa && oa.CatalogTypeKey != OrganizationCatalogTypeKeys.OptionAffinity))
        {
            throw Invalid("bootstrap bodies: ORGANIZATION_DEFAULTS, optional LIST_DEPENDENCY and OPTION_AFFINITY");
        }

        var requestDigest = CanonicalJson.Digest(CanonicalJson.SerializeBytes(request));
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var state = await scope.LockOrganizationAsync(request.OrganizationId, cancellationToken).ConfigureAwait(false)
                    ?? throw AuthorityException.NotRegistered("organization is not registered");
        // C17 (ADR-PB-013 "freeze new writes"): an offboarding organization accepts no catalogue or settings change.
        OrganizationOffboarding.OrganizationWriteFence.Require(state);
        var heads = await scope.OrganizationCatalogs.GetHeadsAsync(state.OrganizationId, cancellationToken).ConfigureAwait(false);
        if (heads.Count > 0)
        {
            // Review m-6: an identical bootstrap request returns the original outcome whatever later commands did to the heads.
            var replay = false;
            foreach (var first in await scope.OrganizationCatalogs.GetRevisionsAsync(state.OrganizationId, OrganizationCatalogTypeKeys.OrganizationDefaults, 1, cancellationToken).ConfigureAwait(false))
            {
                replay |= await scope.OrganizationCatalogs.FindCommandAsync(first.OrganizationCatalogCommandId, cancellationToken).ConfigureAwait(false) is { CommandKindName: OrganizationCatalogCommandKinds.Bootstrap } bootstrap
                          && bootstrap.CommandRequestDigest.AsSpan().SequenceEqual(requestDigest);
            }

            if (!replay)
            {
                throw new AuthorityException(OrganizationCatalogErrorCodes.AlreadyBootstrapped, 409, false, "the organization already has catalogue heads");
            }
        }
        else
        {
            var bodies = OrganizationCatalogTypeKeys.All.ToDictionary(k => k, k => new OrganizationCatalogBodyV1(k), StringComparer.Ordinal);
            var provenances = OrganizationCatalogTypeKeys.All.ToDictionary(k => k, _ => OrganizationCatalogHeadProvenances.Command, StringComparer.Ordinal);
            void Supplied(OrganizationCatalogBody? body, bool alwaysTrustOnFirstUse)
            {
                if (body is null)
                {
                    return;
                }

                var model = OrganizationCatalogBodies.ToModel(body);
                bodies[body.CatalogTypeKey] = model;
                var empty = OrganizationCatalogBodies.Digest(state.OrganizationId, model).AsSpan().SequenceEqual(OrganizationCatalogDigestV1.EmptyDigest(state.OrganizationId, body.CatalogTypeKey));
                if (alwaysTrustOnFirstUse || !empty)
                {
                    provenances[body.CatalogTypeKey] = OrganizationCatalogHeadProvenances.TrustOnFirstUse;
                }
            }

            Supplied(request.OrganizationDefaultsBody, alwaysTrustOnFirstUse: true);
            Supplied(request.ListDependencyBody, alwaysTrustOnFirstUse: false);
            Supplied(request.OptionAffinityBody, alwaysTrustOnFirstUse: false);
            if (provenances.ContainsValue(OrganizationCatalogHeadProvenances.TrustOnFirstUse) && !effectiveOptions.TrustOnFirstUseBootstrapPermitted)
            {
                throw new AuthorityException(OrganizationCatalogErrorCodes.BootstrapNotPermitted, 403, false, "trust-on-first-use bootstrap is permitted only in Development and Testing; the attested bootstrap is not implemented");
            }

            var digests = bodies.ToDictionary(b => b.Key, b => OrganizationCatalogBodies.Digest(state.OrganizationId, b.Value), StringComparer.Ordinal);
            OrganizationCatalogBodies.RequireInvariants(bodies);
            RegisterInitialHeads(scope, state, bodies, digests, provenances, OrganizationCatalogCommandKinds.Bootstrap, requestDigest, correlationId);
            await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        }

        var stored = await scope.OrganizationCatalogs.GetHeadsAsync(state.OrganizationId, cancellationToken).ConfigureAwait(false);
        var views = new List<OrganizationCatalogHeadView>();
        foreach (var key in OrganizationCatalogTypeKeys.All)
        {
            views.Add(await ViewAsync(scope, stored.FirstOrDefault(h => h.CatalogTypeKey == key), key, cancellationToken).ConfigureAwait(false));
        }

        return new OrganizationCatalogHeads(state.OrganizationId, OrganizationCatalogDigestV1.SchemeName, true, views, correlationId);
    }

    /// <summary>
    /// The onboarding hook (OD-C14b-8): the initial heads of a newly initialized organization in the caller's transaction (organization row
    /// locked, no head yet): ORGANIZATION_DEFAULTS from the operator-approved explicit country and derived defaults, every other head the
    /// empty set; provenance Command; Finalized at once (the business creates its settings row from the committed body).
    /// </summary>
    public void RegisterOnboardingHeads(IAuthorityScope scope, OrganizationAuthorizationState state, CatalogOrganizationDefaultsRowV1 defaults, Guid correlationId)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(defaults);
        var bodies = OrganizationCatalogTypeKeys.All.ToDictionary(
            k => k,
            k => k == OrganizationCatalogTypeKeys.OrganizationDefaults ? new OrganizationCatalogBodyV1(k, OrganizationDefaults: defaults) : new OrganizationCatalogBodyV1(k),
            StringComparer.Ordinal);
        var digests = bodies.ToDictionary(b => b.Key, b => OrganizationCatalogBodies.Digest(state.OrganizationId, b.Value), StringComparer.Ordinal);
        OrganizationCatalogBodies.RequireInvariants(bodies);
        var provenances = OrganizationCatalogTypeKeys.All.ToDictionary(k => k, _ => OrganizationCatalogHeadProvenances.Command, StringComparer.Ordinal);
        RegisterInitialHeads(scope, state, bodies, digests, provenances, OrganizationCatalogCommandKinds.Onboarding,
            CanonicalJson.Digest(CanonicalJson.SerializeBytes(digests.OrderBy(d => d.Key, StringComparer.Ordinal).Select(d => Convert.ToHexStringLower(d.Value)).ToList())), correlationId);
    }

    /// <summary>BL-LANG-01 (C-245): the onboarding hook for an approved explicit permitted-language set (same transaction as <see cref="RegisterOnboardingHeads"/>).</summary>
    public void RegisterOnboardingLanguageEntitlement(IAuthorityScope scope, OrganizationAuthorizationState state, IReadOnlyList<string> permittedLanguageCodes, string defaultLanguageCode, Guid platformOperatorId, Guid correlationId) =>
        OrganizationLanguageEntitlementService.RegisterInitial(scope, state, permittedLanguageCodes, defaultLanguageCode, platformOperatorId, correlationId, clock);

    private void RegisterInitialHeads(IAuthorityScope scope, OrganizationAuthorizationState state, Dictionary<string, OrganizationCatalogBodyV1> bodies, Dictionary<string, byte[]> digests,
        Dictionary<string, string> provenances, string commandKind, byte[] requestDigest, Guid correlationId)
    {
        var now = clock.GetUtcNow();
        var command = new OrganizationCatalogCommand
        {
            OrganizationCatalogCommandId = Guid.CreateVersion7(),
            OrganizationId = state.OrganizationId,
            CommandKindName = commandKind,
            CommandRequestDigest = requestDigest,
            CommandStateName = OrganizationCatalogCommandStates.Finalized,
            CorrelationIdentifier = correlationId,
            CommandPreparedOn = now,
            CommandExpiresOn = now.Add(PreparedLifetime),
            CommandCommittedOn = now,
            CommandResolvedOn = now,
        };
        scope.OrganizationCatalogs.AddCommand(command);
        var journalHeads = new List<object>();
        foreach (var key in OrganizationCatalogTypeKeys.All)
        {
            var normalized = OrganizationCatalogBodies.Normalize(bodies[key]);
            scope.OrganizationCatalogs.AddRevision(new OrganizationCatalogHeadRevision
            {
                OrganizationCatalogHeadRevisionId = Guid.CreateVersion7(),
                OrganizationId = state.OrganizationId,
                CatalogTypeKey = key,
                HeadRevision = 1,
                OrganizationCatalogCommandId = command.OrganizationCatalogCommandId,
                PolicyDigest = digests[key],
                PolicyBodyJson = CanonicalJson.Serialize(normalized),
                DigestSchemeName = OrganizationCatalogDigestV1.SchemeName,
                RevisionCreatedOn = now,
            });
            scope.OrganizationCatalogs.AddHead(new OrganizationCatalogHead
            {
                OrganizationCatalogHeadId = Guid.CreateVersion7(),
                OrganizationId = state.OrganizationId,
                CatalogTypeKey = key,
                HeadRevision = 1,
                CommittedPolicyDigest = digests[key],
                CommittedCatalogCommandId = command.OrganizationCatalogCommandId,
                HeadProvenanceName = provenances[key],
                BaselineProvenanceName = provenances[key],
                HeadStateName = OrganizationCatalogHeadStates.Finalized,
                HeadCreatedOn = now,
                HeadModifiedOn = now,
            });
            journalHeads.Add(new { catalog_type_key = key, head_revision = 1, head_provenance = provenances[key], policy_digest = Convert.ToHexStringLower(digests[key]), policy_body = normalized });
        }

        AuditJournal.Append(scope, state, BootstrappedEvent, new
        {
            organization_catalog_command_id = command.OrganizationCatalogCommandId,
            command_kind = commandKind,
            heads = journalHeads,
            digest_scheme = OrganizationCatalogDigestV1.SchemeName,
            correlation_id = correlationId,
        }, clock);
    }

    // ---- helpers ----

    private static (Dictionary<string, long> Expected, Dictionary<string, OrganizationCatalogBodyV1> Candidates) ValidateShape(PrepareOrganizationCatalogCommandRequest request)
    {
        if (request.OrganizationCatalogCommandId == Guid.Empty || request.CommandKindName is null || !OrganizationCatalogCommandKinds.Submittable.Contains(request.CommandKindName))
        {
            throw Invalid("a command id and a submittable command kind are required");
        }

        if (request.ChangeReason is { } reason && (reason.Length > MaximumReasonLength || reason.Any(char.IsControl) || !reason.IsNormalized(System.Text.NormalizationForm.FormC)))
        {
            throw Invalid($"change_reason: at most {MaximumReasonLength} NFC characters without control characters");
        }

        var expectedList = request.ExpectedHeadRevisions ?? [];
        var bodies = request.CandidateBodies ?? [];
        if (expectedList.Count is < 1 or > 12 || expectedList.Any(e => e is null || !OrganizationCatalogTypeKeys.IsKnown(e.CatalogTypeKey) || e.HeadRevision < 1)
            || expectedList.Select(e => e.CatalogTypeKey).Distinct(StringComparer.Ordinal).Count() != expectedList.Count)
        {
            throw Invalid("expected_head_revisions: 1..12 distinct known head keys with revisions ≥ 1");
        }

        if (bodies.Count is < 1 or > 12 || bodies.Any(b => b is null || !OrganizationCatalogTypeKeys.IsKnown(b.CatalogTypeKey))
            || bodies.Select(b => b.CatalogTypeKey).Distinct(StringComparer.Ordinal).Count() != bodies.Count)
        {
            throw Invalid("candidate_bodies: 1..12 bodies of distinct known head keys");
        }

        var expected = expectedList.ToDictionary(e => e.CatalogTypeKey, e => e.HeadRevision, StringComparer.Ordinal);
        if (bodies.Any(b => !expected.ContainsKey(b.CatalogTypeKey)))
        {
            throw Invalid("every moved head must be named in expected_head_revisions");
        }

        return (expected, bodies.ToDictionary(b => b.CatalogTypeKey, OrganizationCatalogBodies.ToModel, StringComparer.Ordinal));
    }

    /// <summary>M6/M7: every expected head exists, is not RecoveryBlocked and is at the expected revision; at Prepare it has no pending command.</summary>
    private static void RequireExpected(Dictionary<string, OrganizationCatalogHead> heads, Dictionary<string, long> expected, Guid? ownCommand)
    {
        foreach (var (key, revision) in expected)
        {
            var head = heads.GetValueOrDefault(key) ?? throw HeadMissing();
            RequireNotBlocked(head);
            // At Prepare every expected head must be free; at Commit only the revision matters (another command merely Prepared on a
            // validated head has changed nothing in force, and one that committed has advanced the revision).
            if (ownCommand is null && head.PendingCatalogCommandId is not null)
            {
                throw new AuthorityException(OrganizationCatalogErrorCodes.CommandPending, 409, true, "a head the command validated against has a pending command; it is never superseded");
            }

            if (head.HeadRevision != revision)
            {
                throw new AuthorityException(OrganizationCatalogErrorCodes.HeadRevisionStale, 409, false, "an expected head revision is stale");
            }
        }
    }

    /// <summary>Review m-11: a Committed command older than the prepared lifetime that still blocks its heads is a security event and an alert.</summary>
    private async Task ReportStaleCommittedAsync(IAuthorityScope scope, OrganizationAuthorizationState state, IReadOnlyList<string> keys, DateTimeOffset now, Guid correlationId, CancellationToken cancellationToken)
    {
        var heads = await scope.OrganizationCatalogs.GetHeadsAsync(state.OrganizationId, cancellationToken).ConfigureAwait(false);
        foreach (var pendingId in heads.Where(h => keys.Contains(h.CatalogTypeKey, StringComparer.Ordinal) && h.HeadStateName == OrganizationCatalogHeadStates.Committed && h.PendingCatalogCommandId is not null)
                     .Select(h => h.PendingCatalogCommandId!.Value).Distinct().ToList())
        {
            if (await scope.OrganizationCatalogs.FindCommandAsync(pendingId, cancellationToken).ConfigureAwait(false) is { CommandStateName: OrganizationCatalogCommandStates.Committed, CommandCommittedOn: { } committedOn } stale
                && now - committedOn > PreparedLifetime)
            {
                AuditJournal.Append(scope, state, StaleCommittedEvent, new { organization_catalog_command_id = stale.OrganizationCatalogCommandId, committed_on = committedOn, correlation_id = correlationId }, clock);
                alerts?.Raise(new SecurityAlert("OrganizationCatalogCommittedCommandStale", "Warning", state.OrganizationId, stale.OrganizationCatalogCommandId, null, "a committed catalogue command has not been finalized", correlationId));
            }
        }
    }

    private async Task AbandonExpiredAsync(IAuthorityScope scope, OrganizationAuthorizationState state, IEnumerable<OrganizationCatalogHead> heads, DateTimeOffset now, Guid correlationId, CancellationToken cancellationToken)
    {
        foreach (var pendingId in heads.Where(h => h.PendingCatalogCommandId is not null).Select(h => h.PendingCatalogCommandId!.Value).Distinct().ToList())
        {
            if (await scope.OrganizationCatalogs.FindCommandAsync(pendingId, cancellationToken).ConfigureAwait(false) is { CommandStateName: OrganizationCatalogCommandStates.Prepared } prepared
                && prepared.CommandExpiresOn <= now)
            {
                AbandonCore(scope, state, prepared, await scope.OrganizationCatalogs.GetHeadsAsync(state.OrganizationId, cancellationToken).ConfigureAwait(false), OrganizationCatalogErrorCodes.CommandExpired, "Expired", correlationId, now);
            }
        }
    }

    private void AbandonCore(IAuthorityScope scope, OrganizationAuthorizationState state, OrganizationCatalogCommand command, IEnumerable<OrganizationCatalogHead> heads, string reasonCode, string step, Guid correlationId, DateTimeOffset now)
    {
        foreach (var head in heads.Where(h => h.PendingCatalogCommandId == command.OrganizationCatalogCommandId))
        {
            head.PendingCatalogCommandId = null;
            head.HeadModifiedOn = now;
        }

        command.CommandStateName = OrganizationCatalogCommandStates.Abandoned;
        command.CommandResolvedOn = now;
        command.ResolutionReasonCode = reasonCode.Length <= 64 ? reasonCode : reasonCode[..64];
        AuditJournal.Append(scope, state, AbandonedEvent, new
        {
            organization_catalog_command_id = command.OrganizationCatalogCommandId,
            command_kind = command.CommandKindName,
            step,
            reason_code = command.ResolutionReasonCode,
            correlation_id = correlationId,
        }, clock);
    }

    /// <summary>The committed body of every head (what is in force; a Prepared candidate is not).</summary>
    private static async Task<Dictionary<string, OrganizationCatalogBodyV1>> CommittedBodiesAsync(IAuthorityScope scope, Dictionary<string, OrganizationCatalogHead> heads, CancellationToken cancellationToken)
    {
        var bodies = new Dictionary<string, OrganizationCatalogBodyV1>(StringComparer.Ordinal);
        foreach (var head in heads.Values)
        {
            var stored = await scope.OrganizationCatalogs.FindRevisionAsync(head.CommittedCatalogCommandId, head.CatalogTypeKey, cancellationToken).ConfigureAwait(false)
                         ?? throw new InvalidOperationException("a catalogue head has no stored committed body");
            bodies[head.CatalogTypeKey] = OrganizationCatalogBodies.Parse(stored.PolicyBodyJson);
        }

        return bodies;
    }

    /// <summary>§3.8 permission per moved head; OD-C14b-9 (a), M1, M2, m-1 for every FIELD_OPTION row that actually changes.</summary>
    private static async Task AuthorizeAsync(IAuthorityScope scope, Guid organizationId, DesiredStateGraph graph, Guid userId, Dictionary<string, OrganizationCatalogBodyV1> committed,
        Dictionary<string, OrganizationCatalogBodyV1> candidates, CancellationToken cancellationToken)
    {
        foreach (var (key, candidate) in candidates)
        {
            foreach (var permission in OrganizationCatalogPermissions.Required(key, committed.GetValueOrDefault(key), candidate))
            {
                if (!OrganizationCatalogPermissions.Holds(graph, organizationId, userId, permission))
                {
                    throw new AuthorityException(OrganizationCatalogErrorCodes.PermissionRequired, 403, false, $"{permission} is required");
                }
            }
        }

        if (candidates.TryGetValue(OrganizationCatalogTypeKeys.FieldOption, out var fieldOptions))
        {
            await RequireReadableFormsAsync(scope, organizationId, graph, userId, committed.GetValueOrDefault(OrganizationCatalogTypeKeys.FieldOption), fieldOptions, cancellationToken).ConfigureAwait(false);
        }
    }

    private static Dictionary<string, byte[]> Digests(Guid organizationId, Dictionary<string, OrganizationCatalogHead> heads, Dictionary<string, OrganizationCatalogBodyV1> candidates)
    {
        var digests = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var (key, candidate) in candidates)
        {
            var digest = OrganizationCatalogBodies.Digest(organizationId, candidate);
            if (digest.AsSpan().SequenceEqual(heads[key].CommittedPolicyDigest))
            {
                throw new AuthorityException(OrganizationCatalogErrorCodes.NoChange, 422, false, "a moved head's candidate equals its committed state");
            }

            digests[key] = digest;
        }

        return digests;
    }

    /// <summary>
    /// m-4: the cross-head invariants over the committed bodies of every head with this command's candidates applied. BL-LANG-01: when the
    /// organization has a language entitlement and the command moves ORGANIZATION_DEFAULTS or LANGUAGE, the resulting default language must
    /// be effective (permitted and not awaiting enablement), re-checked at Commit like every other check.
    /// </summary>
    private static void RequireInvariants(Dictionary<string, OrganizationCatalogHead> heads, Dictionary<string, OrganizationCatalogBodyV1> committed, Dictionary<string, OrganizationCatalogBodyV1> candidates,
        IReadOnlyList<ReferenceListDependency>? referenceDependencies = null, OrganizationLanguageEntitlementRow? languageEntitlement = null)
    {
        if (!candidates.Keys.Any(OrganizationCatalogPermissions.AffectsInvariants))
        {
            return;
        }

        foreach (var key in OrganizationCatalogPermissions.InvariantHeads)
        {
            RequireNotBlocked(heads.GetValueOrDefault(key) ?? throw HeadMissing());
        }

        var effective = new Dictionary<string, OrganizationCatalogBodyV1>(committed, StringComparer.Ordinal);
        foreach (var (key, candidate) in candidates)
        {
            effective[key] = candidate;
        }

        OrganizationCatalogBodies.RequireInvariants(effective, referenceDependencies);
        if (languageEntitlement is not null && (candidates.ContainsKey(OrganizationCatalogTypeKeys.OrganizationDefaults) || candidates.ContainsKey(OrganizationCatalogTypeKeys.Language)))
        {
            var defaults = (effective.TryGetValue(OrganizationCatalogTypeKeys.OrganizationDefaults, out var defaultsBody) ? defaultsBody.OrganizationDefaults : null) ?? OrganizationCatalogBodies.SystemDefaults;
            if (!OrganizationLanguageEntitlementRules.IsEffective(languageEntitlement, defaults.DefaultLanguageCode))
            {
                throw new AuthorityException(OrganizationLanguageEntitlementErrorCodes.NotPermitted, 422, false, "the default language is not permitted for the organization or awaits its enablement");
            }
        }
    }

    private static void RequireNotBlocked(OrganizationCatalogHead head)
    {
        if (head.HeadStateName == OrganizationCatalogHeadStates.RecoveryBlocked)
        {
            throw new AuthorityException(OrganizationCatalogErrorCodes.RecoveryBlocked, 409, false, "a catalogue head is RecoveryBlocked");
        }
    }

    private static void RequireNotQuarantined(OrganizationAuthorizationState state)
    {
        if (state.IntegrityQuarantineEnabled)
        {
            throw AuthorityException.Quarantined("organization quarantined");
        }
    }

    private static void BlockHead(OrganizationCatalogHead head, DateTimeOffset now)
    {
        head.HeadStateName = OrganizationCatalogHeadStates.RecoveryBlocked;
        head.PreviousPolicyDigest = null;
        head.PendingCatalogCommandId = null;
        head.HeadModifiedOn = now;
    }

    /// <summary>
    /// Every FIELD_OPTION row that actually changes (added, removed, flag or form changed) names a registered, active form of the organization
    /// that the user may already read through a DIRECT design or create_record grant (M1, M2); a user with create_record only may restrict
    /// only options of the form's latest registered published version (m-1). One code for absent, foreign, inactive and unreadable.
    /// </summary>
    private static async Task RequireReadableFormsAsync(IAuthorityScope scope, Guid organizationId, DesiredStateGraph graph, Guid userId, OrganizationCatalogBodyV1? previous, OrganizationCatalogBodyV1 candidate, CancellationToken cancellationToken)
    {
        var before = (previous?.OptionPolicies ?? []).ToDictionary(p => p.CatalogOptionId);
        var after = (candidate.OptionPolicies ?? []).Where(p => p is not null).GroupBy(p => p.CatalogOptionId).ToDictionary(g => g.Key, g => g.First());
        var changed = new List<(Guid OptionId, Guid FormId)>();
        foreach (var (id, row) in after)
        {
            if (!before.TryGetValue(id, out var old) || old.IsOptionEnabled != row.IsOptionEnabled || old.FormDefinitionId != row.FormDefinitionId)
            {
                changed.Add((id, row.FormDefinitionId ?? Guid.Empty));
                if (old?.FormDefinitionId is { } oldForm && oldForm != row.FormDefinitionId)
                {
                    changed.Add((id, oldForm));
                }
            }
        }

        changed.AddRange(before.Values.Where(p => !after.ContainsKey(p.CatalogOptionId)).Select(p => (p.CatalogOptionId, p.FormDefinitionId ?? Guid.Empty)));
        var publishedOptions = new Dictionary<(Guid FormId, bool Designer), HashSet<Guid>>();
        foreach (var (optionId, formId) in changed)
        {
            var form = formId == Guid.Empty ? null : await scope.FindResourceAsync(organizationId, ResourceTypeNames.FormDefinition, formId, cancellationToken).ConfigureAwait(false);
            var designer = form is not null && graph.HasEdge(ResourceTypeNames.FormDefinition, formId, "designer", ResourceTypeNames.User, userId);
            var formUser = form is not null && graph.HasEdge(ResourceTypeNames.FormDefinition, formId, "form_user", ResourceTypeNames.User, userId);
            if (!ResourceLifecycleStates.IsLive(form) || !(designer || formUser))
            {
                throw EntryUnavailable();
            }

            // Review M-3: for every caller, the option must belong to a Registered publication of the named form (a designer: any of its
            // registered versions; create_record only: the latest one, m-1). Draft-only options cannot be restricted until published — a
            // stated narrowing. One non-disclosing code for every failure.
            if (!publishedOptions.TryGetValue((formId, designer), out var options))
            {
                if (designer)
                {
                    options = (await scope.OrganizationCatalogs.GetRegisteredFieldManifestsAsync(organizationId, formId, cancellationToken).ConfigureAwait(false))
                        .SelectMany(m => FieldSearchRules.ReadManifest(m)).SelectMany(f => f.Options ?? []).Select(o => o.FieldOptionId).ToHashSet();
                }
                else
                {
                    var publication = await scope.ImportAuthorizations.FindLatestRegisteredPublicationAsync(organizationId, formId, cancellationToken).ConfigureAwait(false);
                    options = publication is null ? [] : FieldSearchRules.ReadManifest(publication.FieldManifestJson).SelectMany(f => f.Options ?? []).Select(o => o.FieldOptionId).ToHashSet();
                }

                publishedOptions[(formId, designer)] = options;
            }

            if (!options.Contains(optionId))
            {
                throw EntryUnavailable();
            }
        }
    }

    private static async Task<List<(OrganizationCatalogHeadRevision Revision, OrganizationCatalogHead Head)>> MovedHeadsAsync(IAuthorityScope scope, OrganizationAuthorizationState state, OrganizationCatalogCommand command, CancellationToken cancellationToken)
    {
        var revisions = await scope.OrganizationCatalogs.GetRevisionsOfCommandAsync(command.OrganizationCatalogCommandId, cancellationToken).ConfigureAwait(false);
        var heads = (await scope.OrganizationCatalogs.GetHeadsAsync(state.OrganizationId, cancellationToken).ConfigureAwait(false)).ToDictionary(h => h.CatalogTypeKey, StringComparer.Ordinal);
        var moved = revisions.Select(r => (Revision: r, Head: heads[r.CatalogTypeKey])).ToList();
        if (moved.Any(m => m.Head.CommittedCatalogCommandId != command.OrganizationCatalogCommandId || m.Head.PendingCatalogCommandId != command.OrganizationCatalogCommandId))
        {
            throw new InvalidOperationException("catalogue head pointers and the committed command disagree");
        }

        return moved;
    }

    private static async Task<OrganizationCatalogCommand> RequireOwnCommandAsync(IAuthorityScope scope, OrganizationAuthorizationState state, VerifiedActor? actor, Guid commandId, CancellationToken cancellationToken)
    {
        var command = await scope.OrganizationCatalogs.FindCommandAsync(commandId, cancellationToken).ConfigureAwait(false);
        if (command is null || command.OrganizationId != state.OrganizationId)
        {
            throw new AuthorityException(AuthorityErrorCodes.NotFound, 404, false);
        }

        if (actor is not null)
        {
            var bound = await ActorResolver.BindAsync(scope, state.OrganizationId, actor, cancellationToken).ConfigureAwait(false);
            if (command.ActorIdentityBindingId != bound.Binding.IdentityBindingId)
            {
                throw new AuthorityException(AuthorityErrorCodes.NotFound, 404, false); // only the issuing user (or the business workload)
            }
        }

        return command;
    }

    private static async Task<OrganizationCatalogHeadView> ViewAsync(IAuthorityScope scope, OrganizationCatalogHead? head, string key, CancellationToken cancellationToken)
    {
        if (head is null)
        {
            return new OrganizationCatalogHeadView(key, OrganizationCatalogHeadStates.Missing, 0, null, null, null, null, null, null);
        }

        PendingCatalogCommand? pending = null;
        if (head.PendingCatalogCommandId is { } pendingId && await scope.OrganizationCatalogs.FindCommandAsync(pendingId, cancellationToken).ConfigureAwait(false) is { } command)
        {
            var candidate = await scope.OrganizationCatalogs.FindRevisionAsync(pendingId, key, cancellationToken).ConfigureAwait(false)
                            ?? throw new InvalidOperationException("a pending catalogue command has no body");
            pending = new PendingCatalogCommand(pendingId, command.CommandStateName, candidate.HeadRevision, Convert.ToHexStringLower(candidate.PolicyDigest), command.CommandPreparedOn, command.CommandExpiresOn);
        }

        return new OrganizationCatalogHeadView(key, head.HeadStateName, head.HeadRevision, Convert.ToHexStringLower(head.CommittedPolicyDigest), head.CommittedCatalogCommandId,
            head.PreviousPolicyDigest is { } previous ? Convert.ToHexStringLower(previous) : null, head.HeadProvenanceName, head.HeadModifiedOn, pending,
            head.PreviousPolicyDigest is null ? null : head.HeadRevision - 1, head.BaselineProvenanceName);
    }

    private static async Task<OrganizationCatalogCommandView> CommandViewAsync(IAuthorityScope scope, OrganizationCatalogCommand command, Guid correlationId, CancellationToken cancellationToken)
    {
        var revisions = await scope.OrganizationCatalogs.GetRevisionsOfCommandAsync(command.OrganizationCatalogCommandId, cancellationToken).ConfigureAwait(false);
        var moved = new List<OrganizationCatalogCommandHead>();
        foreach (var revision in revisions.OrderBy(r => r.CatalogTypeKey, StringComparer.Ordinal))
        {
            string previousDigest = string.Empty;
            foreach (var candidate in await scope.OrganizationCatalogs.GetRevisionsAsync(command.OrganizationId, revision.CatalogTypeKey, revision.HeadRevision - 1, cancellationToken).ConfigureAwait(false))
            {
                if (await scope.OrganizationCatalogs.FindCommandAsync(candidate.OrganizationCatalogCommandId, cancellationToken).ConfigureAwait(false) is { CommandStateName: not (OrganizationCatalogCommandStates.Prepared or OrganizationCatalogCommandStates.Abandoned) })
                {
                    previousDigest = Convert.ToHexStringLower(candidate.PolicyDigest);
                }
            }

            moved.Add(new OrganizationCatalogCommandHead(revision.CatalogTypeKey, revision.HeadRevision - 1, revision.HeadRevision, previousDigest, Convert.ToHexStringLower(revision.PolicyDigest)));
        }

        var validated = System.Text.Json.JsonSerializer.Deserialize<List<CatalogPolicyFenceEntry>>(command.ValidatedHeadRevisionsJson, CanonicalJson.Options) ?? [];
        return new OrganizationCatalogCommandView(command.OrganizationCatalogCommandId, command.OrganizationId, command.CommandKindName, command.CommandStateName, moved, validated,
            command.CommandPreparedOn, command.CommandExpiresOn, command.CommandCommittedOn, command.CommandResolvedOn, command.ResolutionReasonCode, correlationId);
    }

    private static void RequireKnown(string? key)
    {
        if (!OrganizationCatalogTypeKeys.IsKnown(key))
        {
            throw Invalid("unknown catalog_type_key");
        }
    }

    private static void RequireReasonCode(string? reasonCode)
    {
        if (reasonCode is null || !ReasonCodePattern().IsMatch(reasonCode))
        {
            throw Invalid("an upper-case reason code is required");
        }
    }

    private static AuthorityException EntryUnavailable() => new(OrganizationCatalogErrorCodes.EntryUnavailable, 422, false, "a field option restriction names a form or option that is not available to the caller");

    private static AuthorityException HeadMissing() => new(OrganizationCatalogErrorCodes.HeadMissing, 409, false, "the organization has no catalogue head for a key; it is not bootstrapped");

    private static AuthorityException Invalid(string detail) => new(OrganizationCatalogErrorCodes.BodyInvalid, 422, false, detail);
}
