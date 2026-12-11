using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Common.Ports;
using AuthorizationAuthority.Application.Features.Journal;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.Journal;
using AuthorizationAuthority.Domain.Features.Organizations;
using AuthorizationAuthority.Domain.Features.SecurityCommands;

namespace AuthorizationAuthority.Application.Features.SecurityCommands;

/// <summary>Authoritative security-commit point (CROSS_SYSTEM_CONSISTENCY_PROTOCOL.md §2 "Command sequence").</summary>
public sealed class SecurityCommandService(IAuthorityStore store, IFaultInjector faultInjector, TimeProvider clock, FieldSearchApprovalGate approvalGate, AuthorizationAuthority.Application.Features.SearchIndex.SearchIndexWriter? searchIndex = null, IOperationTimingObserver? timing = null, FormPublicationAbandonmentVerifier? abandonmentVerifier = null, HumanCommandStepUpGate? humanCommandGate = null, AuthorizationAuthority.Application.Features.DocumentSecurity.DocumentSecurityAvailability? documentSecurityAvailability = null, AuthorizationAuthority.Application.Features.DocumentSecurity.DocumentPinCrypto? documentPinCrypto = null)
{
    // G27: HumanCommandStepUpGate is optional and defaults to Unavailable, so existing callers and fixtures compile
    // while the host registers the gate from configuration.
    private readonly HumanCommandStepUpGate effectiveHumanGate = humanCommandGate ?? HumanCommandStepUpGate.Unavailable;

    // BL-DOCSEC-01 DS-1: the deployment's document security availability (Secured only in DS-1), one explicit input to the planner.
    private readonly AuthorizationAuthority.Application.Features.DocumentSecurity.DocumentSecurityAvailability effectiveDocumentSecurityAvailability = documentSecurityAvailability ?? AuthorizationAuthority.Application.Features.DocumentSecurity.DocumentSecurityAvailability.SecuredOnly;

    public async Task<OperationStatus> SubmitAsync(VerifiedActor actor, SecurityCommandRequest request, string idempotencyKey, Guid correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateIdempotencyKey(idempotencyKey);

        // Idempotent identity = (organization, actor, key, canonical body WITHOUT the CAS precondition): a legitimate retry
        // after the original commit observes a newer authorization revision; the precondition is enforced separately below.
        // BL-DOCSEC-01 DS-2a: a PIN never enters the digest (an unkeyed SHA-256 of a 6-12 digit PIN would be brute-forced offline from the row).
        var requestDigest = CanonicalJson.Digest(CanonicalJson.SerializeBytes(request with { ExpectedAuthorizationRevision = 0, CommandPayload = WithoutDocumentPin(request.CommandKind, request.CommandPayload) }));

        // C-137 (R-37): phase durations for the optional diagnostics observer (no effect on the command).
        var timer = new LockTiming();
        double graphMs = 0, planMs = 0, commitMs = 0;
        var edgeCount = 0;
        void Report(string outcome) => timing?.SecurityCommand(new SecurityCommandTiming(request.OrganizationId, request.CommandKind.ToString(), outcome, timer.LockedMilliseconds ?? 0, graphMs, edgeCount, planMs, commitMs, timer.ElapsedMilliseconds));

        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var state = await scope.LockOrganizationAsync(request.OrganizationId, cancellationToken).ConfigureAwait(false)
                    ?? throw AuthorityException.NotRegistered("organization is not registered");
        timer.Locked();
        var bound = await ActorResolver.BindAsync(scope, state.OrganizationId, actor, cancellationToken).ConfigureAwait(false);

        var existing = await scope.FindCommandByIdempotencyKeyAsync(state.OrganizationId, idempotencyKey, cancellationToken).ConfigureAwait(false);
        if (existing is not null)
        {
            if (!existing.CommandRequestDigest.AsSpan().SequenceEqual(requestDigest) || existing.ActorIdentityBindingId != bound.Binding.IdentityBindingId)
            {
                throw new AuthorityException(AuthorityErrorCodes.IdempotencyConflict, 409, false, "idempotency key reused with a different request or actor");
            }

            var pinReplay = existing.CommandStateName != SecurityCommandStates.Rejected
                && request.CommandKind is SecurityCommandKind.ProtectDocument or SecurityCommandKind.ChangeDocumentPin;
            if (pinReplay)
            {
                // Deviation 1 (AI review): the PIN is not in the digest, so a retry with a different PIN would otherwise replay the
                // original success. The retried PIN is evaluated against the verifier the command committed; a mismatch is a conflict. The
                // evaluation counts against the PIN-creation quota, committed even when the replay is refused (no free Argon2id oracle).
                AuthorityException? refusal = null;
                try
                {
                    await RequireReplayedDocumentPinAsync(scope, state, bound, request, existing, cancellationToken).ConfigureAwait(false);
                }
                catch (AuthorityException ex)
                {
                    refusal = ex;
                }

                if (refusal is not null)
                {
                    Content.ContentService.JournalCreationCeilingAlert(scope, state, refusal, clock);
                    await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
                    Report("ReplayRefused");
                    throw refusal;
                }
            }

            var replayed = await ToStatusAsync(scope, state, existing, cancellationToken).ConfigureAwait(false);
            if (pinReplay)
            {
                await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
            }

            Report("Replayed");
            return replayed;
        }

        var command = new SecurityCommand
        {
            SecurityCommandId = Guid.CreateVersion7(),
            OrganizationId = state.OrganizationId,
            ActorIdentityBindingId = bound.Binding.IdentityBindingId,
            CommandKindName = request.CommandKind.ToString(),
            CommandIdempotencyKey = idempotencyKey,
            CommandRequestDigest = requestDigest,
            ExpectedAuthorizationRevision = request.ExpectedAuthorizationRevision,
            // G27: keep untrusted step-up evidence out of rejected commands, including refusals before planning.
            CommandPayloadJson = request.CommandKind is SecurityCommandKind.CreateShare or SecurityCommandKind.UpdateShareScope or SecurityCommandKind.RevokeShare or SecurityCommandKind.TransferOwnership or SecurityCommandKind.UpdateRecordExporters
                    or SecurityCommandKind.UpdateRecordImporters or SecurityCommandKind.RegisterImportedRecords
                    or SecurityCommandKind.ArchiveFormDefinition or SecurityCommandKind.UnarchiveFormDefinition
                    or SecurityCommandKind.UpdateDocumentSecurityPolicy
                    or SecurityCommandKind.ProtectDocument or SecurityCommandKind.ChangeDocumentPin or SecurityCommandKind.UnprotectDocument or SecurityCommandKind.ReadmitDocumentPinUser
                ? "{}"
                // BL-DOCSEC-01 DS-1: a publication payload may carry a loosening confirmation's step-up evidence; never stored.
                : request.CommandKind is SecurityCommandKind.PrepareFormVersionPublication or SecurityCommandKind.RegisterPublishedFormVersion
                    ? WithoutStepUpEvidence(request.CommandPayload)
                    : request.CommandPayload.GetRawText(),
            CommandReasonText = request.ChangeReason,
            CorrelationIdentifier = correlationId,
            CommandCreatedOn = clock.GetUtcNow(),
            CommandModifiedOn = clock.GetUtcNow(),
            CommandStateName = SecurityCommandStates.Rejected,
            TargetFormRecordId = request.Resource.ResourceKind == ResourceKind.FormRecord ? request.Resource.ResourceId : null,
        };

        try
        {
            if (state.IntegrityQuarantineEnabled)
            {
                throw AuthorityException.Quarantined("organization quarantined");
            }

            // C17 (PB13-20): an offboarding organization accepts no security command (no grant can be re-created after revocation).
            OrganizationOffboarding.OrganizationWriteFence.Require(state);

            if (request.ExpectedAuthorizationRevision != state.AuthorizationRevision)
            {
                throw new AuthorityException(AuthorityErrorCodes.StaleAuthorizationRevision, 409, false, "expected_authorization_revision is stale");
            }

            var graphStarted = timer.ElapsedMilliseconds;
            var edges = await scope.GetActiveEdgesAsync(state.OrganizationId, cancellationToken).ConfigureAwait(false);
            edgeCount = edges.Count;
            var graph = new DesiredStateGraph(edges);
            graphMs = timer.ElapsedMilliseconds - graphStarted;
            var planStarted = timer.ElapsedMilliseconds;
            var plan = await CommandPlanner.PlanAsync(scope, state.OrganizationId, bound, request, graph, cancellationToken, approvalGate, command.CommandCreatedOn, abandonmentVerifier, effectiveHumanGate, effectiveDocumentSecurityAvailability, documentPinCrypto).ConfigureAwait(false);
            command.CommandPayloadJson = plan.NormalizedPayloadJson;
            if (plan.CommandReasonOverride is { } reasonOverride)
            {
                command.CommandReasonText = reasonOverride;
            }

            plan.SearchIndexChangesAppliedByCaller = true;
            if (plan.RegisterResources.Any(r => r.ResourceTypeName == Domain.Features.Organizations.ResourceTypeNames.FormRecord))
            {
                // RB-CARV-1 (contract §22): registering a record creates its accepted (empty) content head; Release B verifies the
                // floor first, so a refusal is recorded as an ordinary rejected command and nothing of the plan is staged.
                await scope.RequireContentAcceptanceFloorAsync(cancellationToken).ConfigureAwait(false);
            }

            ApplyPlan(scope, state, command, plan, bound, request, cancellationToken);

            // IX-1 (C.2): coverage starts, withdrawals and same-transaction purges for this command's approval changes.
            if (searchIndex is not null)
            {
                await searchIndex.ApplyApprovalChangesAsync(scope, state, plan.NewApprovals, plan.ChangedApprovals, command.CommandCreatedOn, cancellationToken).ConfigureAwait(false);
            }

            planMs = timer.ElapsedMilliseconds - planStarted;
            var commitStarted = timer.ElapsedMilliseconds;
            await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
            commitMs = timer.ElapsedMilliseconds - commitStarted;
        }
        catch (AuthorityException ex)
        {
            // Durable audit of the rejection (A12); no revision is consumed.
            command.CommandStateName = SecurityCommandStates.Rejected;
            command.RejectionReasonCode = ex.ErrorCode;
            scope.AddCommand(command);
            if (request.CommandKind is SecurityCommandKind.ApproveFieldSearch or SecurityCommandKind.WithdrawFieldSearch or SecurityCommandKind.UpdateFieldSearchers or SecurityCommandKind.RegisterPublishedFormVersion
                or SecurityCommandKind.PrepareFormVersionPublication or SecurityCommandKind.ResolveFormVersionPublication)
            {
                // OD-8: refused AC-6 decisions are also hash-chained, archived evidence on the audit stream (no values, no predicates).
                AuditJournal.Append(scope, state, "FieldSearchCommandRejected", new { security_command_id = command.SecurityCommandId, command_kind = request.CommandKind.ToString(), form_definition_id = request.Resource.ResourceId, actor_identity_binding_id = bound.Binding.IdentityBindingId, rejection_reason = ex.ErrorCode, rejection_detail = ex.ErrorCode is AuthorityErrorCodes.FieldSearchNotEligible ? ex.Message : null, correlation_id = correlationId }, clock);
            }
            else if (request.CommandKind is SecurityCommandKind.GrantSystemRole or SecurityCommandKind.RevokeSystemRole)
            {
                // C8 M4 (C-110): a refused role command keeps only validated identifiers — never the raw body (free text, a
                // reason note, step-up evidence or an invalid reason value) — on its row and in its audit-stream entry.
                var facts = RoleCommandEvidence.From(request.CommandPayload, request.CommandKind == SecurityCommandKind.GrantSystemRole);
                command.CommandPayloadJson = RoleCommandEvidence.SanitizedPayloadJson(facts);
                command.CommandReasonText = facts.ReasonCode;
                if (facts.RoleName == OrganizationRoleNames.SecurityAuditor)
                {
                    AuditJournal.Append(scope, state, "SecurityAuditorCommandRejected", new { security_command_id = command.SecurityCommandId, command_kind = request.CommandKind.ToString(), actor_identity_binding_id = bound.Binding.IdentityBindingId, target_authority_user_id = facts.TargetAuthorityUserId, role_name = facts.RoleName, rejection_reason = ex.ErrorCode, reason_code = facts.ReasonCode, reason_code_valid = facts.ReasonCodeValid, correlation_id = correlationId }, clock);
                }
                else
                {
                    // Refused Security Administrator appointments and removals: independent, archived evidence on the audit stream (unchanged shape).
                    AuditJournal.Append(scope, state, "SecurityAdministratorCommandRejected", new { security_command_id = command.SecurityCommandId, command_kind = request.CommandKind.ToString(), actor_identity_binding_id = bound.Binding.IdentityBindingId, rejection_reason = ex.ErrorCode, correlation_id = correlationId }, clock);
                }
            }
            else if (request.CommandKind is SecurityCommandKind.GrantOrganizationRole or SecurityCommandKind.RevokeOrganizationRole or SecurityCommandKind.ProposeOrganizationOwnerChange
                     or SecurityCommandKind.DisableIdentityBinding or SecurityCommandKind.EnableIdentityBinding or SecurityCommandKind.RequestOrganizationMembership
                     or SecurityCommandKind.CancelOrganizationMembershipRequest or SecurityCommandKind.ReplaceOrganizationMembershipRequest)
            {
                // C8 M2 (AC-7): refused membership and role commands are archived evidence too (no identities beyond the actor's binding).
                AuditJournal.Append(scope, state, "MembershipCommandRejected", new { security_command_id = command.SecurityCommandId, command_kind = request.CommandKind.ToString(), actor_identity_binding_id = bound.Binding.IdentityBindingId, rejection_reason = ex.ErrorCode, correlation_id = correlationId }, clock);
            }
            Content.ContentService.JournalCreationCeilingAlert(scope, state, ex, clock);
            await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
            Report(ex.ErrorCode);
            throw;
        }

        Report("Committed");
        faultInjector.CrashIfArmed(FaultNames.CrashAfterJournalCommit);
        return await ToStatusAsync(scope, state, command, cancellationToken).ConfigureAwait(false);
    }

    public async Task<OperationStatus> GetStatusAsync(VerifiedActor actor, Guid commandId, Guid correlationId, CancellationToken cancellationToken)
    {
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var command = await scope.FindCommandAsync(commandId, cancellationToken).ConfigureAwait(false)
                      ?? throw new AuthorityException(AuthorityErrorCodes.NotFound, 404, false);
        var state = await scope.ReadOrganizationAsync(command.OrganizationId, cancellationToken).ConfigureAwait(false)
                    ?? throw new AuthorityException(AuthorityErrorCodes.NotFound, 404, false);
        var bound = await ActorResolver.BindAsync(scope, state.OrganizationId, actor, cancellationToken).ConfigureAwait(false);
        if (command.ActorIdentityBindingId != bound.Binding.IdentityBindingId)
        {
            // Only the originating actor (or a privileged administrator, not implemented in Stage A) may poll a command.
            throw new AuthorityException(AuthorityErrorCodes.NotFound, 404, false);
        }

        var status = await ToStatusAsync(scope, state, command, cancellationToken).ConfigureAwait(false);
        return status with { CorrelationId = correlationId };
    }

    /// <summary>
    /// Applies the plan inside the locked organization transaction: desired state, immutable command, outbox and journal — one commit.
    /// Authority-internal commands without a contract request (C10 M1-WP6 ExpireShare) call this directly; only the resource is journalled.
    /// </summary>
    internal static void ApplyPlan(IAuthorityScope scope, OrganizationAuthorizationState state, SecurityCommand command, CommandPlan plan, BoundActor actor, ResourceRef commandResource, CancellationToken cancellationToken)
    {
        _ = cancellationToken;
        if ((plan.NewApprovals.Count > 0 || plan.ChangedApprovals.Count > 0) && !plan.SearchIndexChangesAppliedByCaller)
        {
            // IX-1: an approval change must purge or start search coverage in this transaction; only SubmitAsync does that.
            throw new InvalidOperationException("search approval changes may only be applied through SecurityCommandService.SubmitAsync");
        }

        var now = command.CommandCreatedOn;
        var revision = state.AuthorizationRevision + 1;
        var delta = new List<RelationshipDeltaEntry>();

        foreach (var edge in plan.RemoveEdges)
        {
            edge.RemovedBySecurityCommandId = command.SecurityCommandId;
            edge.RelationshipRemovedOn = now;
            delta.Add(new RelationshipDeltaEntry(RelationshipDeltaOperations.Delete, edge.ToTuple()));
        }

        foreach (var (resourceType, resourceId, relation, subjectType, subjectId, subjectRelation) in plan.AddEdges)
        {
            var edge = new AuthorityRelationshipEdge
            {
                AuthorityRelationshipEdgeId = Guid.CreateVersion7(),
                OrganizationId = state.OrganizationId,
                ResourceTypeName = resourceType,
                ResourceEntityId = resourceId,
                RelationshipName = relation,
                SubjectTypeName = subjectType,
                SubjectEntityId = subjectId,
                SubjectRelationName = subjectRelation,
                CreatedBySecurityCommandId = command.SecurityCommandId,
                RelationshipCreatedOn = now,
            };
            scope.AddEdge(edge);
            delta.Add(new RelationshipDeltaEntry(RelationshipDeltaOperations.Touch, edge.ToTuple()));
        }

        foreach (var resource in plan.RegisterResources)
        {
            resource.RegisteredBySecurityCommandId = command.SecurityCommandId;
            resource.ResourceRegisteredOn = now;
            scope.AddResource(resource);
            if (resource.ResourceTypeName == Domain.Features.Organizations.ResourceTypeNames.FormRecord)
            {
                scope.AddContentHead(new Domain.Features.Content.RecordContentHead
                {
                    RecordContentHeadId = Guid.CreateVersion7(),
                    OrganizationId = state.OrganizationId,
                    FormRecordId = resource.ResourceEntityId,
                    CommittedContentRevision = 0,
                    CommittedManifestRoot = EnterpriseForms.Integrity.Merkle.MerkleManifestV1.EmptyRoot(),
                    SignatureKeyVersion = 1,
                    ContentHeadModifiedOn = now,
                });
            }
        }

        foreach (var resource in plan.ReactivateResources)
        {
            resource.ResourceLifecycleState = Domain.Features.Organizations.ResourceLifecycleStates.Active;
            resource.RegisteredBySecurityCommandId = command.SecurityCommandId;
            resource.ResourceRegisteredOn = now;
        }

        // C16-AIR-R02: the first accepted encryption requirement of a field is recorded once (the planner proposes it only when none exists; a
        // re-publication, classification raise or re-encryption reactivates the requirement and moves its registration time, never this fact).
        if (plan.FirstProtectionUpgrade is { } first)
        {
            scope.Retention.AddFirstProtectionUpgrade(new Domain.Features.Retention.FieldProtectionFirstUpgrade
            {
                FieldProtectionFirstUpgradeId = Guid.CreateVersion7(),
                OrganizationId = state.OrganizationId,
                FieldDefinitionId = first.FieldDefinitionId,
                FormDefinitionId = first.FormDefinitionId,
                FirstUpgradedOn = now,
                FirstUpgradeSecurityCommandId = command.SecurityCommandId,
            });
        }

        if (plan.ShareMetadata is { } shareMetadata)
        {
            if (shareMetadata.ShareExpiresOn is not null)
            {
                shareMetadata.ExpirySourceSecurityCommandId = command.SecurityCommandId;
            }

            scope.AddShareMetadata(shareMetadata);
        }

        foreach (var binding in plan.AddDocumentBindings)
        {
            binding.BoundBySecurityCommandId = command.SecurityCommandId;
            binding.DocumentBoundOn = now;
            scope.AddShareDocumentBinding(binding);
        }

        foreach (var (binding, entry, version) in plan.UpdatedDocumentBindings)
        {
            binding.CanViewDocument = entry.CanViewDocument;
            binding.CanDownloadDocument = entry.CanDownloadDocument;
            binding.CanReplaceDocument = entry.CanReplaceDocument;
            binding.SharedThroughVersionNumber = version;
            binding.BoundBySecurityCommandId = command.SecurityCommandId;
            binding.DocumentBoundOn = now;
        }

        foreach (var binding in plan.RemovedDocumentBindings)
        {
            scope.RemoveShareDocumentBinding(binding);
        }

        if (plan.ShareMetadataUpdate is { } update)
        {
            // The planner checked the share revision while the organization row was locked.
            if (update.Metadata.ShareExpiresOn != update.ExpiresOn)
            {
                update.Metadata.ExpirySourceSecurityCommandId = update.ExpiresOn is null ? null : command.SecurityCommandId;
            }

            update.Metadata.ShareRevision = update.Revision;
            update.Metadata.ShareExpiresOn = update.ExpiresOn;
            update.Metadata.ShareMetadataModifiedOn = now;
        }

        foreach (var (resource, metadata, reason) in plan.InvalidatedDescendantShares)
        {
            resource.ResourceLifecycleState = ResourceLifecycleStates.Invalidated;
            metadata.ShareInvalidationReasonCode = reason;
            metadata.ShareMetadataModifiedOn = now;
        }

        // BL-DOCSEC-01 DS-2a: an owner PIN command's registration change and the document's unlock revocations.
        plan.DocumentPinChange?.Apply(scope, command.SecurityCommandId, now);

        if (plan.DocumentSecurityPolicy is { } documentSecurityPolicy)
        {
            // BL-DOCSEC-01 DS-1: the policy columns change only here, with the command that journals the previous and new values.
            documentSecurityPolicy.UpdatedBySecurityCommandId = command.SecurityCommandId;
            documentSecurityPolicy.PolicyUpdatedOn = now;
            if (plan.DocumentSecurityPolicyIsNew)
            {
                scope.DocumentSecurity.AddPolicy(documentSecurityPolicy);
            }
        }

        if (plan.ProtectionPolicy is { } policy)
        {
            policy.UpdatedBySecurityCommandId = command.SecurityCommandId;
            policy.PolicyUpdatedOn = now;
            if (plan.ProtectionPolicyIsNew)
            {
                scope.AddProtectionPolicy(policy);
            }
        }

        if (plan.PublishedVersion is { } publishedVersion)
        {
            publishedVersion.RegisteredBySecurityCommandId = command.SecurityCommandId;
            publishedVersion.RegisteredOn = now;
            scope.AddPublishedFormVersion(publishedVersion);
        }

        foreach (var approval in plan.NewApprovals)
        {
            approval.ApprovedBySecurityCommandId = command.SecurityCommandId;
            approval.ApprovedOn = now;
            scope.AddFieldSearchApproval(approval);
        }

        foreach (var approval in plan.ChangedApprovals)
        {
            approval.ChangedBySecurityCommandId = command.SecurityCommandId;
            approval.StateChangedOn = now;
        }

        foreach (var resolved in plan.ResolvedPublications)
        {
            resolved.ResolvedBySecurityCommandId = command.SecurityCommandId;
            resolved.ResolvedOn = now;
        }

        if (plan.NewPublication is { } publication)
        {
            publication.PreparedBySecurityCommandId = command.SecurityCommandId;
            publication.PreparedOn = now;
            scope.AddFormVersionPublication(publication);
        }

        // Phase C13 WP1: each registered import item records the command that registered it under its authorization (write-once).
        foreach (var item in plan.RegisteredImportItems)
        {
            item.RegisteredBySecurityCommandId = command.SecurityCommandId;
            item.RecordRegisteredOn = now;
        }

        foreach (var binding in plan.NewFieldFormBindings)
        {
            binding.BoundBySecurityCommandId = command.SecurityCommandId;
            binding.BoundOn = now;
            scope.AddFieldFormBinding(binding);
        }

        if (plan.SearchPolicyToAdvance is { } searchPolicy)
        {
            searchPolicy.SearchPolicyRevision++;
        }

        ApplyMembershipChanges(scope, command, plan, now);
        if (plan.InvalidatedPlatformApprovals.Count > 0)
        {
            AuditJournal.Append(scope, state, "PlatformOperatorApprovalsInvalidated", new
            {
                security_command_id = command.SecurityCommandId,
                command_kind = command.CommandKindName,
                approvals = plan.InvalidatedPlatformApprovals.Select(i => new { platform_operator_approval_id = i.Approval.PlatformOperatorApprovalId, membership_request_id = i.Approval.OrganizationMembershipRequestId, platform_operator_id = i.Approval.PlatformOperatorId, closure_reason = i.Reason }),
                correlation_id = command.CorrelationIdentifier,
            }, TimeProvider.System);
        }

        command.CommandStateName = SecurityCommandStates.CommittedAwaitingProjection;
        command.CommittedAuthorizationRevision = revision;
        command.CommandModifiedOn = now;
        scope.AddCommand(command);

        scope.AddOutboxEvent(new ProjectionOutboxEvent
        {
            ProjectionOutboxEventId = Guid.CreateVersion7(),
            OrganizationId = state.OrganizationId,
            SecurityCommandId = command.SecurityCommandId,
            TargetAuthorizationRevision = revision,
            RelationshipDeltaJson = CanonicalJson.Serialize(delta),
            ProjectionCreatedOn = now,
        });

        state.AuthorizationRevision = revision;
        state.StateModifiedOn = now;

        var body = new SecurityCommandJournalBody(
            command.SecurityCommandId,
            command.CommandKindName,
            actor.AuthorityUserId,
            actor.Actor.IssuerUri,
            actor.Actor.SubjectIdentifier,
            commandResource.ResourceKind.ToString(),
            commandResource.ResourceId,
            command.ExpectedAuthorizationRevision,
            revision,
            Convert.ToHexStringLower(command.CommandRequestDigest),
            System.Text.Json.JsonDocument.Parse(plan.NormalizedPayloadJson).RootElement,
            delta.Select(d => $"{d.Operation} {d.Tuple.Canonical}").ToList(),
            plan.RegisterResources.Concat(plan.ReactivateResources).Select(r => $"{r.ResourceTypeName}:{r.ResourceEntityId}").ToList(),
            plan.RevokeResources.Select(r => $"{r.ResourceTypeName}:{r.ResourceEntityId}").ToList(),
            command.CommandReasonText,
            command.CorrelationIdentifier);
        var committedEntry = JournalChain.Append(state, JournalStreamNames.Authorization, revision, "SecurityCommandCommitted", body, command.SecurityCommandId, null, TimeProvider.System);
        scope.AddJournalEntry(committedEntry);
        if (plan.DocumentPinChange is { } pinChange)
        {
            // BL-DOCSEC-01 DS-2a, AI review M-2 (G08): the registration names the entry that authorized this protection change; a deferred
            // database trigger refuses a protection change (level, state, lineage, verifier material or revisions) without a matching entry.
            pinChange.Registration.ProtectionChangeSecurityJournalEntryId = committedEntry.SecurityJournalEntryId;
        }

        // C10 M1-WP9: named record-scoped share evidence on the audit stream, in this same transaction (the body above is unchanged).
        ShareLifecycleJournal.Append(scope, state, command, plan, revision);
    }

    /// <summary>As above, for a contract request: the journalled resource is the request's.</summary>
    internal static void ApplyPlan(IAuthorityScope scope, OrganizationAuthorizationState state, SecurityCommand command, CommandPlan plan, BoundActor actor, SecurityCommandRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ApplyPlan(scope, state, command, plan, actor, request.Resource, cancellationToken);
    }

    /// <summary>C8 M2 (AC-7): proposals, membership state, revoked sessions and membership requests, in the command's transaction.</summary>
    private static void ApplyMembershipChanges(IAuthorityScope scope, SecurityCommand command, CommandPlan plan, DateTimeOffset now)
    {
        if (plan.NewProposal is { } proposal)
        {
            proposal.OrganizationRoleChangeProposalId = command.SecurityCommandId;
            scope.AddRoleChangeProposal(proposal);
        }

        if (plan.ConsumedProposal is { } consumed)
        {
            consumed.ProposalStateName = ProposalStates.Consumed;
            consumed.ConsumedBySecurityCommandId = command.SecurityCommandId;
            consumed.ProposalConsumedOn = now;
        }

        if (plan.BindingToDisable is { } disabled)
        {
            disabled.IdentityBindingEnabled = false;
            disabled.IdentityDisabledOn = now;
            disabled.IdentityDisabledBySecurityCommandId = command.SecurityCommandId;
            foreach (var session in plan.SessionsToRevoke)
            {
                session.SessionRevokedOn = now;
                session.SessionRevocationReason = Domain.Features.Sessions.SessionRevocationReasons.MembershipDisabled;
            }
        }

        if (plan.BindingToEnable is { } enabled)
        {
            enabled.IdentityBindingEnabled = true;
            enabled.IdentityDisabledOn = null;
            enabled.IdentityEnabledBySecurityCommandId = command.SecurityCommandId;
        }

        foreach (var expired in plan.ExpiredMembershipRequests)
        {
            expired.RequestStateName = MembershipRequestStates.Expired;
            expired.RequestDecidedOn = now;
            expired.RequestDecisionReasonText = "expired before operator approval";
        }

        // AC-7.5: the original leaves Pending (Cancelled or Replaced) in the same transaction as any replacement is inserted.
        if (plan.CancelledMembershipRequest is { } cancelled)
        {
            cancelled.RequestStateName = plan.NewMembershipRequest is null ? MembershipRequestStates.Cancelled : MembershipRequestStates.Replaced;
            cancelled.RequestCancelledOn = now;
            cancelled.RequestCancelledByAuthorityUserId = plan.CancelledByAuthorityUserId;
            cancelled.RequestCancellationReasonText = plan.CancellationReason;
            cancelled.DecidedBySecurityCommandId = command.SecurityCommandId;
        }

        if (plan.NewMembershipRequest is { } request)
        {
            request.OrganizationMembershipRequestId = command.SecurityCommandId;
            scope.AddMembershipRequest(request);
        }

        if (plan.NewBinding is { } binding)
        {
            scope.AddIdentityBinding(binding);
        }

        if (plan.ApprovedMembershipRequest is { } approved)
        {
            approved.RequestStateName = MembershipRequestStates.Approved;
            approved.RequestDecidedOn = now;
            approved.DecidedBySecurityCommandId = command.SecurityCommandId;
        }

        foreach (var (approval, reason) in plan.InvalidatedPlatformApprovals)
        {
            Features.PlatformOperators.PlatformApprovalLedger.Close(approval, Domain.Features.PlatformOperators.PlatformApprovalStates.Invalidated, reason, now);
        }
    }

    internal static async Task<OperationStatus> ToStatusAsync(IAuthorityScope scope, OrganizationAuthorizationState state, SecurityCommand command, CancellationToken cancellationToken)
    {
        var gate = await OrganizationGate.EvaluateAsync(scope, state, cancellationToken).ConfigureAwait(false);
        return new OperationStatus(
            command.SecurityCommandId,
            Enum.Parse<CommandStatus>(command.CommandStateName),
            command.CommittedAuthorizationRevision ?? state.AuthorizationRevision,
            state.ProjectionAppliedRevision,
            gate,
            command.RejectionReasonCode,
            command.CorrelationIdentifier);
    }

    private static void ValidateIdempotencyKey(string idempotencyKey)
    {
        if (string.IsNullOrWhiteSpace(idempotencyKey) || idempotencyKey.Length is < 8 or > 128)
        {
            throw AuthorityException.Invalid("Idempotency-Key must be 8..128 characters");
        }

        // C10 M1-WP6: the deterministic keys of the internal ExpireShare command are reserved, so no caller can occupy one first.
        if (idempotencyKey.StartsWith(ShareExpiryConvergenceService.IdempotencyKeyPrefix, StringComparison.OrdinalIgnoreCase))
        {
            throw AuthorityException.Invalid("Idempotency-Key uses a reserved prefix");
        }
    }

    private sealed record SecurityCommandJournalBody(
        Guid SecurityCommandId,
        string CommandKind,
        Guid ActorUserId,
        string ActorIssuerUri,
        string ActorSubjectIdentifier,
        string ResourceKind,
        Guid ResourceId,
        long ExpectedAuthorizationRevision,
        long CommittedAuthorizationRevision,
        string RequestDigestHex,
        System.Text.Json.JsonElement NormalizedPayload,
        IReadOnlyList<string> RelationshipDelta,
        IReadOnlyList<string> RegisteredResources,
        IReadOnlyList<string> RevokedResources,
        string? ChangeReason,
        Guid CorrelationId);

    /// <summary>BL-DOCSEC-01 DS-2a: the payload of a PIN command without its <c>document_pin</c> (for the request digest); other kinds unchanged.</summary>
    /// <summary>
    /// Deviation 1: the retried PIN of an idempotent ProtectDocument / ChangeDocumentPin replay against the verifier material the original
    /// command committed (its normalized payload). Missing PIN, unreadable material or a mismatch: 409 <c>IDEMPOTENCY_CONFLICT</c>.
    /// </summary>
    internal static readonly TimeSpan ReplayedPinCheckWindow = TimeSpan.FromMinutes(5);

    private async Task RequireReplayedDocumentPinAsync(IAuthorityScope scope, OrganizationAuthorizationState state, BoundActor bound, SecurityCommandRequest request, SecurityCommand existing,
        CancellationToken cancellationToken)
    {
        static AuthorityException Conflict() => new(AuthorityErrorCodes.IdempotencyConflict, 409, false, "idempotency key reused with a different request or actor");
        // DS-2a Minor: a retried PIN is accepted only shortly after the original command; later, the replay is a conflict and the PIN is not checked.
        if (clock.GetUtcNow() - existing.CommandCreatedOn > ReplayedPinCheckWindow)
        {
            throw Conflict();
        }

        var pin = CanonicalJson.Deserialize<DocumentPinCommandPayload>(request.CommandPayload).DocumentPin;
        if (pin is not { Length: > 0 and <= Content.ContentService.PinLimits.MaximumInputLength } || ReplayMaterial(existing.CommandPayloadJson) is not { } material)
        {
            throw Conflict();
        }

        var crypto = documentPinCrypto ?? throw DocumentSecurity.DocumentPinCrypto.Unavailable();
        var key = await DocumentSecurity.DocumentPinKeys.FindProvenAsync(scope, state.OrganizationId, cancellationToken).ConfigureAwait(false) ?? throw DocumentSecurity.DocumentPinCrypto.Unavailable();
        await Content.ContentService.RequirePinCreationQuotaAsync(scope, state.OrganizationId, bound.AuthorityUserId, clock.GetUtcNow(), cancellationToken).ConfigureAwait(false);
        bool matched;
        try
        {
            matched = await crypto.MatchesAsync(state.OrganizationId, material, pin, key, cancellationToken).ConfigureAwait(false);
        }
        catch (AuthorityException ex) when (ex.ErrorCode == DocumentPinErrorCodes.PinResetRequired)
        {
            // The committed verifier can no longer be evaluated (its key version is below the minimum): the retry cannot be confirmed.
            throw Conflict();
        }

        if (!matched)
        {
            throw Conflict();
        }
    }

    private static DocumentSecurity.DocumentPinVerifierMaterial? ReplayMaterial(string normalizedPayloadJson)
    {
        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(normalizedPayloadJson);
            if (!document.RootElement.TryGetProperty("pin_material", out var material) || material.ValueKind != System.Text.Json.JsonValueKind.Object)
            {
                return null;
            }

            return new DocumentSecurity.DocumentPinVerifierMaterial(
                material.GetProperty("pin_protection_lineage_id").GetGuid(),
                Convert.FromBase64String(material.GetProperty("pin_secret_verifier").GetString()!),
                Convert.FromBase64String(material.GetProperty("pin_hash_salt").GetString()!),
                material.GetProperty("pin_hash_parameters_version").GetInt32(),
                material.GetProperty("pin_protection_key_version").GetInt32(),
                material.TryGetProperty("pin_protection_key_version_reference", out var reference) && reference.ValueKind == System.Text.Json.JsonValueKind.String ? reference.GetString() : null);
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or FormatException or InvalidOperationException or KeyNotFoundException)
        {
            return null;
        }
    }

    private static System.Text.Json.JsonElement WithoutDocumentPin(SecurityCommandKind kind, System.Text.Json.JsonElement payload)
    {
        if (kind is not (SecurityCommandKind.ProtectDocument or SecurityCommandKind.ChangeDocumentPin) || payload.ValueKind != System.Text.Json.JsonValueKind.Object || !payload.TryGetProperty("document_pin", out _))
        {
            return payload;
        }

        var node = System.Text.Json.Nodes.JsonNode.Parse(payload.GetRawText())!.AsObject();
        node.Remove("document_pin");
        return System.Text.Json.JsonDocument.Parse(node.ToJsonString()).RootElement.Clone();
    }

    /// <summary>BL-DOCSEC-01 DS-1: the raw payload without its top-level <c>step_up_evidence</c> (rejected publication commands).</summary>
    private static string WithoutStepUpEvidence(System.Text.Json.JsonElement payload)
    {
        if (payload.ValueKind != System.Text.Json.JsonValueKind.Object || !payload.TryGetProperty("step_up_evidence", out _))
        {
            return payload.GetRawText();
        }

        var node = System.Text.Json.Nodes.JsonNode.Parse(payload.GetRawText())!.AsObject();
        node.Remove("step_up_evidence");
        return node.ToJsonString();
    }
}
