using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Features.FormDefinitions.CreateFormDefinition;
using EnterpriseForms.Contracts.Features;

namespace EnterpriseForms.Application.Features.Documents.Pins;

/// <summary>
/// BL-DOCSEC-01 DS-2b: the PIN surface of Protected documents. The Authority owns every rule (who may manage a PIN, the PIN rules, throttling,
/// lockout, the session-bound unlock); BusinessDb holds nothing about a PIN. A PIN is accepted only in a request body, goes straight to the
/// Authority and is never stored, logged, echoed or part of an idempotency key. Remaining attempts are never disclosed. A protect, change, remove
/// or readmit is a security command (If-Match on the registration revision, an idempotency key, step-up); the response is the document's new
/// PIN state. Nothing here interprets, relaxes or retries an Authority refusal.
/// </summary>
public sealed class DocumentPinHandlers(IDocumentSecurityAuthority documentSecurity, AuthorityCommandAwaiter awaiter)
{
    public async Task<DocumentPinStateResponse> GetStateAsync(RequestContext context, Guid formRecordId, Guid fileAttachmentId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        return ToResponse(await ReadAsync(context, formRecordId, fileAttachmentId, cancellationToken).ConfigureAwait(false));
    }

    public async Task<DocumentUnlockResponse> VerifyAsync(RequestContext context, Guid formRecordId, Guid fileAttachmentId, VerifyDocumentPinBody body, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(body);
        try
        {
            var unlock = await documentSecurity.VerifyDocumentPinAsync(context.ToDelegatedUser(),
                new VerifyDocumentPinRequest(context.OrganizationId, formRecordId, fileAttachmentId, body.DocumentPin, body.UnlockLifetimeMinutes), cancellationToken).ConfigureAwait(false);
            return new DocumentUnlockResponse(unlock.UnlockExpiresOn);
        }
        catch (AuthorityClientException ex)
        {
            throw DocumentSecurityRefusals.ToBusiness(ex);
        }
    }

    /// <summary>Secured to Protected.</summary>
    public Task<DocumentPinStateResponse> ProtectAsync(RequestContext context, Guid formRecordId, Guid fileAttachmentId, SetDocumentPinRequest request, long expectedRegistrationRevision, string idempotencyKey, CancellationToken cancellationToken) =>
        SetPinAsync(context, formRecordId, fileAttachmentId, request, expectedRegistrationRevision, idempotencyKey, SecurityCommandKind.ProtectDocument, cancellationToken);

    /// <summary>A new PIN for a Protected document.</summary>
    public Task<DocumentPinStateResponse> ChangeAsync(RequestContext context, Guid formRecordId, Guid fileAttachmentId, SetDocumentPinRequest request, long expectedRegistrationRevision, string idempotencyKey, CancellationToken cancellationToken) =>
        SetPinAsync(context, formRecordId, fileAttachmentId, request, expectedRegistrationRevision, idempotencyKey, SecurityCommandKind.ChangeDocumentPin, cancellationToken);

    /// <summary>Protected to Secured.</summary>
    public async Task<DocumentPinStateResponse> RemoveAsync(RequestContext context, Guid formRecordId, Guid fileAttachmentId, RemoveDocumentPinRequest request, long expectedRegistrationRevision, string idempotencyKey, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var payload = HumanCommandPayload.Serialize(new Dictionary<string, object>
        {
            ["file_attachment_id"] = fileAttachmentId,
            ["expected_registration_revision"] = expectedRegistrationRevision,
        }, request.UseDevelopmentStepUp);
        return await SubmitAsync(context, formRecordId, fileAttachmentId, SecurityCommandKind.UnprotectDocument, payload, request.ChangeReason, idempotencyKey, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Lets a user the Authority blocked after repeated failures try again.</summary>
    public async Task<DocumentPinStateResponse> ReadmitAsync(RequestContext context, Guid formRecordId, Guid fileAttachmentId, ReadmitDocumentPinUserRequest request, long expectedRegistrationRevision, string idempotencyKey, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var payload = HumanCommandPayload.Serialize(new Dictionary<string, object>
        {
            ["file_attachment_id"] = fileAttachmentId,
            ["readmitted_authority_user_id"] = request.UserId,
            ["expected_registration_revision"] = expectedRegistrationRevision,
        }, request.UseDevelopmentStepUp);
        return await SubmitAsync(context, formRecordId, fileAttachmentId, SecurityCommandKind.ReadmitDocumentPinUser, payload, request.ChangeReason, idempotencyKey, cancellationToken).ConfigureAwait(false);
    }

    private async Task<DocumentPinStateResponse> SetPinAsync(RequestContext context, Guid formRecordId, Guid fileAttachmentId, SetDocumentPinRequest request, long expectedRegistrationRevision, string idempotencyKey, SecurityCommandKind kind, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        // The PIN goes into the command payload for the Authority only; it is not part of the idempotency key.
        var payload = HumanCommandPayload.Serialize(new Dictionary<string, object?>
        {
            ["file_attachment_id"] = fileAttachmentId,
            ["document_pin"] = request.DocumentPin,
            ["expected_registration_revision"] = expectedRegistrationRevision,
        }, request.UseDevelopmentStepUp);
        return await SubmitAsync(context, formRecordId, fileAttachmentId, kind, payload, request.ChangeReason, idempotencyKey, cancellationToken).ConfigureAwait(false);
    }

    private async Task<DocumentPinStateResponse> SubmitAsync(RequestContext context, Guid formRecordId, Guid fileAttachmentId, SecurityCommandKind kind, System.Text.Json.JsonElement payload, string? changeReason, string idempotencyKey, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentException.ThrowIfNullOrWhiteSpace(idempotencyKey);
        var reason = changeReason?.Trim();
        if (reason is { Length: > 2000 })
        {
            throw new BusinessException("INVALID_REQUEST", 422, "the change reason is limited to 2000 characters");
        }

        // The read proves the caller may see the document (the Authority answers 404 otherwise) and yields the revision the command is bound to.
        var current = await ReadAsync(context, formRecordId, fileAttachmentId, cancellationToken).ConfigureAwait(false);
        SecurityCommandResult command;
        try
        {
            command = await awaiter.SubmitAndAwaitAsync(context.ToDelegatedUser(), new SecurityCommandRequest(context.OrganizationId, kind,
                new ResourceReference(ProtectedResourceKind.FormRecord, formRecordId), current.AuthorizationRevision, payload, string.IsNullOrEmpty(reason) ? null : reason),
                "document-pin:" + idempotencyKey, cancellationToken).ConfigureAwait(false);
        }
        catch (AuthorityClientException ex)
        {
            throw DocumentSecurityRefusals.ToBusiness(ex);
        }

        if (command.CommandStatus != SecurityCommandStatus.Effective)
        {
            throw new PendingCommandException(new CommandOutcome(command.CommandId, command.CommandStatus.ToString(), command.AuthorizationRevision, false));
        }

        return ToResponse(await ReadAsync(context, formRecordId, fileAttachmentId, cancellationToken).ConfigureAwait(false));
    }

    private async Task<DocumentPinState> ReadAsync(RequestContext context, Guid formRecordId, Guid fileAttachmentId, CancellationToken cancellationToken)
    {
        try
        {
            return await documentSecurity.GetDocumentPinStateAsync(context.ToDelegatedUser(), context.OrganizationId, formRecordId, fileAttachmentId, cancellationToken).ConfigureAwait(false);
        }
        catch (AuthorityClientException ex)
        {
            throw DocumentSecurityRefusals.ToBusiness(ex);
        }
    }

    private static DocumentPinStateResponse ToResponse(DocumentPinState state) =>
        new(state.DocumentSecurityLevel, state.PinProtectionState, state.RegistrationRevision, state.CanManagePin, state.CallerUnlockExpiresOn, state.CallerLockedOutUntil, state.CallerBlocked);
}
