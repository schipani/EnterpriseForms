using System.Text.RegularExpressions;
using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Common.Ports;
using AuthorizationAuthority.Application.Features.Journal;
using AuthorizationAuthority.Application.Features.SecurityCommands;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.Imports;
using AuthorizationAuthority.Domain.Features.Organizations;
using EnterpriseForms.Integrity.Imports;

namespace AuthorizationAuthority.Application.Features.Imports;

/// <summary>
/// Phase C13 WP1 (WP-0 §3.4, §3.6, §4): the Authority import-authorization service. User-assertion calls on the export-authorization
/// pattern; every decision is from Authority facts only (the desired-state graph under the organization's state, the C-188 publication
/// registry, sessions, the resource registry, content heads and manifest leaves). It journals its decisions on the non-gating audit stream
/// and holds its state in <c>import_authorizations</c> and <c>import_authorization_items</c>. <b>No call is a security command and no call
/// advances the organization authorization revision.</b> Record registration is the separate, batched <c>RegisterImportedRecords</c>
/// security command (CommandPlanner), and content Prepare/Commit of an import-registered record without a first head is guarded by
/// <see cref="ImportContentGuard"/>.
/// </summary>
public sealed partial class ImportAuthorizationService(IAuthorityStore store, TimeProvider clock, ImportAuthorizationOptions options, HumanCommandStepUpGate stepUp)
{
    [GeneratedRegex("^[A-Z][A-Z0-9_]{0,63}$", RegexOptions.CultureInvariant)]
    private static partial Regex ReasonCodePattern();

    private const int MaximumEvidencePage = 250;

    /// <summary>
    /// ApproveImport (step-up). Creates the authorization and its approved items once per job (journal <c>ImportAuthorized</c>); an identical
    /// replay by the same user returns it unchanged; any other request for the same job is refused (409 <c>IMPORT_AUTHORIZATION_CONFLICT</c>).
    /// Checks, in order: the request shape and bounds; the session; step-up; the gate; every form registered, <c>import_records</c> and
    /// <c>create_record</c> on every form, the version and layout digest current; the owner; every derived record id unregistered and
    /// unreserved.
    /// </summary>
    public async Task<ImportAuthorizationResult> ApproveAsync(VerifiedActor actor, ApproveImportRequest request, Guid correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var normalized = Normalize(request);
        var sessionDigest = ImportRules.SessionDigest(request.SessionDigestBase64);
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var state = await scope.LockOrganizationAsync(request.OrganizationId, cancellationToken).ConfigureAwait(false)
                    ?? throw AuthorityException.NotRegistered("organization is not registered");
        // C17: an offboarding organization accepts no new import.
        OrganizationOffboarding.OrganizationWriteFence.Require(state);
        var bound = await ActorResolver.BindAsync(scope, state.OrganizationId, actor, cancellationToken).ConfigureAwait(false);
        var now = clock.GetUtcNow();
        var session = await ImportRules.RequireSessionAsync(scope, state.OrganizationId, sessionDigest, bound, now, cancellationToken).ConfigureAwait(false);
        try
        {
            stepUp.RequireStepUp(request.StepUpEvidence);
            OrganizationGate.RequireOpen(await OrganizationGate.EvaluateAsync(scope, state, cancellationToken).ConfigureAwait(false));
            var existing = await scope.ImportAuthorizations.FindByJobAsync(state.OrganizationId, request.ImportJobId, cancellationToken).ConfigureAwait(false);
            if (existing is not null)
            {
                if (existing.RequestedByAuthorityUserId != bound.AuthorityUserId)
                {
                    throw AuthorizationNotFound();
                }

                if (!existing.ApprovalRequestDigest.AsSpan().SequenceEqual(normalized.RequestDigest))
                {
                    throw new AuthorityException(ImportErrorCodes.AuthorizationConflict, 409, false, "the job already has an approval with other inputs; a new dry run and approval need a new job");
                }

                ImportRules.RequireLive(existing, now);
                return await ResultAsync(scope, existing, [], state.AuthorizationRevision, correlationId, cancellationToken).ConfigureAwait(false);
            }

            var (sourceWithheld, sourceExcluded) = await RequirePartialSourceAcknowledgementAsync(scope, state.OrganizationId, request, cancellationToken).ConfigureAwait(false);
            var graph = new DesiredStateGraph(await scope.GetActiveEdgesAsync(state.OrganizationId, cancellationToken).ConfigureAwait(false));
            await ImportRules.RequireFormsAsync(scope, state.OrganizationId, graph, bound.AuthorityUserId, normalized.FormVersions, approving: true, cancellationToken).ConfigureAwait(false);
            await ImportRules.RequireOwnerAsync(scope, state.OrganizationId, graph, bound.AuthorityUserId, request.OwnerSubjectKind, request.OwnerTeamId, cancellationToken).ConfigureAwait(false);
            var recordIds = normalized.Items.Select(i => i.FormRecordId).ToList();
            if ((await scope.GetResourcesAsync(state.OrganizationId, ResourceTypeNames.FormRecord, recordIds, cancellationToken).ConfigureAwait(false)).Count > 0
                || (await scope.ImportAuthorizations.FindItemsByRecordAsync(state.OrganizationId, recordIds, cancellationToken).ConfigureAwait(false)).Count > 0)
            {
                throw new AuthorityException(ImportErrorCodes.RecordIdUnavailable, 409, false, "a derived record id is already registered or reserved by another import");
            }

            var authorization = new ImportAuthorization
            {
                ImportAuthorizationId = Guid.CreateVersion7(),
                OrganizationId = state.OrganizationId,
                ImportJobId = request.ImportJobId,
                RequestedByAuthorityUserId = bound.AuthorityUserId,
                RequestedByIdentityBindingId = bound.Binding.IdentityBindingId,
                BoundAuthenticatedSessionId = session.AuthenticatedSessionId,
                BoundSessionDigest = sessionDigest,
                SessionBoundOn = now,
                ApprovalRequestDigest = normalized.RequestDigest,
                DryRunDigest = Convert.FromHexString(request.DryRunDigestHex),
                PartsDigest = Convert.FromHexString(request.PartsDigestHex),
                JobSeedDigest = Convert.FromHexString(request.JobSeedDigestHex),
                ApprovedItemSetDigest = Convert.FromHexString(normalized.ItemSetDigestHex),
                OwnerSubjectKindName = request.OwnerSubjectKind,
                OwnerTeamId = request.OwnerTeamId,
                ApprovedFormVersionsJson = CanonicalJson.Serialize(normalized.FormVersions),
                ApprovedItemCount = normalized.Items.Count,
                ApprovedDocumentEntryCount = normalized.Items.Sum(i => i.DocumentEntries.Count),
                ApprovedAuthorizationRevision = state.AuthorizationRevision,
                ApprovedOn = now,
                OriginalExpiresOn = now.AddHours(options.ApprovalLifetimeHours),
                AuthorizationExpiresOn = now.AddHours(options.ApprovalLifetimeHours),
                SourceExportAuthorizationId = request.SourceExportAuthorizationId,
                SourceManifestSha256 = request.SourceManifestSha256Hex is { } source ? Convert.FromHexString(source) : null,
                SourceWithheldDocumentCount = sourceWithheld,
                SourceExcludedChallengedRecordCount = sourceExcluded,
                AcknowledgedPartialSourceManifestSha256 = sourceWithheld > 0 || sourceExcluded > 0 ? Convert.FromHexString(request.AcknowledgedPartialSourceManifestSha256Hex!) : null,
            };
            var recordsByPath = normalized.Items.ToDictionary(i => i.ItemPath, i => i.FormRecordId, StringComparer.Ordinal);
            scope.ImportAuthorizations.Add(authorization);
            scope.ImportAuthorizations.AddItems(normalized.Items.Select((item, ordinal) => new ImportAuthorizationItem
            {
                ImportAuthorizationItemId = Guid.CreateVersion7(),
                ImportAuthorizationId = authorization.ImportAuthorizationId,
                OrganizationId = state.OrganizationId,
                ItemOrdinal = ordinal,
                SourceRowNumber = item.RowNumber,
                ItemPath = item.ItemPath,
                ParentItemPath = item.ParentItemPath,
                FormDefinitionId = item.FormDefinitionId,
                FormVersionId = item.FormVersionId,
                FormRelationshipDefinitionId = item.FormRelationshipDefinitionId,
                DerivedFormRecordId = item.FormRecordId,
                ParentFormRecordId = item.ParentItemPath is { } parent ? recordsByPath[parent] : null,
                ItemCandidateDigest = Convert.FromHexString(item.ItemCandidateDigestHex),
                DocumentEntriesJson = CanonicalJson.Serialize(item.DocumentEntries),
                DocumentEntryCount = item.DocumentEntries.Count,
            }).ToList());
            AuditJournal.Append(scope, state, ImportJournalKinds.Authorized, new AuthorizedBody(authorization.ImportAuthorizationId, authorization.ImportJobId, bound.AuthorityUserId,
                normalized.FormVersions.Select(f => f.FormDefinitionId).ToList(), authorization.ApprovedItemCount, normalized.Items.Count(i => i.ParentItemPath is null), authorization.ApprovedDocumentEntryCount,
                authorization.OwnerSubjectKindName, authorization.OwnerTeamId, request.DryRunDigestHex, request.PartsDigestHex, request.JobSeedDigestHex, normalized.ItemSetDigestHex,
                authorization.AuthorizationExpiresOn, state.AuthorizationRevision, correlationId, sourceWithheld, sourceExcluded), clock);
            await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
            return await ResultAsync(scope, authorization, [], state.AuthorizationRevision, correlationId, cancellationToken).ConfigureAwait(false);
        }
        catch (AuthorityException refused) when (IsJournaledRefusal(refused))
        {
            // Nothing of the approval was staged before the refusal: the scope commits the refusal evidence only.
            AuditJournal.Append(scope, state, ImportJournalKinds.Refused, new RefusedBody(null, request.ImportJobId, bound.AuthorityUserId, "Approve", refused.ErrorCode,
                normalized.Items.Count, normalized.FormVersions.Count, state.AuthorizationRevision, correlationId), clock);
            await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// CheckImport (every step, content commit and document Begin/Commit): the caller's own authorization from its bound live session, not
    /// revoked or expired, the gate open, <c>import_records</c> and <c>create_record</c> still held on every form, every form's current version
    /// and layout digest the approved ones, and the owner team membership still held. Returns the bound digests and the requested approved
    /// items. Records and journals nothing; every refusal is an error.
    /// </summary>
    public async Task<ImportAuthorizationResult> CheckAsync(VerifiedActor actor, Guid importAuthorizationId, CheckImportRequest request, Guid correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var paths = request.ItemPaths ?? [];
        if (paths.Count > ImportRules.MaximumCheckedItemPaths || paths.Any(p => !ImportApprovedItemSetV1.IsItemPath(p)) || paths.Distinct(StringComparer.Ordinal).Count() != paths.Count)
        {
            throw AuthorityException.Invalid($"item_paths: at most {ImportRules.MaximumCheckedItemPaths} distinct item paths");
        }

        var sessionDigest = ImportRules.SessionDigest(request.SessionDigestBase64);
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var (state, bound, authorization) = await RequireOwnAsync(scope, request.OrganizationId, importAuthorizationId, actor, lockOrganization: false, cancellationToken).ConfigureAwait(false);
        var now = clock.GetUtcNow();
        var session = await ImportRules.RequireSessionAsync(scope, state.OrganizationId, sessionDigest, bound, now, cancellationToken).ConfigureAwait(false);
        ImportRules.RequireLive(authorization, now);
        if (authorization.BoundAuthenticatedSessionId != session.AuthenticatedSessionId)
        {
            throw ResumeRequired();
        }

        OrganizationGate.RequireOpen(await OrganizationGate.EvaluateAsync(scope, state, cancellationToken).ConfigureAwait(false));
        await RequireCurrentAsync(scope, state.OrganizationId, bound.AuthorityUserId, authorization, cancellationToken).ConfigureAwait(false);
        var result = await ResultAsync(scope, authorization, paths, state.AuthorizationRevision, correlationId, cancellationToken).ConfigureAwait(false);
        var after = await scope.ReadOrganizationAsync(state.OrganizationId, cancellationToken).ConfigureAwait(false);
        if (after is null || after.AuthorizationRevision != state.AuthorizationRevision)
        {
            throw AuthorityException.NotReady("authorization state moved during the import check");
        }

        return result;
    }

    /// <summary>
    /// RebindImportSession (step-up): moves the binding to the calling live session of the same user after a new sign-in, with the same
    /// current-state checks as Check. The items, digests and form versions never change; the expiry is extended once, by the bounded
    /// extension, from the original expiry. A revoked or expired authorization cannot be rebound. Journal <c>ImportAuthorizationRebound</c>.
    /// </summary>
    public async Task<ImportAuthorizationResult> RebindAsync(VerifiedActor actor, Guid importAuthorizationId, RebindImportSessionRequest request, Guid correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var sessionDigest = ImportRules.SessionDigest(request.SessionDigestBase64);
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var (state, bound, authorization) = await RequireOwnAsync(scope, request.OrganizationId, importAuthorizationId, actor, lockOrganization: true, cancellationToken).ConfigureAwait(false);
        OrganizationOffboarding.OrganizationWriteFence.Require(state); // C17: no import resumes in an offboarding organization
        var now = clock.GetUtcNow();
        var session = await ImportRules.RequireSessionAsync(scope, state.OrganizationId, sessionDigest, bound, now, cancellationToken).ConfigureAwait(false);
        try
        {
            stepUp.RequireStepUp(request.StepUpEvidence);
            ImportRules.RequireLive(authorization, now);
            OrganizationGate.RequireOpen(await OrganizationGate.EvaluateAsync(scope, state, cancellationToken).ConfigureAwait(false));
            await RequireCurrentAsync(scope, state.OrganizationId, bound.AuthorityUserId, authorization, cancellationToken).ConfigureAwait(false);
        }
        catch (AuthorityException refused) when (IsJournaledRefusal(refused))
        {
            AuditJournal.Append(scope, state, ImportJournalKinds.Refused, new RefusedBody(authorization.ImportAuthorizationId, authorization.ImportJobId, bound.AuthorityUserId, "Rebind", refused.ErrorCode,
                authorization.ApprovedItemCount, null, state.AuthorizationRevision, correlationId), clock);
            await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
            throw;
        }

        if (authorization.BoundAuthenticatedSessionId != session.AuthenticatedSessionId)
        {
            authorization.BoundAuthenticatedSessionId = session.AuthenticatedSessionId;
            authorization.BoundSessionDigest = sessionDigest;
            authorization.SessionBoundOn = now;
            authorization.SessionRebindCount++;
            var extended = false;
            if (authorization.ExpiryExtendedOn is null && options.RebindExtensionHours > 0)
            {
                authorization.AuthorizationExpiresOn = authorization.OriginalExpiresOn.AddHours(options.RebindExtensionHours);
                authorization.ExpiryExtendedOn = now;
                extended = true;
            }

            AuditJournal.Append(scope, state, ImportJournalKinds.Rebound, new ReboundBody(authorization.ImportAuthorizationId, authorization.ImportJobId, bound.AuthorityUserId,
                authorization.SessionRebindCount, extended, authorization.AuthorizationExpiresOn, state.AuthorizationRevision, correlationId), clock);
            await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        }

        return await ResultAsync(scope, authorization, [], state.AuthorizationRevision, correlationId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// RevokeImport (cancel, failure, expiry, abandonment): the requester (user assertion) or the business workload alone (the sweeper).
    /// Revoke-only and final: an already revoked authorization keeps its first reason; nothing is granted or restored. Journal
    /// <c>ImportAuthorizationRevoked</c>.
    /// <para>
    /// C-226 (C13 R10): the reason must be one of the closed <see cref="ImportRevocationReasons"/> permitted for the revoker (the requester:
    /// cancelled, completed, approval not bound, stopped; the workload: expired, stopped); any other is refused before anything is read. The
    /// Authority records it only when its own facts support it (<see cref="ImportRevocationReasons.Recorded"/>), so a hostile BusinessDb cannot
    /// choose the reason in the journal. The journal also records the Authority-held approved, registered and first-committed counts.
    /// </para>
    /// </summary>
    public async Task<ImportAuthorizationRevocation> RevokeAsync(VerifiedActor? actor, RevokeImportRequest request, Guid correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if ((request.ImportAuthorizationId is null) == (request.ImportJobId is null) || !ReasonCodePattern().IsMatch(request.ReasonCode ?? string.Empty))
        {
            throw AuthorityException.Invalid("exactly one of import_authorization_id and import_job_id, and an upper-case reason_code, are required");
        }

        if (!ImportRevocationReasons.IsPermitted(actor is null ? ImportRevokers.BusinessWorkload : ImportRevokers.Requester, request.ReasonCode))
        {
            throw AuthorityException.Invalid("reason_code is not a revocation reason permitted for this revoker");
        }

        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var locked = await scope.LockOrganizationAsync(request.OrganizationId, cancellationToken).ConfigureAwait(false)
                     ?? throw AuthorityException.NotRegistered("organization is not registered");
        var authorization = request.ImportAuthorizationId is { } id
            ? await scope.ImportAuthorizations.FindAsync(id, cancellationToken).ConfigureAwait(false)
            : await scope.ImportAuthorizations.FindByJobAsync(locked.OrganizationId, request.ImportJobId!.Value, cancellationToken).ConfigureAwait(false);
        if (authorization is null || authorization.OrganizationId != locked.OrganizationId)
        {
            throw AuthorizationNotFound();
        }

        var revoker = ImportRevokers.BusinessWorkload;
        if (actor is not null)
        {
            var bound = await ActorResolver.BindAsync(scope, locked.OrganizationId, actor, cancellationToken).ConfigureAwait(false);
            if (bound.AuthorityUserId != authorization.RequestedByAuthorityUserId)
            {
                throw AuthorizationNotFound();
            }

            revoker = ImportRevokers.Requester;
        }

        if (authorization.AuthorizationRevokedOn is { } already)
        {
            // C-226: the recorded reason only (never the caller's); a revoked row always has one, STOPPED is the neutral fallback.
            return new ImportAuthorizationRevocation(authorization.ImportAuthorizationId, authorization.ImportJobId, already, authorization.AuthorizationRevocationReasonCode ?? ImportRevocationReasons.Stopped, true, correlationId);
        }

        var now = clock.GetUtcNow();
        var registered = await scope.ImportAuthorizations.CountRegisteredItemsAsync(authorization.ImportAuthorizationId, cancellationToken).ConfigureAwait(false);
        var firstContent = await scope.ImportAuthorizations.CountFirstContentItemsAsync(authorization.ImportAuthorizationId, cancellationToken).ConfigureAwait(false);
        var reason = ImportRevocationReasons.Recorded(request.ReasonCode!, now, authorization.AuthorizationExpiresOn, registered);
        authorization.AuthorizationRevokedOn = now;
        authorization.AuthorizationRevocationReasonCode = reason;
        authorization.AuthorizationRevokedByName = revoker;
        AuditJournal.Append(scope, locked, ImportJournalKinds.Revoked, new RevokedBody(authorization.ImportAuthorizationId, authorization.ImportJobId, authorization.RequestedByAuthorityUserId,
            reason, revoker, correlationId, authorization.ApprovedItemCount, registered, firstContent), clock);
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new ImportAuthorizationRevocation(authorization.ImportAuthorizationId, authorization.ImportJobId, now, reason, false, correlationId);
    }

    /// <summary>
    /// GetImportEvidence: for each approved item (ordinal order, paged), from Authority tables only — registered or not and by which
    /// command, the accepted content head (or none), whether the first content head was committed under this authorization by the importer
    /// (the content guard's stamp), and the attachment versions in the accepted head. The requester (user assertion, any state of the
    /// authorization) or the business workload alone (sweeper reports). Records and journals nothing.
    /// </summary>
    public async Task<ImportEvidence> GetEvidenceAsync(VerifiedActor? actor, ImportEvidenceRequest request, Guid correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        // The authorization and requester checks run before any caller-supplied paging value is examined (PR #99 CodeQL
        // cs/user-controlled-bypass; the PR #88 precedent): no request value guards them.
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var state = await scope.ReadOrganizationAsync(request.OrganizationId, cancellationToken).ConfigureAwait(false)
                    ?? throw AuthorityException.NotRegistered("organization is not registered");
        var authorization = await scope.ImportAuthorizations.FindByJobAsync(state.OrganizationId, request.ImportJobId, cancellationToken).ConfigureAwait(false);
        if (authorization is null || authorization.OrganizationId != state.OrganizationId)
        {
            throw AuthorizationNotFound();
        }

        if (actor is not null && (await ActorResolver.BindAsync(scope, state.OrganizationId, actor, cancellationToken).ConfigureAwait(false)).AuthorityUserId != authorization.RequestedByAuthorityUserId)
        {
            throw AuthorizationNotFound();
        }

        if (request.Offset < 0 || request.Limit is < 1 or > MaximumEvidencePage)
        {
            throw AuthorityException.Invalid($"offset >= 0 and limit 1..{MaximumEvidencePage}");
        }

        var items = await scope.ImportAuthorizations.GetItemsAsync(authorization.ImportAuthorizationId, request.Offset, request.Limit, cancellationToken).ConfigureAwait(false);
        var heads = (await scope.GetContentHeadsAsync(state.OrganizationId, items.Select(i => i.DerivedFormRecordId).ToList(), cancellationToken).ConfigureAwait(false)).ToDictionary(h => h.FormRecordId);
        var evidence = new List<ImportItemEvidence>(items.Count);
        foreach (var item in items)
        {
            var registered = item.RegisteredBySecurityCommandId is not null;
            var head = registered ? heads.GetValueOrDefault(item.DerivedFormRecordId) : null;
            IReadOnlyList<ImportAttachmentVersionEvidence> attachments = [];
            if (head is { CommittedContentRevision: > 0, CurrentRecordManifestCommitId: { } commitId })
            {
                attachments = (await scope.GetManifestLeavesAsync(commitId, cancellationToken).ConfigureAwait(false))
                    .Where(l => l.ManifestItemKindCode == (byte)ManifestItemKind.Attachment && l.AttachmentVersionNumber is not null)
                    .Select(l => new ImportAttachmentVersionEvidence(l.ManifestItemId, l.AttachmentVersionNumber!.Value))
                    .OrderBy(a => a.AttachmentVersionItemId).ToList();
            }

            evidence.Add(new ImportItemEvidence(item.ItemOrdinal, item.SourceRowNumber, item.ItemPath, item.DerivedFormRecordId, registered, item.RegisteredBySecurityCommandId,
                head?.CommittedContentRevision ?? 0, head?.CommittedOperationId, item.FirstContentOperationId is not null, item.FirstContentOperationId, head?.ContentHeadQuarantined ?? false, attachments,
                item.DocumentEntryCount));
        }

        var next = request.Offset + items.Count < authorization.ApprovedItemCount ? request.Offset + items.Count : (int?)null;
        return new ImportEvidence(authorization.ImportAuthorizationId, authorization.ImportJobId, authorization.RequestedByAuthorityUserId, authorization.AuthorizationExpiresOn, authorization.AuthorizationRevokedOn,
            authorization.AuthorizationRevocationReasonCode, authorization.ApprovedItemCount, await scope.ImportAuthorizations.CountRegisteredItemsAsync(authorization.ImportAuthorizationId, cancellationToken).ConfigureAwait(false),
            await scope.ImportAuthorizations.CountFirstContentItemsAsync(authorization.ImportAuthorizationId, cancellationToken).ConfigureAwait(false), evidence, next, state.AuthorizationRevision, state.ContentIntegrityRevision, correlationId,
            authorization.SourceWithheldDocumentCount, authorization.SourceExcludedChallengedRecordCount);
    }

    /// <summary>
    /// Who may import a form's records: the desired-state <c>record_importer</c> edges of the form (users only), for security administrators
    /// only (403 otherwise). An absent, foreign or inactive form gets one 404. Read-only: no command, no revision change.
    /// </summary>
    public async Task<RecordImportersResponse> GetRecordImportersAsync(VerifiedActor actor, RecordImportersRequest request, Guid correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.FormDefinitionId == Guid.Empty)
        {
            throw AuthorityException.Invalid("form_definition_id is required");
        }

        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var state = await scope.ReadOrganizationAsync(request.OrganizationId, cancellationToken).ConfigureAwait(false)
                    ?? throw AuthorityException.NotRegistered("organization is not registered");
        var bound = await ActorResolver.BindAsync(scope, state.OrganizationId, actor, cancellationToken).ConfigureAwait(false);
        OrganizationGate.RequireOpen(await OrganizationGate.EvaluateAsync(scope, state, cancellationToken).ConfigureAwait(false));
        var graph = new DesiredStateGraph(await scope.GetActiveEdgesAsync(state.OrganizationId, cancellationToken).ConfigureAwait(false));
        if (!graph.HasOrganizationRole(state.OrganizationId, bound.AuthorityUserId, OrganizationRoleNames.SystemAdministrator))
        {
            throw AuthorityException.Forbidden("record importers are administered by security administrators");
        }

        var form = await scope.FindResourceAsync(state.OrganizationId, ResourceTypeNames.FormDefinition, request.FormDefinitionId, cancellationToken).ConfigureAwait(false);
        if (!ResourceLifecycleStates.IsLive(form)) // C16: the importers of an archived form stay readable
        {
            throw new AuthorityException(AuthorityErrorCodes.NotFound, 404, false, "form definition not found");
        }

        var users = graph.EdgesOf(ResourceTypeNames.FormDefinition, request.FormDefinitionId, CommandPlanner.RecordImporterRelation)
            .Where(e => e.SubjectTypeName == ResourceTypeNames.User).Select(e => e.SubjectEntityId).Distinct().Order().ToList();
        var after = await scope.ReadOrganizationAsync(state.OrganizationId, cancellationToken).ConfigureAwait(false);
        if (after is null || after.AuthorizationRevision != state.AuthorizationRevision)
        {
            throw AuthorityException.NotReady("authorization state moved while reading record importers");
        }

        return new RecordImportersResponse(request.FormDefinitionId, users, state.AuthorizationRevision, correlationId);
    }

    /// <summary>
    /// Phase C13 WP2 (WP-0 §3.3): <c>import_records</c> and <c>create_record</c> on every named form, for the business checks at job creation,
    /// source completion and dry run (before an approval exists). Read-only: no journal, no revision change. A form that is not an active
    /// registered resource of the organization answers like a missing permission (one 403, no form enumeration).
    /// </summary>
    public async Task<ImportPermissionResult> CheckPermissionAsync(VerifiedActor actor, CheckImportPermissionRequest request, Guid correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.FormDefinitionIds is not { Count: > 0 and <= 50 } forms || forms.Any(f => f == Guid.Empty) || forms.Distinct().Count() != forms.Count)
        {
            throw AuthorityException.Invalid("form_definition_ids: 1..50 distinct form ids");
        }

        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var state = await scope.ReadOrganizationAsync(request.OrganizationId, cancellationToken).ConfigureAwait(false)
                    ?? throw AuthorityException.NotRegistered("organization is not registered");
        var bound = await ActorResolver.BindAsync(scope, state.OrganizationId, actor, cancellationToken).ConfigureAwait(false);
        OrganizationGate.RequireOpen(await OrganizationGate.EvaluateAsync(scope, state, cancellationToken).ConfigureAwait(false));
        var graph = new DesiredStateGraph(await scope.GetActiveEdgesAsync(state.OrganizationId, cancellationToken).ConfigureAwait(false));
        var archived = false;
        foreach (var formId in forms)
        {
            var form = await scope.FindResourceAsync(state.OrganizationId, ResourceTypeNames.FormDefinition, formId, cancellationToken).ConfigureAwait(false);
            if (!ResourceLifecycleStates.IsLive(form) || !ImportRules.CanImportRecords(graph, bound.AuthorityUserId, formId) || !graph.CanCreateRecord(bound.AuthorityUserId, formId))
            {
                throw new AuthorityException(ImportErrorCodes.PermissionRequired, 403, false, "import_records and create_record are required on every form of the import");
            }

            archived |= ResourceLifecycleStates.IsArchivedForm(form);
        }

        if (archived)
        {
            // C16 (OD-AI-7): told only to a caller holding both permissions on every form; nothing else is disclosed.
            throw CommandPlanner.FormArchived();
        }

        var after = await scope.ReadOrganizationAsync(state.OrganizationId, cancellationToken).ConfigureAwait(false);
        if (after is null || after.AuthorizationRevision != state.AuthorizationRevision)
        {
            throw AuthorityException.NotReady("authorization state moved during the import permission check");
        }

        return new ImportPermissionResult(true, state.AuthorizationRevision, correlationId);
    }

    // ---------------------------------------------------------------- helpers

    /// <summary>The bound forms, permissions and owner, against the current desired state (Check and Rebind).</summary>
    private static async Task RequireCurrentAsync(IAuthorityScope scope, Guid organizationId, Guid userId, ImportAuthorization authorization, CancellationToken cancellationToken)
    {
        var graph = new DesiredStateGraph(await scope.GetActiveEdgesAsync(organizationId, cancellationToken).ConfigureAwait(false));
        await ImportRules.RequireFormsAsync(scope, organizationId, graph, userId, BoundForms(authorization), approving: false, cancellationToken).ConfigureAwait(false);
        await ImportRules.RequireOwnerAsync(scope, organizationId, graph, userId, authorization.OwnerSubjectKindName, authorization.OwnerTeamId, cancellationToken).ConfigureAwait(false);
    }

    internal static List<ImportApprovedFormVersion> BoundForms(ImportAuthorization authorization) =>
        System.Text.Json.JsonSerializer.Deserialize<List<ImportApprovedFormVersion>>(authorization.ApprovedFormVersionsJson, CanonicalJson.Options) ?? [];

    private static async Task<(OrganizationAuthorizationState State, BoundActor Bound, ImportAuthorization Authorization)> RequireOwnAsync(IAuthorityScope scope, Guid organizationId, Guid importAuthorizationId, VerifiedActor actor, bool lockOrganization, CancellationToken cancellationToken)
    {
        var state = (lockOrganization ? await scope.LockOrganizationAsync(organizationId, cancellationToken).ConfigureAwait(false) : await scope.ReadOrganizationAsync(organizationId, cancellationToken).ConfigureAwait(false))
                    ?? throw AuthorityException.NotRegistered("organization is not registered");
        var bound = await ActorResolver.BindAsync(scope, state.OrganizationId, actor, cancellationToken).ConfigureAwait(false);
        var authorization = await scope.ImportAuthorizations.FindAsync(importAuthorizationId, cancellationToken).ConfigureAwait(false);
        if (authorization is null || authorization.OrganizationId != state.OrganizationId || authorization.RequestedByAuthorityUserId != bound.AuthorityUserId)
        {
            // Another user's or another organization's authorization, or none: one answer.
            throw AuthorizationNotFound();
        }

        return (state, bound, authorization);
    }

    private static async Task<ImportAuthorizationResult> ResultAsync(IAuthorityScope scope, ImportAuthorization a, IReadOnlyCollection<string> itemPaths, long authorizationRevision, Guid correlationId, CancellationToken cancellationToken)
    {
        var items = itemPaths.Count == 0 ? [] : await scope.ImportAuthorizations.FindItemsByPathAsync(a.ImportAuthorizationId, itemPaths, cancellationToken).ConfigureAwait(false);
        return new ImportAuthorizationResult(a.ImportAuthorizationId, a.ImportJobId, Hex(a.DryRunDigest), Hex(a.PartsDigest), Hex(a.JobSeedDigest), Hex(a.ApprovedItemSetDigest), a.OwnerSubjectKindName,
            a.OwnerTeamId, BoundForms(a), a.ApprovedItemCount, a.ApprovedDocumentEntryCount, a.ApprovedOn, a.AuthorizationExpiresOn, a.SessionRebindCount, authorizationRevision,
            items.OrderBy(i => i.ItemOrdinal).Select(ToAuthorizedItem).ToList(), correlationId, a.SourceWithheldDocumentCount,
            a.AcknowledgedPartialSourceManifestSha256 is { } acknowledged ? Hex(acknowledged) : null, a.SourceExcludedChallengedRecordCount);
    }

    /// <summary>
    /// BL-DOCSEC-01 DS-2a (owner decision, review M1): an archive source must be an export this Authority published for this organization
    /// with exactly the presented manifest digest; when that publication withheld document versions (its published count, never a business
    /// value), the request must acknowledge exactly that digest. Owner decision C-255: so must a source that left challenged records out (this
    /// Authority's own <c>excluded_challenged_record_count</c> of the export, which the sealed governance block must equal at publication).
    /// Returns the withheld document count and the excluded challenged record count (0 and 0 for a CSV or JSON source).
    /// </summary>
    private static async Task<(int Withheld, int Excluded)> RequirePartialSourceAcknowledgementAsync(IAuthorityScope scope, Guid organizationId, ApproveImportRequest request, CancellationToken cancellationToken)
    {
        if (request.SourceExportAuthorizationId is not { } exportAuthorizationId)
        {
            return (0, 0);
        }

        var export = await scope.Exports.FindAsync(exportAuthorizationId, cancellationToken).ConfigureAwait(false);
        if (export is not { PublishedManifestSha256: { } published } || export.OrganizationId != organizationId
            || !System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(published, Convert.FromHexString(request.SourceManifestSha256Hex!)))
        {
            throw new AuthorityException(ImportErrorCodes.ApprovalInvalid, 422, false, "the archive source is not an export this Authority published for this organization with this manifest digest");
        }

        if (export.PublishedWithheldDocumentCount > 0 || export.ExcludedChallengedRecordCount > 0)
        {
            if (request.AcknowledgedPartialSourceManifestSha256Hex != request.SourceManifestSha256Hex)
            {
                throw new AuthorityException(ImportErrorCodes.PartialSourceNotAcknowledged, 422, false,
                    "the source is a partial package (document versions were withheld or challenged records were excluded); the approval must acknowledge exactly its manifest digest");
            }
        }
        else if (request.AcknowledgedPartialSourceManifestSha256Hex is not null)
        {
            throw new AuthorityException(ImportErrorCodes.ApprovalInvalid, 422, false, "only a partial package is acknowledged");
        }

        return (export.PublishedWithheldDocumentCount, export.ExcludedChallengedRecordCount);
    }

    internal static ImportAuthorizedItem ToAuthorizedItem(ImportAuthorizationItem i) =>
        new(i.ItemOrdinal, i.SourceRowNumber, i.ItemPath, i.ParentItemPath, i.FormDefinitionId, i.FormVersionId, i.DerivedFormRecordId, i.ParentFormRecordId, i.FormRelationshipDefinitionId,
            Hex(i.ItemCandidateDigest), System.Text.Json.JsonSerializer.Deserialize<List<ImportDocumentEntry>>(i.DocumentEntriesJson, CanonicalJson.Options) ?? [], i.RegisteredBySecurityCommandId is not null);

    /// <summary>The approval request validated, with its canonical digest and the Authority's approved item set digest.</summary>
    private NormalizedApproval Normalize(ApproveImportRequest request)
    {
        static AuthorityException Invalid(string detail) => new(ImportErrorCodes.ApprovalInvalid, 422, false, detail);

        if (request.ImportJobId == Guid.Empty || !ImportApprovedItemSetV1.IsDigestHex(request.DryRunDigestHex) || !ImportApprovedItemSetV1.IsDigestHex(request.PartsDigestHex)
            || !ImportApprovedItemSetV1.IsDigestHex(request.JobSeedDigestHex))
        {
            throw Invalid("import_job_id and lower-case SHA-256 dry-run, parts and job-seed digests are required");
        }

        if (request.OwnerSubjectKind is not (ImportOwnerKinds.User or ImportOwnerKinds.Team) || (request.OwnerSubjectKind == ImportOwnerKinds.Team) != (request.OwnerTeamId is { } team && team != Guid.Empty))
        {
            throw Invalid("owner_subject_kind User (no team) or Team (with owner_team_id)");
        }

        if (request.FormVersions is not { Count: > 0 } versions || versions.Any(v => v is null || v.FormDefinitionId == Guid.Empty || v.FormVersionId == Guid.Empty || !ImportApprovedItemSetV1.IsDigestHex(v.LayoutDigestHex))
            || versions.Select(v => v.FormDefinitionId).Distinct().Count() != versions.Count)
        {
            throw Invalid("form_versions: one entry per form with a form version id and a lower-case SHA-256 layout digest");
        }

        if (request.Items is not { Count: > 0 } items || items.Count > options.MaximumItems || items.Any(i => i is null || i.DocumentEntries is null))
        {
            throw Invalid($"items: 1..{options.MaximumItems}");
        }

        var forms = versions.ToDictionary(v => v.FormDefinitionId);
        var byPath = new Dictionary<string, ImportApprovedItem>(StringComparer.Ordinal);
        foreach (var item in items)
        {
            if (item.RowNumber < 1 || !ImportApprovedItemSetV1.IsItemPath(item.ItemPath) || (item.ParentItemPath is not null && !ImportApprovedItemSetV1.IsItemPath(item.ParentItemPath))
                || item.FormRecordId == Guid.Empty || !ImportApprovedItemSetV1.IsDigestHex(item.ItemCandidateDigestHex) || !byPath.TryAdd(item.ItemPath, item))
            {
                throw Invalid("every item has a row number from 1, a unique structural item path, a record id and a lower-case candidate digest");
            }

            if (!forms.TryGetValue(item.FormDefinitionId, out var version) || version.FormVersionId != item.FormVersionId)
            {
                throw Invalid("every item names one of the form versions");
            }

            if ((item.ParentItemPath is null) != (item.FormRelationshipDefinitionId is null) || item.FormRelationshipDefinitionId == Guid.Empty)
            {
                throw Invalid("a child item names its parent item path and its relationship definition together; a root names neither");
            }

            ValidateDocuments(item.DocumentEntries, Invalid);
        }

        if (items.Select(i => i.FormRecordId).Distinct().Count() != items.Count || versions.Any(v => items.All(i => i.FormDefinitionId != v.FormDefinitionId)))
        {
            throw Invalid("record ids are distinct and every form version is used by an item");
        }

        if (items.Sum(i => i.DocumentEntries.Count) > options.MaximumDocumentEntries)
        {
            throw Invalid($"at most {options.MaximumDocumentEntries} document entries per import");
        }

        // The tree: every parent is another approved item, acyclic, within the depth bound, a child's record never its parent's.
        foreach (var item in items)
        {
            var depth = 0;
            var current = item;
            var seen = new HashSet<string>(StringComparer.Ordinal) { item.ItemPath };
            while (current.ParentItemPath is { } parent)
            {
                if (!byPath.TryGetValue(parent, out var parentItem) || !seen.Add(parent) || ++depth > options.MaximumTreeDepth)
                {
                    throw Invalid("every parent item path names another approved item; the tree is acyclic and within the depth bound");
                }

                current = parentItem;
            }
        }

        var formVersions = versions.OrderBy(v => v.FormDefinitionId).ToList();
        var lines = items.Select((i, ordinal) => new ImportApprovedItemLineV1(ordinal, i.RowNumber, i.ItemPath, i.ParentItemPath, i.FormDefinitionId, i.FormVersionId, i.FormRecordId,
            i.FormRelationshipDefinitionId, i.ItemCandidateDigestHex, i.DocumentEntries.Select(d => new ImportApprovedDocumentLineV1(d.AttachmentOrdinal, d.DocumentVersionNumber, d.FileFieldDefinitionId,
                d.ManifestSha256Hex, d.DocumentSizeBytes)).ToList())).ToList();
        // BL-DOCSEC-01 DS-2a (review M1): an archive source names its export authorization and manifest digest together; an acknowledgement
        // needs a source. The digest of an approval without a source is unchanged (v1); with a source it covers the source and acknowledgement (v2).
        if ((request.SourceExportAuthorizationId is null) != (request.SourceManifestSha256Hex is null) || request.SourceExportAuthorizationId == Guid.Empty
            || (request.SourceManifestSha256Hex is { } sourceDigest && !ImportApprovedItemSetV1.IsDigestHex(sourceDigest))
            || (request.AcknowledgedPartialSourceManifestSha256Hex is { } acknowledged && (request.SourceManifestSha256Hex is null || !ImportApprovedItemSetV1.IsDigestHex(acknowledged))))
        {
            throw Invalid("source_export_authorization_id and source_manifest_sha256_hex together (lower-case SHA-256); an acknowledgement only with a source");
        }

        var itemSetDigest = ImportApprovedItemSetV1.Digest(lines);
        var requestDigest = request.SourceExportAuthorizationId is null
            ? CanonicalJson.Digest(CanonicalJson.SerializeBytes(new ApprovalDigestBody("EnterpriseForms/ImportApproval/v1", request.OrganizationId, request.ImportJobId,
                request.DryRunDigestHex, request.PartsDigestHex, request.JobSeedDigestHex, request.OwnerSubjectKind, request.OwnerTeamId, formVersions, itemSetDigest)))
            : CanonicalJson.Digest(CanonicalJson.SerializeBytes(new ApprovalDigestBodyV2("EnterpriseForms/ImportApproval/v2", request.OrganizationId, request.ImportJobId,
                request.DryRunDigestHex, request.PartsDigestHex, request.JobSeedDigestHex, request.OwnerSubjectKind, request.OwnerTeamId, formVersions, itemSetDigest,
                request.SourceExportAuthorizationId.Value, request.SourceManifestSha256Hex!, request.AcknowledgedPartialSourceManifestSha256Hex)));
        return new NormalizedApproval(formVersions, items, itemSetDigest, requestDigest);
    }

    private void ValidateDocuments(IReadOnlyList<ImportDocumentEntry> entries, Func<string, AuthorityException> invalid)
    {
        var previous = (Ordinal: -1, Version: 0);
        var fields = new Dictionary<int, Guid>();
        foreach (var entry in entries)
        {
            if (entry is null || entry.AttachmentOrdinal < 0 || entry.DocumentVersionNumber < 1 || entry.FileFieldDefinitionId == Guid.Empty || !ImportApprovedItemSetV1.IsDigestHex(entry.ManifestSha256Hex)
                || entry.DocumentSizeBytes < 1 || entry.DocumentSizeBytes > options.MaximumDocumentBytes)
            {
                throw invalid("a document entry has an attachment ordinal, a version from 1, a file field, a lower-case SHA-256 and a size within the upload limit");
            }

            // Ordered by (attachment, version), versions strictly increasing within an attachment, one file field per attachment.
            if (entry.AttachmentOrdinal < previous.Ordinal || (entry.AttachmentOrdinal == previous.Ordinal && entry.DocumentVersionNumber <= previous.Version)
                || (fields.TryGetValue(entry.AttachmentOrdinal, out var field) && field != entry.FileFieldDefinitionId))
            {
                throw invalid("document entries are ordered by attachment and strictly increasing version, with one file field per attachment");
            }

            fields[entry.AttachmentOrdinal] = entry.FileFieldDefinitionId;
            previous = (entry.AttachmentOrdinal, entry.DocumentVersionNumber);
        }

        if (fields.Count > options.MaximumDocumentsPerRecord)
        {
            throw invalid($"at most {options.MaximumDocumentsPerRecord} documents per record");
        }
    }

    private static bool IsJournaledRefusal(AuthorityException refused) => refused.ErrorCode is ImportErrorCodes.PermissionRequired or ImportErrorCodes.PartialSourceNotAcknowledged or ImportErrorCodes.FormVersionChanged
        or ImportErrorCodes.FormVersionNotRegistered or ImportErrorCodes.OwnerNotAvailable or ImportErrorCodes.RecordIdUnavailable or ImportErrorCodes.AuthorizationConflict
        or ImportErrorCodes.AuthorizationRevoked or ImportErrorCodes.Expired or AuthorityErrorCodes.StepUpRequired or HumanCommandStepUpGate.UnavailableReasonCode;

    private static string Hex(byte[] bytes) => Convert.ToHexStringLower(bytes);

    private static AuthorityException AuthorizationNotFound() => new(ImportErrorCodes.AuthorizationNotAvailable, 404, false, "the import authorization is not available");

    private static AuthorityException ResumeRequired() => new(ImportErrorCodes.ResumeRequired, 409, false, "the import is bound to another session; rebind it here");

    private sealed record NormalizedApproval(List<ImportApprovedFormVersion> FormVersions, IReadOnlyList<ImportApprovedItem> Items, string ItemSetDigestHex, byte[] RequestDigest);

    private sealed record ApprovalDigestBody(string Domain, Guid OrganizationId, Guid ImportJobId, string DryRunDigest, string PartsDigest, string JobSeedDigest, string OwnerSubjectKind, Guid? OwnerTeamId,
        IReadOnlyList<ImportApprovedFormVersion> FormVersions, string ApprovedItemSetDigest);

    private sealed record ApprovalDigestBodyV2(string Domain, Guid OrganizationId, Guid ImportJobId, string DryRunDigest, string PartsDigest, string JobSeedDigest, string OwnerSubjectKind, Guid? OwnerTeamId,
        IReadOnlyList<ImportApprovedFormVersion> FormVersions, string ApprovedItemSetDigest, Guid SourceExportAuthorizationId, string SourceManifestSha256, string? AcknowledgedPartialSourceManifestSha256);

    // Journal bodies: identifiers, codes, counts, flags, digests and times only (never item paths, record ids, values or file names).
    private sealed record AuthorizedBody(Guid ImportAuthorizationId, Guid ImportJobId, Guid AuthorityUserId, IReadOnlyList<Guid> FormDefinitionIds, int ItemCount, int RootItemCount, int DocumentEntryCount,
        string OwnerSubjectKind, Guid? OwnerTeamId, string DryRunDigest, string PartsDigest, string JobSeedDigest, string ApprovedItemSetDigest, DateTimeOffset ExpiresOn, long AuthorizationRevision, Guid CorrelationId,
        int WithheldDocumentCount = 0, int ExcludedChallengedRecordCount = 0);

    private sealed record ReboundBody(Guid ImportAuthorizationId, Guid ImportJobId, Guid AuthorityUserId, int SessionRebindCount, bool ExpiryExtended, DateTimeOffset ExpiresOn, long AuthorizationRevision, Guid CorrelationId);

    private sealed record RevokedBody(Guid ImportAuthorizationId, Guid ImportJobId, Guid AuthorityUserId, string RevocationReason, string RevokedBy, Guid CorrelationId,
        int ApprovedItemCount, int RegisteredItemCount, int FirstContentCommittedItemCount);

    private sealed record RefusedBody(Guid? ImportAuthorizationId, Guid ImportJobId, Guid AuthorityUserId, string ImportOperation, string RefusalReason, int? ItemCount, int? FormCount, long AuthorizationRevision, Guid CorrelationId);
}

/// <summary>Phase C13 WP1: the import journal event kinds on the audit stream (allowlisted in SecurityCommandTimelineCatalog).</summary>
public static class ImportJournalKinds
{
    public const string Authorized = "ImportAuthorized";
    public const string Rebound = "ImportAuthorizationRebound";
    public const string Revoked = "ImportAuthorizationRevoked";
    public const string Refused = "ImportRefused";
}
