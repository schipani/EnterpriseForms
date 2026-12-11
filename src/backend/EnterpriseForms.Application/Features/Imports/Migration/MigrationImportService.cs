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
using EnterpriseForms.Integrity.Exports;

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

    /// <summary>Review C17-m12: the record names a relationship the definitions phase did not create (that record fails, reported).</summary>
    public const string RelationshipNotImported = "MIGRATION_IMPORT_RELATIONSHIP_NOT_IMPORTED";
    public const string OwnerTransferRefused = "MIGRATION_IMPORT_OWNER_TRANSFER_REFUSED";
    public const string DocumentBytesMissing = "MIGRATION_IMPORT_DOCUMENT_BYTES_MISSING";
    public const string DocumentRefused = "MIGRATION_IMPORT_DOCUMENT_REFUSED";
    public const string DocumentRejected = "MIGRATION_IMPORT_DOCUMENT_REJECTED";
    public const string LifecycleRefused = "MIGRATION_IMPORT_LIFECYCLE_REFUSED";

    /// <summary>
    /// BL-DOCSEC-01 DS-2a review M1: the package withheld document versions of this record (Protected content; the level is kept in the
    /// manifest). Reported per record; the record imports without them and its documents are not complete.
    /// </summary>
    public const string DocumentsWithheld = "MIGRATION_IMPORT_DOCUMENTS_WITHHELD";

    /// <summary>
    /// BL-DOCSEC-01 DS-2a WP-D review M1: the package carries versions of a document that was removed from the source record (soft-deleted or
    /// unlinked) before the export; they are kept in the package as evidence and not imported as a live document of the record.
    /// </summary>
    public const string DocumentRemovedFromHead = "MIGRATION_IMPORT_DOCUMENT_REMOVED_FROM_HEAD";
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
/// Document versions go through the existing upload pipeline (Begin, chunks, Complete, the Worker's scan and encryption, Commit).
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
    IImportDocumentWriter documents,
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
            tracked.PackageDocumentCount = package.Documents.Count;
            var claims = MigrationImportRules.Claims(package);
            tracked.IdentityClaimCount = claims.Count;
            tracked.WithheldDocumentCount = package.WithheldDocumentCount;
            tracked.MigrationProgressJson = new MigrationImportProgress
            {
                ExcludedChallengedRecordCount = package.ExcludedChallengedRecordCount,
                WithheldDocumentsByRecord = (package.WithheldDocuments ?? []).GroupBy(w => w.FormRecordId).ToDictionary(g => g.Key, g => g.Count()),
            }.Serialize();
            if (claims.Count == 0)
            {
                // Nothing to map: the (empty) mapping is saved and still needs the step-up approval before execution.
                var empty = new List<MigrationMappingEntry>();
                tracked.IdentityMappingJson = MigrationImportRules.SerializeMapping(empty);
                tracked.IdentityMappingDigestHex = MigrationImportRules.MappingDigest(jobId, empty);
            }

            Transition(tracked, MigrationImportJobStates.Verified, null);
            AuditRecorder.Record(scope, context, clock, AuditCategories.Record, AuditActions.MigrationImportVerified, "migration package verified (signature, manifest, entries, organization binding)", targetEntityType: "MigrationImportJob", targetEntityId: jobId,
                metadata: new { migrationImportJobId = jobId, sourceOrganizationId = package.SourceOrganizationId, crossOrganization = tracked.IsCrossOrganization, packageIntent = package.Statement.Intent, manifestSha256 = package.Statement.ManifestSha256, formCount = package.Forms.Count, recordCount = package.Records.Count, withheldDocumentCount = package.WithheldDocumentCount, excludedChallengedRecordCount = package.ExcludedChallengedRecordCount });
            await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
            return await ResponseAsync(tracked, cancellationToken).ConfigureAwait(false);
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
            var user = c.Kind == "User" ? users.GetValueOrDefault(c.SourceId) : null;
            var name = c.Kind == "User" ? user?.DisplayNameClaim : teams.GetValueOrDefault(c.SourceId)?.TeamNameClaim;
            return new MigrationIdentityClaimResponse(c.Kind, c.SourceId, string.IsNullOrEmpty(name) ? null : name, user?.EmailAddressClaim, user?.SubjectIdentifierClaim, c.Usages.Order(StringComparer.Ordinal).ToList(), c.RecordCount, target, target is { } t ? available.Contains((c.Kind, t)) : null);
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
        tracked.AcknowledgedPartialPackageManifestSha256Hex = null;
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
            .Select(m => new AuthorityImportIdentityMappingTarget(m.PrincipalKind, m.TargetPrincipalId!.Value, ownerClaims.Contains((m.PrincipalKind, m.SourcePrincipalId)), m.PrincipalKind, m.SourcePrincipalId)).ToList();
        // Review C17-M7: the Authority persists this per-claim mapping, bound to the package it published (export authorization and manifest
        // digest); a later ownership transfer is accepted only for an owner-type entry of it. Flags this business sets cannot widen anything:
        // an owner claim flagged non-owner can never be used for an ownership transfer, and an owner-type entry needs an Organization Owner.
        // BL-DOCSEC-01 DS-2a review M1 (owner decision): a partial package (the verified signed manifest withheld document versions) is approved
        // only with the approver's explicit acknowledgement of exactly its manifest digest. The Authority checks it against its own publication
        // (withheld count and digest) and keeps it with the approval; every step requires it.
        // Owner decision C-255: a package that left challenged records out (the sealed governance block's count, which the Authority also holds
        // for the export) is partial in the same way and needs the same acknowledgement.
        var withheld = package.WithheldDocumentCount;
        var excluded = package.ExcludedChallengedRecordCount;
        var partial = withheld > 0 || excluded > 0;
        if (partial && request.AcknowledgedPartialPackageManifestSha256Hex != package.Statement.ManifestSha256)
        {
            throw new BusinessException(ImportErrorCodes.PartialSourceNotAcknowledged, 422,
                "the package is partial: document versions were withheld or challenged records were excluded; acknowledge exactly its manifest digest to approve the import");
        }

        var acknowledged = partial ? package.Statement.ManifestSha256 : null;
        var approval = await identities.ApproveAsync(context.ToDelegatedUser(), new AuthorityApproveImportIdentityMappingRequest(context.OrganizationId, jobId, job.IdentityMappingDigestHex, targets,
            ImportJobLifecycle.StepUp(request.UseDevelopmentStepUp), package.Statement.ExportAuthorizationId, package.Statement.ManifestSha256, acknowledged), cancellationToken).ConfigureAwait(false);
        if (approval.MappingDigestHex != job.IdentityMappingDigestHex || approval.MigrationImportJobId != jobId)
        {
            throw new BusinessException(MigrationImportErrorCodes.MappingInvalid, 409, "the Authority approved a different mapping; reload and approve again");
        }

        if (approval.SourceWithheldDocumentCount != withheld || approval.SourceExcludedChallengedRecordCount != excluded || approval.AcknowledgedPartialPackageManifestSha256Hex != acknowledged)
        {
            throw new BusinessException("AUTHORITY_RESPONSE_INVALID", 502, "the Authority's mapping approval did not match the package's withheld documents and excluded records");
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
        tracked.AcknowledgedPartialPackageManifestSha256Hex = acknowledged;
        Transition(tracked, MigrationImportJobStates.MappingApproved, null);
        AuditRecorder.Record(scope, context, clock, AuditCategories.Record, AuditActions.MigrationImportMappingApproved, "migration identity mapping approved by the Authority", targetEntityType: "MigrationImportJob", targetEntityId: jobId,
            metadata: new { migrationImportJobId = jobId, mappingDigest = approval.MappingDigestHex, mappedTargetCount = approval.MappedTargetCount, ownerMappingCount = approval.OwnerMappingCount, ignoredClaimCount = tracked.IgnoredClaimCount, withheldDocumentCount = approval.SourceWithheldDocumentCount, excludedChallengedRecordCount = approval.SourceExcludedChallengedRecordCount });
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        return ToResponse(tracked);
    }

    // ---------------------------------------------------------------- execution

    /// <summary>
    /// One bounded step (at most 25 writes or about 10 s) under the importer's own authority; idempotent on retry. Phases: definitions;
    /// versions and record history interleaved (each source revision is replayed while the imported counterpart of the form version it used
    /// is the current one, so its values validate against that version and values of fields a later version removed are kept, never re-sent);
    /// documents through the existing upload pipeline (scan, encrypt, commit; a step that meets a version still in the Worker ends and the
    /// next step continues); deactivated options; record lifecycle status; approved owners.
    /// </summary>
    public async Task<MigrationImportJobResponse> AdvanceAsync(RequestContext context, Guid jobId, CancellationToken cancellationToken)
    {
        ImportJobLifecycle.RequireSession(context);
        var job = await LoadAsync(context, jobId, cancellationToken).ConfigureAwait(false);
        if (job.MigrationJobState is not (MigrationImportJobStates.MappingApproved or MigrationImportJobStates.Running))
        {
            return MigrationImportJobStates.IsTerminal(job.MigrationJobState)
                ? await ResponseAsync(job, cancellationToken).ConfigureAwait(false)
                : throw new BusinessException(MigrationImportErrorCodes.StateInvalid, 409, "approve the identity mapping before running the import");
        }

        var (package, bytes) = await ReadWithBytesAsync(context, job, await CommittedPartsAsync(jobId, cancellationToken).ConfigureAwait(false), scan: false, cancellationToken).ConfigureAwait(false);
        if (package.Statement.ManifestSha256 != job.PackageManifestSha256 || MigrationImportRules.MappingDigest(jobId, MigrationImportRules.ParseMapping(job.IdentityMappingJson)) != job.IdentityMappingDigestHex)
        {
            throw new BusinessException(MigrationImportErrorCodes.PackageChanged, 423, "the staged package or the stored mapping no longer matches what was verified and approved");
        }

        // BL-DOCSEC-01 DS-2a review M1: every step of a partial package (the verified signed manifest withheld document versions) requires the
        // acknowledgement of exactly its manifest digest recorded with the Authority's approval (retries and re-runs included).
        if (package.IsPartial ? job.AcknowledgedPartialPackageManifestSha256Hex != package.Statement.ManifestSha256 : job.AcknowledgedPartialPackageManifestSha256Hex is not null)
        {
            throw new BusinessException(ImportErrorCodes.PartialSourceNotAcknowledged, 409, "the package is partial and its approval does not acknowledge it; approve the mapping again with the acknowledgement");
        }

        var progress = MigrationImportProgress.Parse(job.MigrationProgressJson);
        var mapping = MigrationImportRules.ParseMapping(job.IdentityMappingJson).ToDictionary(m => (m.PrincipalKind, m.SourcePrincipalId), m => m.TargetPrincipalId);
        var run = new StepRun(context, job, package, bytes, progress, mapping, new StepBudget(clock, StepOperationBudget, StepTimeBudget));
        var done = await RunDefinitionsAsync(run, cancellationToken).ConfigureAwait(false)
                   && await RunVersionsAndRecordsAsync(run, cancellationToken).ConfigureAwait(false)
                   && await RunOptionDeactivationAsync(run, cancellationToken).ConfigureAwait(false)
                   && await RunLifecycleAsync(run, cancellationToken).ConfigureAwait(false)
                   && await RunOwnersAsync(run, cancellationToken).ConfigureAwait(false);

        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var tracked = await RequireJobAsync(scope, context, jobId, cancellationToken).ConfigureAwait(false);
        tracked.MigrationProgressJson = progress.Serialize();
        tracked.ImportedFormCount = progress.Forms.Count;
        tracked.PublishedVersionCount = progress.Versions.Count;
        tracked.ImportedRecordCount = progress.Records.Count(r => !progress.Failed.ContainsKey(r.Key));
        tracked.ImportedRevisionCount = progress.RevisionsDone.Values.Sum();
        tracked.AppliedOwnerCount = progress.OwnersApplied.Count;
        tracked.FailedItemCount = progress.Failed.Count + progress.Notes.Count;
        tracked.SkippedDocumentCount = progress.SkippedDocumentCount;
        if (tracked.MigrationJobState == MigrationImportJobStates.MappingApproved)
        {
            Transition(tracked, MigrationImportJobStates.Running, null);
        }

        foreach (var (recordId, revisions) in run.Budget.Provenance)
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
            // BL-DOCSEC-01 DS-2a review M1: a partial package (the verified package's withheld count, not a stored value) never completes fully.
            var state = progress.Failed.Count == 0 && progress.Notes.Count == 0 && progress.SkippedDocumentCount == 0 && progress.SkippedValueCount == 0 && !package.IsPartial
                ? MigrationImportJobStates.Completed : MigrationImportJobStates.PartiallyCompleted;
            Transition(tracked, state, null);
            AuditRecorder.Record(scope, context, clock, AuditCategories.Record, state == MigrationImportJobStates.Completed ? AuditActions.MigrationImportCompleted : AuditActions.MigrationImportPartiallyCompleted,
                "migration import ended", targetEntityType: "MigrationImportJob", targetEntityId: jobId,
                metadata: new { migrationImportJobId = jobId, formCount = tracked.ImportedFormCount, versionCount = tracked.PublishedVersionCount, recordCount = tracked.ImportedRecordCount, revisionCount = tracked.ImportedRevisionCount, ownerCount = tracked.AppliedOwnerCount, failedCount = tracked.FailedItemCount, skippedDocumentCount = tracked.SkippedDocumentCount, withheldDocumentCount = package.WithheldDocumentCount, excludedChallengedRecordCount = package.ExcludedChallengedRecordCount });
        }

        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        return await ResponseAsync(tracked, cancellationToken).ConfigureAwait(false);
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
        await ResponseAsync(await LoadAsync(context, jobId, cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);

    public async Task<MigrationImportJobPageResponse> ListAsync(RequestContext context, CancellationToken cancellationToken)
    {
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        return new MigrationImportJobPageResponse((await scope.GetMigrationImportJobsOfRequesterAsync(context.OrganizationId, context.LocalUserId, 50, cancellationToken).ConfigureAwait(false)).Select(j => ToResponse(j)).ToList());
    }

    /// <summary>The state of one step: the caller, the job, the verified package and its bytes, the cursor and the budget.</summary>
    private sealed record StepRun(RequestContext Context, MigrationImportJob Job, MigrationPackage Package, IImportSourceBytes Bytes, MigrationImportProgress Progress,
        Dictionary<(string, Guid), Guid?> Mapping, StepBudget Budget)
    {
        public Dictionary<Guid, (IReadOnlySet<string> Fields, IReadOnlySet<string> Groups)> Placed { get; } = [];
    }

    // ---------------------------------------------------------------- definitions

    private async Task<bool> RunDefinitionsAsync(StepRun run, CancellationToken cancellationToken)
    {
        var (context, job, package, progress, budget) = (run.Context, run.Job, run.Package, run.Progress, run.Budget);

        // The form, its groups, its fields with every option active (options deactivated in the source are deactivated only after every
        // record revision is replayed, so historical selections still validate), keyed by the stable keys and re-found by key after a crash.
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
                    var options = field.FieldDataType == "Option" ? (field.Options ?? []).OrderBy(o => o.OptionSortOrder).Select(o => new CreateFieldOptionRequest(o.OptionKey, o.OptionDisplayText)).ToList() : null;
                    target = await forms.AddFieldAsync(context, targetForm, new AddFieldDefinitionRequest(field.FieldKey, field.FieldDisplayName, field.FieldDescription ?? string.Empty, field.FieldDataType, options,
                        field.FieldClassification, field.FieldProtectionMode, field.FieldDataType == "Option" ? field.OptionSelectionMode : null, null,
                        field.GroupDefinitionId is { } g ? progress.Groups[g] : null), cancellationToken).ConfigureAwait(false);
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

        // Relationship definitions (both forms exist now), by key.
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

    // ---------------------------------------------------------------- versions and records

    private enum Replay
    {
        Advanced,
        Blocked,
        Waiting,
        OutOfBudget,
    }

    private async Task<bool> RunVersionsAndRecordsAsync(StepRun run, CancellationToken cancellationToken)
    {
        var (package, progress) = (run.Package, run.Progress);
        var recordsByForm = package.Records.GroupBy(r => r.Current.FormDefinitionId).ToDictionary(g => g.Key, g => g.ToList());
        var numbers = package.Versions.ToDictionary(v => v.Key, v => v.Value.VersionNumber);
        int NextNumber(MigrationPackageRecord record)
        {
            var revisions = Revisions(record);
            var index = progress.RevisionsDone.GetValueOrDefault(record.Current.FormRecordId);
            return index < revisions.Count ? numbers[revisions[index].FormVersionId] : int.MaxValue;
        }

        bool Finished(MigrationPackageRecord record) =>
            progress.Failed.ContainsKey(record.Current.FormRecordId) || progress.RevisionsDone.GetValueOrDefault(record.Current.FormRecordId) >= Revisions(record).Count;

        while (true)
        {
            var progressed = false;
            foreach (var form in package.Forms)
            {
                var ordered = form.Versions.OrderBy(v => v.VersionNumber).ToList();
                var published = ordered.Count(v => progress.Versions.ContainsKey(v.FormVersionId));
                var currentNumber = published == 0 ? 0 : ordered[published - 1].VersionNumber;
                var formRecords = recordsByForm.GetValueOrDefault(form.FormDefinitionId) ?? [];
                if (published > 0)
                {
                    foreach (var record in formRecords)
                    {
                        while (true)
                        {
                            var outcome = await ReplayNextAsync(run, record, form, currentNumber, numbers, cancellationToken).ConfigureAwait(false);
                            if (outcome == Replay.Advanced)
                            {
                                progressed = true;
                                continue;
                            }

                            if (outcome is Replay.Waiting or Replay.OutOfBudget)
                            {
                                return false;
                            }

                            break;
                        }
                    }
                }

                // The next version is published once no record of this form still needs the current one (or an earlier one).
                if (published < ordered.Count && !formRecords.Any(r => !Finished(r) && NextNumber(r) <= currentNumber))
                {
                    if (!run.Budget.Take())
                    {
                        return false;
                    }

                    await PublishAsync(run, form, ordered[published], cancellationToken).ConfigureAwait(false);
                    run.Placed.Remove(form.FormDefinitionId);
                    progressed = true;
                }
            }

            if (package.Forms.All(f => f.Versions.All(v => progress.Versions.ContainsKey(v.FormVersionId))) && package.Records.All(Finished))
            {
                return true;
            }

            if (!progressed)
            {
                // Nothing can move (a parent that is never created): the remaining records are reported, never forced.
                foreach (var record in package.Records.Where(r => !Finished(r)))
                {
                    progress.Failed[record.Current.FormRecordId] = MigrationImportErrorCodes.ParentNotImported;
                }
            }
        }
    }

    private async Task PublishAsync(StepRun run, MigrationFormDefinition form, MigrationVersionInfo version, CancellationToken cancellationToken)
    {
        var (context, progress) = (run.Context, run.Progress);
        var target = progress.Forms[form.FormDefinitionId];
        var detail = await forms.GetFormAsync(context, target, cancellationToken).ConfigureAwait(false);
        var currentNumber = detail.CurrentVersion?.VersionNumber ?? 0;
        var publishedSoFar = form.Versions.Count(v => progress.Versions.ContainsKey(v.FormVersionId));
        if (currentNumber > publishedSoFar && detail.CurrentVersion is { } already)
        {
            // A crash after the publish and before the progress was saved: the target already holds this version.
            progress.Versions[version.FormVersionId] = already.FormVersionId;
            return;
        }

        var layout = MigrationImportRules.RewriteLayout(run.Package.Versions[version.FormVersionId].Layout, IdMap(progress));
        var draft = await forms.SaveDraftAsync(context, target, new SaveDraftRequest(detail.Draft?.DraftRevision ?? 0, layout), cancellationToken).ConfigureAwait(false);
        var published = await forms.PublishAsync(context, target, new PublishFormRequest(draft.DraftRevision, currentNumber,
            string.Create(CultureInfo.InvariantCulture, $"Imported from a migration package (source version {version.VersionNumber})")), cancellationToken).ConfigureAwait(false);
        progress.Versions[version.FormVersionId] = published.FormVersionId;
    }

    private static List<MigrationRecordEntry> Revisions(MigrationPackageRecord record) => record.History.Append(record.Current).ToList();

    /// <summary>The field and repeating-section keys placed in the target form's current version (where values may be written now).</summary>
    private async Task<(IReadOnlySet<string> Fields, IReadOnlySet<string> Groups)> PlacedAsync(StepRun run, MigrationFormDefinition form, CancellationToken cancellationToken)
    {
        if (!run.Placed.TryGetValue(form.FormDefinitionId, out var placed))
        {
            var detail = await forms.GetFormAsync(run.Context, run.Progress.Forms[form.FormDefinitionId], cancellationToken).ConfigureAwait(false);
            var targetToSource = form.Fields.Where(f => run.Progress.Fields.ContainsKey(f.FieldDefinitionId)).ToDictionary(f => run.Progress.Fields[f.FieldDefinitionId], f => f.FieldDefinitionId);
            var sourceIds = MigrationImportRules.PlacedFieldIds(detail.CurrentVersion?.LayoutJson ?? string.Empty, targetToSource);
            var groupKeys = (form.Groups ?? []).ToDictionary(g => g.GroupDefinitionId, g => g.GroupKey);
            var fields = form.Fields.Where(f => sourceIds.Contains(f.FieldDefinitionId)).ToList();
            placed = (fields.Select(f => f.FieldKey).ToHashSet(StringComparer.Ordinal),
                fields.Where(f => f.GroupDefinitionId is { } g && groupKeys.ContainsKey(g)).Select(f => groupKeys[f.GroupDefinitionId!.Value]).ToHashSet(StringComparer.Ordinal));
            run.Placed[form.FormDefinitionId] = placed;
        }

        return placed;
    }

    /// <summary>Replays the record's next revision when the imported counterpart of its form version (or a later one) is current: values, then its new document versions.</summary>
    private async Task<Replay> ReplayNextAsync(StepRun run, MigrationPackageRecord record, MigrationFormDefinition form, int currentNumber, Dictionary<Guid, int> numbers, CancellationToken cancellationToken)
    {
        var (context, job, progress, budget) = (run.Context, run.Job, run.Progress, run.Budget);
        var sourceId = record.Current.FormRecordId;
        var revisions = Revisions(record);
        var index = progress.RevisionsDone.GetValueOrDefault(sourceId);
        if (progress.Failed.ContainsKey(sourceId) || index >= revisions.Count || numbers[revisions[index].FormVersionId] > currentNumber)
        {
            return Replay.Blocked;
        }

        if (index == 0 && record.ParentFormRecordId is { } parentId)
        {
            if (progress.Failed.ContainsKey(parentId))
            {
                progress.Failed[sourceId] = MigrationImportErrorCodes.ParentNotImported;
                return Replay.Blocked;
            }

            if (!progress.Records.ContainsKey(parentId))
            {
                return Replay.Blocked;
            }
        }

        var revision = revisions[index];
        var stage = sourceId.ToString("N") + ":" + index.ToString(CultureInfo.InvariantCulture);
        if (!progress.Occurrences.TryGetValue(sourceId, out var occurrences))
        {
            progress.Occurrences[sourceId] = occurrences = [];
        }

        if (!progress.ValuesDone.Contains(stage))
        {
            if (!budget.Take())
            {
                return Replay.OutOfBudget;
            }

            var (placedFields, placedGroups) = await PlacedAsync(run, form, cancellationToken).ConfigureAwait(false);
            var mapped = MigrationImportRules.MapRevision(revision, form);
            var previous = index == 0 ? null : MigrationImportRules.MapRevision(revisions[index - 1], form);
            var key = MigrationImportRules.Key(job.MigrationImportJobId, "revision", sourceId, revision.ContentRevision);
            var change = MigrationImportRules.ChangeOf(mapped, previous, placedFields, placedGroups, occurrences);
            FormRecordResponse? response = null;
            try
            {
                if (index == 0)
                {
                    if (record.ParentFormRecordId is { } parent)
                    {
                        // Review C17-m12: a relationship the definitions phase could not create fails this record, reported, never the step.
                        if (record.ParentRelationshipDefinitionId is not { } relationshipId || !progress.Relationships.TryGetValue(relationshipId, out var targetRelationship))
                        {
                            progress.Failed[sourceId] = MigrationImportErrorCodes.RelationshipNotImported;
                            return Replay.Blocked;
                        }

                        response = await records.CreateChildAsync(context, progress.Records[parent], new CreateChildRecordRequest(targetRelationship, change.Values, change.Groups), key, cancellationToken).ConfigureAwait(false);
                    }
                    else
                    {
                        response = await records.CreateAsync(context, progress.Forms[form.FormDefinitionId], new CreateFormRecordRequest(change.Values, null, change.Groups), key, cancellationToken,
                            new FormRecords.CreateFormRecord.MigrationRecordProvenance(job.MigrationImportJobId, sourceId)).ConfigureAwait(false);
                    }

                    progress.Records[sourceId] = response.FormRecordId;
                }
                else if (change.Values.Count > 0 || change.Groups.Count > 0)
                {
                    response = await records.UpdateAsync(context, progress.Records[sourceId], new UpdateFormRecordRequest(progress.TargetRevisions[sourceId], change.Values, change.Groups), key, cancellationToken).ConfigureAwait(false);
                }
            }
            catch (BusinessException refused) when (refused.HttpStatusCode is >= 400 and < 500 and not 401 and not 409 and not 412 and not 423 and not 429)
            {
                // A data refusal of the normal path for this record (validation, availability, protection floor): reported, never forced.
                progress.Failed[sourceId] = SafeCode(refused.ErrorCode, MigrationImportErrorCodes.RecordRefused);
                return Replay.Blocked;
            }

            progress.SkippedValueCount += mapped.InvalidValues + change.OffLayoutChanges;
            if (response is not null)
            {
                MigrationImportRules.RecordOccurrences(mapped, response, occurrences);
                progress.TargetRevisions[sourceId] = response.ContentRevision;
                AddProvenance(run, record, revision, index, response.FormRecordId, response.ContentRevision, response.CommittedOperationId);
            }

            progress.ValuesDone.Add(stage);
        }

        // The document versions this revision added, in attachment and version order, through the existing upload pipeline.
        var before = index == 0 ? [] : (revisions[index - 1].Documents ?? []).Select(d => (d.FileAttachmentId, d.VersionNumber)).ToHashSet();
        foreach (var reference in (revision.Documents ?? []).Where(d => !before.Contains((d.FileAttachmentId, d.VersionNumber))).OrderBy(d => d.FileAttachmentId).ThenBy(d => d.VersionNumber))
        {
            // WP-D review M1 and round-2 N1: a version removed from the source head is refused inside DocumentAsync from the signed manifest's
            // head disposition, whichever revision (history or current) first references it; the record entry's own flag is not relied on.
            var outcome = await DocumentAsync(run, record, revision, index, reference.FileAttachmentId, reference.VersionNumber, cancellationToken).ConfigureAwait(false);
            if (outcome != Replay.Advanced)
            {
                return outcome;
            }
        }

        progress.RevisionsDone[sourceId] = index + 1;
        return Replay.Advanced;
    }

    private void AddProvenance(StepRun run, MigrationPackageRecord record, MigrationRecordEntry revision, int index, Guid targetRecordId, long contentRevision, Guid? operationId)
    {
        var actor = revision.ActorClaim ?? (index == 0 ? record.Current.CreatedByClaim : null);
        run.Budget.AddProvenance(targetRecordId, new ImportedRecordRevision
        {
            ImportedRecordRevisionId = Guid.CreateVersion7(),
            TenantId = run.Context.OrganizationId,
            FormRecordId = targetRecordId,
            ContentRevision = contentRevision,
            CommittedOperationId = operationId,
            MigrationImportJobId = run.Job.MigrationImportJobId,
            SourceOrganizationId = run.Package.SourceOrganizationId,
            SourceFormRecordId = record.Current.FormRecordId,
            SourceContentRevision = revision.ContentRevision,
            SourceActorKindName = revision.ActorKind is ImportedRevisionActorKinds.User or ImportedRevisionActorKinds.ProtectionMigration ? revision.ActorKind
                : actor is { PrincipalKind: "User" } ? ImportedRevisionActorKinds.User : ImportedRevisionActorKinds.Unknown,
            SourceActorPrincipalId = actor?.SourcePrincipalId,
            MappedActorUserId = actor is { PrincipalKind: "User" } ? run.Mapping.GetValueOrDefault(("User", actor.SourcePrincipalId)) : null,
            SourceAcceptedOn = revision.AcceptedOn,
            ImportedOn = clock.GetUtcNow(),
            ImportedByUserId = run.Context.LocalUserId,
        });
    }

    private static string SafeCode(string? code, string fallback) =>
        code is { Length: > 0 and <= 64 } c && c.All(ch => char.IsAsciiLetterUpper(ch) || char.IsAsciiDigit(ch) || ch == '_') ? c : fallback;

    // ---------------------------------------------------------------- documents

    private const int MaximumDocumentAttempts = 3;

    /// <summary>
    /// One document version through the existing upload pipeline under the importer's context (Begin with every check of the interactive
    /// path, the verified bytes in the pipeline's chunks, Complete, the Worker's scan and encryption, Commit). Deterministic keys make every
    /// call resumable; a version still in the Worker ends the step (Waiting). A rejected or refused version is reported and its later versions
    /// are not imported; bytes that differ from the signed manifest stop the step (423).
    /// </summary>
    private async Task<Replay> DocumentAsync(StepRun run, MigrationPackageRecord record, MigrationRecordEntry revision, int index, Guid sourceAttachmentId, int versionNumber, CancellationToken cancellationToken)
    {
        var (context, job, progress) = (run.Context, run.Job, run.Progress);
        var documentKey = sourceAttachmentId.ToString("N") + ":" + versionNumber.ToString(CultureInfo.InvariantCulture);
        if (progress.DocumentsDone.ContainsKey(documentKey))
        {
            return Replay.Advanced;
        }

        Replay Skip(string code)
        {
            progress.DocumentsDone[documentKey] = Guid.Empty;
            progress.SkippedDocumentCount++;
            progress.Notes.TryAdd(sourceAttachmentId, code);
            return Replay.Advanced;
        }

        // WP-D review M1 and round-2 N1: a version the signed manifest classifies RemovedFromHead (included with its bytes as evidence, or
        // withheld) is never made a live document of the imported record, even when an earlier history revision references it while it was
        // still on the source record (added at revision 2, soft-deleted at revision 4, exported at 5: the replay of revision 2 must not attach
        // it). Reported per document.
        var withheld = run.Package.WithheldDocuments?.FirstOrDefault(w => w.FileAttachmentId == sourceAttachmentId && w.VersionNumber == versionNumber);
        run.Package.Documents.TryGetValue((sourceAttachmentId, versionNumber), out var listed);
        if (listed?.RemovedFromHead == true || withheld?.HeadDisposition == ExportManifestJsonV1.HeadDispositionRemovedFromHead)
        {
            return Skip(MigrationImportErrorCodes.DocumentRemovedFromHead);
        }

        if (withheld is not null)
        {
            // BL-DOCSEC-01 DS-2a review M1: a withheld version has no bytes by design; its record is reported with DOCUMENTS_WITHHELD, not as
            // missing bytes or a failure.
            progress.DocumentsDone[documentKey] = Guid.Empty;
            return Replay.Advanced;
        }

        if (listed is not { } document)
        {
            return Skip(MigrationImportErrorCodes.DocumentBytesMissing);
        }

        Guid? replaces = null;
        if (versionNumber > 1)
        {
            if (progress.Attachments.TryGetValue(sourceAttachmentId, out var existing))
            {
                replaces = existing;
            }
            else if (run.Package.Documents.Keys.Any(k => k.Item1 == sourceAttachmentId && k.Item2 < versionNumber)
                || run.Package.WithheldDocuments?.Any(w => w.FileAttachmentId == sourceAttachmentId && w.VersionNumber < versionNumber) == true)
            {
                // An earlier version is in the package but was not imported (refused or skipped): its later versions are reported, never
                // attached to a document that does not hold it.
                return Skip(MigrationImportErrorCodes.DocumentBytesMissing);
            }

            else if (!run.Package.RetainedVersionsComplete)
            {
                // WP-D round-2 N3: a package published before WP-D (no signed completeness marker) never proved that its retained versions
                // are complete; a missing earlier version may be an omission, so the gap is reported, never accepted.
                return Skip(MigrationImportErrorCodes.DocumentBytesMissing);
            }

            // WP-D review minor 7: no earlier version is in the Authority-certified package inventory (each was disposed under retention
            // before the export, or never accepted), so the gap is the source's own: the first present version starts the imported document.
        }

        if (!progress.Fields.TryGetValue(document.FieldDefinitionId, out var targetField))
        {
            return Skip(MigrationImportErrorCodes.DocumentRefused);
        }

        var targetRecord = progress.Records[record.Current.FormRecordId];
        if (!run.Budget.Take())
        {
            return Replay.OutOfBudget;
        }

        var attempt = progress.DocumentAttempts.GetValueOrDefault(documentKey);
        while (true)
        {
            if (attempt > MaximumDocumentAttempts)
            {
                return Skip(MigrationImportErrorCodes.DocumentRefused);
            }

            var key = MigrationImportRules.Key(job.MigrationImportJobId, "document", sourceAttachmentId, versionNumber, attempt);
            UploadSessionResponse? upload;
            try
            {
                upload = await documents.FindAsync(context, key, cancellationToken).ConfigureAwait(false);
                if (upload is not null && (upload.SessionState is UploadSessionStates.Expired or UploadSessionStates.Failed or UploadSessionStates.Cancelled
                    || (upload.SessionState == UploadSessionStates.Open && upload.SessionExpiresOn <= clock.GetUtcNow())))
                {
                    progress.DocumentAttempts[documentKey] = ++attempt;
                    continue;
                }

                // BL-DOCSEC-01 DS-1 (§11.1): a migration has no Authority import authorization, so the intent is a NewDocument or Replacement
                // intent bound at once to the signed package manifest's digest of these bytes (verified again as they are sent); the Authority
                // refuses the Commit if the processed bytes differ.
                upload ??= await documents.BeginAsync(context, new BeginUploadRequest(targetRecord, targetField, document.FileName, document.ContentType, document.ByteLength, replaces), key,
                    new ServerDocumentContentBinding(document.Sha256Hex), cancellationToken).ConfigureAwait(false);
                if (upload.FormRecordId != targetRecord || upload.FieldDefinitionId != targetField || upload.DeclaredSizeBytes != document.ByteLength || upload.ChunkSizeBytes != IImportDocumentWriter.ChunkSizeBytes)
                {
                    throw new BusinessException(ImportErrorCodes.DocumentEvidenceMismatch, 423, "an upload session under this import's key does not belong to this document version");
                }

                if (upload.SessionState == UploadSessionStates.Open)
                {
                    await SendDocumentAsync(run, upload, document, cancellationToken).ConfigureAwait(false);
                    upload = await documents.CompleteAsync(context, upload.UploadSessionId, cancellationToken).ConfigureAwait(false);
                }

                if (upload.SessionState is UploadSessionStates.Completed or UploadSessionStates.Processing)
                {
                    return Replay.Waiting; // the Worker scans and encrypts; a later step continues
                }

                if (upload.SessionState == UploadSessionStates.Rejected)
                {
                    return Skip(MigrationImportErrorCodes.DocumentRejected);
                }

                if (upload.SessionState == UploadSessionStates.Processed)
                {
                    upload = await documents.CommitAsync(context, upload.UploadSessionId, key, cancellationToken).ConfigureAwait(false);
                }

                if (upload.SessionState != UploadSessionStates.Committed)
                {
                    progress.DocumentAttempts[documentKey] = ++attempt;
                    continue;
                }
            }
            catch (BusinessException ex) when (ex.ErrorCode is "UPLOAD_SESSION_NOT_OPEN" or "UPLOAD_SESSION_EXPIRED" or "UPLOAD_NOT_PROCESSED")
            {
                return Replay.Waiting; // the session moved on meanwhile; the next step reads it again
            }
            catch (BusinessException ex) when (ex.HttpStatusCode is >= 400 and < 500 and not 401 and not 409 and not 412 and not 423 and not 429)
            {
                return Skip(SafeCode(ex.ErrorCode, MigrationImportErrorCodes.DocumentRefused));
            }

            var produced = upload.FileAttachmentId ?? throw new BusinessException(ImportErrorCodes.DocumentEvidenceMismatch, 423, "a committed document version has no attachment");
            if (replaces is { } expected && produced != expected)
            {
                throw new BusinessException(ImportErrorCodes.DocumentEvidenceMismatch, 423, "a replacement version was committed to another attachment");
            }

            progress.Attachments[sourceAttachmentId] = produced;
            progress.DocumentsDone[documentKey] = produced;
            var revisionNow = await records.ContentRevisionAsync(context, targetRecord, cancellationToken).ConfigureAwait(false);
            progress.TargetRevisions[record.Current.FormRecordId] = revisionNow;
            AddProvenance(run, record, revision, index, targetRecord, revisionNow, null);
            return Replay.Advanced;
        }
    }

    /// <summary>The bytes are checked against the signed manifest first, then sent in the pipeline's chunks (the chunks it holds are skipped) and hashed again.</summary>
    private async Task SendDocumentAsync(StepRun run, UploadSessionResponse upload, MigrationDocumentVersion document, CancellationToken cancellationToken)
    {
        if (!await ImportDocumentTransfer.MatchesAsync(run.Bytes, document.DataOffset, document.ByteLength, document.Sha256Hex, IImportDocumentWriter.ChunkSizeBytes, cancellationToken).ConfigureAwait(false))
        {
            throw new BusinessException(ImportErrorCodes.DocumentTampered, 423, "a document of the staged package does not match the signed manifest");
        }

        var sent = await ImportDocumentTransfer.SendAsync(run.Bytes, document.DataOffset, document.ByteLength, IImportDocumentWriter.ChunkSizeBytes, upload.ReceivedChunkIndexes.ToHashSet(),
            async (chunkIndex, window) =>
            {
                var copy = window.ToArray();
                try
                {
                    using var content = new MemoryStream(copy, writable: false);
                    await documents.AcceptChunkAsync(run.Context, upload.UploadSessionId, chunkIndex, content, copy.Length, cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    System.Security.Cryptography.CryptographicOperations.ZeroMemory(copy);
                }
            },
            null, cancellationToken).ConfigureAwait(false);
        if (!string.Equals(sent, document.Sha256Hex, StringComparison.Ordinal))
        {
            throw new BusinessException(ImportErrorCodes.DocumentTampered, 423, "a document of the staged package does not match the signed manifest");
        }
    }

    // ---------------------------------------------------------------- options, lifecycle and owners

    /// <summary>Options the source had deactivated are deactivated now that every revision is replayed (stable keys; stored values still resolve).</summary>
    private async Task<bool> RunOptionDeactivationAsync(StepRun run, CancellationToken cancellationToken)
    {
        foreach (var form in run.Package.Forms)
        {
            foreach (var field in form.Fields.Where(f => (f.Options ?? []).Any(o => !o.IsActive) && !run.Progress.OptionsDeactivated.Contains(f.FieldDefinitionId)))
            {
                if (!run.Budget.Take())
                {
                    return false;
                }

                var target = run.Progress.Forms[form.FormDefinitionId];
                var current = (await forms.GetFormAsync(run.Context, target, cancellationToken).ConfigureAwait(false)).Fields.Single(f => f.FieldDefinitionId == run.Progress.Fields[field.FieldDefinitionId]);
                var inactive = (field.Options ?? []).Where(o => !o.IsActive).Select(o => o.OptionKey).ToHashSet(StringComparer.Ordinal);
                try
                {
                    await forms.UpdateOptionsAsync(run.Context, target, current.FieldDefinitionId, new UpdateFieldOptionsRequest(current.Options.Select(o =>
                        new FieldOptionChange(o.FieldOptionId, o.OptionKey, o.OptionDisplayText, o.OptionSortOrder, o.IsActive && !inactive.Contains(o.OptionKey))).ToList()), cancellationToken).ConfigureAwait(false);
                }
                catch (BusinessException refused) when (refused.HttpStatusCode is >= 400 and < 500 and not 401 and not 409 and not 412 and not 423 and not 429)
                {
                    run.Progress.Notes.TryAdd(field.FieldDefinitionId, SafeCode(refused.ErrorCode, MigrationImportErrorCodes.FormRefused));
                }

                run.Progress.OptionsDeactivated.Add(field.FieldDefinitionId);
            }
        }

        return true;
    }

    /// <summary>
    /// The source's final lifecycle status through the normal lifecycle transitions, children first (a Submitted or Archived parent locks its
    /// children). Submitted: Submit; Archived: Submit then Archive when the source had been submitted, otherwise Archive.
    /// </summary>
    private async Task<bool> RunLifecycleAsync(StepRun run, CancellationToken cancellationToken)
    {
        foreach (var record in Enumerable.Reverse(run.Package.Records))
        {
            var sourceId = record.Current.FormRecordId;
            if (run.Progress.LifecycleDone.Contains(sourceId) || run.Progress.Failed.ContainsKey(sourceId) || !run.Progress.Records.TryGetValue(sourceId, out var target))
            {
                continue;
            }

            string[] transitions = record.Current.RecordStatus switch
            {
                "Submitted" => ["Submit"],
                "Archived" => record.Current.SubmittedOn is null ? ["Archive"] : ["Submit", "Archive"],
                _ => [],
            };
            foreach (var transition in transitions.Skip(run.Progress.LifecycleSteps.GetValueOrDefault(sourceId)))
            {
                if (!run.Budget.Take())
                {
                    return false;
                }

                try
                {
                    var revision = await records.ContentRevisionAsync(run.Context, target, cancellationToken).ConfigureAwait(false);
                    var result = await records.TransitionAsync(run.Context, target, transition, new RecordLifecycleRequest(revision),
                        MigrationImportRules.Key(run.Job.MigrationImportJobId, "lifecycle", sourceId, transition), cancellationToken).ConfigureAwait(false);
                    AddProvenance(run, record, record.Current, -1, target, result.ContentRevision, result.CommittedOperationId);
                }
                catch (BusinessException refused) when (refused.HttpStatusCode is >= 400 and < 500 and not 401 and not 409 and not 412 and not 423 and not 429)
                {
                    run.Progress.Notes.TryAdd(sourceId, SafeCode(refused.ErrorCode, MigrationImportErrorCodes.LifecycleRefused));
                    break;
                }

                run.Progress.LifecycleSteps[sourceId] = run.Progress.LifecycleSteps.GetValueOrDefault(sourceId) + 1;
            }

            run.Progress.LifecycleDone.Add(sourceId);
        }

        return true;
    }

    private async Task<bool> RunOwnersAsync(StepRun run, CancellationToken cancellationToken)
    {
        var (context, job, package, progress, mapping, budget) = (run.Context, run.Job, run.Package, run.Progress, run.Mapping, run.Budget);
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
                // Review C17-M7/m11: the transfer names this job and the source claim; the Authority accepts it only for an owner-type entry of the
                // job's live identity mapping approval made (with step-up) by this importer. That approval-time step-up is the assurance; no
                // stored step-up flag is replayed and no new step-up is asked for.
                var result = await records.TransferMigratedOwnershipAsync(context, target, new MigratedOwnershipTransfer(job.MigrationImportJobId, claim.PrincipalKind, claim.SourcePrincipalId,
                    claim.PrincipalKind == "User" ? owner : null, claim.PrincipalKind == "Team" ? owner : null, sourceId), MigrationImportRules.Key(job.MigrationImportJobId, "owner", sourceId), cancellationToken).ConfigureAwait(false);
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

    private async Task<MigrationPackage> ReadAsync(RequestContext context, MigrationImportJob job, IReadOnlyList<MigrationImportJobPart> committed, bool scan, CancellationToken cancellationToken) =>
        (await ReadWithBytesAsync(context, job, committed, scan, cancellationToken).ConfigureAwait(false)).Package;

    private async Task<(MigrationPackage Package, IImportSourceBytes Bytes)> ReadWithBytesAsync(RequestContext context, MigrationImportJob job, IReadOnlyList<MigrationImportJobPart> committed, bool scan, CancellationToken cancellationToken)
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
            // At completion (scan) every JSON entry is scanned and every document entry's bytes are hashed against the signed manifest.
            var package = await ArchiveImportReader.ReadMigrationPackageAsync(bytes, new MigrationPackageExpectations(context.OrganizationId, keys, options.TrustedSealKeyFingerprints), options.Limits(),
                scan ? ScanEntryAsync : static (_, _) => Task.CompletedTask, cancellationToken, verifyDocumentBytes: scan).ConfigureAwait(false);
            return (package, bytes);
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

    /// <summary>The response with the chunk numbers received so far (the app-shell transfer resumes from them).</summary>
    private async Task<MigrationImportJobResponse> ResponseAsync(MigrationImportJob job, CancellationToken cancellationToken) =>
        ToResponse(job, (await CommittedPartsAsync(job.MigrationImportJobId, cancellationToken).ConfigureAwait(false)).Select(p => p.PartSequenceNumber).Distinct().Order().ToList());

    public static MigrationImportJobResponse ToResponse(MigrationImportJob job, IReadOnlyList<int>? receivedChunkNumbers = null)
    {
        var progress = MigrationImportProgress.Parse(job.MigrationProgressJson);
        return new MigrationImportJobResponse(job.MigrationImportJobId, job.MigrationJobState, job.MigrationJobRevision, ETag(job), job.PackageByteLength, job.ReceivedPartCount,
            receivedChunkNumbers ?? [],
            job.SourceOrganizationId, job.IsCrossOrganization, job.PackageIntentName, job.PackageFormCount, job.PackageVersionCount, job.PackageRecordCount, job.PackageHistoryRevisionCount,
            job.PackageDocumentCount, job.IdentityClaimCount, job.IdentityMappingJson is not null, job.IdentityMappingApprovedOn, job.ImportedFormCount, job.PublishedVersionCount,
            job.ImportedRecordCount, job.ImportedRevisionCount, job.AppliedOwnerCount, job.IgnoredClaimCount, job.FailedItemCount, job.SkippedDocumentCount, progress.SkippedValueCount,
            progress.ExcludedChallengedRecordCount,
            job.LastErrorCode, job.CreatedOn, job.TerminalOn,
            progress.Failed.Concat(progress.Notes).Select(f => new MigrationImportIssueResponse(f.Key, f.Value))
                .Concat(progress.WithheldDocumentsByRecord.Keys.Order().Select(id => new MigrationImportIssueResponse(id, MigrationImportErrorCodes.DocumentsWithheld))).Take(200).ToList(),
            job.WithheldDocumentCount, job.WithheldDocumentCount > 0 || progress.ExcludedChallengedRecordCount > 0, job.PackageManifestSha256);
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
