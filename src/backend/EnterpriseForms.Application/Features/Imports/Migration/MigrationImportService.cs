using System.Globalization;
using System.Text.Json;
using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Common.Persistence;
using EnterpriseForms.Application.Features.Audit;
using EnterpriseForms.Application.Features.Documents.Ports;
using EnterpriseForms.Application.Features.Exports.Ports;
using EnterpriseForms.Application.Features.Imports.Planning;
using EnterpriseForms.Application.Features.Imports.Ports;
using EnterpriseForms.Application.Features.Imports.Sources;
using EnterpriseForms.Application.Features.Imports.Staging;
using EnterpriseForms.Contracts.Features;
using EnterpriseForms.Domain.Features.Audit;
using EnterpriseForms.Domain.Features.Documents;
using EnterpriseForms.Domain.Features.Imports;

namespace EnterpriseForms.Application.Features.Imports.Migration;

/// <summary>Migration import error codes (the business API's; Authority codes pass through unchanged).</summary>
public static class MigrationImportErrorCodes
{
    public const string NotFound = "MIGRATION_IMPORT_NOT_FOUND";
    public const string StateInvalid = "MIGRATION_IMPORT_STATE_INVALID";
    public const string DesignPermissionRequired = "MIGRATION_IMPORT_DESIGN_PERMISSION_REQUIRED";
    public const string MappingIncomplete = "MIGRATION_IMPORT_MAPPING_INCOMPLETE";
    public const string MappingInvalid = "MIGRATION_IMPORT_MAPPING_INVALID";
    public const string PackageChanged = "MIGRATION_IMPORT_PACKAGE_CHANGED";
    public const string FormRefused = "MIGRATION_IMPORT_FORM_REFUSED";
    public const string RecordRefused = "MIGRATION_IMPORT_RECORD_REFUSED";
    public const string ParentNotImported = "MIGRATION_IMPORT_PARENT_NOT_IMPORTED";
    public const string OwnerTransferRefused = "MIGRATION_IMPORT_OWNER_TRANSFER_REFUSED";
}

/// <summary>
/// Phase C17 (OD-AI-15, OD-AI-16; PB13-04/05/14): personal migration imports of a signed governance archive.
/// <list type="number">
/// <item><b>Package.</b> Uploaded in 4 MiB chunks sealed under <c>import-staging</c>; at completion the hardened reader verifies the ES256
/// statement against the pinned Authority keys, the manifest, every entry and the organization binding (another organization's package only
/// when its signed governance block names this organization and records this organization's approval). The signature confers nothing.</item>
/// <item><b>Identity mapping.</b> Every user and team claim is mapped by the importer to an active principal of this organization or ignored;
/// the Authority resolves every target and approves the mapping digest (step-up; owner-type mappings need an Organization Owner).</item>
/// <item><b>Execution</b> (bounded, session-driven steps, idempotent by derived keys): new form definitions (new ids, stable field, option,
/// group and relationship keys) through the normal designer path; every published version in order through the normal draft save and publish
/// (organization protection floors, catalogue and option availability, layout validation); records with their history as successive content
/// revisions through the normal create, create-child and update paths under the importer's authority, each marked with an imported-provenance
/// row (the original actor and time are provenance only); finally approved owner mappings as ordinary TransferOwnership commands.</item>
/// </list>
/// Source identifiers, owner, share and permission claims in the package never become grants: nothing is written except through those paths.
/// Documents of the package are not imported by this version (counted and reported).
/// </summary>
public sealed class MigrationImportService(
    IBusinessStore store,
    IAuthorizationAuthorityClient authority,
    IImportIdentityMappingAuthority identities,
    IExportAuthorizationAuthority exports,
    IFileMalwareScanner scanner,
    MigrationPackageStore packages,
    IMigrationFormWriter forms,
    IMigrationRecordWriter records,
    ImportOptions options,
    TimeProvider clock)
{
    public const int MaximumOpenJobsPerUser = 2;
    private const int StepOperationBudget = 25;
    private static readonly TimeSpan StepTimeBudget = TimeSpan.FromSeconds(10);

    // ---------------------------------------------------------------- lifecycle

    public async Task<MigrationImportJobResponse> CreateAsync(RequestContext context, string idempotencyKey, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentException.ThrowIfNullOrWhiteSpace(idempotencyKey);
        ImportJobLifecycle.RequireSession(context);
        await RequireDesignAsync(context, cancellationToken).ConfigureAwait(false);
        var keyDigest = ImportDigests.Sha256Hex(idempotencyKey);
        var now = clock.GetUtcNow();
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        await scope.EnsureTenantAndUserProjectionAsync(context.OrganizationId, context.LocalUserId, context.IssuerUri, context.SubjectIdentifier, context.DisplayName, cancellationToken).ConfigureAwait(false);
        if (await scope.FindMigrationImportJobByIdempotencyKeyDigestAsync(context.OrganizationId, context.LocalUserId, keyDigest, cancellationToken).ConfigureAwait(false) is { } existing)
        {
            return ToResponse(existing);
        }

        var open = (await scope.GetMigrationImportJobsOfRequesterAsync(context.OrganizationId, context.LocalUserId, 50, cancellationToken).ConfigureAwait(false)).Count(j => !MigrationImportJobStates.IsTerminal(j.MigrationJobState));
        if (open >= MaximumOpenJobsPerUser)
        {
            throw new BusinessException(ImportErrorCodes.LimitReached, 429, "you already have the maximum number of migration imports in progress");
        }

        var job = new MigrationImportJob
        {
            MigrationImportJobId = Guid.CreateVersion7(),
            TenantId = context.OrganizationId,
            RequestedByUserId = context.LocalUserId,
            IdempotencyKeyDigest = keyDigest,
            CreatedOn = now,
            JobModifiedOn = now,
        };
        scope.AddMigrationImportJob(job);
        AuditRecorder.Record(scope, context, clock, AuditCategories.Record, AuditActions.MigrationImportSubmitted, "migration import created", targetEntityType: "MigrationImportJob", targetEntityId: job.MigrationImportJobId,
            metadata: new { migrationImportJobId = job.MigrationImportJobId });
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        return ToResponse(job);
    }

    public async Task<MigrationPackageChunkReceiptResponse> AcceptChunkAsync(RequestContext context, Guid jobId, int chunkNumber, ReadOnlyMemory<byte> content, CancellationToken cancellationToken)
    {
        ImportJobLifecycle.RequireSession(context);
        var job = await LoadAsync(context, jobId, cancellationToken).ConfigureAwait(false);
        RequireState(job, MigrationImportJobStates.Created);
        var maximumChunks = (int)((options.MaximumArchiveBytes + MigrationPackageStore.ChunkBytes - 1) / MigrationPackageStore.ChunkBytes);
        if (chunkNumber < 1 || chunkNumber > maximumChunks || content.Length is < 1 or > MigrationPackageStore.ChunkBytes)
        {
            throw new BusinessException(ImportErrorCodes.ChunkInvalid, 422, "chunks are numbered from 1 and hold 1 byte to 4 MiB");
        }

        var committed = await CommittedPartsAsync(jobId, cancellationToken).ConfigureAwait(false);
        if (committed.FirstOrDefault(p => p.PartSequenceNumber == chunkNumber) is { } received)
        {
            return new MigrationPackageChunkReceiptResponse(jobId, chunkNumber, received.PlaintextByteLength, committed.Select(p => p.PartSequenceNumber).Order().ToList());
        }

        if (committed.Sum(p => p.PlaintextByteLength) + content.Length > options.MaximumArchiveBytes)
        {
            throw new BusinessException(ImportSourceErrorCodes.LimitExceeded, 413, "the package exceeds the maximum import size");
        }

        try
        {
            var part = await packages.WriteChunkAsync(job, chunkNumber, content, cancellationToken).ConfigureAwait(false);
            return new MigrationPackageChunkReceiptResponse(jobId, chunkNumber, part.PlaintextByteLength, committed.Select(p => p.PartSequenceNumber).Append(chunkNumber).Order().ToList());
        }
        catch (IOException)
        {
            throw new BusinessException(ImportErrorCodes.StorageUnavailable, 503, "storage is unavailable; send the chunk again");
        }
        catch (EncryptionUnavailableException)
        {
            throw new BusinessException(ImportErrorCodes.EncryptionUnavailable, 503, "encryption is unavailable; send the chunk again");
        }
    }

    /// <summary>Completes the upload and verifies the package (scanning every JSON entry first). A refused package fails the job with its code.</summary>
    public async Task<MigrationImportJobResponse> CompleteAsync(RequestContext context, Guid jobId, CompleteMigrationPackageRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ImportJobLifecycle.RequireSession(context);
        var job = await LoadAsync(context, jobId, cancellationToken).ConfigureAwait(false);
        RequireState(job, MigrationImportJobStates.Created);
        var committed = await CommittedPartsAsync(jobId, cancellationToken).ConfigureAwait(false);
        var bySequence = committed.GroupBy(p => p.PartSequenceNumber).ToDictionary(g => g.Key, g => g.First());
        if (request.ChunkCount < 1 || bySequence.Count != request.ChunkCount || Enumerable.Range(1, request.ChunkCount).Any(n => !bySequence.ContainsKey(n))
            || bySequence.Values.Sum(p => p.PlaintextByteLength) != request.PackageBytes)
        {
            throw new BusinessException(ImportErrorCodes.SourceIncomplete, 409, "the package is incomplete: send every chunk, then complete with the chunk count and size");
        }

        MigrationPackage package;
        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            var tracked = await RequireJobAsync(scope, context, jobId, cancellationToken).ConfigureAwait(false);
            tracked.ReceivedPartCount = request.ChunkCount;
            tracked.PackageByteLength = request.PackageBytes;
            try
            {
                package = await ReadAsync(context, tracked, committed.Where(p => bySequence[p.PartSequenceNumber] == p).ToList(), scan: true, cancellationToken).ConfigureAwait(false);
            }
            catch (ImportSourceException refused)
            {
                Transition(tracked, MigrationImportJobStates.Failed, refused.Code);
                AuditRecorder.Record(scope, context, clock, AuditCategories.Record, AuditActions.MigrationImportFailed, "migration package refused", targetEntityType: "MigrationImportJob", targetEntityId: jobId,
                    metadata: new { migrationImportJobId = jobId, reasonCode = refused.Code }, outcome: "Denied");
                await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
                throw new BusinessException(refused.Code, 422, refused.Detail);
            }

            tracked.SourceOrganizationId = package.SourceOrganizationId;
            tracked.IsCrossOrganization = package.SourceOrganizationId != context.OrganizationId;
            tracked.PackageIntentName = package.Statement.Intent;
            tracked.PackageManifestSha256 = package.Statement.ManifestSha256;
            tracked.SourceExportJobId = package.Statement.ExportJobId;
            tracked.PackageFormCount = package.Forms.Count;
            tracked.PackageVersionCount = package.Versions.Count;
            tracked.PackageRecordCount = package.Records.Count;
            tracked.PackageHistoryRevisionCount = package.HistoryRevisionCount;
            tracked.PackageDocumentCount = package.DocumentCount;
            var claims = MigrationImportRules.Claims(package);
            tracked.IdentityClaimCount = claims.Count;
            if (claims.Count == 0)
            {
                // Nothing to map: the (empty) mapping is saved and still needs the step-up approval before execution.
                var empty = new List<MigrationMappingEntry>();
                tracked.IdentityMappingJson = MigrationImportRules.SerializeMapping(empty);
                tracked.IdentityMappingDigestHex = MigrationImportRules.MappingDigest(jobId, empty);
            }

            Transition(tracked, MigrationImportJobStates.Verified, null);
            AuditRecorder.Record(scope, context, clock, AuditCategories.Record, AuditActions.MigrationImportVerified, "migration package verified (signature, manifest, entries, organization binding)", targetEntityType: "MigrationImportJob", targetEntityId: jobId,
                metadata: new { migrationImportJobId = jobId, sourceOrganizationId = package.SourceOrganizationId, crossOrganization = tracked.IsCrossOrganization, packageIntent = package.Statement.Intent, manifestSha256 = package.Statement.ManifestSha256, formCount = package.Forms.Count, recordCount = package.Records.Count });
            await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
            return ToResponse(tracked);
        }
    }

    // ---------------------------------------------------------------- identity mapping

    public async Task<MigrationIdentityMappingResponse> GetMappingAsync(RequestContext context, Guid jobId, CancellationToken cancellationToken)
    {
        ImportJobLifecycle.RequireSession(context);
        var job = await LoadAsync(context, jobId, cancellationToken).ConfigureAwait(false);
        if (job.MigrationJobState == MigrationImportJobStates.Created || job.SourceOrganizationId is null)
        {
            throw new BusinessException(MigrationImportErrorCodes.StateInvalid, 409, "the package is not verified yet");
        }

        var package = await ReadAsync(context, job, await CommittedPartsAsync(jobId, cancellationToken).ConfigureAwait(false), scan: false, cancellationToken).ConfigureAwait(false);
        var saved = MigrationImportRules.ParseMapping(job.IdentityMappingJson).ToDictionary(e => (e.PrincipalKind, e.SourcePrincipalId), e => e.TargetPrincipalId);
        var claims = MigrationImportRules.Claims(package);
        var targets = saved.Where(s => s.Value is not null).Select(s => new AuthorityImportIdentityMappingTarget(s.Key.PrincipalKind, s.Value!.Value, false)).ToList();
        var resolution = await identities.ResolveAsync(context.ToDelegatedUser(), new AuthorityResolveImportIdentityMappingRequest(context.OrganizationId, jobId, targets), cancellationToken).ConfigureAwait(false);
        var available = resolution.Targets.Where(t => t.IsAvailable).Select(t => (t.PrincipalKind, t.TargetPrincipalId)).ToHashSet();
        var users = package.Identities.Users.ToDictionary(u => u.SourceUserId);
        var teams = package.Identities.Teams.ToDictionary(t => t.SourceTeamId);
        return new MigrationIdentityMappingResponse(jobId, claims.Select(c =>
        {
            var target = saved.GetValueOrDefault((c.Kind, c.SourceId));
            var (name, email) = c.Kind == "User"
                ? (users.GetValueOrDefault(c.SourceId)?.DisplayNameClaim, users.GetValueOrDefault(c.SourceId)?.EmailAddressClaim)
                : (teams.GetValueOrDefault(c.SourceId)?.TeamNameClaim, null);
            return new MigrationIdentityClaimResponse(c.Kind, c.SourceId, name, email, c.Usages.Order(StringComparer.Ordinal).ToList(), c.RecordCount, target, target is { } t ? available.Contains((c.Kind, t)) : null);
        }).ToList(), resolution.CallerMayApproveOwnerMappings, ETag(job));
    }

    /// <summary>Saves the complete mapping (If-Match). Every target must be an active principal of this organization of the claim's kind (the Authority decides).</summary>
    public async Task<MigrationImportJobResponse> UpdateMappingAsync(RequestContext context, Guid jobId, UpdateMigrationIdentityMappingRequest request, string? ifMatch, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ImportJobLifecycle.RequireSession(context);
        var job = await LoadAsync(context, jobId, cancellationToken).ConfigureAwait(false);
        RequireIfMatch(job, ifMatch);
        if (job.MigrationJobState is not (MigrationImportJobStates.Verified or MigrationImportJobStates.MappingApproved))
        {
            throw new BusinessException(MigrationImportErrorCodes.StateInvalid, 409, "the mapping can be changed only after verification and before the import runs");
        }

        var package = await ReadAsync(context, job, await CommittedPartsAsync(jobId, cancellationToken).ConfigureAwait(false), scan: false, cancellationToken).ConfigureAwait(false);
        var claims = MigrationImportRules.Claims(package).Select(c => (c.Kind, c.SourceId)).ToHashSet();
        var entries = request.Entries ?? [];
        if (entries.Any(e => e is null || !claims.Contains((e.PrincipalKind, e.SourcePrincipalId)) || e.TargetPrincipalId == Guid.Empty)
            || entries.Select(e => (e.PrincipalKind, e.SourcePrincipalId)).Distinct().Count() != entries.Count)
        {
            throw new BusinessException(MigrationImportErrorCodes.MappingInvalid, 422, "every entry names one claim of the package once, with a target of the same kind or none");
        }

        if (entries.Count != claims.Count)
        {
            throw new BusinessException(MigrationImportErrorCodes.MappingIncomplete, 422, "every claim of the package must be mapped or explicitly ignored");
        }

        var targets = entries.Where(e => e.TargetPrincipalId is not null).Select(e => new AuthorityImportIdentityMappingTarget(e.PrincipalKind, e.TargetPrincipalId!.Value, false)).ToList();
        var resolution = await identities.ResolveAsync(context.ToDelegatedUser(), new AuthorityResolveImportIdentityMappingRequest(context.OrganizationId, jobId, targets), cancellationToken).ConfigureAwait(false);
        if (resolution.Targets.Any(t => !t.IsAvailable))
        {
            throw new BusinessException(AuthorityImportIdentityErrorCodes.TargetUnavailable, 422, "a mapped target is not an active user or team of this organization");
        }

        var mapping = entries.Select(e => new MigrationMappingEntry(e.PrincipalKind, e.SourcePrincipalId, e.TargetPrincipalId)).ToList();
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var tracked = await RequireJobAsync(scope, context, jobId, cancellationToken).ConfigureAwait(false);
        tracked.IdentityMappingJson = MigrationImportRules.SerializeMapping(mapping);
        tracked.IdentityMappingDigestHex = MigrationImportRules.MappingDigest(jobId, mapping);
        tracked.IdentityMappingApprovedOn = null;
        tracked.IdentityMappingApprovedByUserId = null;
        tracked.IgnoredClaimCount = mapping.Count(m => m.TargetPrincipalId is null);
        Transition(tracked, MigrationImportJobStates.Verified, null);
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        return ToResponse(tracked);
    }

    /// <summary>Approves the saved mapping with the Authority (step-up; If-Match). Owner mappings need an Organization Owner (403 from the Authority).</summary>
    public async Task<MigrationImportJobResponse> ApproveAsync(RequestContext context, Guid jobId, ApproveMigrationImportRequest request, string? ifMatch, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ImportJobLifecycle.RequireSession(context);
        var job = await LoadAsync(context, jobId, cancellationToken).ConfigureAwait(false);
        RequireIfMatch(job, ifMatch);
        RequireState(job, MigrationImportJobStates.Verified);
        if (job.IdentityMappingJson is null || job.IdentityMappingDigestHex is null)
        {
            throw new BusinessException(MigrationImportErrorCodes.MappingIncomplete, 422, "save the identity mapping before approving");
        }

        await RequireDesignAsync(context, cancellationToken).ConfigureAwait(false);
        var package = await ReadAsync(context, job, await CommittedPartsAsync(jobId, cancellationToken).ConfigureAwait(false), scan: false, cancellationToken).ConfigureAwait(false);
        var ownerClaims = MigrationImportRules.Claims(package).Where(c => c.Usages.Contains(MigrationClaimUsages.Owner)).Select(c => (c.Kind, c.SourceId)).ToHashSet();
        var mapping = MigrationImportRules.ParseMapping(job.IdentityMappingJson);
        var targets = mapping.Where(m => m.TargetPrincipalId is not null)
            .Select(m => new AuthorityImportIdentityMappingTarget(m.PrincipalKind, m.TargetPrincipalId!.Value, ownerClaims.Contains((m.PrincipalKind, m.SourcePrincipalId)))).ToList();
        var approval = await identities.ApproveAsync(context.ToDelegatedUser(), new AuthorityApproveImportIdentityMappingRequest(context.OrganizationId, jobId, job.IdentityMappingDigestHex, targets,
            ImportJobLifecycle.StepUp(request.UseDevelopmentStepUp)), cancellationToken).ConfigureAwait(false);
        if (approval.MappingDigestHex != job.IdentityMappingDigestHex || approval.MigrationImportJobId != jobId)
        {
            throw new BusinessException(MigrationImportErrorCodes.MappingInvalid, 409, "the Authority approved a different mapping; reload and approve again");
        }

        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var tracked = await RequireJobAsync(scope, context, jobId, cancellationToken).ConfigureAwait(false);
        if (tracked.IdentityMappingDigestHex != approval.MappingDigestHex)
        {
            throw new BusinessException("PRECONDITION_FAILED", 412, "the mapping changed while it was approved; reload and approve again");
        }

        tracked.IdentityMappingApprovedOn = approval.ApprovedOn;
        tracked.IdentityMappingApprovedByUserId = approval.ApprovedByUserId;
        tracked.ApprovalUsedDevelopmentStepUp = request.UseDevelopmentStepUp;
        Transition(tracked, MigrationImportJobStates.MappingApproved, null);
        AuditRecorder.Record(scope, context, clock, AuditCategories.Record, AuditActions.MigrationImportMappingApproved, "migration identity mapping approved by the Authority", targetEntityType: "MigrationImportJob", targetEntityId: jobId,
            metadata: new { migrationImportJobId = jobId, mappingDigest = approval.MappingDigestHex, mappedTargetCount = approval.MappedTargetCount, ownerMappingCount = approval.OwnerMappingCount, ignoredClaimCount = tracked.IgnoredClaimCount });
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        return ToResponse(tracked);
    }

    // ---------------------------------------------------------------- execution

    /// <summary>One bounded step (at most 25 operations or about 10 s) under the importer's own authority; idempotent on retry.</summary>
    public async Task<MigrationImportJobResponse> AdvanceAsync(RequestContext context, Guid jobId, CancellationToken cancellationToken)
    {
        ImportJobLifecycle.RequireSession(context);
        var job = await LoadAsync(context, jobId, cancellationToken).ConfigureAwait(false);
        if (job.MigrationJobState is not (MigrationImportJobStates.MappingApproved or MigrationImportJobStates.Running))
        {
            return MigrationImportJobStates.IsTerminal(job.MigrationJobState) ? ToResponse(job) : throw new BusinessException(MigrationImportErrorCodes.StateInvalid, 409, "approve the identity mapping before running the import");
        }

        var package = await ReadAsync(context, job, await CommittedPartsAsync(jobId, cancellationToken).ConfigureAwait(false), scan: false, cancellationToken).ConfigureAwait(false);
        if (package.Statement.ManifestSha256 != job.PackageManifestSha256 || MigrationImportRules.MappingDigest(jobId, MigrationImportRules.ParseMapping(job.IdentityMappingJson)) != job.IdentityMappingDigestHex)
        {
            throw new BusinessException(MigrationImportErrorCodes.PackageChanged, 423, "the staged package or the stored mapping no longer matches what was verified and approved");
        }

        var progress = MigrationImportProgress.Parse(job.MigrationProgressJson);
        var mapping = MigrationImportRules.ParseMapping(job.IdentityMappingJson).ToDictionary(m => (m.PrincipalKind, m.SourcePrincipalId), m => m.TargetPrincipalId);
        var budget = new StepBudget(clock, StepOperationBudget, StepTimeBudget);
        var done = await RunFormsAsync(context, job, package, progress, budget, cancellationToken).ConfigureAwait(false)
                   && await RunRecordsAsync(context, job, package, progress, mapping, budget, cancellationToken).ConfigureAwait(false)
                   && await RunOwnersAsync(context, job, package, progress, mapping, budget, cancellationToken).ConfigureAwait(false);

        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var tracked = await RequireJobAsync(scope, context, jobId, cancellationToken).ConfigureAwait(false);
        tracked.MigrationProgressJson = progress.Serialize();
        tracked.ImportedFormCount = progress.Forms.Count;
        tracked.PublishedVersionCount = progress.Versions.Count;
        tracked.ImportedRecordCount = progress.Records.Count(r => !progress.Failed.ContainsKey(r.Key));
        tracked.ImportedRevisionCount = progress.RevisionsDone.Values.Sum();
        tracked.AppliedOwnerCount = progress.OwnersApplied.Count;
        tracked.FailedItemCount = progress.Failed.Count;
        tracked.SkippedDocumentCount = package.DocumentCount;
        if (tracked.MigrationJobState == MigrationImportJobStates.MappingApproved)
        {
            Transition(tracked, MigrationImportJobStates.Running, null);
        }

        foreach (var (recordId, revisions) in budget.Provenance)
        {
            foreach (var provenance in revisions)
            {
                scope.AddImportedRecordRevision(provenance);
            }

            AuditRecorder.Record(scope, context, clock, AuditCategories.Record, AuditActions.RecordRevisionImported, "record revisions imported from a migration package (provenance recorded; committed by the importer)", formRecordId: recordId,
                targetEntityType: "MigrationImportJob", targetEntityId: jobId, metadata: new { migrationImportJobId = jobId, revisionCount = revisions.Count, sourceOrganizationId = job.SourceOrganizationId });
        }

        if (done)
        {
            var state = progress.Failed.Count == 0 ? MigrationImportJobStates.Completed : MigrationImportJobStates.PartiallyCompleted;
            Transition(tracked, state, null);
            AuditRecorder.Record(scope, context, clock, AuditCategories.Record, state == MigrationImportJobStates.Completed ? AuditActions.MigrationImportCompleted : AuditActions.MigrationImportPartiallyCompleted,
                "migration import ended", targetEntityType: "MigrationImportJob", targetEntityId: jobId,
                metadata: new { migrationImportJobId = jobId, formCount = tracked.ImportedFormCount, versionCount = tracked.PublishedVersionCount, recordCount = tracked.ImportedRecordCount, revisionCount = tracked.ImportedRevisionCount, ownerCount = tracked.AppliedOwnerCount, failedCount = tracked.FailedItemCount, skippedDocumentCount = tracked.SkippedDocumentCount });
        }

        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        return ToResponse(tracked);
    }

    public async Task<MigrationImportJobResponse> CancelAsync(RequestContext context, Guid jobId, CancellationToken cancellationToken)
    {
        ImportJobLifecycle.RequireSession(context);
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var tracked = await RequireJobAsync(scope, context, jobId, cancellationToken).ConfigureAwait(false);
        if (MigrationImportJobStates.IsTerminal(tracked.MigrationJobState))
        {
            throw new BusinessException(ImportErrorCodes.NotCancellable, 409, "the migration import has already ended");
        }

        Transition(tracked, MigrationImportJobStates.Cancelled, null);
        AuditRecorder.Record(scope, context, clock, AuditCategories.Record, AuditActions.MigrationImportCancelled, "migration import cancelled (nothing committed is rolled back)", targetEntityType: "MigrationImportJob", targetEntityId: jobId,
            metadata: new { migrationImportJobId = jobId });
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        return ToResponse(tracked);
    }

    public async Task<MigrationImportJobResponse> GetAsync(RequestContext context, Guid jobId, CancellationToken cancellationToken) =>
        ToResponse(await LoadAsync(context, jobId, cancellationToken).ConfigureAwait(false));

    public async Task<MigrationImportJobPageResponse> ListAsync(RequestContext context, CancellationToken cancellationToken)
    {
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        return new MigrationImportJobPageResponse((await scope.GetMigrationImportJobsOfRequesterAsync(context.OrganizationId, context.LocalUserId, 50, cancellationToken).ConfigureAwait(false)).Select(ToResponse).ToList());
    }

    // ---------------------------------------------------------------- forms

    private async Task<bool> RunFormsAsync(RequestContext context, MigrationImportJob job, MigrationPackage package, MigrationImportProgress progress, StepBudget budget, CancellationToken cancellationToken)
    {
        // 1. Definitions: the form, its groups, its fields (with options) — keyed by the stable keys, re-found by key after a crash.
        foreach (var form in package.Forms)
        {
            if (progress.Forms.ContainsKey(form.FormDefinitionId) && form.Fields.All(f => progress.Fields.ContainsKey(f.FieldDefinitionId)))
            {
                continue;
            }

            if (!budget.Take())
            {
                return false;
            }

            var created = await forms.CreateFormAsync(context, new CreateFormDefinitionV2Request(form.FormDefinitionName, form.FormDefinitionDescription ?? string.Empty, [context.LocalUserId], [], form.NameSourceLanguageCode),
                MigrationImportRules.Key(job.MigrationImportJobId, "form", form.FormDefinitionId), cancellationToken).ConfigureAwait(false);
            var targetForm = created.Summary.FormDefinitionId;
            progress.Forms[form.FormDefinitionId] = targetForm;
            var existingGroups = (created.Groups ?? []).ToDictionary(g => g.GroupKey, g => g.GroupDefinitionId, StringComparer.Ordinal);
            foreach (var group in form.Groups ?? [])
            {
                progress.Groups[group.GroupDefinitionId] = existingGroups.TryGetValue(group.GroupKey, out var existingGroup)
                    ? existingGroup
                    : (await forms.CreateGroupAsync(context, targetForm, new CreateGroupDefinitionRequest(group.GroupKey, group.GroupDisplayName), cancellationToken).ConfigureAwait(false)).GroupDefinitionId;
            }

            var existingFields = created.Fields.ToDictionary(f => f.FieldKey, StringComparer.Ordinal);
            foreach (var field in form.Fields)
            {
                if (!existingFields.TryGetValue(field.FieldKey, out var target))
                {
                    var activeOptions = field.FieldDataType == "Option" ? (field.Options ?? []).OrderBy(o => o.OptionSortOrder).Select(o => new CreateFieldOptionRequest(o.OptionKey, o.OptionDisplayText)).ToList() : null;
                    target = await forms.AddFieldAsync(context, targetForm, new AddFieldDefinitionRequest(field.FieldKey, field.FieldDisplayName, field.FieldDescription ?? string.Empty, field.FieldDataType, activeOptions,
                        field.FieldClassification, field.FieldProtectionMode, field.FieldDataType == "Option" ? field.OptionSelectionMode : null, null,
                        field.GroupDefinitionId is { } g ? progress.Groups[g] : null), cancellationToken).ConfigureAwait(false);
                    var inactive = (field.Options ?? []).Where(o => !o.IsActive).Select(o => o.OptionKey).ToHashSet(StringComparer.Ordinal);
                    if (inactive.Count > 0)
                    {
                        // Deactivated options stay deactivated (stable keys; historical values still resolve).
                        target = await forms.UpdateOptionsAsync(context, targetForm, target.FieldDefinitionId, new UpdateFieldOptionsRequest(target.Options.Select(o =>
                            new FieldOptionChange(o.FieldOptionId, o.OptionKey, o.OptionDisplayText, o.OptionSortOrder, !inactive.Contains(o.OptionKey))).ToList()), cancellationToken).ConfigureAwait(false);
                    }
                }

                progress.Fields[field.FieldDefinitionId] = target.FieldDefinitionId;
                var targetOptions = target.Options.ToDictionary(o => o.OptionKey, o => o.FieldOptionId, StringComparer.Ordinal);
                foreach (var option in field.Options ?? [])
                {
                    if (targetOptions.TryGetValue(option.OptionKey, out var targetOption))
                    {
                        progress.Options[option.FieldOptionId] = targetOption;
                    }
                }
            }
        }

        // 2. Relationship definitions (both forms exist now), by key.
        foreach (var form in package.Forms.Where(f => !progress.FormsWithRelationships.Contains(f.FormDefinitionId)))
        {
            if (!budget.Take())
            {
                return false;
            }

            var target = progress.Forms[form.FormDefinitionId];
            var existing = (await forms.GetFormAsync(context, target, cancellationToken).ConfigureAwait(false)).Relationships.ToDictionary(r => r.RelationshipDefinitionKey, r => r.FormRelationshipDefinitionId, StringComparer.Ordinal);
            foreach (var relationship in form.Relationships ?? [])
            {
                if (!progress.Forms.TryGetValue(relationship.ChildFormDefinitionId, out var child))
                {
                    throw new BusinessException(MigrationImportErrorCodes.FormRefused, 422, "a relationship names a child form the package does not contain");
                }

                progress.Relationships[relationship.FormRelationshipDefinitionId] = existing.TryGetValue(relationship.RelationshipDefinitionKey, out var id)
                    ? id
                    : (await forms.CreateRelationshipAsync(context, target, new CreateRelationshipDefinitionRequest(child, relationship.RelationshipDefinitionKey, relationship.RelationshipDisplayName,
                        relationship.MinimumChildCount, relationship.MaximumChildCount), cancellationToken).ConfigureAwait(false)).FormRelationshipDefinitionId;
            }

            progress.FormsWithRelationships.Add(form.FormDefinitionId);
        }

        // 3. Every published version in ascending order through the normal draft save and publish.
        var idMap = IdMap(progress);
        foreach (var form in package.Forms)
        {
            foreach (var version in form.Versions.OrderBy(v => v.VersionNumber))
            {
                if (progress.Versions.ContainsKey(version.FormVersionId))
                {
                    continue;
                }

                if (!budget.Take())
                {
                    return false;
                }

                var target = progress.Forms[form.FormDefinitionId];
                var detail = await forms.GetFormAsync(context, target, cancellationToken).ConfigureAwait(false);
                var currentNumber = detail.CurrentVersion?.VersionNumber ?? 0;
                var publishedSoFar = progress.Versions.Keys.Count(v => form.Versions.Any(fv => fv.FormVersionId == v));
                if (currentNumber > publishedSoFar && detail.CurrentVersion is { } already)
                {
                    // A crash after the publish and before the progress was saved: the target already holds this version.
                    progress.Versions[version.FormVersionId] = already.FormVersionId;
                    continue;
                }

                var layout = MigrationImportRules.RewriteLayout(package.Versions[version.FormVersionId].Layout, idMap);
                var draft = await forms.SaveDraftAsync(context, target, new SaveDraftRequest(detail.Draft?.DraftRevision ?? 0, layout), cancellationToken).ConfigureAwait(false);
                var published = await forms.PublishAsync(context, target, new PublishFormRequest(draft.DraftRevision, currentNumber,
                    string.Create(CultureInfo.InvariantCulture, $"Imported from a migration package (source version {version.VersionNumber})")), cancellationToken).ConfigureAwait(false);
                progress.Versions[version.FormVersionId] = published.FormVersionId;
            }
        }

        return true;
    }

    private static Dictionary<Guid, Guid> IdMap(MigrationImportProgress progress)
    {
        var map = new Dictionary<Guid, Guid>();
        foreach (var source in new[] { progress.Forms, progress.Fields, progress.Groups, progress.Options, progress.Relationships })
        {
            foreach (var (from, to) in source)
            {
                map[from] = to;
            }
        }

        return map;
    }

    // ---------------------------------------------------------------- records

    private async Task<bool> RunRecordsAsync(RequestContext context, MigrationImportJob job, MigrationPackage package, MigrationImportProgress progress, Dictionary<(string, Guid), Guid?> mapping, StepBudget budget, CancellationToken cancellationToken)
    {
        var formsById = package.Forms.ToDictionary(f => f.FormDefinitionId);
        var placed = new Dictionary<Guid, IReadOnlySet<Guid>>();
        async Task<IReadOnlySet<Guid>> PlacedAsync(MigrationFormDefinition form)
        {
            if (!placed.TryGetValue(form.FormDefinitionId, out var set))
            {
                var detail = await forms.GetFormAsync(context, progress.Forms[form.FormDefinitionId], cancellationToken).ConfigureAwait(false);
                var targetToSource = form.Fields.Where(f => progress.Fields.ContainsKey(f.FieldDefinitionId)).ToDictionary(f => progress.Fields[f.FieldDefinitionId], f => f.FieldDefinitionId);
                placed[form.FormDefinitionId] = set = MigrationImportRules.PlacedFieldIds(detail.CurrentVersion?.LayoutJson ?? string.Empty, targetToSource);
            }

            return set;
        }

        foreach (var record in package.Records)
        {
            var sourceId = record.Current.FormRecordId;
            var revisions = record.History.Append(record.Current).ToList();
            if (progress.Failed.ContainsKey(sourceId) || progress.RevisionsDone.GetValueOrDefault(sourceId) >= revisions.Count)
            {
                continue;
            }

            if (record.ParentFormRecordId is { } parent && (progress.Failed.ContainsKey(parent) || !progress.Records.ContainsKey(parent)))
            {
                progress.Failed[sourceId] = MigrationImportErrorCodes.ParentNotImported;
                continue;
            }

            var form = formsById[record.Current.FormDefinitionId];
            var placedFields = await PlacedAsync(form).ConfigureAwait(false);
            var occurrences = progress.Occurrences.TryGetValue(sourceId, out var known) ? known : progress.Occurrences[sourceId] = [];
            for (var index = progress.RevisionsDone.GetValueOrDefault(sourceId); index < revisions.Count; index++)
            {
                if (!budget.Take())
                {
                    return false;
                }

                var revision = revisions[index];
                var mapped = MigrationImportRules.MapRevision(revision, form, placedFields);
                var previous = index == 0 ? null : MigrationImportRules.MapRevision(revisions[index - 1], form, placedFields);
                var key = MigrationImportRules.Key(job.MigrationImportJobId, "revision", sourceId, revision.ContentRevision);
                FormRecordResponse response;
                try
                {
                    if (index == 0)
                    {
                        response = record.ParentFormRecordId is { } parentId
                            ? await records.CreateChildAsync(context, progress.Records[parentId], new CreateChildRecordRequest(progress.Relationships[record.ParentRelationshipDefinitionId!.Value], mapped.Values, MigrationImportRules.CreateGroupsOf(mapped)), key, cancellationToken).ConfigureAwait(false)
                            : await records.CreateAsync(context, progress.Forms[form.FormDefinitionId], new CreateFormRecordRequest(mapped.Values, null, MigrationImportRules.CreateGroupsOf(mapped)), key, cancellationToken).ConfigureAwait(false);
                        progress.Records[sourceId] = response.FormRecordId;
                    }
                    else
                    {
                        var (values, groups) = MigrationImportRules.UpdateOf(mapped, previous, occurrences);
                        response = await records.UpdateAsync(context, progress.Records[sourceId], new UpdateFormRecordRequest(progress.TargetRevisions[sourceId], values, groups), key, cancellationToken).ConfigureAwait(false);
                    }
                }
                catch (BusinessException refused) when (refused.HttpStatusCode is >= 400 and < 500 and not 401 and not 409 and not 412 and not 423 and not 429)
                {
                    // A data refusal of the normal path for this record (validation, availability, protection floor): reported, never forced.
                    progress.Failed[sourceId] = refused.ErrorCode is { Length: <= 64 } code && code.All(ch => char.IsAsciiLetterUpper(ch) || char.IsAsciiDigit(ch) || ch == '_') ? code : MigrationImportErrorCodes.RecordRefused;
                    break;
                }

                MigrationImportRules.RecordOccurrences(mapped, response, occurrences);
                progress.RevisionsDone[sourceId] = index + 1;
                progress.TargetRevisions[sourceId] = response.ContentRevision;
                progress.SkippedValueCount += mapped.SkippedValues;
                budget.AddProvenance(response.FormRecordId, new ImportedRecordRevision
                {
                    ImportedRecordRevisionId = Guid.CreateVersion7(),
                    TenantId = context.OrganizationId,
                    FormRecordId = response.FormRecordId,
                    ContentRevision = response.ContentRevision,
                    CommittedOperationId = response.CommittedOperationId,
                    MigrationImportJobId = job.MigrationImportJobId,
                    SourceOrganizationId = package.SourceOrganizationId,
                    SourceFormRecordId = sourceId,
                    SourceContentRevision = revision.ContentRevision,
                    SourceActorKindName = ActorKind(revision, ActorOf(revision, index, record)),
                    SourceActorPrincipalId = ActorOf(revision, index, record)?.SourcePrincipalId,
                    MappedActorUserId = ActorOf(revision, index, record) is { PrincipalKind: "User" } actor ? mapping.GetValueOrDefault(("User", actor.SourcePrincipalId)) : null,
                    SourceAcceptedOn = revision.AcceptedOn,
                    ImportedOn = clock.GetUtcNow(),
                    ImportedByUserId = context.LocalUserId,
                });
            }
        }

        return true;
    }

    /// <summary>The source actor of a revision: its actor claim, or for the first revision without one the record's creator claim.</summary>
    private static MigrationPrincipalClaim? ActorOf(MigrationRecordEntry revision, int index, MigrationPackageRecord record) =>
        revision.ActorClaim ?? (index == 0 ? record.Current.CreatedByClaim : null);

    private static string ActorKind(MigrationRecordEntry revision, MigrationPrincipalClaim? claim) =>
        revision.ActorKind is ImportedRevisionActorKinds.User or ImportedRevisionActorKinds.ProtectionMigration ? revision.ActorKind
        : claim is { PrincipalKind: "User" } ? ImportedRevisionActorKinds.User : ImportedRevisionActorKinds.Unknown;

    // ---------------------------------------------------------------- owners

    private async Task<bool> RunOwnersAsync(RequestContext context, MigrationImportJob job, MigrationPackage package, MigrationImportProgress progress, Dictionary<(string, Guid), Guid?> mapping, StepBudget budget, CancellationToken cancellationToken)
    {
        foreach (var record in package.Records.Where(r => r.ParentFormRecordId is null && r.Current.OwnerClaim is not null))
        {
            var sourceId = record.Current.FormRecordId;
            var claim = record.Current.OwnerClaim!;
            if (progress.OwnersApplied.Contains(sourceId) || progress.Failed.ContainsKey(sourceId) || !progress.Records.TryGetValue(sourceId, out var target)
                || mapping.GetValueOrDefault((claim.PrincipalKind, claim.SourcePrincipalId)) is not { } owner
                || (claim.PrincipalKind == "User" && owner == context.LocalUserId))
            {
                continue;
            }

            if (!budget.Take())
            {
                return false;
            }

            try
            {
                var result = await records.TransferOwnershipAsync(context, target, new TransferOwnershipRequest(claim.PrincipalKind == "User" ? owner : null, claim.PrincipalKind == "Team" ? owner : null,
                    "Owner from an approved migration identity mapping", job.ApprovalUsedDevelopmentStepUp ? true : null), MigrationImportRules.Key(job.MigrationImportJobId, "owner", sourceId), cancellationToken).ConfigureAwait(false);
                if (result.Command.Effective)
                {
                    progress.OwnersApplied.Add(sourceId);
                }
                else
                {
                    return false; // pending at the Authority: the next step asks again with the same idempotency key
                }
            }
            catch (BusinessException refused) when (refused.HttpStatusCode is >= 400 and < 500 and not 401 and not 409 and not 412 and not 429)
            {
                progress.Failed[sourceId] = MigrationImportErrorCodes.OwnerTransferRefused;
            }
            catch (AuthorityClientException rejected) when (rejected.HttpStatusCode is >= 400 and < 500 and not 409 and not 429)
            {
                progress.Failed[sourceId] = MigrationImportErrorCodes.OwnerTransferRefused;
            }
        }

        return true;
    }

    // ---------------------------------------------------------------- helpers

    private async Task<MigrationPackage> ReadAsync(RequestContext context, MigrationImportJob job, IReadOnlyList<MigrationImportJobPart> committed, bool scan, CancellationToken cancellationToken)
    {
        AuthorityExportSigningKeys keys;
        try
        {
            keys = await exports.GetSigningKeysAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (AuthorityClientException)
        {
            throw new ImportSourceException(ImportSourceErrorCodes.ArchiveSignatureInvalid, "the export key pins are not available");
        }

        var bytes = packages.Open(job, committed.Where(p => p.PartCommittedOn is not null).GroupBy(p => p.PartSequenceNumber).Select(g => g.First()).ToList());
        try
        {
            return await ArchiveImportReader.ReadMigrationPackageAsync(bytes, new MigrationPackageExpectations(context.OrganizationId, keys, options.TrustedSealKeyFingerprints), options.Limits(),
                scan ? ScanEntryAsync : static (_, _) => Task.CompletedTask, cancellationToken).ConfigureAwait(false);
        }
        catch (ImportIntegrityException integrity)
        {
            throw new BusinessException(integrity.ReasonCode, 423, "the staged package failed its integrity check");
        }
    }

    private async Task ScanEntryAsync(ReadOnlyMemory<byte> entry, CancellationToken cancellationToken)
    {
        using var stream = new MemoryStream(entry.ToArray(), writable: false);
        var result = await scanner.ScanAsync(stream, entry.Length, cancellationToken).ConfigureAwait(false);
        if (result.Verdict == ScanVerdicts.Infected)
        {
            throw new ImportSourceException(ImportSourceErrorCodes.SourceRejected, "the package did not scan clean");
        }

        if (result.Verdict != ScanVerdicts.Clean)
        {
            throw new BusinessException(ImportErrorCodes.ScanPending, 503, "the scanner is unavailable; complete the package again later");
        }
    }

    private async Task RequireDesignAsync(RequestContext context, CancellationToken cancellationToken)
    {
        var decision = await authority.CheckPermissionAsync(context.ToDelegatedUser(), new PermissionCheckRequest(context.OrganizationId, new ResourceReference(ProtectedResourceKind.Organization, context.OrganizationId), ProtectedAction.DesignForm), cancellationToken).ConfigureAwait(false);
        if (!decision.Allowed)
        {
            throw new BusinessException(MigrationImportErrorCodes.DesignPermissionRequired, 403, "a migration import creates forms: the designer role is required");
        }
    }

    private async Task<List<MigrationImportJobPart>> CommittedPartsAsync(Guid jobId, CancellationToken cancellationToken)
    {
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        return (await scope.GetMigrationImportJobPartsAsync(jobId, cancellationToken).ConfigureAwait(false)).Where(p => p.PartCommittedOn is not null).ToList();
    }

    private async Task<MigrationImportJob> LoadAsync(RequestContext context, Guid jobId, CancellationToken cancellationToken)
    {
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        return await RequireJobAsync(scope, context, jobId, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<MigrationImportJob> RequireJobAsync(IBusinessScope scope, RequestContext context, Guid jobId, CancellationToken cancellationToken) =>
        await scope.FindMigrationImportJobAsync(context.OrganizationId, context.LocalUserId, jobId, cancellationToken).ConfigureAwait(false)
        ?? throw new BusinessException(MigrationImportErrorCodes.NotFound, 404, "migration import not found");

    private static void RequireState(MigrationImportJob job, string state)
    {
        if (job.MigrationJobState != state)
        {
            throw new BusinessException(MigrationImportErrorCodes.StateInvalid, 409, "the migration import is not in the state this action needs");
        }
    }

    private static void RequireIfMatch(MigrationImportJob job, string? ifMatch)
    {
        if (string.IsNullOrWhiteSpace(ifMatch))
        {
            throw new BusinessException("PRECONDITION_REQUIRED", 428, "If-Match with the job's ETag is required");
        }

        if (ifMatch.Trim() != ETag(job) && ifMatch.Trim().Trim('"') != job.MigrationJobRevision.ToString(CultureInfo.InvariantCulture))
        {
            throw new BusinessException("PRECONDITION_FAILED", 412, "the migration import changed; reload it and try again");
        }
    }

    private void Transition(MigrationImportJob job, string state, string? errorCode)
    {
        if (!MigrationImportJobStates.CanTransition(job.MigrationJobState, state))
        {
            throw new BusinessException(MigrationImportErrorCodes.StateInvalid, 409, "the migration import cannot move to that state");
        }

        var now = clock.GetUtcNow();
        job.MigrationJobState = state;
        job.MigrationJobRevision++;
        job.JobModifiedOn = now;
        job.LastErrorCode = errorCode ?? job.LastErrorCode;
        if (MigrationImportJobStates.IsTerminal(state))
        {
            job.TerminalOn = now;
        }
    }

    public static string ETag(MigrationImportJob job) =>
        "\"" + job.MigrationImportJobId.ToString("D") + ":" + job.MigrationJobRevision.ToString(CultureInfo.InvariantCulture) + "\"";

    public static MigrationImportJobResponse ToResponse(MigrationImportJob job)
    {
        var progress = MigrationImportProgress.Parse(job.MigrationProgressJson);
        return new MigrationImportJobResponse(job.MigrationImportJobId, job.MigrationJobState, job.MigrationJobRevision, ETag(job), job.PackageByteLength, job.ReceivedPartCount,
            job.SourceOrganizationId, job.IsCrossOrganization, job.PackageIntentName, job.PackageFormCount, job.PackageVersionCount, job.PackageRecordCount, job.PackageHistoryRevisionCount,
            job.PackageDocumentCount, job.IdentityClaimCount, job.IdentityMappingJson is not null, job.IdentityMappingApprovedOn, job.ImportedFormCount, job.PublishedVersionCount,
            job.ImportedRecordCount, job.ImportedRevisionCount, job.AppliedOwnerCount, job.IgnoredClaimCount, job.FailedItemCount, job.SkippedDocumentCount, progress.SkippedValueCount,
            job.LastErrorCode, job.CreatedOn, job.TerminalOn,
            progress.Failed.Take(200).Select(f => new MigrationImportIssueResponse(f.Key, f.Value)).ToList());
    }

    /// <summary>The operation and time budget of one step, and the provenance rows the step produced.</summary>
    private sealed class StepBudget(TimeProvider clock, int operations, TimeSpan time)
    {
        private readonly DateTimeOffset deadline = clock.GetUtcNow() + time;
        private int remaining = operations;

        public Dictionary<Guid, List<ImportedRecordRevision>> Provenance { get; } = [];

        public bool Take()
        {
            if (remaining <= 0 || clock.GetUtcNow() >= deadline)
            {
                return false;
            }

            remaining--;
            return true;
        }

        public void AddProvenance(Guid formRecordId, ImportedRecordRevision revision)
        {
            if (!Provenance.TryGetValue(formRecordId, out var list))
            {
                Provenance[formRecordId] = list = [];
            }

            list.Add(revision);
        }
    }
}
