using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Common.Ports;
using AuthorizationAuthority.Application.Features.Journal;
using AuthorizationAuthority.Application.Features.SecurityCommands;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.Organizations;
using AuthorizationAuthority.Domain.Features.SecurityCommands;

namespace AuthorizationAuthority.Application.Features.Imports;

/// <summary>
/// Phase C16 (OD-AI-10; DR-C7-1 and C13 WP-0 §3.6 "Registered but uncommitted"): the single Authority transition
/// <c>AbandonRecordRegistration</c> shared by orphan import registrations and stale interactive registrations. The business workload only
/// <b>nominates</b> record ids; every eligibility fact is the Authority's own, read under the organization lock:
/// <list type="bullet">
/// <item>the record is a registered, Active form_record of the organization whose content head is revision 0 and not quarantined (it never
/// received accepted content, so nothing is lost);</item>
/// <item>it was registered at least <see cref="ImportAuthorizationOptions.RegistrationAbandonmentMinimumAgeHours"/> ago (far beyond the
/// prepared-operation expiry, so no live creation is cut off);</item>
/// <item>it has no child record and no share;</item>
/// <item>when an import registered it, that import authorization is revoked or past its Authority-held expiry (a live import may resume).</item>
/// </list>
/// An eligible record gets one ordinary journaled security command (deterministic idempotency key <c>registration-abandonment:{record}</c>,
/// attributed to the identity binding of the command that registered it, workload <see cref="WorkloadName"/>): all its relationship edges
/// are removed (owner or parent, organization), the registry entry moves to the terminal <see cref="ResourceLifecycleStates.Abandoned"/>,
/// and a <c>RecordRegistrationAbandoned</c> audit-stream entry records it. Afterwards the record is in no catalogue, holds no child slot
/// in the Authority, and every content Prepare or Commit of it is refused with <c>RECORD_REGISTRATION_ABANDONED</c>. Idempotent: an
/// abandoned record answers <c>AlreadyAbandoned</c>. Nothing is ever deleted.
/// </summary>
public sealed class RecordRegistrationAbandonmentService(IAuthorityStore store, TimeProvider clock, ImportAuthorizationOptions options)
{
    public const string IdempotencyKeyPrefix = "registration-abandonment:";

    public const string WorkloadName = "registration-abandonment-worker";

    public const int MaximumBatch = 100;

    /// <summary>The audit-stream entry kind (allowlisted in SecurityCommandTimelineCatalog).</summary>
    public const string AbandonedEventKind = "RecordRegistrationAbandoned";

    /// <summary>Reason codes of an abandonment (journaled) and of a refusal (answered).</summary>
    public static class Reasons
    {
        public const string StaleRegistration = "STALE_REGISTRATION";
        public const string ImportAuthorizationEnded = "IMPORT_AUTHORIZATION_ENDED";
        public const string NotRegistered = "RECORD_NOT_REGISTERED";
        public const string NotActive = "RECORD_NOT_ACTIVE";
        public const string HasContent = "RECORD_HAS_CONTENT";
        public const string TooRecent = "REGISTRATION_TOO_RECENT";
        public const string HasChildren = "RECORD_HAS_CHILDREN";
        public const string HasShares = "RECORD_HAS_SHARES";
        public const string ImportAuthorizationLive = "IMPORT_AUTHORIZATION_LIVE";
        public const string SourceBindingNotFound = "SOURCE_BINDING_NOT_FOUND";
        public const string Quarantined = "ORGANIZATION_QUARANTINED";
    }

    public async Task<AbandonRecordRegistrationsResult> AbandonAsync(AbandonRecordRegistrationsRequest request, Guid correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.FormRecordIds is not { Count: > 0 and <= MaximumBatch } ids || ids.Any(i => i == Guid.Empty) || ids.Distinct().Count() != ids.Count)
        {
            throw AuthorityException.Invalid($"form_record_ids: 1..{MaximumBatch} distinct record ids");
        }

        var results = new List<AbandonedRecordRegistration>(ids.Count);
        foreach (var id in ids)
        {
            results.Add(await AbandonOneAsync(request.OrganizationId, id, correlationId, cancellationToken).ConfigureAwait(false));
        }

        return new AbandonRecordRegistrationsResult(results, correlationId);
    }

    private async Task<AbandonedRecordRegistration> AbandonOneAsync(Guid organizationId, Guid formRecordId, Guid correlationId, CancellationToken cancellationToken)
    {
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var state = await scope.LockOrganizationAsync(organizationId, cancellationToken).ConfigureAwait(false)
                    ?? throw AuthorityException.NotRegistered("organization is not registered");
        AbandonedRecordRegistration Refused(string reason) => new(formRecordId, RecordRegistrationAbandonmentOutcomes.NotEligible, reason, null);
        if (state.IntegrityQuarantineEnabled)
        {
            return Refused(Reasons.Quarantined);
        }

        var resource = await scope.FindResourceAsync(state.OrganizationId, ResourceTypeNames.FormRecord, formRecordId, cancellationToken).ConfigureAwait(false);
        if (resource is null)
        {
            return Refused(Reasons.NotRegistered);
        }

        if (resource.ResourceLifecycleState == ResourceLifecycleStates.Abandoned)
        {
            return new AbandonedRecordRegistration(formRecordId, RecordRegistrationAbandonmentOutcomes.AlreadyAbandoned, Reasons.StaleRegistration, null);
        }

        if (resource.ResourceLifecycleState != ResourceLifecycleStates.Active)
        {
            return Refused(Reasons.NotActive);
        }

        var head = await scope.FindContentHeadAsync(state.OrganizationId, formRecordId, lockForUpdate: true, cancellationToken).ConfigureAwait(false);
        if (head is null || head.CommittedContentRevision != 0 || head.ContentHeadQuarantined || head.CurrentRecordManifestCommitId is not null)
        {
            return Refused(Reasons.HasContent);
        }

        var now = clock.GetUtcNow();
        if (now - resource.ResourceRegisteredOn < TimeSpan.FromHours(options.RegistrationAbandonmentMinimumAgeHours))
        {
            return Refused(Reasons.TooRecent);
        }

        var graph = new DesiredStateGraph(await scope.GetActiveEdgesAsync(state.OrganizationId, cancellationToken).ConfigureAwait(false));
        if (graph.Edges.Any(e => e.ResourceTypeName == ResourceTypeNames.FormRecord && e.RelationshipName == "parent" && e.SubjectTypeName == ResourceTypeNames.FormRecord && e.SubjectEntityId == formRecordId))
        {
            return Refused(Reasons.HasChildren);
        }

        if ((await scope.GetActiveResourcesByParentAsync(state.OrganizationId, formRecordId, [ResourceTypeNames.RecordShare], cancellationToken).ConfigureAwait(false)).Count > 0)
        {
            return Refused(Reasons.HasShares);
        }

        var reason = Reasons.StaleRegistration;
        Guid? importAuthorizationId = null;
        var item = (await scope.ImportAuthorizations.FindItemsByRecordAsync(state.OrganizationId, [formRecordId], cancellationToken).ConfigureAwait(false))
            .FirstOrDefault(i => i.RegisteredBySecurityCommandId == resource.RegisteredBySecurityCommandId);
        if (item is not null)
        {
            var authorization = await scope.ImportAuthorizations.FindAsync(item.ImportAuthorizationId, cancellationToken).ConfigureAwait(false);
            if (authorization is null || (authorization.AuthorizationRevokedOn is null && now < authorization.AuthorizationExpiresOn))
            {
                return Refused(Reasons.ImportAuthorizationLive);
            }

            reason = Reasons.ImportAuthorizationEnded;
            importAuthorizationId = authorization.ImportAuthorizationId;
        }

        var key = IdempotencyKeyPrefix + formRecordId.ToString("D");
        var registering = await scope.FindCommandAsync(resource.RegisteredBySecurityCommandId, cancellationToken).ConfigureAwait(false);
        var binding = registering is null ? null : await scope.FindIdentityBindingByIdAsync(registering.ActorIdentityBindingId, cancellationToken).ConfigureAwait(false);
        if (binding is null || binding.OrganizationId != state.OrganizationId || await scope.FindCommandByIdempotencyKeyAsync(state.OrganizationId, key, cancellationToken).ConfigureAwait(false) is not null)
        {
            // The deterministic key is reserved for this transition; a used key with an Active record is not ours to explain: refuse.
            return Refused(Reasons.SourceBindingNotFound);
        }

        var plan = new CommandPlan
        {
            NormalizedPayloadJson = CanonicalJson.Serialize(new AbandonPayload(formRecordId, resource.ParentResourceEntityId, reason, importAuthorizationId, resource.RegisteredBySecurityCommandId, resource.ResourceRegisteredOn)),
        };
        plan.RemoveEdges.AddRange(graph.EdgesOf(ResourceTypeNames.FormRecord, formRecordId));
        plan.RevokeResources.Add(resource);
        resource.ResourceLifecycleState = ResourceLifecycleStates.Abandoned;
        var command = new SecurityCommand
        {
            SecurityCommandId = Guid.CreateVersion7(),
            OrganizationId = state.OrganizationId,
            ActorIdentityBindingId = binding.IdentityBindingId,
            CommandKindName = SecurityCommandKinds.AbandonRecordRegistration,
            CommandIdempotencyKey = key,
            TargetFormRecordId = formRecordId,
            CommandRequestDigest = CanonicalJson.Digest(System.Text.Encoding.UTF8.GetBytes(plan.NormalizedPayloadJson)),
            ExpectedAuthorizationRevision = state.AuthorizationRevision,
            CommandPayloadJson = plan.NormalizedPayloadJson,
            CommandReasonText = "abandon record registration without accepted content",
            CorrelationIdentifier = correlationId,
            CommandCreatedOn = now,
            CommandModifiedOn = now,
            CommandStateName = SecurityCommandStates.Rejected,
        };

        var actor = new BoundActor(new VerifiedActor(binding.IdentityIssuerUri, binding.IdentitySubjectIdentifier, WorkloadName), binding);
        SecurityCommandService.ApplyPlan(scope, state, command, plan, actor, new ResourceRef(ResourceKind.FormRecord, formRecordId), cancellationToken);
        AuditJournal.Append(scope, state, AbandonedEventKind, new AbandonedBody(formRecordId, command.SecurityCommandId, resource.ParentResourceEntityId, reason, importAuthorizationId,
            resource.ResourceRegisteredOn, state.AuthorizationRevision, correlationId), clock);
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new AbandonedRecordRegistration(formRecordId, RecordRegistrationAbandonmentOutcomes.Abandoned, reason, command.SecurityCommandId);
    }

    private sealed record AbandonPayload(Guid FormRecordId, Guid? FormDefinitionId, string AbandonmentReason, Guid? ImportAuthorizationId, Guid RegisteredBySecurityCommandId, DateTimeOffset RegisteredOn);

    // Journal body: identifiers, codes, counts and times only.
    private sealed record AbandonedBody(Guid FormRecordId, Guid SecurityCommandId, Guid? FormDefinitionId, string AbandonmentReason, Guid? ImportAuthorizationId, DateTimeOffset RegisteredOn,
        long AuthorizationRevision, Guid CorrelationId);
}
