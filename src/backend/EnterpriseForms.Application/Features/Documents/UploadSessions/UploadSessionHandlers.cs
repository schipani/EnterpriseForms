using System.Globalization;
using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Common.Persistence;
using EnterpriseForms.Application.Features.Audit;
using EnterpriseForms.Application.Features.Documents.Ports;
using EnterpriseForms.Application.Features.FormDefinitions.Layout;
using EnterpriseForms.Application.Features.FormRecords.Projection;
using EnterpriseForms.Application.Features.FormRecords.Staging;
using EnterpriseForms.Contracts.Features;
using EnterpriseForms.Domain.Features.Audit;
using EnterpriseForms.Domain.Features.Documents;
using EnterpriseForms.Domain.Features.FormRecords;

namespace EnterpriseForms.Application.Features.Documents.UploadSessions;

public static class UploadLimits
{
    public const int ChunkSizeBytes = 4 * 1024 * 1024;
    public const long MaxSizeBytes = 500L * 1024 * 1024;
    public static readonly TimeSpan SessionLifetime = TimeSpan.FromHours(24);
}

/// <summary>
/// Upload session lifecycle (CLAUDE-DESIGN §6.2): begin (authorized, idempotent) → chunks (bounded, acknowledged
/// server-side) → complete (durable job) → [worker: scan, encrypt, store] → commit (user session binds the signed
/// attachment version into the record manifest; only then is the document Ready).
/// </summary>
public sealed class UploadSessionHandlers(IBusinessStore store, IAuthorizationAuthorityClient authority, IFileStorageProvider storage, VerifiedRecordReader reader, RecordCandidateStager stager, TimeProvider clock, IDocumentSecurityAuthority documentSecurity)
{
    public Task<UploadSessionResponse> BeginAsync(RequestContext context, BeginUploadRequest request, string idempotencyKey, CancellationToken cancellationToken) =>
        BeginCoreAsync(context, request, idempotencyKey, null, cancellationToken);

    /// <summary>BL-DOCSEC-01 DS-1: Begin for a job-driven upload whose content digest the server already holds from a verified manifest.</summary>
    public Task<UploadSessionResponse> BeginWithServerBindingAsync(RequestContext context, BeginUploadRequest request, string idempotencyKey, ServerDocumentContentBinding binding, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(binding);
        return BeginCoreAsync(context, request, idempotencyKey, binding, cancellationToken);
    }

    private async Task<UploadSessionResponse> BeginCoreAsync(RequestContext context, BeginUploadRequest request, string idempotencyKey, ServerDocumentContentBinding? serverBinding, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(request);
        var fileName = SanitizeFileName(request.OriginalFileName);
        if (request.SizeBytes is < 1 or > UploadLimits.MaxSizeBytes || string.IsNullOrWhiteSpace(request.ContentType) || request.ContentType.Length > 127)
        {
            throw new BusinessException("INVALID_REQUEST", 422, "size must be 1..500 MiB and a content type is required") { Reason = ErrorReason.Of("UPLOAD_SIZE_OR_TYPE_INVALID").Number("maxMebibytes", 500) };
        }

        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            var existing = await scope.FindUploadSessionByIdempotencyAsync(context.OrganizationId, context.LocalUserId, idempotencyKey, cancellationToken).ConfigureAwait(false);
            if (existing is not null)
            {
                // A replay never returns the intent token (it is not persisted): a browser without the token in memory restarts the upload.
                return await ToResponseAsync(scope, existing, cancellationToken).ConfigureAwait(false);
            }
        }

        if (request.RequestedDocumentSecurityLevel is { } requestedLevel && !DocumentSecurityLevels.IsKnown(requestedLevel))
        {
            throw new BusinessException(DocumentSecurityErrorCodes.LevelUnavailable, 422, "the requested document security level is not available");
        }

        // Authorization: the record must verify and the caller must hold Edit (owner or parent owner); document fields come from the layout.
        var verified = await reader.ReadAsync(context, request.FormRecordId, ProtectedAction.Edit, cancellationToken).ConfigureAwait(false);
        FormRecords.Lifecycle.RecordLifecycle.RequireContentEditable(verified);

        // Phase C9 (D9-5): the upload policy comes from the record's edit layout; the one the client showed must still be it.
        FormRecords.Projection.EditLayoutGuard.Require(verified, request.ExpectedLayoutVersionId);
        var edit = await authority.CheckPermissionAsync(context.ToDelegatedUser(), new PermissionCheckRequest(context.OrganizationId, new ResourceReference(ProtectedResourceKind.FormRecord, request.FormRecordId), ProtectedAction.Edit), cancellationToken).ConfigureAwait(false);
        // C10 WP8-B: a share recipient may only replace the one attachment the Authority lists as replaceable for them.
        var shareReplacement = !edit.Allowed && request.ReplacesFileAttachmentId is { } shared && Replaceable(verified, shared);
        if (!edit.Allowed && !shareReplacement)
        {
            RecordChallengeDenial.ThrowIfChallengeRequired(edit); // Phase C15: the record is locked for this session
            throw new BusinessException("FORBIDDEN", 403, "uploading documents requires edit permission on the record");
        }

        // C10 (independent review F-7): a share replacement is validated under the replaced attachment's own field and its upload policy;
        // any other declared field gets the same answer as an attachment outside the record (no policy of another field is evaluated).
        // Stage B (C-200): the replaced attachment is looked up among the verified rows; an edit read authorizes a share recipient's editable
        // field items only, never documents, so AuthorizedAttachments never holds it. The Authority listed it as replaceable (viewable).
        if (shareReplacement && verified.AllRows.OfType<FileAttachmentVersion>().FirstOrDefault(a => a.FileAttachmentId == request.ReplacesFileAttachmentId)?.FieldDefinitionId != request.FieldDefinitionId)
        {
            throw new BusinessException("NOT_FOUND", 404, "attachment to replace is not part of the accepted record content");
        }

        var element = verified.Layout.Elements.FirstOrDefault(e => e.Kind == LayoutElementKinds.DocumentCollection && e.FieldDefinitionId == request.FieldDefinitionId)
                      ?? throw new BusinessException("INVALID_REQUEST", 422, "field is not a document collection of this form version") { Reason = ErrorReason.Of("FIELD_NOT_DOCUMENT_COLLECTION") };
        var policy = element.Upload!;
        if (request.SizeBytes > policy.MaxFileSizeBytes)
        {
            throw new BusinessException("FILE_TOO_LARGE", 422, $"this field accepts files up to {policy.MaxFileSizeBytes} bytes");
        }

        if (!policy.AllowedContentTypes.Contains(request.ContentType.ToLowerInvariant(), StringComparer.Ordinal))
        {
            throw new BusinessException("CONTENT_TYPE_NOT_ALLOWED", 422, "content type is not permitted for this field");
        }

        var currentCount = verified.AuthorizedAttachments.Count(a => a.FieldDefinitionId == request.FieldDefinitionId);
        if (request.ReplacesFileAttachmentId is null && currentCount >= policy.MaxFiles)
        {
            throw new BusinessException("FILE_COUNT_EXCEEDED", 422, $"this field accepts at most {policy.MaxFiles} documents");
        }

        if (request.ReplacesFileAttachmentId is { } replaces && !shareReplacement && verified.AuthorizedAttachments.All(a => a.FileAttachmentId != replaces))
        {
            throw new BusinessException("NOT_FOUND", 404, "attachment to replace is not part of the accepted record content");
        }

        var sessionId = Guid.CreateVersion7();

        // BL-DOCSEC-01 DS-1 (§4.3 Phase 1, §11.1): every Begin registers an Authority intent; the Authority allocates the new attachment's
        // id, checks Edit or share-Replace, the record challenge and the level. A refused or failed registration refuses the Begin (fail
        // closed); nothing is opened without an intent.
        var intent = await RegisterIntentAsync(context, request, sessionId, serverBinding, DocumentCurrentAttachmentRow.From(verified.ObservedItems, request.ReplacesFileAttachmentId), cancellationToken).ConfigureAwait(false);
        var now = clock.GetUtcNow();
        var chunkCount = (int)Math.Ceiling(request.SizeBytes / (double)UploadLimits.ChunkSizeBytes);
        var session = new UploadSession
        {
            UploadSessionId = sessionId,
            TenantId = context.OrganizationId,
            FormRecordId = request.FormRecordId,
            FieldDefinitionId = request.FieldDefinitionId,
            ReplacesFileAttachmentId = request.ReplacesFileAttachmentId,
            OwnerUserId = context.LocalUserId,
            SessionIdempotencyKey = idempotencyKey,
            OriginalFileName = fileName,
            DeclaredContentType = request.ContentType.ToLowerInvariant(),
            DeclaredSizeBytes = request.SizeBytes,
            ChunkSizeBytes = UploadLimits.ChunkSizeBytes,
            ExpectedChunkCount = chunkCount,
            ReceivedChunkBitmap = new byte[chunkCount],
            StagingObjectKey = $"staging/{context.OrganizationId:N}/{request.FormRecordId:N}/{sessionId:N}",
            SessionState = UploadSessionStates.Open,
            SessionCreatedOn = now,
            SessionExpiresOn = now.Add(UploadLimits.SessionLifetime),
            SessionModifiedOn = now,
            RequestedDocumentSecurityLevel = intent.IntendedDocumentSecurityLevel,
            AuthorityAllocatedAttachmentId = intent.FileAttachmentId,
            AuthorityDocumentIntentId = intent.DocumentAttachmentIntentId,
        };

        try
        {
            await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
            scope.AddUploadSession(session);
            AuditRecorder.Record(scope, context, clock, AuditCategories.Document, AuditActions.DocumentUploadStarted, "upload session opened", request.FormRecordId, fieldDefinitionId: request.FieldDefinitionId, targetEntityType: "upload_session", targetEntityId: sessionId, metadata: new { sizeBytes = request.SizeBytes, chunkCount });
            await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
            var response = await ToResponseAsync(scope, session, cancellationToken).ConfigureAwait(false);
            // The token goes to the browser once, in this response only; restore, import and server-bound intents never expose one.
            return response with { DocumentIntentToken = serverBinding is null ? intent.IntentTokenBase64 : null, DocumentContentBound = intent.ContentBound || serverBinding is not null };
        }
        catch
        {
            // The session was not recorded: withdraw its intent (best effort; the Authority's backstop abandons an orphan otherwise).
            await TryAbandonIntentAsync(context, intent.DocumentAttachmentIntentId, CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// BL-DOCSEC-01 DS-1 (§5.2 step 4): forwards the browser's intent token and the SHA-256 of the exact bytes it sent to the Authority,
    /// after every chunk was acknowledged. The token and digest are not stored here; the Authority checks the token and binds the digest,
    /// and refuses a Commit whose processed bytes have another digest.
    /// </summary>
    public async Task<UploadSessionResponse> BindContentAsync(RequestContext context, Guid uploadSessionId, BindUploadContentRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(request);
        if (request.ContentSha256Hex is not { Length: 64 } digest || !digest.All(Uri.IsHexDigit) || string.IsNullOrEmpty(request.DocumentIntentToken) || request.DocumentIntentToken.Length > 100)
        {
            throw new BusinessException("INVALID_REQUEST", 422, "a 64-character SHA-256 hex digest and the intent token are required") { Reason = ErrorReason.Of("UPLOAD_CONTENT_BINDING_INVALID") };
        }

        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var session = await RequireOwnedSessionAsync(scope, context, uploadSessionId, cancellationToken).ConfigureAwait(false);
        if (session.SessionState != UploadSessionStates.Open)
        {
            throw new BusinessException("UPLOAD_SESSION_NOT_OPEN", 409, "the content of a session is bound before it is completed");
        }

        RequireUnexpired(session);
        if (ReceivedIndexes(session.ReceivedChunkBitmap).Count != session.ExpectedChunkCount)
        {
            throw new BusinessException("UPLOAD_INCOMPLETE", 409, "not every chunk has been received");
        }

        if (session.AuthorityDocumentIntentId is not { } intentId)
        {
            throw new BusinessException(DocumentSecurityErrorCodes.IntentInvalid, 409, "this upload session has no document intent; start the upload again");
        }

        DocumentAttachmentIntentState state;
        try
        {
            state = await documentSecurity.BindDocumentIntentContentAsync(context.ToDelegatedUser(),
                new BindDocumentIntentContentRequest(context.OrganizationId, intentId, request.DocumentIntentToken, digest.ToLowerInvariant()), cancellationToken).ConfigureAwait(false);
        }
        catch (AuthorityClientException ex)
        {
            throw DocumentSecurityRefusals.ToBusiness(ex);
        }

        var response = await ToResponseAsync(scope, session, cancellationToken).ConfigureAwait(false);
        return response with { DocumentContentBound = state.ContentBound };
    }

    /// <summary>
    /// Registers the session's intent with the Authority. Interactive uploads register a NewDocument or Replacement intent (the token is
    /// returned once); server-bound uploads register an Import intent (every C13 version: the first, and later versions of the same
    /// imported attachment, both bound by the Authority to its import evidence) or a NewDocument/Replacement intent bound at once (C17
    /// migration, which has no Authority import authorization). A replacement presents the attachment's current row from the verified
    /// snapshot; the Authority uses it only for a head accepted before C10 WP8 and only after checking it is the accepted row.
    /// </summary>
    private async Task<DocumentAttachmentIntentResult> RegisterIntentAsync(RequestContext context, BeginUploadRequest request, Guid sessionId, ServerDocumentContentBinding? serverBinding, DocumentCurrentAttachmentRow? currentRow, CancellationToken cancellationToken)
    {
        var user = context.ToDelegatedUser();
        var import = serverBinding?.ImportBinding is not null;
        var kind = import ? DocumentIntentKinds.Import : request.ReplacesFileAttachmentId is null ? DocumentIntentKinds.NewDocument : DocumentIntentKinds.Replacement;
        DocumentAttachmentIntentResult intent;
        try
        {
            intent = await documentSecurity.RegisterDocumentIntentAsync(user, new RegisterDocumentIntentRequest(context.OrganizationId, request.FormRecordId, request.FieldDefinitionId, kind, request.SizeBytes,
                "upload-session:" + sessionId.ToString("N"), request.RequestedDocumentSecurityLevel, request.ReplacesFileAttachmentId,
                ImportBinding: import ? serverBinding!.ImportBinding : null, CurrentAttachmentRow: request.ReplacesFileAttachmentId is null ? null : currentRow, DocumentPin: request.DocumentPin), cancellationToken).ConfigureAwait(false);
        }
        catch (AuthorityClientException ex)
        {
            throw DocumentSecurityRefusals.ToBusiness(ex);
        }

        if (serverBinding is null || import)
        {
            return intent;
        }

        // The job holds the verified manifest digest: bind it now, with the token, which never leaves this call.
        try
        {
            var bound = await documentSecurity.BindDocumentIntentContentAsync(user,
                new BindDocumentIntentContentRequest(context.OrganizationId, intent.DocumentAttachmentIntentId, intent.IntentTokenBase64 ?? string.Empty, serverBinding.ContentSha256Hex.ToLowerInvariant()), cancellationToken).ConfigureAwait(false);
            return intent with { IntentTokenBase64 = null, ContentBound = bound.ContentBound };
        }
        catch (AuthorityClientException ex)
        {
            await TryAbandonIntentAsync(context, intent.DocumentAttachmentIntentId, CancellationToken.None).ConfigureAwait(false);
            throw DocumentSecurityRefusals.ToBusiness(ex);
        }
        catch
        {
            await TryAbandonIntentAsync(context, intent.DocumentAttachmentIntentId, CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Abandons an Open intent; a failure is left to the Authority's 48-hour backstop (an Open intent alone confers nothing).</summary>
    private async Task TryAbandonIntentAsync(RequestContext context, Guid intentId, CancellationToken cancellationToken)
    {
        try
        {
            await documentSecurity.AbandonDocumentIntentAsync(context.ToDelegatedUser(), new AbandonDocumentIntentRequest(context.OrganizationId, intentId, DocumentIntentAbandonReasons.Cancelled), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is AuthorityClientException or HttpRequestException or OperationCanceledException)
        {
            // Not Open any more, or unreachable: the backstop abandons it.
        }
    }

    public async Task<UploadChunkReceiptResponse> AcceptChunkAsync(RequestContext context, Guid uploadSessionId, int chunkIndex, Stream content, long? declaredLength, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(content);
        UploadSession session;
        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            session = await RequireOwnedSessionAsync(scope, context, uploadSessionId, cancellationToken).ConfigureAwait(false);
        }

        if (session.SessionState != UploadSessionStates.Open)
        {
            throw new BusinessException("UPLOAD_SESSION_NOT_OPEN", 409, "session is " + session.SessionState);
        }

        RequireUnexpired(session);
        // Re-check live authorization per chunk (revocation mid-upload stops the transfer, CLAUDE-DESIGN §6.1), before any
        // caller-supplied value is examined (CodeQL cs/user-controlled-bypass, alert 8 on PR #88).
        await RequireUploadAuthorityAsync(context, session, cancellationToken).ConfigureAwait(false);
        if (chunkIndex < 0 || chunkIndex >= session.ExpectedChunkCount)
        {
            throw new BusinessException("INVALID_REQUEST", 422, "chunk index out of range") { Reason = ErrorReason.Of("CHUNK_INDEX_OUT_OF_RANGE") };
        }

        var expectedLength = chunkIndex == session.ExpectedChunkCount - 1 ? session.DeclaredSizeBytes - (long)chunkIndex * session.ChunkSizeBytes : session.ChunkSizeBytes;
        if (declaredLength is { } declared && declared != expectedLength)
        {
            throw new BusinessException("INVALID_REQUEST", 422, $"chunk {chunkIndex} must be exactly {expectedLength} bytes") { Reason = ErrorReason.Of("CHUNK_LENGTH_MISMATCH").Number("chunkIndex", chunkIndex).Number("expectedLength", expectedLength) };
        }

        using var buffered = new MemoryStream(capacity: (int)Math.Min(expectedLength, int.MaxValue));
        await CopyBoundedAsync(content, buffered, expectedLength, cancellationToken).ConfigureAwait(false);
        if (buffered.Length != expectedLength)
        {
            throw new BusinessException("INVALID_REQUEST", 422, $"chunk {chunkIndex} must be exactly {expectedLength} bytes") { Reason = ErrorReason.Of("CHUNK_LENGTH_MISMATCH").Number("chunkIndex", chunkIndex).Number("expectedLength", expectedLength) };
        }

        buffered.Position = 0;
        await storage.StageChunkAsync(session.StagingObjectKey, chunkIndex, buffered, expectedLength, cancellationToken).ConfigureAwait(false);

        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            var tracked = await RequireOwnedSessionAsync(scope, context, uploadSessionId, cancellationToken).ConfigureAwait(false);
            if (tracked.ReceivedChunkBitmap[chunkIndex] == 0)
            {
                var bitmap = (byte[])tracked.ReceivedChunkBitmap.Clone();
                bitmap[chunkIndex] = 1;
                tracked.ReceivedChunkBitmap = bitmap;
                tracked.ReceivedBytes += expectedLength;
            }

            tracked.SessionModifiedOn = clock.GetUtcNow();
            await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
            var received = ReceivedIndexes(tracked.ReceivedChunkBitmap);
            return new UploadChunkReceiptResponse(uploadSessionId, chunkIndex, tracked.ReceivedBytes, received, received.Count == tracked.ExpectedChunkCount);
        }
    }

    public async Task<UploadSessionResponse> CompleteAsync(RequestContext context, Guid uploadSessionId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var session = await RequireOwnedSessionAsync(scope, context, uploadSessionId, cancellationToken).ConfigureAwait(false);
        if (session.SessionState != UploadSessionStates.Open)
        {
            return await ToResponseAsync(scope, session, cancellationToken).ConfigureAwait(false); // idempotent
        }

        RequireUnexpired(session);
        if (ReceivedIndexes(session.ReceivedChunkBitmap).Count != session.ExpectedChunkCount)
        {
            throw new BusinessException("UPLOAD_INCOMPLETE", 409, "not every chunk has been received");
        }

        await RequireUploadAuthorityAsync(context, session, cancellationToken).ConfigureAwait(false);

        await storage.CommitStagedChunksAsync(session.StagingObjectKey, session.ExpectedChunkCount, cancellationToken).ConfigureAwait(false);
        var now = clock.GetUtcNow();
        session.SessionState = UploadSessionStates.Completed;
        session.SessionCompletedOn = now;
        session.SessionModifiedOn = now;
        scope.AddProcessingJob(new DocumentProcessingJob
        {
            DocumentProcessingJobId = Guid.CreateVersion7(),
            TenantId = context.OrganizationId,
            UploadSessionId = session.UploadSessionId,
            JobState = ProcessingJobStates.Queued,
            NextAttemptOn = now,
            JobCreatedOn = now,
            JobModifiedOn = now,
        });
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        return await ToResponseAsync(scope, session, cancellationToken).ConfigureAwait(false);
    }

    public async Task<UploadSessionResponse> GetAsync(RequestContext context, Guid uploadSessionId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var session = await RequireOwnedSessionAsync(scope, context, uploadSessionId, cancellationToken).ConfigureAwait(false);
        return await ToResponseAsync(scope, session, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The caller's own session opened with this Idempotency-Key, or null; never opens one (Phase C13: the import resumes a document from
    /// Authority evidence and needs to know whether a deterministic key was used without creating a session as Begin would).
    /// </summary>
    public async Task<UploadSessionResponse?> FindByIdempotencyKeyAsync(RequestContext context, string idempotencyKey, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentException.ThrowIfNullOrWhiteSpace(idempotencyKey);
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var session = await scope.FindUploadSessionByIdempotencyAsync(context.OrganizationId, context.LocalUserId, idempotencyKey, cancellationToken).ConfigureAwait(false);
        return session is null ? null : await ToResponseAsync(scope, session, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<UploadSessionResponse>> ListMineAsync(RequestContext context, IReadOnlyCollection<string> states, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var sessions = await scope.GetUploadSessionsForUserAsync(context.OrganizationId, context.LocalUserId, states, cancellationToken).ConfigureAwait(false);
        var result = new List<UploadSessionResponse>();
        foreach (var session in sessions)
        {
            result.Add(await ToResponseAsync(scope, session, cancellationToken).ConfigureAwait(false));
        }

        return result;
    }

    public async Task<UploadSessionResponse> CancelAsync(RequestContext context, Guid uploadSessionId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var session = await RequireOwnedSessionAsync(scope, context, uploadSessionId, cancellationToken).ConfigureAwait(false);
        if (session.SessionState is UploadSessionStates.Rejected or UploadSessionStates.Failed && session.AuthorityDocumentIntentId is { } failedIntent)
        {
            // BL-DOCSEC-01 DS-1: a terminal failure's intent is abandoned when the uploader acknowledges it (the worker has no user to act as).
            await TryAbandonIntentAsync(context, failedIntent, cancellationToken).ConfigureAwait(false);
        }

        if (session.SessionState is UploadSessionStates.Open or UploadSessionStates.Completed)
        {
            session.SessionState = UploadSessionStates.Cancelled;
            session.SessionModifiedOn = clock.GetUtcNow();
            await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await storage.DeleteAsync(StorageArea.Staging, session.StagingObjectKey, cancellationToken).ConfigureAwait(false);
            }
            catch (IOException)
            {
                // staged bytes are reclaimed by the staging sweep (DocumentProcessingService.SweepStagingAsync)
            }

            if (session.AuthorityDocumentIntentId is { } intentId)
            {
                await TryAbandonIntentAsync(context, intentId, cancellationToken).ConfigureAwait(false); // BL-DOCSEC-01 DS-1
            }
        }

        return await ToResponseAsync(scope, session, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The live re-check of every chunk and of completion (revocation mid-upload stops the transfer). Edit permission on the record, or,
    /// for a C10 WP8-B share-replacement session, the Authority still listing the replaced attachment as replaceable for the caller
    /// (Stage B C-200: the edit check alone refused every recipient's replacement after it had been admitted).
    /// </summary>
    private async Task RequireUploadAuthorityAsync(RequestContext context, UploadSession session, CancellationToken cancellationToken)
    {
        var edit = await authority.CheckPermissionAsync(context.ToDelegatedUser(), new PermissionCheckRequest(context.OrganizationId, new ResourceReference(ProtectedResourceKind.FormRecord, session.FormRecordId), ProtectedAction.Edit), cancellationToken).ConfigureAwait(false);
        if (edit.Allowed)
        {
            return;
        }

        RecordChallengeDenial.ThrowIfChallengeRequired(edit); // Phase C15: a lock expired or was revoked during the upload

        if (session.ReplacesFileAttachmentId is { } replaces && Replaceable(await reader.ReadAsync(context, session.FormRecordId, ProtectedAction.Edit, cancellationToken).ConfigureAwait(false), replaces))
        {
            return;
        }

        throw new BusinessException("FORBIDDEN", 403, "edit permission on the record was revoked");
    }

    /// <summary>
    /// Final step (B-05): binds the processed version into the record manifest through the caller's authenticated
    /// context (full candidate = current rows + the new attachment leaf, replacing a prior version of the same attachment).
    /// </summary>
    private static bool Replaceable(FormRecords.Projection.VerifiedRecord verified, Guid fileAttachmentId) =>
        verified.Verification.ReplaceableItems?.Any(i => i.ItemKind == ManifestItemKind.Attachment && i.ItemId == fileAttachmentId) == true;

    public async Task<UploadSessionResponse> CommitAsync(RequestContext context, Guid uploadSessionId, string idempotencyKey, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        UploadSession session;
        FileAttachmentVersion processed;
        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            session = await RequireOwnedSessionAsync(scope, context, uploadSessionId, cancellationToken).ConfigureAwait(false);
            if (session.SessionState == UploadSessionStates.Committed)
            {
                return await ToResponseAsync(scope, session, cancellationToken).ConfigureAwait(false);
            }

            if (session.SessionState != UploadSessionStates.Processed || session.ProducedFileAttachmentVersionId is null)
            {
                throw new BusinessException("UPLOAD_NOT_PROCESSED", 409, "document is still being processed (scan/encryption) or was rejected");
            }

            processed = await scope.FindAttachmentVersionAsync(session.ProducedFileAttachmentVersionId.Value, cancellationToken).ConfigureAwait(false)
                        ?? throw new BusinessException("UPLOAD_NOT_PROCESSED", 409, "processed version missing");
        }

        if (processed.ScanVerdict != ScanVerdicts.Clean)
        {
            throw new BusinessException("DOCUMENT_REJECTED", 422, "a document that did not scan clean cannot be committed");
        }

        var verified = await reader.ReadAsync(context, session.FormRecordId, ProtectedAction.Edit, cancellationToken).ConfigureAwait(false);
        // C10 WP8-B: a share recipient commits only the replacement of the one attachment their owner-granted share allows replacing; the
        // candidate is built exactly as for the owner, and the Authority re-derives every rule at Prepare and Commit.
        if (!verified.IsComplete && !(session.ReplacesFileAttachmentId == processed.FileAttachmentId && Replaceable(verified, processed.FileAttachmentId)))
        {
            throw new BusinessException("FORBIDDEN", 403, "committing documents requires record ownership");
        }

        FormRecords.Lifecycle.RecordLifecycle.RequireContentEditable(verified);

        // C10 owner decision 2: the processed version must be exactly the next version of the verified accepted one. A version accepted
        // since this upload was processed (or a local projection that missed one) refuses it here, before anything is staged; the local
        // projection is corrected from the verified record so the next upload is numbered correctly. The Authority enforces the same rule.
        if (verified.AllRows.OfType<FileAttachmentVersion>().FirstOrDefault(a => a.FileAttachmentId == processed.FileAttachmentId)?.VersionNumber is { } acceptedVersion
            && processed.VersionNumber != acceptedVersion + 1)
        {
            await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
            {
                if (await scope.FindAttachmentAsync(context.OrganizationId, processed.FileAttachmentId, cancellationToken).ConfigureAwait(false) is { } projected && projected.CurrentVersionNumber < acceptedVersion)
                {
                    projected.CurrentVersionNumber = acceptedVersion;
                    await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
                }
            }

            throw new BusinessException("DOCUMENT_VERSION_SUPERSEDED", 409, "another version of this document was accepted after this upload was processed; upload it again");
        }

        var header = CandidateBuilder.CloneHeader(verified.Header);
        var rows = new List<ISignedContentRow>();
        rows.AddRange(verified.AllRows.OfType<FieldValueRowBase>().Select(v => CloneValue(v)));
        rows.AddRange(verified.AllRows.OfType<FormRecordGroupRevision>().Select(g => CandidateBuilder.CloneOccurrence(g)));
        rows.AddRange(verified.AllRows.OfType<FileAttachmentVersion>().Where(a => a.FileAttachmentId != processed.FileAttachmentId).Select(a => CandidateBuilder.CloneAttachment(a)));
        rows.Add(CandidateBuilder.CloneAttachment(processed));
        CandidateBuilder.EnsureWithinCeiling(rows.Count + 1);

        var accepted = await stager.StageAndCommitAsync(context, verified.Head, new RecordCandidateStager.CandidateInput(header, rows), "doc-commit:" + idempotencyKey, cancellationToken).ConfigureAwait(false);
        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            var tracked = await RequireOwnedSessionAsync(scope, context, uploadSessionId, cancellationToken).ConfigureAwait(false);
            if (tracked.SessionState != UploadSessionStates.Committed)
            {
                tracked.SessionState = UploadSessionStates.Committed;
                tracked.SessionModifiedOn = clock.GetUtcNow();
                var attachment = await scope.FindAttachmentAsync(context.OrganizationId, processed.FileAttachmentId, cancellationToken).ConfigureAwait(false);
                if (attachment is not null)
                {
                    attachment.CurrentVersionNumber = processed.VersionNumber;
                    attachment.AttachmentLifecycleState = AttachmentLifecycleStates.Ready;
                    attachment.AttachmentModifiedOn = clock.GetUtcNow();
                    attachment.AttachmentModifiedByUserId = context.LocalUserId;
                }

                var record = await scope.FindFormRecordAsync(context.OrganizationId, session.FormRecordId, cancellationToken).ConfigureAwait(false);
                if (record is not null && accepted.CommittedOperationId is not null && await scope.ProjectAcceptedHeadAsync(context.OrganizationId, session.FormRecordId, accepted.CommittedContentRevision, accepted.CommittedOperationId, cancellationToken).ConfigureAwait(false))
                {
                    record.ModifiedOn = clock.GetUtcNow();
                    record.ModifiedByUserId = context.LocalUserId;
                }

                AuditRecorder.Record(scope, context, clock, AuditCategories.Document, AuditActions.DocumentReady, "document version committed into the record manifest", session.FormRecordId, fieldDefinitionId: session.FieldDefinitionId, fileAttachmentId: processed.FileAttachmentId, metadata: new { versionNumber = processed.VersionNumber, contentRevision = accepted.CommittedContentRevision });
                await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
            }

            return await ToResponseAsync(scope, tracked, cancellationToken).ConfigureAwait(false);
        }
    }

    internal static FieldValueRowBase CloneValue(FieldValueRowBase v)
    {
        FieldValueRowBase clone = v switch
        {
            FieldStringValue s => new FieldStringValue { FieldStringValueId = Guid.CreateVersion7(), StringValue = s.StringValue },
            FieldIntegerValue i => new FieldIntegerValue { FieldIntegerValueId = Guid.CreateVersion7(), IntegerValue = i.IntegerValue },
            FieldDecimalValue d => new FieldDecimalValue { FieldDecimalValueId = Guid.CreateVersion7(), DecimalValue = d.DecimalValue },
            FieldDateValue d => new FieldDateValue { FieldDateValueId = Guid.CreateVersion7(), DateValue = d.DateValue },
            FieldDateTimeValue dt => new FieldDateTimeValue { FieldDateTimeValueId = Guid.CreateVersion7(), DateTimeValue = dt.DateTimeValue },
            FieldGuidValue g => new FieldGuidValue { FieldGuidValueId = Guid.CreateVersion7(), GuidValue = g.GuidValue },
            FieldBooleanValue b => new FieldBooleanValue { FieldBooleanValueId = Guid.CreateVersion7(), BooleanValue = b.BooleanValue },
            FieldOptionValue o => new FieldOptionValue { FieldOptionValueId = Guid.CreateVersion7(), FieldOptionId = o.FieldOptionId },
            // Ciphertext is carried unchanged: the AAD binds tenant/record/field/item, none of which change in a copy.
            // E3-M2b-2 (S-3): the whole envelope is carried, including the Envelope v2 metadata and the signed schema version,
            // so a copy can never be re-encoded under another schema or silently lose v2 metadata.
            FieldEncryptedValue e => new FieldEncryptedValue
            {
                FieldEncryptedValueId = Guid.CreateVersion7(), EncryptedValueBytes = e.EncryptedValueBytes, EncryptionNonceBytes = e.EncryptionNonceBytes, EncryptionAuthTagBytes = e.EncryptionAuthTagBytes,
                WrappedDataKeyBytes = e.WrappedDataKeyBytes, EncryptionAlgorithmName = e.EncryptionAlgorithmName, EncryptionKeyReference = e.EncryptionKeyReference, EncryptionEnvelopeVersion = e.EncryptionEnvelopeVersion,
                EncryptedLogicalType = e.EncryptedLogicalType, DataKeyIdentifier = e.DataKeyIdentifier, DataKeyCommitmentBytes = e.DataKeyCommitmentBytes, KeyWrapAlgorithmCode = e.KeyWrapAlgorithmCode,
                RowSignatureSchemaVersion = e.RowSignatureSchemaVersion,
            },
            _ => throw new InvalidOperationException("unsupported value row " + v.GetType().Name),
        };
        clone.TenantId = v.TenantId;
        clone.FormRecordId = v.FormRecordId;
        clone.FieldDefinitionId = v.FieldDefinitionId;
        clone.FormRecordGroupId = v.FormRecordGroupId;
        clone.FieldValueItemId = v.FieldValueItemId;
        clone.CreatedOn = v.CreatedOn;
        clone.CreatedByUserId = v.CreatedByUserId;
        return clone;
    }

    /// <summary>An expired session accepts no more plaintext and cannot be released; the staging sweep purges what it holds.</summary>
    private void RequireUnexpired(UploadSession session)
    {
        if (session.SessionExpiresOn <= clock.GetUtcNow())
        {
            throw new BusinessException("UPLOAD_SESSION_EXPIRED", 409, "the upload session expired; start a new upload");
        }
    }

    private static async Task<UploadSession> RequireOwnedSessionAsync(IBusinessScope scope, RequestContext context, Guid uploadSessionId, CancellationToken cancellationToken)
    {
        var session = await scope.FindUploadSessionAsync(context.OrganizationId, uploadSessionId, cancellationToken).ConfigureAwait(false);
        if (session is null || session.OwnerUserId != context.LocalUserId)
        {
            throw new BusinessException("NOT_FOUND", 404, "upload session not found"); // concealment-safe: no existence leak
        }

        return session;
    }

    private static async Task<UploadSessionResponse> ToResponseAsync(IBusinessScope scope, UploadSession s, CancellationToken cancellationToken)
    {
        var job = s.SessionState is UploadSessionStates.Open or UploadSessionStates.Cancelled ? null : await scope.FindProcessingJobAsync(s.UploadSessionId, cancellationToken).ConfigureAwait(false);
        FileAttachmentVersion? version = s.ProducedFileAttachmentVersionId is { } id ? await scope.FindAttachmentVersionAsync(id, cancellationToken).ConfigureAwait(false) : null;
        var stage = s.SessionState switch
        {
            UploadSessionStates.Open => "Transferring",
            UploadSessionStates.Completed => job?.JobState == ProcessingJobStates.ScanPending ? "ScanPending" : "Received",
            UploadSessionStates.Processing => "Scanning",
            UploadSessionStates.Processed => "AwaitingCommit",
            UploadSessionStates.Committed => "Ready",
            UploadSessionStates.Rejected => "Rejected",
            UploadSessionStates.Failed => "Failed",
            UploadSessionStates.Cancelled => "Cancelled",
            _ => s.SessionState,
        };
        // A rejected session has no version row; its verdict is the one the worker recorded from the real scanner result
        // (MALWARE_DETECTED only ever follows an Infected verdict, SCAN_ERROR a scanner error). Never synthesized otherwise.
        var failureCode = s.FailureReasonCode ?? job?.LastErrorCode;
        var verdict = version?.ScanVerdict ?? failureCode switch
        {
            "MALWARE_DETECTED" => ScanVerdicts.Infected,
            "SCAN_ERROR" => ScanVerdicts.ScanError,
            _ => null,
        };
        return new UploadSessionResponse(s.UploadSessionId, s.FormRecordId, s.FieldDefinitionId, s.OriginalFileName, s.DeclaredSizeBytes, s.ChunkSizeBytes, s.ExpectedChunkCount, ReceivedIndexes(s.ReceivedChunkBitmap), s.ReceivedBytes, s.SessionState, failureCode, stage, s.SessionExpiresOn, version?.FileAttachmentId, version?.VersionNumber, verdict)
        {
            DocumentSecurityLevel = s.RequestedDocumentSecurityLevel,
        };
    }

    private static List<int> ReceivedIndexes(byte[] bitmap) => bitmap.Select((b, i) => (b, i)).Where(x => x.b != 0).Select(x => x.i).ToList();

    private static string SanitizeFileName(string? name)
    {
        var trimmed = (name ?? string.Empty).Trim();
        trimmed = trimmed.Replace('\\', '/');
        trimmed = trimmed[(trimmed.LastIndexOf('/') + 1)..];
        var cleaned = new string(trimmed.Where(c => !char.IsControl(c)).ToArray());
        if (cleaned.Length is 0 or > 255 || cleaned is "." or "..")
        {
            throw new BusinessException("INVALID_REQUEST", 422, "a plain file name (1..255 chars) is required") { Reason = ErrorReason.Of("FILE_NAME_INVALID").Number("maxLength", 255) };
        }

        return cleaned;
    }

    private static async Task CopyBoundedAsync(Stream source, Stream destination, long maxBytes, CancellationToken cancellationToken)
    {
        var buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            total += read;
            if (total > maxBytes)
            {
                throw new BusinessException("INVALID_REQUEST", 422, "chunk exceeds the declared length") { Reason = ErrorReason.Of("CHUNK_TOO_LONG") };
            }

            await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
        }

        _ = CultureInfo.InvariantCulture;
    }
}
