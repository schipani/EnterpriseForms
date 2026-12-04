using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Common.Ports;
using AuthorizationAuthority.Application.Features.Authorization;
using AuthorizationAuthority.Application.Features.SecurityCommands;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.FieldSearch;
using AuthorizationAuthority.Domain.Features.Organizations;

namespace AuthorizationAuthority.Application.Features.FieldSearch;

/// <summary>
/// AC-6 §4.6 (D5): what a caller may search on a form, and — only for designers of the form and security administrators —
/// the search configuration of its fields. Everything comes from Authority-held facts (approvals with their frozen labels
/// and options, the registered published version, the organization policy, protection resources) and from the caller's
/// permissions at one authorization revision. A caller without query permission, an unknown form and a form without
/// approvals all get the same empty field list; configuration is never returned to other callers.
/// </summary>
public sealed class FieldSearchCapabilityService(IAuthorityStore store, PermissionCheckService permissions, FieldSearchApprovalGate gate)
{
    public async Task<FieldSearchCapabilitiesResponse> GetAsync(VerifiedActor actor, FieldSearchCapabilitiesRequest request, Guid correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.FormDefinitionId == Guid.Empty)
        {
            throw AuthorityException.Invalid("form_definition_id is required");
        }

        var decisions = await permissions.CheckBatchAsync(actor,
        [
            new PermissionCheckRequest(request.OrganizationId, new ResourceRef(ResourceKind.FormDefinition, request.FormDefinitionId), RequestedAction.QueryFields),
            new PermissionCheckRequest(request.OrganizationId, new ResourceRef(ResourceKind.FormDefinition, request.FormDefinitionId), RequestedAction.DesignForm),
            new PermissionCheckRequest(request.OrganizationId, new ResourceRef(ResourceKind.Organization, request.OrganizationId), RequestedAction.AdministerSecurity),
        ], correlationId, cancellationToken).ConfigureAwait(false);
        var (mayQuery, mayDesign, mayAdminister) = (decisions[0].Allowed, decisions[1].Allowed, decisions[2].Allowed);
        var revision = decisions[0].AuthorizationRevision;

        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var policy = await scope.FindProtectionPolicyAsync(request.OrganizationId, cancellationToken).ConfigureAwait(false);
        var fields = new List<SearchableFieldCapability>();
        FieldSearchConfiguration? configuration = null;
        FormVersionPublication? pending = null;
        // administer_security is an organization permission: it shows configuration only for a form registered and active
        // in the caller's own organization. Anything else gets the same empty answer as an unknown form.
        var form = await scope.FindResourceAsync(request.OrganizationId, ResourceTypeNames.FormDefinition, request.FormDefinitionId, cancellationToken).ConfigureAwait(false);
        if (ResourceLifecycleStates.IsLive(form) && (mayQuery || mayDesign || mayAdminister))
        {
            var approvals = (await scope.GetFieldSearchApprovalsAsync(request.OrganizationId, request.FormDefinitionId, cancellationToken).ConfigureAwait(false)).ToList();
            // C-188 BF-1: a publication awaiting registration makes every approval of the form ineffective (IneffectiveAsync); say so.
            pending = await scope.FindPendingFormVersionPublicationAsync(request.OrganizationId, request.FormDefinitionId, cancellationToken).ConfigureAwait(false);
            var active = approvals.Where(a => a.ApprovalStateName == FieldSearchApprovalStates.Active).ToList();
            if (mayQuery && policy is { PlaintextSearchPermitted: true })
            {
                // C-188: a retained-field approval confers search only while it is effective (enabled, field still absent, bound, eligible);
                // BF-1: no approval confers search while a publication of the form is pending.
                var ineffective = await SecurityCommands.RetainedFieldApprovals.IneffectiveAsync(scope, request.OrganizationId, active, policy, gate.RetainedFieldApprovalsEnabled, cancellationToken).ConfigureAwait(false);
                fields.AddRange(active.Where(a => !ineffective.Contains(a.FieldSearchApprovalId)).OrderBy(a => a.ApprovedFieldLabelSnapshot, StringComparer.Ordinal).ThenBy(a => a.FieldDefinitionId)
                    .Select(a => new SearchableFieldCapability(a.FieldDefinitionId, a.ApprovedFieldLabelSnapshot, a.ApprovedFieldDataType, FieldSearchRules.ReadOperators(a), FieldSearchRules.ReadOptions(a), a.ApprovedFormVersionNumber,
                        a.ApprovalScopeName == FieldSearchApprovalScopes.CurrentVersion)));
            }

            if (mayDesign || mayAdminister)
            {
                var latest = await scope.FindLatestPublishedFormVersionAsync(request.OrganizationId, request.FormDefinitionId, cancellationToken).ConfigureAwait(false);
                var statuses = new List<FieldSearchStatus>();
                foreach (var entry in latest is null ? [] : FieldSearchRules.ReadManifest(latest))
                {
                    var facts = await FieldSearchRules.ReadProtectionFactsAsync(scope, request.OrganizationId, entry.FieldDefinitionId, cancellationToken).ConfigureAwait(false);
                    var current = approvals.Where(a => a.FieldDefinitionId == entry.FieldDefinitionId).OrderByDescending(a => a.ApprovedOn).FirstOrDefault();
                    statuses.Add(new FieldSearchStatus(entry.FieldDefinitionId, entry.FieldLabel, entry.FieldDataType, entry.FieldClassification, facts.RequirementActive ? "ApplicationEncrypted" : entry.ProtectionMode,
                        FieldSearchRules.Eligibility(entry, policy, facts), current?.ApprovalStateName ?? "None", current?.InvalidationReasonCode,
                        current is { ApprovalStateName: FieldSearchApprovalStates.Active } ? FieldSearchRules.ReadOperators(current) : [], FieldSearchRules.PermittedOperators(entry.FieldDataType),
                        InCurrentVersion: true, LastPlacedVersionNumber: latest!.FormVersionNumber, ApprovalScope: current?.ApprovalScopeName));
                }

                // C-188 (D-H9): fields of earlier registered versions that the latest one no longer places ("No longer in the form"),
                // each described from the most recent version that placed it - only for designers of the form and security administrators.
                if (latest is not null)
                {
                    var listed = statuses.Select(s => s.FieldDefinitionId).ToHashSet();
                    foreach (var earlier in await scope.GetPublishedFormVersionsAsync(request.OrganizationId, request.FormDefinitionId, cancellationToken).ConfigureAwait(false))
                    {
                        foreach (var entry in FieldSearchRules.ReadManifest(earlier).Where(e => listed.Add(e.FieldDefinitionId)))
                        {
                            var facts = await FieldSearchRules.ReadProtectionFactsAsync(scope, request.OrganizationId, entry.FieldDefinitionId, cancellationToken).ConfigureAwait(false);
                            var current = approvals.Where(a => a.FieldDefinitionId == entry.FieldDefinitionId).OrderByDescending(a => a.ApprovedOn).FirstOrDefault();
                            statuses.Add(new FieldSearchStatus(entry.FieldDefinitionId, entry.FieldLabel, entry.FieldDataType, entry.FieldClassification, facts.RequirementActive ? "ApplicationEncrypted" : entry.ProtectionMode,
                                FieldSearchRules.Eligibility(entry, policy, facts), current?.ApprovalStateName ?? "None", current?.InvalidationReasonCode,
                                current is { ApprovalStateName: FieldSearchApprovalStates.Active } ? FieldSearchRules.ReadOperators(current) : [], FieldSearchRules.PermittedOperators(entry.FieldDataType),
                                InCurrentVersion: false, LastPlacedVersionNumber: earlier.FormVersionNumber, ApprovalScope: current?.ApprovalScopeName));
                        }
                    }
                }

                IReadOnlyList<FormAccessSubject>? searchers = null;
                if (mayAdminister)
                {
                    var graph = new DesiredStateGraph(await scope.GetActiveEdgesAsync(request.OrganizationId, cancellationToken).ConfigureAwait(false));
                    searchers = graph.EdgesOf(ResourceTypeNames.FormDefinition, request.FormDefinitionId, "field_searcher")
                        .Select(e => new FormAccessSubject(e.SubjectTypeName == ResourceTypeNames.Team ? "Team" : "User", e.SubjectEntityId))
                        .OrderBy(s => s.SubjectKind, StringComparer.Ordinal).ThenBy(s => s.SubjectId).ToList();
                }

                configuration = new FieldSearchConfiguration(mayAdminister, gate.ApprovalsOperational, gate.UnavailableReason, latest?.FormVersionNumber,
                    statuses.OrderBy(s => s.InCurrentVersion ? 0 : 1).ThenBy(s => s.FieldLabel, StringComparer.Ordinal).ToList(), searchers, gate.RetainedFieldApprovalsEnabled,
                    pending is null ? null : new PendingFormVersionPublication(pending.BusinessFormVersionId, pending.FormVersionNumber, Convert.ToHexStringLower(pending.LayoutDigest), pending.PreparedOn, pending.FormVersionPublicationId));
            }
        }

        var after = await scope.ReadOrganizationAsync(request.OrganizationId, cancellationToken).ConfigureAwait(false);
        if (after is null || after.AuthorizationRevision != revision)
        {
            throw AuthorityException.NotReady("authorization state moved while reading field search capabilities");
        }

        return new FieldSearchCapabilitiesResponse(request.FormDefinitionId, policy?.PlaintextSearchPermitted ?? false, policy?.SearchPolicyRevision ?? 0, revision, fields, configuration, correlationId, pending is not null);
    }

    /// <summary>
    /// C12 review finding 15: who may export a form's records — the desired-state <c>record_exporter</c> edges of the form (users only),
    /// for security administrators (<c>administer_security</c>) only (403 otherwise). An absent form, another organization's form and an
    /// inactive form get one 404. Read-only: no command, no revision change; the revision must not move while it is read.
    /// </summary>
    public async Task<RecordExportersResponse> GetRecordExportersAsync(VerifiedActor actor, RecordExportersRequest request, Guid correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.FormDefinitionId == Guid.Empty)
        {
            throw AuthorityException.Invalid("form_definition_id is required");
        }

        var decisions = await permissions.CheckBatchAsync(actor,
            [new PermissionCheckRequest(request.OrganizationId, new ResourceRef(ResourceKind.Organization, request.OrganizationId), RequestedAction.AdministerSecurity)], correlationId, cancellationToken).ConfigureAwait(false);
        if (!decisions[0].Allowed)
        {
            throw AuthorityException.Forbidden("record exporters are administered by security administrators");
        }

        var revision = decisions[0].AuthorizationRevision;
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var form = await scope.FindResourceAsync(request.OrganizationId, ResourceTypeNames.FormDefinition, request.FormDefinitionId, cancellationToken).ConfigureAwait(false);
        if (!ResourceLifecycleStates.IsLive(form)) // C16: an archived form stays searchable
        {
            throw new AuthorityException("NOT_FOUND", 404, false, "form definition not found");
        }

        var graph = new DesiredStateGraph(await scope.GetActiveEdgesAsync(request.OrganizationId, cancellationToken).ConfigureAwait(false));
        var users = graph.EdgesOf(ResourceTypeNames.FormDefinition, request.FormDefinitionId, "record_exporter")
            .Where(e => e.SubjectTypeName == ResourceTypeNames.User).Select(e => e.SubjectEntityId).Distinct().Order().ToList();
        var after = await scope.ReadOrganizationAsync(request.OrganizationId, cancellationToken).ConfigureAwait(false);
        if (after is null || after.AuthorizationRevision != revision)
        {
            throw AuthorityException.NotReady("authorization state moved while reading record exporters");
        }

        return new RecordExportersResponse(request.FormDefinitionId, users, revision, correlationId);
    }

    /// <summary>
    /// Phase C7 M3: search-approval administration for security administrators. Lists the forms of the caller's organization
    /// that have an Authority-registered published version (latest version, registered title, field and approval counts),
    /// so approvals can be administered without Designer or record access. Only <c>administer_security</c>; nothing from
    /// business rows; forms whose resource is not Active are omitted.
    /// </summary>
    /// <summary>
    /// Phase C16 (C16-AIR-06/18): the forms the caller may field-search — live forms with an Active approval and <c>query_fields</c> for
    /// the caller — from Authority state only, at one authorization revision. Forms the caller may not query are simply absent (the same
    /// answer as for forms without approvals).
    /// </summary>
    public async Task<SearchableFormsResponse> SearchableFormsAsync(VerifiedActor actor, SearchableFormsRequest request, Guid correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        List<Guid> candidates;
        long? revisionAtRead;
        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            revisionAtRead = (await scope.ReadOrganizationAsync(request.OrganizationId, cancellationToken).ConfigureAwait(false))?.AuthorizationRevision;
            var policy = await scope.FindProtectionPolicyAsync(request.OrganizationId, cancellationToken).ConfigureAwait(false);
            candidates = [];
            if (revisionAtRead is not null && policy is { PlaintextSearchPermitted: true })
            {
                var approved = (await scope.GetFieldSearchApprovalsAsync(request.OrganizationId, null, cancellationToken).ConfigureAwait(false))
                    .Where(a => a.ApprovalStateName == FieldSearchApprovalStates.Active).Select(a => a.FormDefinitionId).Distinct().OrderBy(id => id).ToList();
                foreach (var formId in approved)
                {
                    var form = await scope.FindResourceAsync(request.OrganizationId, ResourceTypeNames.FormDefinition, formId, cancellationToken).ConfigureAwait(false);
                    if (ResourceLifecycleStates.IsLive(form))
                    {
                        candidates.Add(formId);
                    }
                }
            }
        }

        var allowed = new List<Guid>();
        if (revisionAtRead is not { } revision)
        {
            return new SearchableFormsResponse(request.OrganizationId, 0, [], correlationId); // unregistered organization: nothing is searchable
        }

        foreach (var chunk in candidates.Chunk(250)) // the permission batch bound
        {
            var decisions = await permissions.CheckBatchAsync(actor,
                chunk.Select(id => new PermissionCheckRequest(request.OrganizationId, new ResourceRef(ResourceKind.FormDefinition, id), RequestedAction.QueryFields)).ToList(), correlationId, cancellationToken).ConfigureAwait(false);
            if (decisions.Any(d => d.AuthorizationRevision != revisionAtRead))
            {
                throw AuthorityException.NotReady("authorization state moved while listing searchable forms");
            }

            allowed.AddRange(chunk.Where((_, i) => decisions[i].Allowed));
        }

        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            var after = await scope.ReadOrganizationAsync(request.OrganizationId, cancellationToken).ConfigureAwait(false);
            if (after is null || after.AuthorizationRevision != revision)
            {
                throw AuthorityException.NotReady("authorization state moved while listing searchable forms");
            }
        }

        return new SearchableFormsResponse(request.OrganizationId, revision, allowed, correlationId);
    }

    public async Task<FieldSearchAdministrationResponse> AdministerAsync(VerifiedActor actor, FieldSearchAdministrationRequest request, Guid correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var decisions = await permissions.CheckBatchAsync(actor,
            [new PermissionCheckRequest(request.OrganizationId, new ResourceRef(ResourceKind.Organization, request.OrganizationId), RequestedAction.AdministerSecurity)], correlationId, cancellationToken).ConfigureAwait(false);
        if (!decisions[0].Allowed)
        {
            throw AuthorityException.Forbidden("search-approval administration requires administer_security");
        }

        var revision = decisions[0].AuthorizationRevision;
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var policy = await scope.FindProtectionPolicyAsync(request.OrganizationId, cancellationToken).ConfigureAwait(false);
        var approvals = (await scope.GetFieldSearchApprovalsAsync(request.OrganizationId, null, cancellationToken).ConfigureAwait(false)).ToList();
        var forms = new List<FieldSearchAdministrationForm>();
        foreach (var version in await scope.GetLatestPublishedFormVersionsAsync(request.OrganizationId, cancellationToken).ConfigureAwait(false))
        {
            var form = await scope.FindResourceAsync(request.OrganizationId, ResourceTypeNames.FormDefinition, version.FormDefinitionId, cancellationToken).ConfigureAwait(false);
            if (!ResourceLifecycleStates.IsLive(form)) // C16: an archived form stays searchable
            {
                continue;
            }

            var entries = FieldSearchRules.ReadManifest(version);
            var eligible = 0;
            foreach (var entry in entries)
            {
                var facts = await FieldSearchRules.ReadProtectionFactsAsync(scope, request.OrganizationId, entry.FieldDefinitionId, cancellationToken).ConfigureAwait(false);
                if (FieldSearchRules.Eligibility(entry, policy, facts) == FieldSearchEligibility.Eligible)
                {
                    eligible++;
                }
            }

            var formApprovals = approvals.Where(a => a.FormDefinitionId == version.FormDefinitionId).ToList();
            forms.Add(new FieldSearchAdministrationForm(version.FormDefinitionId, version.FormTitleSnapshot, version.FormVersionNumber, version.RegisteredOn, entries.Count, eligible,
                formApprovals.Count(a => a.ApprovalStateName == FieldSearchApprovalStates.Active), formApprovals.Count(a => a.ApprovalStateName == FieldSearchApprovalStates.Invalidated),
                formApprovals.Count(a => a.ApprovalStateName == FieldSearchApprovalStates.Active && a.ApprovalScopeName == FieldSearchApprovalScopes.RetainedField)));
        }

        var after = await scope.ReadOrganizationAsync(request.OrganizationId, cancellationToken).ConfigureAwait(false);
        if (after is null || after.AuthorizationRevision != revision)
        {
            throw AuthorityException.NotReady("authorization state moved while reading search-approval administration");
        }

        return new FieldSearchAdministrationResponse(policy?.PlaintextSearchPermitted ?? false, gate.ApprovalsOperational, gate.UnavailableReason,
            forms.OrderBy(f => f.FormTitle ?? string.Empty, StringComparer.OrdinalIgnoreCase).ThenBy(f => f.FormDefinitionId).ToList(), revision, correlationId);
    }
}
