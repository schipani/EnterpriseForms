using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Common.Ports;
using AuthorizationAuthority.Application.Features.Content;
using AuthorizationAuthority.Application.Features.DocumentSecurity;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.Content;
using AuthorizationAuthority.Domain.Features.DocumentSecurity;
using AuthorizationAuthority.Domain.Features.Organizations;

namespace AuthorizationAuthority.Application.Features.SecurityCommands;

/// <summary>
/// BL-DOCSEC-01 DS-2a (§5.6): the owner PIN commands <c>ProtectDocument</c>, <c>ChangeDocumentPin</c>, <c>UnprotectDocument</c> and
/// <c>ReadmitDocumentPinUser</c>. Every one: the current record owner (a user owner or an active member of the owning team), the human-command
/// step-up gate, the caller's own record unlock when the record is challenged, a current attachment of the record, If-Match on the
/// registration revision. Each advances the registration revision (and, for a protection change, the credential revision), revokes the
/// document's unlocks with a reason and, as every security command, advances the authorization revision. Every check runs before anything is
/// changed: the plan is applied by <see cref="SecurityCommandService"/> in the command's transaction. The journalled payload is complete (the
/// verifier material, never the PIN or the step-up evidence).
/// </summary>
public static partial class CommandPlanner
{
    private sealed record DocumentPinCommandTarget(Guid FormRecordId, Guid FileAttachmentId, DocumentSecurityRegistration? Registration, string Level, EffectiveDocumentSecuritySettings Effective);

    private static async Task<CommandPlan> DocumentPinCommandAsync(IAuthorityScope scope, Guid organizationId, BoundActor actor, SecurityCommandRequest request, DesiredStateGraph graph,
        HumanCommandStepUpGate humanGate, DocumentSecurityAvailability availability, DocumentPinCrypto? crypto, DateTimeOffset now, CancellationToken cancellationToken)
    {
        string? pin = null;
        Guid fileAttachmentId;
        long expectedRevision;
        string? stepUpEvidence;
        Guid? readmitted = null;
        switch (request.CommandKind)
        {
            case SecurityCommandKind.ProtectDocument or SecurityCommandKind.ChangeDocumentPin:
            {
                var payload = CanonicalJson.Deserialize<DocumentPinCommandPayload>(request.CommandPayload);
                (pin, fileAttachmentId, expectedRevision, stepUpEvidence) = (payload.DocumentPin, payload.FileAttachmentId, payload.ExpectedRegistrationRevision, payload.StepUpEvidence);
                break;
            }

            case SecurityCommandKind.UnprotectDocument:
            {
                var payload = CanonicalJson.Deserialize<UnprotectDocumentPayload>(request.CommandPayload);
                (fileAttachmentId, expectedRevision, stepUpEvidence) = (payload.FileAttachmentId, payload.ExpectedRegistrationRevision, payload.StepUpEvidence);
                break;
            }

            default:
            {
                var payload = CanonicalJson.Deserialize<ReadmitDocumentPinUserPayload>(request.CommandPayload);
                (fileAttachmentId, expectedRevision, stepUpEvidence, readmitted) = (payload.FileAttachmentId, payload.ExpectedRegistrationRevision, payload.StepUpEvidence, payload.ReadmittedAuthorityUserId);
                break;
            }
        }

        if (pin is { Length: > ContentService.PinLimits.MaximumInputLength })
        {
            throw new AuthorityException(DocumentPinRuleCodes.Format, 400, false, "the PIN is not 6 to 12 digits");
        }

        var target = await RequireDocumentPinTargetAsync(scope, organizationId, actor, request, graph, humanGate, fileAttachmentId, stepUpEvidence, availability, now, cancellationToken).ConfigureAwait(false);
        var registration = target.Registration;
        if ((registration?.RegistrationRevision ?? 0) != expectedRevision)
        {
            throw new AuthorityException(DocumentPinErrorCodes.RegistrationRevisionStale, 412, false, "expected_registration_revision is stale");
        }

        var isProtected = string.Equals(target.Level, DocumentSecurityLevels.Protected, StringComparison.Ordinal);
        var change = new DocumentPinPlanChange
        {
            Registration = registration ?? NewCommandRegistration(organizationId, target),
            IsNew = registration is null,
            PreviousLevel = target.Level,
            PreviousRegistrationRevision = registration?.RegistrationRevision ?? 0,
            PreviousPinCredentialRevision = registration?.PinCredentialRevision ?? 0,
            PreviousProtectionState = registration?.PinProtectionStateName,
        };
        DocumentPinVerifierMaterial? material = null;
        switch (request.CommandKind)
        {
            case SecurityCommandKind.ProtectDocument:
            {
                if (isProtected)
                {
                    throw new AuthorityException(DocumentPinErrorCodes.AlreadyProtected, 409, false, "the document is already Protected; change its PIN instead");
                }

                if (!availability.IsAvailable(DocumentSecurityLevels.Protected))
                {
                    throw new AuthorityException(DocumentSecurityErrorCodes.LevelUnavailable, 422, false, "Protected documents are not available in this organization");
                }

                if (!target.Effective.EffectivePermittedLevels.Contains(DocumentSecurityLevels.Protected, StringComparer.Ordinal))
                {
                    throw new AuthorityException(DocumentSecurityErrorCodes.LevelNotPermitted, 422, false, "Protected is not permitted for this field");
                }

                material = await NewVerifierAsync(scope, organizationId, actor, crypto, pin, registration?.PinProtectionLineageId ?? Guid.CreateVersion7(), now, cancellationToken).ConfigureAwait(false);
                change = change with { Level = DocumentSecurityLevels.Protected, ProtectionState = DocumentPinProtectionStateNames.Active, Material = material, AdvanceCredential = true, RevocationReason = DocumentUnlockRevocationReasons.ProtectionEstablished };
                break;
            }

            case SecurityCommandKind.ChangeDocumentPin:
            {
                RequireProtected(isProtected, registration);
                material = await NewVerifierAsync(scope, organizationId, actor, crypto, pin, registration!.PinProtectionLineageId!.Value, now, cancellationToken).ConfigureAwait(false);
                change = change with { Level = DocumentSecurityLevels.Protected, ProtectionState = DocumentPinProtectionStateNames.Active, Material = material, AdvanceCredential = true, RevocationReason = DocumentUnlockRevocationReasons.PinChanged };
                break;
            }

            case SecurityCommandKind.UnprotectDocument:
            {
                if (pin is not null)
                {
                    throw new AuthorityException(DocumentPinErrorCodes.PinMissing, 400, false, "UnprotectDocument accepts no PIN");
                }

                RequireProtected(isProtected, registration);
                if (DocumentSecurityLevels.Rank(target.Effective.EffectiveMinimumLevel) >= DocumentSecurityLevels.Rank(DocumentSecurityLevels.Protected))
                {
                    throw new AuthorityException(DocumentSecurityErrorCodes.BelowMinimum, 409, false, "the field's effective minimum is Protected or higher; the document cannot be unprotected");
                }

                change = change with { Level = DocumentSecurityLevels.Secured, ProtectionState = DocumentPinProtectionStateNames.Removed, ClearMaterial = true, AdvanceCredential = true, RevocationReason = DocumentUnlockRevocationReasons.ProtectionRemoved };
                break;
            }

            default:
            {
                RequireProtected(isProtected, registration);
                var lineage = registration!.PinProtectionLineageId!.Value;
                var rows = await scope.DocumentSecurity.ReadAttemptsAsync(organizationId, readmitted!.Value, lineage, cancellationToken).ConfigureAwait(false);
                var consecutive = rows.FirstOrDefault(r => r.AttemptScopeName == DocumentPinAttemptScopes.UserDocumentConsecutive && r.PinProtectionLineageId == lineage);
                if (consecutive is not ({ UserDocumentBlockedOn: not null } or { AttemptFailureCount: >= ContentService.PinLimits.ConsecutiveFailuresToBlock }))
                {
                    throw new AuthorityException(DocumentPinErrorCodes.UserNotBlocked, 409, false, "the user is not blocked for this document");
                }

                change = change with { Level = target.Level, ProtectionState = registration.PinProtectionStateName, RevocationReason = DocumentUnlockRevocationReasons.UserReadmitted, ReadmittedAuthorityUserId = readmitted };
                break;
            }
        }

        if (request.CommandKind != SecurityCommandKind.ProtectDocument && request.CommandKind != SecurityCommandKind.ChangeDocumentPin && pin is not null)
        {
            throw new AuthorityException(DocumentPinErrorCodes.PinMissing, 400, false, "this command accepts no PIN");
        }

        var changeLineage = material?.PinProtectionLineageId ?? registration?.PinProtectionLineageId;
        var credentialRevision = change.PreviousPinCredentialRevision;
        if (change.AdvanceCredential)
        {
            // AI review m-7: the next credential revision is above every revision the lineage has used (restore copies included), so a
            // revision is never reused within a lineage, also after a restore.
            var lineageMaximum = changeLineage is { } existingLineage
                ? (await scope.DocumentSecurity.GetLineageRegistrationsAsync(organizationId, existingLineage, cancellationToken).ConfigureAwait(false)).Select(r => r.PinCredentialRevision).DefaultIfEmpty(0).Max()
                : 0;
            credentialRevision = checked(Math.Max(lineageMaximum, change.PreviousPinCredentialRevision) + 1);
        }

        change = change with
        {
            RegistrationRevision = change.IsNew ? 1 : checked(change.PreviousRegistrationRevision + 1),
            PinCredentialRevision = credentialRevision,
            Lineage = changeLineage,
            UnlocksToRevoke = await scope.DocumentSecurity.GetUnrevokedUnlocksForAttachmentsAsync(organizationId, [fileAttachmentId], cancellationToken).ConfigureAwait(false),
        };

        // Last (every refusal above has been raised; raw counter statements run in the command's transaction): a PIN change resets the
        // lineage's window and consecutive counts and lockouts (blocks stay, §5.6); a re-admission lifts the one user's block and counts.
        var inferredBlocks = new List<Guid>();
        if (change.Lineage is { } counted)
        {
            if (request.CommandKind is SecurityCommandKind.ChangeDocumentPin or SecurityCommandKind.ProtectDocument)
            {
                // AI review m-6: a consecutive count at the block limit with no recorded block and no reservation in flight is a crashed
                // tenth failure (the crash rule of the reservation); it becomes a recorded block before the counts are reset, so a PIN change
                // never lifts it. The users are journalled with the command (replay rebuilds the blocks).
                foreach (var row in (await scope.DocumentSecurity.ReadLineageAttemptsAsync(organizationId, counted, cancellationToken).ConfigureAwait(false))
                    .Where(r => r.AttemptScopeName == DocumentPinAttemptScopes.UserDocumentConsecutive && ContentService.IsInferredPinBlock(r, now))
                    .OrderBy(r => r.AuthorityUserId))
                {
                    await scope.DocumentSecurity.ChangeAttemptAsync(organizationId, DocumentPinAttemptScopes.UserDocumentConsecutive, row.AuthorityUserId, counted, new DocumentPinAttemptChange(SetBlockedOn: now), now, cancellationToken).ConfigureAwait(false);
                    inferredBlocks.Add(row.AuthorityUserId);
                }

                await scope.DocumentSecurity.ResetLineageCountersAsync(organizationId, counted, now, cancellationToken).ConfigureAwait(false);
            }
            else if (readmitted is { } user)
            {
                await scope.DocumentSecurity.ChangeAttemptAsync(organizationId, DocumentPinAttemptScopes.UserDocumentConsecutive, user, counted, new DocumentPinAttemptChange(ResetFailureCount: true, ClearBlock: true), now, cancellationToken).ConfigureAwait(false);
                await scope.DocumentSecurity.ChangeAttemptAsync(organizationId, DocumentPinAttemptScopes.UserDocumentWindow, user, counted, new DocumentPinAttemptChange(ResetFailureCount: true, ClearLockout: true), now, cancellationToken).ConfigureAwait(false);
            }
        }

        return new CommandPlan
        {
            DocumentPinChange = change,
            // Complete body (§5.8): enough to rebuild the registration; the verifier material, never the PIN or the step-up evidence.
            NormalizedPayloadJson = CanonicalJson.Serialize(new
            {
                organization_id = organizationId,
                form_record_id = target.FormRecordId,
                file_attachment_id = fileAttachmentId,
                registration_created = change.IsNew,
                previous_document_security_level = change.PreviousLevel,
                document_security_level = change.Level,
                previous_registration_revision = change.PreviousRegistrationRevision,
                registration_revision = change.RegistrationRevision,
                previous_pin_credential_revision = change.PreviousPinCredentialRevision,
                pin_credential_revision = change.PinCredentialRevision,
                previous_pin_protection_state_name = change.PreviousProtectionState,
                pin_protection_state_name = change.ProtectionState,
                pin_protection_lineage_id = change.Lineage,
                pin_material = material is null ? null : DocumentPinMaterial.Body(material),
                pin_material_cleared = change.ClearMaterial,
                readmitted_authority_user_id = readmitted,
                inferred_blocked_authority_user_ids = inferredBlocks,
                unlock_revocation_reason = change.RevocationReason,
                revoked_unlock_count = change.UnlocksToRevoke.Count,
                revoked_document_access_unlock_ids = change.UnlocksToRevoke.Select(u => u.DocumentAccessUnlockId).Order().ToArray(),
            }),
        };
    }

    private static void RequireProtected(bool isProtected, DocumentSecurityRegistration? registration)
    {
        if (!isProtected || registration?.PinProtectionLineageId is null)
        {
            throw new AuthorityException(DocumentPinErrorCodes.NotProtected, 409, false, "the document is not Protected");
        }
    }

    /// <summary>
    /// The shared checks of the four commands, in order: the record resource, the current owner, step-up, the record gate (purged, quarantined,
    /// the caller's own record unlock), a current attachment of the record, its level (registration missing, Sealed) and the field's settings.
    /// </summary>
    private static async Task<DocumentPinCommandTarget> RequireDocumentPinTargetAsync(IAuthorityScope scope, Guid organizationId, BoundActor actor, SecurityCommandRequest request, DesiredStateGraph graph,
        HumanCommandStepUpGate humanGate, Guid fileAttachmentId, string? stepUpEvidence, DocumentSecurityAvailability availability, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (request.Resource.ResourceKind != ResourceKind.FormRecord || fileAttachmentId == Guid.Empty)
        {
            throw AuthorityException.Invalid("the resource must be the document's record and the payload must name the document");
        }

        var formRecordId = request.Resource.ResourceId;
        var record = await RequireActiveResourceAsync(scope, organizationId, ResourceTypeNames.FormRecord, formRecordId, cancellationToken).ConfigureAwait(false);
        if (!graph.IsRecordOwner(actor.AuthorityUserId, formRecordId))
        {
            throw AuthorityException.Forbidden("a document's PIN protection is managed by the record owner");
        }

        humanGate.RequireStepUp(stepUpEvidence);
        var state = await scope.ReadOrganizationAsync(organizationId, cancellationToken).ConfigureAwait(false)
                    ?? throw AuthorityException.NotRegistered("organization is not registered");
        var head = await scope.FindContentHeadAsync(organizationId, formRecordId, lockForUpdate: false, cancellationToken).ConfigureAwait(false)
                   ?? throw new AuthorityException(AuthorityErrorCodes.NotFound, 404, false);
        if (head.ContentHeadPurgedOn is not null)
        {
            throw new AuthorityException(RetentionErrorCodes.RecordPurged, 410, false, "the record's content was purged");
        }

        await RecordChallenges.RecordChallengeGate.RequireUnlockedAsync(scope, state, actor, formRecordId, now, cancellationToken).ConfigureAwait(false);
        if (head.ContentHeadQuarantined)
        {
            throw AuthorityException.Quarantined("record content is quarantined");
        }

        var leaves = head.CurrentRecordManifestCommitId is { } commitId ? await scope.GetManifestLeavesAsync(commitId, cancellationToken).ConfigureAwait(false) : [];
        var identity = leaves.Any(l => l.ManifestItemKindCode == (byte)ManifestItemKind.Attachment && l.ManifestItemId == fileAttachmentId)
            ? (await scope.FindItemIdentitiesAsync([fileAttachmentId], cancellationToken).ConfigureAwait(false)).FirstOrDefault(i => i.OrganizationId == organizationId && i.FormRecordId == formRecordId)
            : null;
        if (identity is not { BoundFieldDefinitionId: { } fieldDefinitionId } || record.ParentResourceEntityId is not { } formDefinitionId)
        {
            throw new AuthorityException(AuthorityErrorCodes.NotFound, 404, false);
        }

        var level = (await ContentService.AttachmentLevelsAsync(scope, organizationId, [fileAttachmentId], cancellationToken).ConfigureAwait(false))[fileAttachmentId];
        if (level.RegistrationMissing)
        {
            throw new AuthorityException(DocumentSecurityErrorCodes.RegistrationMissing, 409, false, "the attachment has no document security registration and is not a legacy attachment");
        }

        if (string.Equals(level.DocumentSecurityLevel, DocumentSecurityLevels.Sealed, StringComparison.Ordinal))
        {
            throw new AuthorityException(DocumentPinErrorCodes.SealedImmutable, 409, false, "a Sealed document's security never changes");
        }

        var governing = await DocumentSecurityGoverningEntry.FindAsync(scope, organizationId, formDefinitionId, fieldDefinitionId, cancellationToken).ConfigureAwait(false);
        if (governing is null || !string.Equals(governing.Entry.FieldDataType, "File", StringComparison.Ordinal))
        {
            throw new AuthorityException(DocumentSecurityErrorCodes.FieldNotRegistered, 409, false, "the document's field is not a registered File field");
        }

        var (_, policy) = await DocumentSecurityGoverningEntry.ReadPolicyAsync(scope, organizationId, cancellationToken).ConfigureAwait(false);
        var effective = DocumentSecurityRules.Effective(governing.Entry.DocumentSecurity, policy, availability);
        var registration = (await scope.DocumentSecurity.GetRegistrationsAsync(organizationId, [fileAttachmentId], cancellationToken).ConfigureAwait(false)).SingleOrDefault();
        return new DocumentPinCommandTarget(formRecordId, fileAttachmentId, registration, level.DocumentSecurityLevel, effective);
    }

    /// <summary>The PIN rules, a proven K_pin, the creation quota (last of the refusals before hashing) and the verifier under the current key version.</summary>
    private static async Task<DocumentPinVerifierMaterial> NewVerifierAsync(IAuthorityScope scope, Guid organizationId, BoundActor actor, DocumentPinCrypto? crypto, string? pin, Guid lineage, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ContentService.RequireAcceptablePin(pin);
        var key = await DocumentPinKeys.FindProvenAsync(scope, organizationId, cancellationToken).ConfigureAwait(false);
        if (key is null || crypto is null)
        {
            throw DocumentPinCrypto.Unavailable();
        }

        await ContentService.RequirePinCreationQuotaAsync(scope, organizationId, actor.AuthorityUserId, now, cancellationToken).ConfigureAwait(false);
        return await crypto.CreateAsync(organizationId, lineage, pin!, key, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>A registration created by an owner command for an unregistered (pre-cut-over or legacy) Secured document; added by the service.</summary>
    private static DocumentSecurityRegistration NewCommandRegistration(Guid organizationId, DocumentPinCommandTarget target) => new()
    {
        DocumentSecurityRegistrationId = Guid.CreateVersion7(),
        OrganizationId = organizationId,
        FormRecordId = target.FormRecordId,
        FileAttachmentId = target.FileAttachmentId,
        DocumentSecurityLevel = DocumentSecurityLevels.Secured,
        RegistrationRevision = 1,
        RegisteredOnContentRevision = 0,
    };
}

/// <summary>
/// BL-DOCSEC-01 DS-2a: the verified, not yet applied, effect of one owner PIN command on a registration (applied by
/// <see cref="SecurityCommandService"/> in the command's transaction, after every check has passed).
/// </summary>
public sealed record DocumentPinPlanChange
{
    public required DocumentSecurityRegistration Registration { get; init; }

    public bool IsNew { get; init; }

    public string PreviousLevel { get; init; } = DocumentSecurityLevels.Secured;

    public long PreviousRegistrationRevision { get; init; }

    public long PreviousPinCredentialRevision { get; init; }

    public string? PreviousProtectionState { get; init; }

    public string Level { get; init; } = DocumentSecurityLevels.Secured;

    public string? ProtectionState { get; init; }

    public DocumentPinVerifierMaterial? Material { get; init; }

    public bool ClearMaterial { get; init; }

    public bool AdvanceCredential { get; init; }

    public long RegistrationRevision { get; init; }

    public long PinCredentialRevision { get; init; }

    public Guid? Lineage { get; init; }

    public Guid? ReadmittedAuthorityUserId { get; init; }

    public string RevocationReason { get; init; } = DocumentUnlockRevocationReasons.PinChanged;

    public IReadOnlyList<DocumentAccessUnlock> UnlocksToRevoke { get; init; } = [];

    /// <summary>Applies the change (the registration is added when new, with the command as its origin) and revokes the document's unlocks.</summary>
    public void Apply(IAuthorityScope scope, Guid securityCommandId, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(scope);
        var registration = Registration;
        if (IsNew)
        {
            registration.RegisteredBySecurityCommandId = securityCommandId;
            registration.RegistrationCreatedOn = now;
        }

        registration.DocumentSecurityLevel = Level;
        registration.PinProtectionStateName = ProtectionState;
        registration.RegistrationRevision = RegistrationRevision;
        registration.PinCredentialRevision = PinCredentialRevision;
        if (Lineage is { } lineage)
        {
            registration.PinProtectionLineageId = lineage;
        }

        if (Material is { } material)
        {
            DocumentPinMaterial.Apply(registration, material);
        }
        else if (ClearMaterial)
        {
            DocumentPinMaterial.Clear(registration);
        }

        registration.RegistrationModifiedOn = now;
        if (IsNew)
        {
            scope.DocumentSecurity.AddRegistration(registration);
        }

        foreach (var unlock in UnlocksToRevoke)
        {
            unlock.UnlockRevokedOn = now;
            unlock.UnlockRevocationReason = RevocationReason;
        }
    }
}
