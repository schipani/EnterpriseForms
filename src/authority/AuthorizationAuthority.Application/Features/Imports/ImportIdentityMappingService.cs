using System.Security.Cryptography;
using System.Text.RegularExpressions;
using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Common.Ports;
using AuthorizationAuthority.Application.Features.Journal;
using AuthorizationAuthority.Application.Features.SecurityCommands;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.Organizations;
using ImportIdentityMappingApprovalEntry = AuthorizationAuthority.Domain.Features.Imports.ImportIdentityMappingApprovalEntry;

namespace AuthorizationAuthority.Application.Features.Imports;

/// <summary>
/// Phase C17 (OD-AI-16): the Authority's identity-mapping decisions for a migration import. Targets are resolved from Authority facts only
/// (enabled identity bindings of the organization for users; Active team resources of the organization for teams), never from the
/// business projection or from anything in the package. <see cref="ApproveAsync"/> (step-up) records the approval on the non-gating audit
/// stream; owner-type targets need the approver to hold <c>organization_owner</c>. Nothing here is a security command, grants a relation or
/// advances the authorization revision: an approved owner mapping is applied later as an ordinary <c>TransferOwnership</c> command under
/// the importer's own authority, and the Authority evaluates that command on its own.
/// </summary>
public sealed partial class ImportIdentityMappingService(IAuthorityStore store, TimeProvider clock, HumanCommandStepUpGate stepUp, ImportAuthorizationOptions options)
{
    public const int MaximumTargets = 1000;

    public const string TargetUnavailable = "IMPORT_IDENTITY_TARGET_UNAVAILABLE";

    public const string OwnerApprovalRequired = "IMPORT_IDENTITY_OWNER_APPROVAL_REQUIRED";

    /// <summary>403: a migration import's TransferOwnership not covered by an owner-type entry of the job's live approval (review C17-M7).</summary>
    public const string OwnerMappingNotApproved = "IMPORT_IDENTITY_OWNER_MAPPING_NOT_APPROVED";

    /// <summary>422: the approval names a package this Authority did not publish for this organization.</summary>
    public const string PackageNotRecognized = "IMPORT_IDENTITY_PACKAGE_NOT_RECOGNIZED";

    public const string ApprovedJournalKind = "ImportIdentityMappingApproved";

    [GeneratedRegex("^[0-9a-f]{64}$", RegexOptions.CultureInvariant)]
    private static partial Regex DigestHex();

    public async Task<ImportIdentityMappingResolution> ResolveAsync(VerifiedActor actor, ResolveImportIdentityMappingRequest request, Guid correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        RequireShape(request.MigrationImportJobId, request.Targets);
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var state = await scope.ReadOrganizationAsync(request.OrganizationId, cancellationToken).ConfigureAwait(false)
                    ?? throw AuthorityException.NotRegistered("organization is not registered");
        var bound = await ActorResolver.BindAsync(scope, state.OrganizationId, actor, cancellationToken).ConfigureAwait(false);
        OrganizationGate.RequireOpen(await OrganizationGate.EvaluateAsync(scope, state, cancellationToken).ConfigureAwait(false));
        var graph = new DesiredStateGraph(await scope.GetActiveEdgesAsync(state.OrganizationId, cancellationToken).ConfigureAwait(false));
        var available = await AvailableAsync(scope, state.OrganizationId, request.Targets, cancellationToken).ConfigureAwait(false);
        return new ImportIdentityMappingResolution(
            request.Targets.Select(t => new ImportIdentityTargetResolution(t.PrincipalKind, t.TargetPrincipalId, available.Contains((t.PrincipalKind, t.TargetPrincipalId)))).ToList(),
            graph.HasOrganizationRole(state.OrganizationId, bound.AuthorityUserId, OrganizationRoleNames.OrganizationOwner),
            state.AuthorizationRevision,
            correlationId);
    }

    public async Task<ImportIdentityMappingApproval> ApproveAsync(VerifiedActor actor, ApproveImportIdentityMappingRequest request, Guid correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        RequireShape(request.MigrationImportJobId, request.Targets);
        if (request.MappingDigestHex is null || !DigestHex().IsMatch(request.MappingDigestHex) || request.PackageManifestSha256Hex is null || !DigestHex().IsMatch(request.PackageManifestSha256Hex)
            || request.SourceExportAuthorizationId is not { } exportAuthorizationId || exportAuthorizationId == Guid.Empty)
        {
            throw new AuthorityException(ImportErrorCodes.ApprovalInvalid, 422, false, "mapping_digest_hex, package_manifest_sha256_hex (64 lower-case hex) and source_export_authorization_id are required");
        }

        if (request.AcknowledgedPartialPackageManifestSha256Hex is { } acknowledgedHex && !DigestHex().IsMatch(acknowledgedHex))
        {
            throw new AuthorityException(ImportErrorCodes.ApprovalInvalid, 422, false, "acknowledged_partial_package_manifest_sha256_hex is 64 lower-case hex");
        }

        // Every entry names its source claim once (the persisted mapping is keyed by it; a transfer must name it).
        if (request.Targets.Any(t => t.SourcePrincipalKind is not (ImportIdentityPrincipalKinds.User or ImportIdentityPrincipalKinds.Team) || t.SourcePrincipalId is null || t.SourcePrincipalId == Guid.Empty
                || t.SourcePrincipalKind != t.PrincipalKind)
            || request.Targets.Select(t => (t.SourcePrincipalKind, t.SourcePrincipalId)).Distinct().Count() != request.Targets.Count)
        {
            throw new AuthorityException(ImportErrorCodes.ApprovalInvalid, 422, false, "every target names its source claim (same kind) exactly once");
        }

        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var state = await scope.LockOrganizationAsync(request.OrganizationId, cancellationToken).ConfigureAwait(false)
                    ?? throw AuthorityException.NotRegistered("organization is not registered");
        var bound = await ActorResolver.BindAsync(scope, state.OrganizationId, actor, cancellationToken).ConfigureAwait(false);
        stepUp.RequireStepUp(request.StepUpEvidence);
        OrganizationGate.RequireOpen(await OrganizationGate.EvaluateAsync(scope, state, cancellationToken).ConfigureAwait(false));
        var graph = new DesiredStateGraph(await scope.GetActiveEdgesAsync(state.OrganizationId, cancellationToken).ConfigureAwait(false));

        // A migration import creates forms: the approver needs the designer role of this organization.
        if (!graph.CanCreateForm(state.OrganizationId, bound.AuthorityUserId))
        {
            throw new AuthorityException(ImportErrorCodes.PermissionRequired, 403, false, "a migration import's identity mapping is approved by a designer of the organization");
        }

        // The package must be one this Authority published: of this organization, or a governance package whose signed target is this
        // organization with the target approval recorded (the grant).
        var manifestSha256 = Convert.FromHexString(request.PackageManifestSha256Hex);
        var export = await scope.Exports.FindAsync(exportAuthorizationId, cancellationToken).ConfigureAwait(false);
        var destinedHere = export is not null && (export.OrganizationId == state.OrganizationId
            || (export.DataGovernanceGrantId is { } grantId && await scope.Exports.FindGrantAsync(grantId, cancellationToken).ConfigureAwait(false) is { } grant
                && grant.TargetOrganizationId == state.OrganizationId && grant.TargetApprovedByUserId is not null));
        if (export is not { PublishedManifestSha256: { } published } || !CryptographicOperations.FixedTimeEquals(published, manifestSha256) || !destinedHere)
        {
            throw new AuthorityException(PackageNotRecognized, 422, false, "the mapping does not belong to a package this Authority published for this organization");
        }

        // BL-DOCSEC-01 DS-2a (owner decision, review M1): a partial package (its export withheld document versions, as this Authority published
        // it; never a business value) is approved only with the approver's acknowledgement of exactly its manifest digest.
        var withheld = export.PublishedWithheldDocumentCount;
        var excluded = export.ExcludedChallengedRecordCount;
        var partial = withheld > 0 || excluded > 0;
        if (partial ? request.AcknowledgedPartialPackageManifestSha256Hex != request.PackageManifestSha256Hex : request.AcknowledgedPartialPackageManifestSha256Hex is not null)
        {
            throw partial
                ? new AuthorityException(ImportErrorCodes.PartialSourceNotAcknowledged, 422, false, "the package is partial (document versions were withheld or challenged records were excluded); the approval must acknowledge exactly its manifest digest")
                : new AuthorityException(ImportErrorCodes.ApprovalInvalid, 422, false, "only a partial package is acknowledged");
        }

        var available = await AvailableAsync(scope, state.OrganizationId, request.Targets, cancellationToken).ConfigureAwait(false);
        if (request.Targets.Any(t => !available.Contains((t.PrincipalKind, t.TargetPrincipalId))))
        {
            throw new AuthorityException(TargetUnavailable, 422, false, "a mapped target is not an active user or team of the organization");
        }

        // Review C17-M7: owner-type is classified by the Authority, not taken from the business flag alone. A source claim is owner-type when
        // the source organization's relationship graph holds it as a direct owner (user or team) of a record of the published package, or when
        // the importer marks it so (the package's own owner claims, which may predate a later source-side transfer). A claim marked non-owner
        // that the Authority sees as an owner is therefore still owner-type; a forged non-owner entry could not cover a transfer anyway.
        var sourceGraph = export.OrganizationId == state.OrganizationId
            ? graph
            : new DesiredStateGraph(await scope.GetActiveEdgesAsync(export.OrganizationId, cancellationToken).ConfigureAwait(false));
        var exportedRecords = (System.Text.Json.JsonSerializer.Deserialize<List<ExportResolvedRecord>>(export.ResolvedRecordsJson, CanonicalJson.Options) ?? []).Select(r => r.FormRecordId).ToHashSet();
        var sourceOwners = exportedRecords.SelectMany(id => sourceGraph.EdgesOf(ResourceTypeNames.FormRecord, id, "owner"))
            .Select(e => e.SubjectTypeName == ResourceTypeNames.User ? (ImportIdentityPrincipalKinds.User, e.SubjectEntityId) : e.SubjectTypeName == ResourceTypeNames.Team ? (ImportIdentityPrincipalKinds.Team, e.SubjectEntityId) : (string.Empty, Guid.Empty))
            .ToHashSet();
        bool IsOwnerType(ImportIdentityMappingTarget t) => t.IsOwnerMapping || sourceOwners.Contains((t.SourcePrincipalKind!, t.SourcePrincipalId!.Value));

        var ownerMappings = request.Targets.Count(IsOwnerType);
        if (ownerMappings > 0 && !graph.HasOrganizationRole(state.OrganizationId, bound.AuthorityUserId, OrganizationRoleNames.OrganizationOwner))
        {
            throw new AuthorityException(OwnerApprovalRequired, 403, false, "owner mappings must be approved by an Organization Owner");
        }

        var now = clock.GetUtcNow();
        var entries = request.Targets.OrderBy(t => t.SourcePrincipalKind, StringComparer.Ordinal).ThenBy(t => t.SourcePrincipalId)
            .Select(t => new ImportIdentityMappingApprovalEntry(t.SourcePrincipalKind!, t.SourcePrincipalId!.Value, t.PrincipalKind, t.TargetPrincipalId, IsOwnerType(t))).ToList();
        var mapped = entries.Select(e => (e.TargetPrincipalKind, e.TargetPrincipalId)).Distinct().Count();
        var approval = new Domain.Features.Imports.ImportIdentityMappingApproval
        {
            ImportIdentityMappingApprovalId = Guid.CreateVersion7(),
            OrganizationId = state.OrganizationId,
            MigrationImportJobId = request.MigrationImportJobId,
            MappingDigest = Convert.FromHexString(request.MappingDigestHex),
            SourceExportAuthorizationId = exportAuthorizationId,
            PackageManifestSha256 = manifestSha256,
            ApprovedMappingJson = CanonicalJson.Serialize(entries),
            MappedTargetCount = mapped,
            OwnerMappingCount = ownerMappings,
            ApprovedByAuthorityUserId = bound.AuthorityUserId,
            ApprovedByIdentityBindingId = bound.Binding.IdentityBindingId,
            ApprovedOn = now,
            ApprovalExpiresOn = now.AddHours(options.IdentityMappingApprovalLifetimeHours),
            SourceRecordOwnersJson = CanonicalJson.Serialize(exportedRecords.Order().ToDictionary(id => id, id => sourceGraph.EdgesOf(ResourceTypeNames.FormRecord, id, "owner")
                .Where(e => e.SubjectTypeName is ResourceTypeNames.User or ResourceTypeNames.Team)
                .Select(e => (e.SubjectTypeName == ResourceTypeNames.User ? ImportIdentityPrincipalKinds.User : ImportIdentityPrincipalKinds.Team) + ":" + e.SubjectEntityId.ToString("D"))
                .Order(StringComparer.Ordinal).ToList())),
            SourceWithheldDocumentCount = withheld,
            SourceExcludedChallengedRecordCount = excluded,
            AcknowledgedPartialPackageManifestSha256 = partial ? manifestSha256 : null,
        };
        scope.ImportAuthorizations.AddIdentityMappingApproval(approval);
        AuditJournal.Append(scope, state, ApprovedJournalKind, new ApprovedBody(request.MigrationImportJobId, bound.AuthorityUserId, request.MappingDigestHex, mapped, ownerMappings,
            state.AuthorizationRevision, correlationId, withheld, excluded), clock);
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new Contracts.V1.ImportIdentityMappingApproval(state.OrganizationId, request.MigrationImportJobId, request.MappingDigestHex, bound.AuthorityUserId, now, mapped, ownerMappings,
            state.AuthorizationRevision, correlationId, approval.ImportIdentityMappingApprovalId, approval.ApprovalExpiresOn, withheld, partial ? request.PackageManifestSha256Hex : null, excluded);
    }

    /// <summary>
    /// Review C17-M7 and re-review 2 N-6: a migration import's ownership transfer is accepted only when:
    /// <list type="bullet">
    /// <item>a live identity mapping approval of the job, by this actor (who still holds <c>organization_owner</c>), has an owner-type entry for
    /// the named source claim with exactly this new owner (any unexpired approval of the job, so a re-approval does not strand earlier records);</item>
    /// <item>the record is the import's counterpart of the named package record: it was registered by this actor with the job and that source
    /// record as its migration provenance (the registration command carries both);</item>
    /// <item>the named claim owned that source record in the source organization when the approval was made (the owners the Authority
    /// recorded with the approval, not the live source graph, which may since have changed or been offboarded).</item>
    /// </list>
    /// Refuses with <c>IMPORT_IDENTITY_OWNER_MAPPING_NOT_APPROVED</c> otherwise.
    /// </summary>
    public static async Task RequireOwnerMappingAsync(IAuthorityScope scope, Guid organizationId, Guid actorUserId, DesiredStateGraph graph, Guid migrationImportJobId, string? sourcePrincipalKind,
        Guid? sourcePrincipalId, Guid? newOwnerUserId, Guid? newOwnerTeamId, DateTimeOffset now, CancellationToken cancellationToken, Guid? formRecordId = null, Guid? sourceFormRecordId = null)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(graph);
        var (targetKind, targetId) = newOwnerUserId is { } user ? (ImportIdentityPrincipalKinds.User, user) : (ImportIdentityPrincipalKinds.Team, newOwnerTeamId ?? Guid.Empty);
        var claim = sourcePrincipalKind + ":" + sourcePrincipalId?.ToString("D");
        var approvals = graph.HasOrganizationRole(organizationId, actorUserId, OrganizationRoleNames.OrganizationOwner)
            ? await scope.ImportAuthorizations.GetIdentityMappingApprovalsAsync(organizationId, migrationImportJobId, cancellationToken).ConfigureAwait(false)
            : [];
        var covering = approvals.Where(a => a.ApprovalExpiresOn > now && a.ApprovedByAuthorityUserId == actorUserId
                && (System.Text.Json.JsonSerializer.Deserialize<List<ImportIdentityMappingApprovalEntry>>(a.ApprovedMappingJson, CanonicalJson.Options) ?? []).Any(e =>
                    e.IsOwnerMapping && e.SourcePrincipalKind == sourcePrincipalKind && e.SourcePrincipalId == sourcePrincipalId && e.TargetPrincipalKind == targetKind && e.TargetPrincipalId == targetId))
            .ToList();
        if (covering.Count == 0)
        {
            throw new AuthorityException(OwnerMappingNotApproved, 403, false, "the transfer is not covered by an owner-type entry of a live identity mapping approval of the migration import");
        }

        // N-6: the import's counterpart of the named package record, registered by this actor with that provenance.
        var resource = formRecordId is { } recordId ? await scope.FindResourceAsync(organizationId, ResourceTypeNames.FormRecord, recordId, cancellationToken).ConfigureAwait(false) : null;
        var registering = resource?.RegisteredBySecurityCommandId is { } commandId ? await scope.FindCommandAsync(commandId, cancellationToken).ConfigureAwait(false) : null;
        var registeringBinding = registering is null ? null : await scope.FindIdentityBindingByIdAsync(registering.ActorIdentityBindingId, cancellationToken).ConfigureAwait(false);
        RegisterRecordPayload? provenance = null;
        try
        {
            provenance = registering is null ? null : System.Text.Json.JsonSerializer.Deserialize<RegisterRecordPayload>(registering.CommandPayloadJson, CanonicalJson.Options);
        }
        catch (System.Text.Json.JsonException)
        {
        }

        if (registeringBinding?.AuthorityUserId != actorUserId || provenance?.MigrationImportJobId != migrationImportJobId || sourceFormRecordId is not { } sourceRecord
            || provenance.MigrationSourceFormRecordId != sourceRecord)
        {
            throw new AuthorityException(OwnerMappingNotApproved, 403, false, "the record is not this migration import's counterpart of the named package record");
        }

        // N-6: the named claim owned the source record when the covering approval was made (Authority-recorded with the approval).
        if (!covering.Any(a => (System.Text.Json.JsonSerializer.Deserialize<Dictionary<Guid, List<string>>>(a.SourceRecordOwnersJson, CanonicalJson.Options) ?? []).TryGetValue(sourceRecord, out var owners)
                               && owners.Contains(claim, StringComparer.Ordinal)))
        {
            throw new AuthorityException(OwnerMappingNotApproved, 403, false, "the named claim did not own the package record when the mapping was approved");
        }
    }

    private static void RequireShape(Guid jobId, IReadOnlyList<ImportIdentityMappingTarget>? targets)
    {
        if (jobId == Guid.Empty || targets is null || targets.Count > MaximumTargets
            || targets.Any(t => t is null || t.TargetPrincipalId == Guid.Empty || t.PrincipalKind is not (ImportIdentityPrincipalKinds.User or ImportIdentityPrincipalKinds.Team)))
        {
            throw new AuthorityException(ImportErrorCodes.ApprovalInvalid, 422, false, "migration_import_job_id and at most 1000 targets of kind User or Team are required");
        }
    }

    private static async Task<HashSet<(string, Guid)>> AvailableAsync(IAuthorityScope scope, Guid organizationId, IReadOnlyList<ImportIdentityMappingTarget> targets, CancellationToken cancellationToken)
    {
        var result = new HashSet<(string, Guid)>();
        if (targets.Count == 0)
        {
            return result;
        }

        var enabledUsers = (await scope.GetIdentityBindingsAsync(organizationId, cancellationToken).ConfigureAwait(false)).Where(b => b.IdentityBindingEnabled).Select(b => b.AuthorityUserId).ToHashSet();
        foreach (var target in targets.DistinctBy(t => (t.PrincipalKind, t.TargetPrincipalId)))
        {
            var isAvailable = target.PrincipalKind == ImportIdentityPrincipalKinds.User
                ? enabledUsers.Contains(target.TargetPrincipalId)
                : await scope.FindResourceAsync(organizationId, ResourceTypeNames.Team, target.TargetPrincipalId, cancellationToken).ConfigureAwait(false) is { ResourceLifecycleState: ResourceLifecycleStates.Active };
            if (isAvailable)
            {
                result.Add((target.PrincipalKind, target.TargetPrincipalId));
            }
        }

        return result;
    }

    private sealed record ApprovedBody(Guid MigrationImportJobId, Guid AuthorityUserId, string MappingDigest, int MappedTargetCount, int OwnerMappingCount, long AuthorizationRevision, Guid CorrelationId,
        int WithheldDocumentCount = 0, int ExcludedChallengedRecordCount = 0);
}
