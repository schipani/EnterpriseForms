using System.Security.Cryptography;
using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Common.Ports;
using AuthorizationAuthority.Application.Features.DocumentSecurity;
using AuthorizationAuthority.Application.Features.Journal;
using AuthorizationAuthority.Application.Features.SecurityCommands;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.Content;
using AuthorizationAuthority.Domain.Features.DocumentSecurity;
using AuthorizationAuthority.Domain.Features.Organizations;
using EnterpriseForms.Integrity;
using EnterpriseForms.Integrity.Canonical;

namespace AuthorizationAuthority.Application.Features.Content;

/// <summary>
/// BL-DOCSEC-01 DS-1: document-security intents (§11.1), the Commit rules (§11.2 rules 1, 2, 3 and 6; the rule 5 hook only), the one
/// content-release decision (§5.5) and the attachment level in the verified projection. In DS-1 only Secured is available: Protected and
/// Sealed are refused wherever they are requested, and a Protected document can never exist. Every check fails closed; no path here signs
/// anything, and every state change is journalled in the transaction that makes it.
/// </summary>
public sealed partial class ContentService
{
    /// <summary>An interactive intent's session lifetime; the backstop abandons an intent still Open <see cref="IntentBackstopGrace"/> after it.</summary>
    public static readonly TimeSpan IntentSessionLifetime = TimeSpan.FromHours(24);

    /// <summary>§11.1: Open intents are abandoned by the Authority 48 hours after their session lifetime.</summary>
    public static readonly TimeSpan IntentBackstopGrace = TimeSpan.FromHours(48);

    /// <summary>The largest declared document size an intent accepts (PB-09: 2 GB controlled uploads).</summary>
    public const long MaximumDeclaredContentSizeBytes = 2L * 1024 * 1024 * 1024;

    /// <summary>Operation abort reasons of the document-security Commit rules.</summary>
    public const string DocumentSecurityAbortReason = "DOCUMENT_SECURITY_INVALID_AT_COMMIT";

    public const string IntentRegisteredEvent = "DocumentAttachmentIntentRegistered";
    public const string IntentContentBoundEvent = "DocumentAttachmentIntentContentBound";
    public const string IntentAbandonedEvent = "DocumentAttachmentIntentAbandoned";
    public const string RegistrationMissingEvent = "DocumentSecurityRegistrationMissing";

    /// <summary>The closure reason the backstop records.</summary>
    public const string IntentExpiredReason = "INTENT_EXPIRED";

    // The deployment's availability (DS-2a: Protected where the host offers it, Sealed never). Unit tests and tools without a host get Secured only.
    private DocumentSecurityAvailability DeploymentAvailability => documentSecurityAvailability ?? DocumentSecurityAvailability.SecuredOnly;

    /// <summary>The deployment's availability for one organization: Protected only once the organization's K_pin is proven (§5.9.1, §9.4).</summary>
    private Task<DocumentSecurityAvailability> OrganizationAvailabilityAsync(IAuthorityScope scope, Guid organizationId, CancellationToken cancellationToken) =>
        DocumentPinKeys.AvailabilityAsync(scope, organizationId, DeploymentAvailability, cancellationToken);

    /// <summary>
    /// One element of the optional <c>document_security_intents_consumed</c> array of a <c>ContentHeadCommitted</c> body. DS-2a: a Protected
    /// registration created by the commit carries its <c>document_protection_established</c> body (the verifier material, never the PIN), so the
    /// content stream alone rebuilds it (one journal entry per content revision; non-advancing for authorization).
    /// </summary>
    internal sealed record DocumentSecurityCheckpointEntry(Guid DocumentAttachmentIntentId, Guid FileAttachmentId, string IntentKindName, string DocumentSecurityLevel, bool RegistrationCreated, long? RegistrationRevision,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] object? DocumentProtectionEstablished = null);

    /// <summary>The verified, not yet applied, effect of the Commit rules (applied only after every abort check of the commit passed).</summary>
    private sealed record DocumentSecurityCommitPlan(IReadOnlyList<(DocumentAttachmentIntent Intent, bool CreateRegistration, string Level)> Consumed)
    {
        public static readonly DocumentSecurityCommitPlan Empty = new([]);
    }

    // ------------------------------------------------------------------------------------------------------------------------------
    // Intents (§11.1)
    // ------------------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Registers an intent for a new document, a replacement, a C16 restore or an import. The Authority allocates the attachment id (UUID v7)
    /// for a new attachment, checks Edit (record owner) or share-Replace authorization, the record challenge, that no publication of the
    /// form is pending, and the level against effective settings derived from its own registered field entry and policy. Not idempotent: a
    /// retry registers another intent and an orphan is abandoned by the backstop.
    /// </summary>
    public async Task<DocumentAttachmentIntentResult> RegisterDocumentIntentAsync(VerifiedActor actor, RegisterDocumentIntentRequest request, Guid correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(request);
        ValidateIntentRequestShape(request);
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var state = await scope.LockOrganizationAsync(request.OrganizationId, cancellationToken).ConfigureAwait(false)
                    ?? throw AuthorityException.NotRegistered("organization is not registered");
        OrganizationOffboarding.OrganizationWriteFence.Require(state);
        var bound = await ActorResolver.BindAsync(scope, state.OrganizationId, actor, cancellationToken).ConfigureAwait(false);
        OrganizationGate.RequireOpen(await OrganizationGate.EvaluateAsync(scope, state, cancellationToken).ConfigureAwait(false));
        var now = clock.GetUtcNow();

        var resource = await scope.FindResourceAsync(state.OrganizationId, ResourceTypeNames.FormRecord, request.FormRecordId, cancellationToken).ConfigureAwait(false);
        RequireNotAbandoned(resource);
        if (resource is null || resource.ResourceLifecycleState != ResourceLifecycleStates.Active || resource.ParentResourceEntityId is not { } formDefinitionId)
        {
            throw new AuthorityException(AuthorityErrorCodes.NotFound, 404, false);
        }

        var head = await scope.FindContentHeadAsync(state.OrganizationId, request.FormRecordId, lockForUpdate: false, cancellationToken).ConfigureAwait(false)
                   ?? throw new AuthorityException(AuthorityErrorCodes.NotFound, 404, false);
        var currentLeaves = head.CurrentRecordManifestCommitId is { } commitId ? await scope.GetManifestLeavesAsync(commitId, cancellationToken).ConfigureAwait(false) : [];

        // Authorization first (concealment-safe): the record owner, or for a replacement exactly one owner-granted replace share.
        var graph = new DesiredStateGraph(await scope.GetActiveEdgesAsync(state.OrganizationId, cancellationToken).ConfigureAwait(false));
        if (!graph.IsRecordOwner(bound.AuthorityUserId, request.FormRecordId))
        {
            var replaceable = request.IntentKind == DocumentIntentKinds.Replacement && contributorWrites.Enabled && request.ReplacesFileAttachmentId is { } replaced
                ? (await ShareDocumentReadability.ReplaceableAsync(scope, state.OrganizationId, request.FormRecordId, bound.AuthorityUserId, now, currentLeaves, cancellationToken).ConfigureAwait(false)).GetValueOrDefault(replaced)
                : null;
            if (replaceable is not { Count: 1 })
            {
                throw new AuthorityException(AuthorityErrorCodes.NotFound, 404, false);
            }
        }

        if (head.ContentHeadPurgedOn is not null)
        {
            RequireNotPurged(head);
        }

        await RecordChallenges.RecordChallengeGate.RequireUnlockedAsync(scope, state, bound, request.FormRecordId, now, cancellationToken).ConfigureAwait(false);
        if (head.ContentHeadQuarantined)
        {
            throw AuthorityException.Quarantined("record content is quarantined");
        }

        if (await scope.FindPendingFormVersionPublicationAsync(state.OrganizationId, formDefinitionId, cancellationToken).ConfigureAwait(false) is not null)
        {
            throw new AuthorityException(AuthorityErrorCodes.FormPublicationPending, 409, true, "a publication of this form is pending; register the document after it resolves");
        }

        var governing = await DocumentSecurityGoverningEntry.FindAsync(scope, state.OrganizationId, formDefinitionId, request.FieldDefinitionId, cancellationToken).ConfigureAwait(false);
        if (governing is null || !string.Equals(governing.Entry.FieldDataType, "File", StringComparison.Ordinal))
        {
            throw new AuthorityException(DocumentSecurityErrorCodes.FieldNotRegistered, 422, false, "the field is not a File field of a registered publication of the record's form");
        }

        var (policyRow, policy) = await DocumentSecurityGoverningEntry.ReadPolicyAsync(scope, state.OrganizationId, cancellationToken).ConfigureAwait(false);
        var availability = await OrganizationAvailabilityAsync(scope, state.OrganizationId, cancellationToken).ConfigureAwait(false);
        var effective = DocumentSecurityRules.Effective(governing.Entry.DocumentSecurity, policy, availability);
        if (request.RequestedDocumentSecurityLevel is { } requested && DocumentSecurityLevels.IsKnown(requested) && !availability.IsAvailable(requested))
        {
            throw new AuthorityException(DocumentSecurityErrorCodes.LevelUnavailable, 422, false, $"{requested} documents are not available");
        }

        var intent = new DocumentAttachmentIntent
        {
            DocumentAttachmentIntentId = Guid.CreateVersion7(),
            OrganizationId = state.OrganizationId,
            FormRecordId = request.FormRecordId,
            FormDefinitionId = formDefinitionId,
            FieldDefinitionId = request.FieldDefinitionId,
            IntentKindName = request.IntentKind,
            UploadSessionReference = request.UploadSessionReference,
            IntentCreatorUserId = bound.AuthorityUserId,
            DeclaredContentSizeBytes = request.DeclaredContentSizeBytes,
            IntentStateName = DocumentIntentStateNames.Open,
            IntentAuthorizationRevision = state.AuthorizationRevision,
            IntentCreatedOn = now,
            IntentExpiresOn = now.Add(IntentSessionLifetime),
        };
        string? token = null;
        switch (request.IntentKind)
        {
            case DocumentIntentKinds.NewDocument:
                intent.FileAttachmentId = Guid.CreateVersion7();
                intent.IntendedDocumentSecurityLevel = DocumentSecurityRules.RequireNewDocumentLevel(request.RequestedDocumentSecurityLevel, effective, availability);
                break;
            case DocumentIntentKinds.Replacement:
            {
                var (target, acceptedVersion) = await RequireCurrentAttachmentAsync(scope, state.OrganizationId, request.FormRecordId, request.FieldDefinitionId, request.ReplacesFileAttachmentId!.Value, currentLeaves,
                    request.CurrentAttachmentRow, cancellationToken).ConfigureAwait(false);
                intent.FileAttachmentId = target.ManifestItemId;
                intent.ReplacedAttachmentVersionNumber = acceptedVersion;
                var current = await RequireResolvedLevelAsync(scope, state.OrganizationId, target.ManifestItemId, cancellationToken).ConfigureAwait(false);
                intent.IntendedDocumentSecurityLevel = DocumentSecurityRules.RequireExistingDocumentLevel(current, request.RequestedDocumentSecurityLevel, effective, availability);
                break;
            }

            case DocumentIntentKinds.Restore:
            {
                var source = request.RestoreSource!;
                var (sourceSha256, sourceSize) = await VerifyRestoreSourceAsync(scope, state.OrganizationId, request.FormRecordId, request.FieldDefinitionId, source, cancellationToken).ConfigureAwait(false);
                if (sourceSize != request.DeclaredContentSizeBytes)
                {
                    throw new AuthorityException(DocumentSecurityErrorCodes.RestoreSourceUnverified, 422, false, "the declared size is not the restore source's size");
                }

                intent.RestoreSourceFileAttachmentId = source.SourceFileAttachmentId;
                intent.RestoreSourceAttachmentVersionNumber = source.SourceAttachmentVersionNumber;
                intent.BoundContentSha256 = sourceSha256;
                var sourceLevel = await RequireResolvedLevelAsync(scope, state.OrganizationId, source.SourceFileAttachmentId, cancellationToken).ConfigureAwait(false);
                if (request.RestoreIntoNewAttachment)
                {
                    // ContentItemIdentityRules I-2: a removed attachment id never returns, so a restored deleted document gets a new id.
                    intent.FileAttachmentId = Guid.CreateVersion7();
                }
                else
                {
                    var (target, acceptedVersion) = await RequireCurrentAttachmentAsync(scope, state.OrganizationId, request.FormRecordId, request.FieldDefinitionId, source.SourceFileAttachmentId, currentLeaves,
                        request.CurrentAttachmentRow, cancellationToken).ConfigureAwait(false);
                    intent.FileAttachmentId = target.ManifestItemId;
                    intent.ReplacedAttachmentVersionNumber = acceptedVersion;
                    sourceLevel = await RequireResolvedLevelAsync(scope, state.OrganizationId, target.ManifestItemId, cancellationToken).ConfigureAwait(false);
                }

                intent.IntendedDocumentSecurityLevel = DocumentSecurityRules.RequireExistingDocumentLevel(sourceLevel, request.RequestedDocumentSecurityLevel, effective, availability);
                break;
            }

            case DocumentIntentKinds.Import when request.ReplacesFileAttachmentId is { } importedAttachment:
            {
                // A later version of an imported attachment: bound to its current accepted version (verified, as a replacement) and to the
                // import evidence the Authority holds (the version before it was produced by this import; the approved manifest lists the next).
                var (target, acceptedVersion) = await RequireCurrentAttachmentAsync(scope, state.OrganizationId, request.FormRecordId, request.FieldDefinitionId, importedAttachment, currentLeaves,
                    request.CurrentAttachmentRow, cancellationToken).ConfigureAwait(false);
                var (manifestDigest, contentSha256, ordinal, basis) = await VerifyImportBindingAsync(scope, state.OrganizationId, request, bound.AuthorityUserId, now,
                    new ImportedVersion(importedAttachment, acceptedVersion, DocumentSecurityGoverningEntry.EnforcementActive(policyRow)), cancellationToken).ConfigureAwait(false);
                intent.FileAttachmentId = target.ManifestItemId;
                intent.ReplacedAttachmentVersionNumber = acceptedVersion;
                intent.ImportAuthorizationId = request.ImportBinding!.ImportAuthorizationId;
                intent.ImportManifestDigest = manifestDigest;
                intent.ImportAttachmentOrdinal = ordinal;
                intent.ImportBindingBasisName = basis;
                intent.BoundContentSha256 = contentSha256;
                var current = await RequireResolvedLevelAsync(scope, state.OrganizationId, target.ManifestItemId, cancellationToken).ConfigureAwait(false);
                intent.IntendedDocumentSecurityLevel = DocumentSecurityRules.RequireExistingDocumentLevel(current, request.RequestedDocumentSecurityLevel, effective, availability);
                break;
            }

            case DocumentIntentKinds.Import:
            {
                var (manifestDigest, contentSha256, ordinal, _) = await VerifyImportBindingAsync(scope, state.OrganizationId, request, bound.AuthorityUserId, now, null, cancellationToken).ConfigureAwait(false);
                intent.FileAttachmentId = Guid.CreateVersion7();
                intent.ImportAuthorizationId = request.ImportBinding!.ImportAuthorizationId;
                intent.ImportManifestDigest = manifestDigest;
                intent.ImportAttachmentOrdinal = ordinal;
                intent.BoundContentSha256 = contentSha256;
                intent.IntendedDocumentSecurityLevel = DocumentSecurityRules.RequireNewDocumentLevel(request.RequestedDocumentSecurityLevel, effective, availability);
                break;
            }

            default:
                throw new AuthorityException(DocumentSecurityErrorCodes.IntentInvalid, 422, false, "unknown intent kind");
        }

        // BL-DOCSEC-01 DS-2a: the PIN rules of the intent (a new Protected document's verifier, the unlock of a Protected document, a restore copy).
        await ApplyIntentPinRulesAsync(scope, state, actor, bound, graph, intent, request, now, cancellationToken).ConfigureAwait(false);

        if (request.IntentKind is DocumentIntentKinds.NewDocument or DocumentIntentKinds.Replacement)
        {
            var tokenBytes = RandomNumberGenerator.GetBytes(32);
            token = Convert.ToBase64String(tokenBytes);
            intent.IntentTokenDigest = SHA256.HashData(tokenBytes);
            CryptographicOperations.ZeroMemory(tokenBytes);
        }

        scope.DocumentSecurity.AddIntent(intent);
        // Complete body (§5.8): every intent column needed to rebuild it, never the token (its digest only).
        AuditJournal.Append(scope, state, IntentRegisteredEvent, IntentBody(intent, correlationId), clock);
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new DocumentAttachmentIntentResult(intent.DocumentAttachmentIntentId, intent.FileAttachmentId, intent.IntentKindName, intent.IntendedDocumentSecurityLevel, token,
            intent.BoundContentSha256 is not null, intent.ReplacedAttachmentVersionNumber, intent.IntentExpiresOn, state.AuthorizationRevision, effective);
    }

    /// <summary>Binds the SHA-256 of the uploaded bytes to an interactive intent, with the token from its registration (once; a repeat of the same digest is idempotent).</summary>
    public async Task<DocumentAttachmentIntentState> BindDocumentIntentContentAsync(VerifiedActor actor, BindDocumentIntentContentRequest request, Guid correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(request);
        var contentSha256 = ParseSha256(request.ContentSha256Hex, DocumentSecurityErrorCodes.IntentInvalid);
        byte[] token;
        try
        {
            token = Convert.FromBase64String(request.IntentTokenBase64 ?? string.Empty);
        }
        catch (FormatException)
        {
            throw new AuthorityException(DocumentSecurityErrorCodes.IntentTokenInvalid, 403, false, "the intent token is invalid");
        }

        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var state = await scope.LockOrganizationAsync(request.OrganizationId, cancellationToken).ConfigureAwait(false)
                    ?? throw AuthorityException.NotRegistered("organization is not registered");
        OrganizationOffboarding.OrganizationWriteFence.Require(state);
        var bound = await ActorResolver.BindAsync(scope, state.OrganizationId, actor, cancellationToken).ConfigureAwait(false);
        OrganizationGate.RequireOpen(await OrganizationGate.EvaluateAsync(scope, state, cancellationToken).ConfigureAwait(false));
        var intent = await FindOwnIntentAsync(scope, state.OrganizationId, request.DocumentAttachmentIntentId, bound, cancellationToken).ConfigureAwait(false);
        if (intent.IntentTokenDigest is not { Length: 32 } expected)
        {
            throw new AuthorityException(DocumentSecurityErrorCodes.IntentInvalid, 422, false, "restore and import intents are bound at registration");
        }

        var presented = SHA256.HashData(token);
        CryptographicOperations.ZeroMemory(token);
        if (!CryptographicOperations.FixedTimeEquals(presented, expected))
        {
            throw new AuthorityException(DocumentSecurityErrorCodes.IntentTokenInvalid, 403, false, "the intent token is invalid");
        }

        if (intent.IntentStateName != DocumentIntentStateNames.Open)
        {
            throw new AuthorityException(DocumentSecurityErrorCodes.IntentNotOpen, 409, false, $"the intent is {intent.IntentStateName}");
        }

        if (intent.BoundContentSha256 is { } already)
        {
            if (CryptographicOperations.FixedTimeEquals(already, contentSha256))
            {
                return ToState(intent);
            }

            throw new AuthorityException(DocumentSecurityErrorCodes.IntentAlreadyBound, 409, false, "the intent is already bound to other content");
        }

        if (intent.IntentExpiresOn <= clock.GetUtcNow())
        {
            throw new AuthorityException(DocumentSecurityErrorCodes.IntentNotOpen, 409, false, "the intent's session lifetime has ended");
        }

        intent.BoundContentSha256 = contentSha256;
        AuditJournal.Append(scope, state, IntentContentBoundEvent, new
        {
            document_attachment_intent_id = intent.DocumentAttachmentIntentId,
            form_record_id = intent.FormRecordId,
            file_attachment_id = intent.FileAttachmentId,
            bound_content_sha256_hex = Convert.ToHexStringLower(contentSha256),
            authority_user_id = bound.AuthorityUserId,
            correlation_id = correlationId,
        }, clock);
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        return ToState(intent);
    }

    /// <summary>Abandons an Open intent of the caller (idempotent for an already abandoned intent).</summary>
    public async Task<DocumentAttachmentIntentState> AbandonDocumentIntentAsync(VerifiedActor actor, AbandonDocumentIntentRequest request, Guid correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrEmpty(request.AbandonReasonCode) || request.AbandonReasonCode.Length > 60 || !request.AbandonReasonCode.All(c => c is (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '_'))
        {
            throw new AuthorityException(DocumentSecurityErrorCodes.IntentInvalid, 422, false, "abandon_reason_code must be 1..60 upper-case letters, digits or underscores");
        }

        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var state = await scope.LockOrganizationAsync(request.OrganizationId, cancellationToken).ConfigureAwait(false)
                    ?? throw AuthorityException.NotRegistered("organization is not registered");
        var bound = await ActorResolver.BindAsync(scope, state.OrganizationId, actor, cancellationToken).ConfigureAwait(false);
        var intent = await FindOwnIntentAsync(scope, state.OrganizationId, request.DocumentAttachmentIntentId, bound, cancellationToken).ConfigureAwait(false);
        if (intent.IntentStateName == DocumentIntentStateNames.Abandoned)
        {
            return ToState(intent);
        }

        if (intent.IntentStateName != DocumentIntentStateNames.Open)
        {
            throw new AuthorityException(DocumentSecurityErrorCodes.IntentNotOpen, 409, false, $"the intent is {intent.IntentStateName}");
        }

        CloseAbandoned(scope, state, intent, request.AbandonReasonCode, bound.AuthorityUserId, correlationId);
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        return ToState(intent);
    }

    /// <summary>
    /// The Authority's backstop (operator plane / scheduler): every intent still Open 48 hours after its session lifetime is abandoned with
    /// <see cref="IntentExpiredReason"/>, journalled per organization under its lock. At most <paramref name="limit"/> intents per call.
    /// </summary>
    public async Task<DocumentIntentBackstopResult> AbandonExpiredDocumentIntentsAsync(int limit, Guid correlationId, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        limit = Math.Clamp(limit, 1, 1000);
        List<(Guid OrganizationId, Guid IntentId)> candidates;
        await using (var read = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            candidates = [.. (await read.DocumentSecurity.GetOpenIntentsExpiredBeforeAsync(now - IntentBackstopGrace, limit, cancellationToken).ConfigureAwait(false))
                .Select(i => (i.OrganizationId, i.DocumentAttachmentIntentId))];
        }

        var abandoned = 0;
        foreach (var organization in candidates.GroupBy(c => c.OrganizationId))
        {
            await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
            var state = await scope.LockOrganizationAsync(organization.Key, cancellationToken).ConfigureAwait(false);
            if (state is null)
            {
                continue;
            }

            foreach (var (_, intentId) in organization)
            {
                var intent = await scope.DocumentSecurity.FindIntentAsync(organization.Key, intentId, cancellationToken).ConfigureAwait(false);
                // Re-read under the lock: an intent consumed or abandoned meanwhile is left alone.
                if (intent is { IntentStateName: DocumentIntentStateNames.Open } && intent.IntentExpiresOn < now - IntentBackstopGrace)
                {
                    CloseAbandoned(scope, state, intent, IntentExpiredReason, null, correlationId);
                    abandoned++;
                }
            }

            await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        }

        return new DocumentIntentBackstopResult(abandoned, now);
    }

    private void CloseAbandoned(IAuthorityScope scope, OrganizationAuthorizationState state, DocumentAttachmentIntent intent, string reasonCode, Guid? actorUserId, Guid correlationId)
    {
        intent.IntentStateName = DocumentIntentStateNames.Abandoned;
        intent.IntentClosedOn = clock.GetUtcNow();
        intent.IntentClosureReasonCode = reasonCode;
        PurgePendingPin(intent); // DS-2a: the pending verifier never outlives the open intent (same update as the closure).
        AuditJournal.Append(scope, state, IntentAbandonedEvent, new
        {
            document_attachment_intent_id = intent.DocumentAttachmentIntentId,
            form_record_id = intent.FormRecordId,
            file_attachment_id = intent.FileAttachmentId,
            intent_closure_reason_code = reasonCode,
            intent_closed_on = intent.IntentClosedOn,
            authority_user_id = actorUserId,
            correlation_id = correlationId,
        }, clock);
    }

    private static async Task<DocumentAttachmentIntent> FindOwnIntentAsync(IAuthorityScope scope, Guid organizationId, Guid intentId, BoundActor bound, CancellationToken cancellationToken)
    {
        var intent = await scope.DocumentSecurity.FindIntentAsync(organizationId, intentId, cancellationToken).ConfigureAwait(false);
        // Another user's intent is reported exactly like a missing one.
        if (intent is null || intent.IntentCreatorUserId != bound.AuthorityUserId)
        {
            throw new AuthorityException(DocumentSecurityErrorCodes.IntentNotFound, 404, false);
        }

        return intent;
    }

    private static DocumentAttachmentIntentState ToState(DocumentAttachmentIntent intent) =>
        new(intent.DocumentAttachmentIntentId, intent.FileAttachmentId, intent.IntentStateName, intent.BoundContentSha256 is not null, intent.IntentExpiresOn);

    private static object IntentBody(DocumentAttachmentIntent intent, Guid correlationId) => new
    {
        document_attachment_intent_id = intent.DocumentAttachmentIntentId,
        form_record_id = intent.FormRecordId,
        form_definition_id = intent.FormDefinitionId,
        field_definition_id = intent.FieldDefinitionId,
        file_attachment_id = intent.FileAttachmentId,
        intent_kind_name = intent.IntentKindName,
        upload_session_reference = intent.UploadSessionReference,
        intended_document_security_level = intent.IntendedDocumentSecurityLevel,
        intent_creator_user_id = intent.IntentCreatorUserId,
        declared_content_size_bytes = intent.DeclaredContentSizeBytes,
        intent_token_digest_hex = intent.IntentTokenDigest is null ? null : Convert.ToHexStringLower(intent.IntentTokenDigest),
        bound_content_sha256_hex = intent.BoundContentSha256 is null ? null : Convert.ToHexStringLower(intent.BoundContentSha256),
        replaced_attachment_version_number = intent.ReplacedAttachmentVersionNumber,
        restore_source_file_attachment_id = intent.RestoreSourceFileAttachmentId,
        restore_source_attachment_version_number = intent.RestoreSourceAttachmentVersionNumber,
        import_authorization_id = intent.ImportAuthorizationId,
        import_manifest_digest_hex = intent.ImportManifestDigest is null ? null : Convert.ToHexStringLower(intent.ImportManifestDigest),
        import_attachment_ordinal = intent.ImportAttachmentOrdinal,
        import_binding_basis_name = intent.ImportBindingBasisName,
        intent_authorization_revision = intent.IntentAuthorizationRevision,
        // DS-2a: the pending protection's identity (never the verifier: it is journalled when Commit establishes the protection).
        pending_pin_protection_lineage_id = intent.PendingPinProtectionLineageId,
        pending_pin_protection_key_version = intent.PendingPinProtectionKeyVersion,
        pending_pin_credential_revision = intent.PendingPinCredentialRevision,
        bound_pin_credential_revision = intent.BoundPinCredentialRevision,
        intent_created_on = intent.IntentCreatedOn,
        intent_expires_on = intent.IntentExpiresOn,
        correlation_id = correlationId,
    };

    private static void ValidateIntentRequestShape(RegisterDocumentIntentRequest request)
    {
        static AuthorityException Invalid(string detail) => new(DocumentSecurityErrorCodes.IntentInvalid, 422, false, detail);
        if (!DocumentIntentKinds.All.Contains(request.IntentKind))
        {
            throw Invalid("intent_kind is unknown");
        }

        if (request.DeclaredContentSizeBytes is <= 0 or > MaximumDeclaredContentSizeBytes)
        {
            throw Invalid("declared_content_size_bytes must be 1..2147483648");
        }

        if (string.IsNullOrWhiteSpace(request.UploadSessionReference) || request.UploadSessionReference.Length > 200)
        {
            throw Invalid("upload_session_reference must be 1..200 characters");
        }

        if (request.FieldDefinitionId == Guid.Empty || request.FormRecordId == Guid.Empty)
        {
            throw Invalid("form_record_id and field_definition_id are required");
        }

        var shapeValid = request.IntentKind switch
        {
            DocumentIntentKinds.NewDocument => request.ReplacesFileAttachmentId is null && request.RestoreSource is null && request.ImportBinding is null && !request.RestoreIntoNewAttachment && request.CurrentAttachmentRow is null,
            DocumentIntentKinds.Replacement => request.ReplacesFileAttachmentId is { } r && r != Guid.Empty && request.RestoreSource is null && request.ImportBinding is null && !request.RestoreIntoNewAttachment,
            DocumentIntentKinds.Restore => request.RestoreSource is { SourceAttachmentVersionNumber: >= 1 } s && s.SourceFileAttachmentId != Guid.Empty && request.ReplacesFileAttachmentId is null && request.ImportBinding is null
                                           && !(request.RestoreIntoNewAttachment && request.CurrentAttachmentRow is not null),
            // A later version of an imported attachment names the attachment it replaces; a first version never carries a current row. Every
            // import names its approved manifest document (C-253 N-2).
            DocumentIntentKinds.Import => request.ImportBinding is { AttachmentOrdinal: >= 0 } b && b.ImportAuthorizationId != Guid.Empty && request.ReplacesFileAttachmentId != Guid.Empty && request.RestoreSource is null && !request.RestoreIntoNewAttachment
                                          && (request.ReplacesFileAttachmentId is not null || request.CurrentAttachmentRow is null),
            _ => false,
        };
        if (!shapeValid)
        {
            throw Invalid($"the request does not have the shape of a {request.IntentKind} intent");
        }
    }

    /// <summary>
    /// The current accepted leaf of an attachment of the record and field (the field from the Authority's identity binding) and its accepted
    /// version number. The version is the leaf's own evidence; for a leaf accepted before C10 WP8 (no version evidence) it is read from the
    /// presented current row, which must be byte-for-byte that accepted leaf (<see cref="VerifyCurrentAttachmentRow"/>). Without either,
    /// the intent is refused: an unverified business version is never trusted. A presented row is verified whenever it is sent.
    /// </summary>
    private static async Task<(RecordManifestLeaf Leaf, int AcceptedVersion)> RequireCurrentAttachmentAsync(IAuthorityScope scope, Guid organizationId, Guid formRecordId, Guid fieldDefinitionId, Guid fileAttachmentId,
        IReadOnlyList<RecordManifestLeaf> currentLeaves, DocumentCurrentAttachmentRow? presented, CancellationToken cancellationToken)
    {
        var leaf = currentLeaves.FirstOrDefault(l => l.ManifestItemKindCode == (byte)ManifestItemKind.Attachment && l.ManifestItemId == fileAttachmentId);
        var identity = leaf is null ? null : (await scope.FindItemIdentitiesAsync([fileAttachmentId], cancellationToken).ConfigureAwait(false)).FirstOrDefault(i => i.OrganizationId == organizationId && i.FormRecordId == formRecordId);
        if (leaf is null || identity is null || identity.BoundFieldDefinitionId != fieldDefinitionId)
        {
            throw new AuthorityException(DocumentSecurityErrorCodes.IntentInvalid, 422, false, "the attachment is not a current document of this record and field");
        }

        int? verified = presented is null ? null : VerifyCurrentAttachmentRow(presented, leaf, organizationId, formRecordId, fieldDefinitionId, fileAttachmentId);
        if (leaf.AttachmentVersionNumber is { } own and >= 1)
        {
            return verified is { } read && read != own
                ? throw new AuthorityException(DocumentSecurityErrorCodes.IntentInvalid, 422, false, "the presented current row is not the attachment's accepted version")
                : (leaf, own);
        }

        // C10 WP8: a head accepted before version evidence existed. Its accepted version is the one the verified current row carries.
        return verified is { } version
            ? (leaf, version)
            : throw new AuthorityException(DocumentSecurityErrorCodes.IntentInvalid, 422, false, "the attachment's accepted version is not recorded; present its current verified row");
    }

    /// <summary>
    /// A presented current attachment row: canonical, of this organization, record, field and attachment, carrying a version number, and
    /// byte-for-byte the accepted leaf (its canonical payload digest and row signature, compared in fixed time). Returns its version number.
    /// </summary>
    private static int VerifyCurrentAttachmentRow(DocumentCurrentAttachmentRow presented, RecordManifestLeaf leaf, Guid organizationId, Guid formRecordId, Guid fieldDefinitionId, Guid fileAttachmentId)
    {
        static AuthorityException Unverified(string detail) => new(DocumentSecurityErrorCodes.IntentInvalid, 422, false, detail);
        byte[] bytes;
        byte[] signature;
        RowCanonicalDocument document;
        try
        {
            bytes = Convert.FromBase64String(presented.CanonicalBytesBase64 ?? string.Empty);
            signature = Convert.FromBase64String(presented.RowSignatureBase64 ?? string.Empty);
            document = RowCanonicalDecoder.Decode(bytes);
        }
        catch (Exception ex) when (ex is FormatException or IntegrityFormatException)
        {
            throw Unverified("the presented current attachment row is not canonical");
        }

        var digest = SHA256.HashData(bytes);
        if (!CryptographicOperations.FixedTimeEquals(digest, leaf.CanonicalPayloadDigest) || signature.Length != leaf.RowSignature.Length || !CryptographicOperations.FixedTimeEquals(signature, leaf.RowSignature))
        {
            throw Unverified("the presented current attachment row is not the accepted row");
        }

        var version = document.Column("version_number")?.AsInt32();
        if (document.Column("file_attachment_id")?.AsUuid() != fileAttachmentId
            || document.Column(ContentDeltaRules.RecordColumn)?.AsUuid() != formRecordId
            || document.Column(ContentDeltaRules.FieldColumn)?.AsUuid() != fieldDefinitionId
            || RowCanonicalHeader.Parse(bytes).OrganizationId != organizationId
            || version is not >= 1)
        {
            throw Unverified("the presented current attachment row is not a version of this record's field and attachment");
        }

        return version.Value;
    }

    /// <summary>
    /// An attachment's current level through the one resolver (<see cref="AttachmentLevelsAsync"/>): its registration; without one, Secured
    /// before the cut-over or for a legacy attachment. In Phase 2 an attachment that has neither a registration nor a place in the legacy set
    /// is refused with <c>DOCUMENT_SECURITY_REGISTRATION_MISSING</c>: no intent may build on it (fail closed, §4.3).
    /// </summary>
    private static async Task<string> RequireResolvedLevelAsync(IAuthorityScope scope, Guid organizationId, Guid fileAttachmentId, CancellationToken cancellationToken)
    {
        var level = (await AttachmentLevelsAsync(scope, organizationId, [fileAttachmentId], cancellationToken).ConfigureAwait(false))[fileAttachmentId];
        return level.RegistrationMissing ? throw RegistrationMissingError() : level.DocumentSecurityLevel;
    }

    private static AuthorityException RegistrationMissingError() =>
        new(DocumentSecurityErrorCodes.RegistrationMissing, 409, false, "the attachment has no document security registration and is not a legacy attachment; it is held for reconciliation");

    /// <summary>
    /// C16 restore source (§11.1): the presented row must be an accepted attachment leaf of this record (any accepted manifest commit, so a
    /// pre-C10 head verifies by its canonical digest and signature alike), of the same field, attachment and version. Returns the source's
    /// <c>plaintext_sha256</c> and size, which the intent binds.
    /// </summary>
    private static async Task<(byte[] PlaintextSha256, long PlaintextSize)> VerifyRestoreSourceAsync(IAuthorityScope scope, Guid organizationId, Guid formRecordId, Guid fieldDefinitionId, DocumentRestoreSource source, CancellationToken cancellationToken)
    {
        static AuthorityException Unverified(string detail) => new(DocumentSecurityErrorCodes.RestoreSourceUnverified, 422, false, detail);
        byte[] bytes;
        byte[] signature;
        RowCanonicalDocument document;
        try
        {
            bytes = Convert.FromBase64String(source.SourceCanonicalBytesBase64 ?? string.Empty);
            signature = Convert.FromBase64String(source.SourceRowSignatureBase64 ?? string.Empty);
            document = RowCanonicalDecoder.Decode(bytes);
        }
        catch (Exception ex) when (ex is FormatException or IntegrityFormatException)
        {
            throw Unverified("the restore source row is not canonical");
        }

        if (document.Column("file_attachment_id")?.AsUuid() != source.SourceFileAttachmentId
            || document.Column(ContentDeltaRules.RecordColumn)?.AsUuid() != formRecordId
            || document.Column(ContentDeltaRules.FieldColumn)?.AsUuid() != fieldDefinitionId
            || document.Column("version_number")?.AsInt32() != source.SourceAttachmentVersionNumber
            || RowCanonicalHeader.Parse(bytes).OrganizationId != organizationId)
        {
            throw Unverified("the restore source row is not the named version of this record's field");
        }

        var digest = SHA256.HashData(bytes);
        var found = false;
        long afterRevision = 0;
        while (!found)
        {
            var commits = await scope.GetManifestCommitsAsync(organizationId, formRecordId, afterRevision, 200, cancellationToken).ConfigureAwait(false);
            if (commits.Count == 0)
            {
                break;
            }

            foreach (var commit in commits)
            {
                var leaves = await scope.GetManifestLeavesAsync(commit.RecordManifestCommitId, cancellationToken).ConfigureAwait(false);
                if (leaves.Any(l => l.ManifestItemKindCode == (byte)ManifestItemKind.Attachment && l.ManifestItemId == source.SourceFileAttachmentId
                    && CryptographicOperations.FixedTimeEquals(l.CanonicalPayloadDigest, digest) && signature.Length == l.RowSignature.Length && CryptographicOperations.FixedTimeEquals(l.RowSignature, signature)))
                {
                    found = true;
                    break;
                }
            }

            afterRevision = commits.Max(c => c.CommittedContentRevision);
        }

        if (!found)
        {
            throw Unverified("the restore source row is not an accepted version of this record");
        }

        var sha = document.Column("plaintext_sha256")?.AsBytes()?.ToArray();
        var size = document.Column("plaintext_size_bytes")?.AsInt64();
        if (sha is not { Length: 32 } || size is not >= 0)
        {
            throw Unverified("the restore source row carries no content digest");
        }

        return (sha, size.Value);
    }

    /// <summary>A later imported version: the attachment, its verified accepted version N-1 and whether the organization is in Phase 2.</summary>
    private sealed record ImportedVersion(Guid FileAttachmentId, int AcceptedVersion, bool EnforcementActive);

    /// <summary>
    /// Import binding (§11.1): a live import authorization of this organization requested by the caller, under which this record was
    /// approved; <c>VerifiedManifestDigestHex</c> is the authorization's approved item-set digest; the binding names the approved manifest's
    /// document (<c>AttachmentOrdinal</c>, C-253 N-2) and that document's entry for this field lists exactly the bound content digest and the
    /// declared size: version 1 for a new attachment. A document of an import is held by one attachment: an ordinal already held by another
    /// attachment of this import, record and field (a consumed Import intent) is refused, and Commit checks it again.
    /// <para>For a later version (<paramref name="replaced"/>: the attachment and its verified accepted version N-1) the accepted version N-1
    /// must have been produced by a consumed import intent of the same authorization for the same document, and the document must list
    /// version N-1 with exactly that intent's bound digest and version N with the bound digest and declared size. A business-held digest alone
    /// never binds a later imported version.</para>
    /// <para>Phase 1 fallback (C-253 N-1, §4.3 "no upload stops"): an attachment whose earlier versions were committed by an import before
    /// DS-1 has no intent at all. Only while the organization's enforcement is not active, and only when no intent of any kind or state names
    /// the attachment, the later version is bound to the presented current row instead (verified byte-for-byte against the accepted leaf):
    /// the document must list version N-1 with that row's content digest and size, and version N with the bound digest and size. Never in
    /// Phase 2, and never once any intent exists for the attachment. The returned basis (null for a first version) is persisted on the intent:
    /// Commit refuses a <see cref="DocumentImportBindingBasisNames.Phase1Fallback"/> intent once enforcement is active.</para>
    /// </summary>
    private static async Task<(byte[] ManifestDigest, byte[] ContentSha256, int AttachmentOrdinal, string? BindingBasis)> VerifyImportBindingAsync(IAuthorityScope scope, Guid organizationId, RegisterDocumentIntentRequest request, Guid actorUserId,
        DateTimeOffset now, ImportedVersion? replaced, CancellationToken cancellationToken)
    {
        static AuthorityException Unverified(string detail) => new(DocumentSecurityErrorCodes.ImportBindingUnverified, 422, false, detail);
        var binding = request.ImportBinding!;
        var ordinal = binding.AttachmentOrdinal ?? throw Unverified("the import binding names no manifest document");
        var contentSha256 = ParseSha256(binding.ContentSha256Hex, DocumentSecurityErrorCodes.ImportBindingUnverified);
        var authorization = await scope.ImportAuthorizations.FindAsync(binding.ImportAuthorizationId, cancellationToken).ConfigureAwait(false);
        if (authorization is null || authorization.OrganizationId != organizationId || !Imports.ImportRules.IsLiveFor(authorization, actorUserId, now))
        {
            throw Unverified("the import authorization is not live for this actor");
        }

        if (!Imports.ImportRules.DigestMatches(authorization.ApprovedItemSetDigest, binding.VerifiedManifestDigestHex))
        {
            throw Unverified("the manifest digest is not the import's approved digest");
        }

        var item = (await scope.ImportAuthorizations.FindItemsByRecordAsync(organizationId, [request.FormRecordId], cancellationToken).ConfigureAwait(false))
            .SingleOrDefault(i => i.ImportAuthorizationId == authorization.ImportAuthorizationId);
        if (item is null)
        {
            throw Unverified("the record was not approved under this import");
        }

        // The named document's entries for this field only: another document's versions never bind (the reviewer's crossed chain).
        var entries = (System.Text.Json.JsonSerializer.Deserialize<List<ImportDocumentEntry>>(item.DocumentEntriesJson, CanonicalJson.Options) ?? [])
            .Where(e => e.FileFieldDefinitionId == request.FieldDefinitionId && e.AttachmentOrdinal == ordinal).ToList();
        var expectedHex = Convert.ToHexStringLower(contentSha256);
        bool Lists(ImportDocumentEntry e, int version) =>
            e.DocumentVersionNumber == version && string.Equals(e.ManifestSha256Hex, expectedHex, StringComparison.OrdinalIgnoreCase) && e.DocumentSizeBytes == request.DeclaredContentSizeBytes;

        // One attachment per document: the document is not held by another attachment of this import, record and field.
        var held = await scope.DocumentSecurity.GetConsumedImportIntentsAsync(organizationId, authorization.ImportAuthorizationId, request.FormRecordId, cancellationToken).ConfigureAwait(false);
        if (held.Any(i => i.FieldDefinitionId == request.FieldDefinitionId && i.ImportAttachmentOrdinal == ordinal && i.FileAttachmentId != replaced?.FileAttachmentId))
        {
            throw Unverified("the approved import document is already held by another attachment");
        }

        if (replaced is not { } previous)
        {
            if (!entries.Any(e => Lists(e, 1)))
            {
                throw Unverified("the approved import lists no such first document version for this field");
            }

            return ([.. authorization.ApprovedItemSetDigest], contentSha256, ordinal, null);
        }

        bool ListsNext() => entries.Any(e => Lists(e, previous.AcceptedVersion + 1));

        // The accepted version N-1 was produced by this import: a consumed import intent of the same authorization for this attachment whose
        // produced version is N-1 (version numbers of one attachment are accepted once each), with the digest it was bound to.
        var producer = (await scope.DocumentSecurity.GetConsumedIntentsForAttachmentAsync(organizationId, previous.FileAttachmentId, cancellationToken).ConfigureAwait(false))
            .FirstOrDefault(i => i.IntentKindName == DocumentIntentKinds.Import && i.ImportAuthorizationId == authorization.ImportAuthorizationId && i.FormRecordId == request.FormRecordId
                && (i.ReplacedAttachmentVersionNumber ?? 0) + 1 == previous.AcceptedVersion && i.BoundContentSha256 is { Length: 32 });
        if (producer is null)
        {
            if (previous.EnforcementActive || await scope.DocumentSecurity.AnyIntentForAttachmentAsync(organizationId, previous.FileAttachmentId, cancellationToken).ConfigureAwait(false))
            {
                throw Unverified("the attachment's accepted version was not produced by this import");
            }

            // Phase 1 fallback: the presented current row (already verified to be the accepted leaf) carries version N-1's content digest.
            var (currentSha256, currentSize) = CurrentRowContent(request.CurrentAttachmentRow) ?? throw Unverified("the attachment's accepted version was not produced by this import");
            var currentHex = Convert.ToHexStringLower(currentSha256);
            if (!entries.Any(e => e.DocumentVersionNumber == previous.AcceptedVersion && string.Equals(e.ManifestSha256Hex, currentHex, StringComparison.OrdinalIgnoreCase) && e.DocumentSizeBytes == currentSize)
                || !ListsNext())
            {
                throw Unverified("the approved import lists no such next version of this document");
            }

            return ([.. authorization.ApprovedItemSetDigest], contentSha256, ordinal, DocumentImportBindingBasisNames.Phase1Fallback);
        }

        // Every version of one attachment names the same document (an intent registered before the ordinal existed binds none: fail closed).
        if (producer.ImportAttachmentOrdinal != ordinal)
        {
            throw Unverified("the attachment's accepted version belongs to another document of the import");
        }

        var producedHex = Convert.ToHexStringLower(producer.BoundContentSha256!);
        if (!entries.Any(e => e.DocumentVersionNumber == previous.AcceptedVersion && string.Equals(e.ManifestSha256Hex, producedHex, StringComparison.OrdinalIgnoreCase)) || !ListsNext())
        {
            throw Unverified("the approved import lists no such next version of this document");
        }

        return ([.. authorization.ApprovedItemSetDigest], contentSha256, ordinal, DocumentImportBindingBasisNames.ProducerChain);
    }

    /// <summary>
    /// The content digest and size a presented current attachment row carries. Only called after <see cref="RequireCurrentAttachmentAsync"/>
    /// verified the presented row byte-for-byte against the accepted leaf; null when no row was presented or it carries no digest.
    /// </summary>
    private static (byte[] Sha256, long Size)? CurrentRowContent(DocumentCurrentAttachmentRow? presented)
    {
        if (presented is null)
        {
            return null;
        }

        var document = RowCanonicalDecoder.Decode(Convert.FromBase64String(presented.CanonicalBytesBase64));
        var sha = document.Column("plaintext_sha256")?.AsBytes()?.ToArray();
        var size = document.Column("plaintext_size_bytes")?.AsInt64();
        return sha is { Length: 32 } && size is >= 0 ? (sha, size.Value) : null;
    }

    private static byte[] ParseSha256(string? hex, string errorCode)
    {
        if (hex is not { Length: 64 } || !hex.All(Uri.IsHexDigit))
        {
            throw new AuthorityException(errorCode, 422, false, "a SHA-256 digest must be 64 hexadecimal characters");
        }

        return Convert.FromHexString(hex);
    }

    // ------------------------------------------------------------------------------------------------------------------------------
    // Commit rules (§11.2)
    // ------------------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// The document-security rules at Commit, on the verified staged bytes. For every attachment version that is new in this operation (a
    /// new attachment, or a version above the accepted one):
    /// <list type="number">
    /// <item>Rule 1: an Open intent of this record names it; without one the version is refused once the organization is in Phase 2 (a
    /// changed version without an intent too: the re-key issuer does not exist yet), and accepted unregistered in Phase 1.</item>
    /// <item>Rule 2: the intent matches the staged row: field, replaced version, creator (the committing user), bound content digest and
    /// declared size.</item>
    /// <item>Rule 3: the staged scan verdict is Clean.</item>
    /// <item>Rule 6: no publication of the form is pending and the intent's level is still allowed by the governing entry and policy.</item>
    /// <item>Rule 5 (hook only): the level is taken from the intent; there is no level-change issuer in DS-1.</item>
    /// </list>
    /// Nothing is written here; the returned plan is applied after every other abort check of the commit.
    /// </summary>
    private async Task<DocumentSecurityCommitPlan> EvaluateDocumentSecurityAtCommitAsync(IAuthorityScope scope, Guid organizationId, Guid formRecordId, Guid? formDefinitionId, BoundActor bound,
        IReadOnlyList<(ManifestItemKind ItemKind, Guid ItemId, RowCanonicalDocument Document)> staged, Dictionary<Guid, int?> accepted, CancellationToken cancellationToken)
    {
        // `accepted`: every attachment of the current head with the accepted version the C10 version rule used for this commit (the leaf's
        // own evidence, or for a pre-C10 head the version Prepare observed in the verified snapshot); that rule has already passed.
        var produced = new List<(Guid FileAttachmentId, int? AcceptedVersion, RowCanonicalDocument Document)>();
        foreach (var (kind, itemId, document) in staged)
        {
            if (kind != ManifestItemKind.Attachment)
            {
                continue;
            }

            var version = document.Column("version_number")?.AsInt32();
            if (!accepted.TryGetValue(itemId, out var acceptedVersion))
            {
                produced.Add((itemId, null, document));
            }
            else if (version is { } v && (acceptedVersion is null || v > acceptedVersion))
            {
                produced.Add((itemId, acceptedVersion, document));
            }
        }

        if (produced.Count == 0)
        {
            return DocumentSecurityCommitPlan.Empty;
        }

        var (policyRow, policy) = await DocumentSecurityGoverningEntry.ReadPolicyAsync(scope, organizationId, cancellationToken).ConfigureAwait(false);
        var availability = await OrganizationAvailabilityAsync(scope, organizationId, cancellationToken).ConfigureAwait(false);
        var enforced = DocumentSecurityGoverningEntry.EnforcementActive(policyRow);
        var intents = (await scope.DocumentSecurity.GetOpenIntentsAsync(organizationId, produced.Select(p => p.FileAttachmentId).ToList(), cancellationToken).ConfigureAwait(false))
            .Where(i => i.FormRecordId == formRecordId).ToList();
        // The one level resolver (registration, legacy set, enforcement) for the attachments that already exist.
        var levels = await AttachmentLevelsAsync(scope, organizationId, [.. produced.Where(p => accepted.ContainsKey(p.FileAttachmentId)).Select(p => p.FileAttachmentId)], cancellationToken).ConfigureAwait(false);
        var registrations = (await scope.DocumentSecurity.GetRegistrationsAsync(organizationId, produced.Select(p => p.FileAttachmentId).ToList(), cancellationToken).ConfigureAwait(false))
            .ToDictionary(r => r.FileAttachmentId);
        var now = clock.GetUtcNow();
        var consumed = new List<(DocumentAttachmentIntent, bool, string)>();
        List<Domain.Features.FieldSearch.PublishedFormVersion>? registered = null;
        Dictionary<Guid, List<DocumentAttachmentIntent>>? importHolders = null;
        foreach (var (fileAttachmentId, acceptedVersion, document) in produced)
        {
            var isNew = acceptedVersion is null && !accepted.ContainsKey(fileAttachmentId);
            if (!isNew && levels.TryGetValue(fileAttachmentId, out var existingLevel) && existingLevel.RegistrationMissing)
            {
                // Phase 2: an existing attachment with neither a registration nor a place in the legacy set takes no new version (§4.3).
                throw RegistrationMissingError();
            }

            var candidates = intents.Where(i => i.FileAttachmentId == fileAttachmentId && (isNew ? i.ReplacedAttachmentVersionNumber is null : i.ReplacedAttachmentVersionNumber == acceptedVersion)).ToList();
            // Only the committing user's intents can be consumed (rule 2: the creator commits); an intent beyond its expiry plus the backstop
            // window is treated as abandoned even before the backstop has closed it.
            var mine = candidates.Where(i => i.IntentCreatorUserId == bound.AuthorityUserId).ToList();
            var mineLive = mine.Where(i => !PastBackstop(i, now)).ToList();
            if (mineLive.Count == 0)
            {
                if (mine.Count > 0)
                {
                    throw new AuthorityException(DocumentSecurityErrorCodes.IntentNotOpen, 409, false, "the attachment's Authority intent expired beyond its backstop window; register a new intent");
                }

                if (candidates.Any(i => !PastBackstop(i, now)))
                {
                    // Security-preserving: another user's upload of this document is in progress, so this commit may not change it.
                    throw new AuthorityException(DocumentSecurityErrorCodes.CommitIntentHeldByAnotherUser, 409, false,
                        "another user's upload of this document is in progress; commit again once it is committed or abandoned");
                }

                if (enforced)
                {
                    throw new AuthorityException(DocumentSecurityErrorCodes.CommitIntentMissing, 409, false,
                        isNew ? "a new attachment needs an Authority intent" : "a new attachment version needs an Authority intent");
                }

                continue; // Phase 1: a leaf without an intent is accepted, unregistered (Secured).
            }

            string? failure = null;
            DocumentAttachmentIntent? matched = null;
            foreach (var intent in mineLive)
            {
                failure = MatchIntent(intent, document, bound, acceptedVersion);
                if (failure is null)
                {
                    matched = intent;
                    break;
                }
            }

            if (matched is null)
            {
                throw new AuthorityException(failure == DocumentSecurityErrorCodes.CommitIntentUnbound || failure == DocumentSecurityErrorCodes.CommitScanVerdict ? failure : DocumentSecurityErrorCodes.CommitIntentMismatch, 409, false,
                    "the staged attachment version does not match its Authority intent");
            }

            // Rule 6: no pending publication, and the level still allowed by the governing entry and the current policy.
            if (formDefinitionId is not { } form || form != matched.FormDefinitionId)
            {
                throw new AuthorityException(DocumentSecurityErrorCodes.CommitIntentMismatch, 409, false, "the intent names another form");
            }

            if (await scope.FindPendingFormVersionPublicationAsync(organizationId, form, cancellationToken).ConfigureAwait(false) is not null)
            {
                throw new AuthorityException(AuthorityErrorCodes.FormPublicationPending, 409, true, "a publication of this form is pending");
            }

            registered ??= await scope.GetPublishedFormVersionsAsync(organizationId, form, cancellationToken).ConfigureAwait(false);
            var governing = DocumentSecurityGoverningEntry.Find(registered, matched.FieldDefinitionId);
            if (governing is null || !string.Equals(governing.Entry.FieldDataType, "File", StringComparison.Ordinal))
            {
                throw new AuthorityException(DocumentSecurityErrorCodes.FieldNotRegistered, 409, false, "the field is no longer a registered File field");
            }

            var effective = DocumentSecurityRules.Effective(governing.Entry.DocumentSecurity, policy, availability);
            var level = matched.IntendedDocumentSecurityLevel;
            if (matched.ReplacedAttachmentVersionNumber is null && matched.IntentKindName is DocumentIntentKinds.NewDocument or DocumentIntentKinds.Import)
            {
                DocumentSecurityRules.RequireNewDocumentLevel(level, effective, availability);
            }
            else
            {
                DocumentSecurityRules.RequireExistingDocumentLevel(level, null, effective, availability);
            }

            // Rule 5 (DS-2a): the PIN credential the intent was registered against is still the document's; a Protected new document or
            // restore copy carries its complete pending verifier.
            await RequirePinRuleAtCommitAsync(scope, organizationId, matched, isNew, registrations.GetValueOrDefault(fileAttachmentId), level, cancellationToken).ConfigureAwait(false);

            if (matched.IntentKindName == DocumentIntentKinds.Import)
            {
                // C-253 N-2, again at Commit (registration checked it; this commit holds the organization lock): an import document is held by
                // one attachment. An Import intent without a document ordinal (registered before it existed) is not consumed.
                if (matched.ImportAttachmentOrdinal is not { } ordinal || matched.ImportAuthorizationId is not { } importAuthorization)
                {
                    throw new AuthorityException(DocumentSecurityErrorCodes.CommitIntentMismatch, 409, false, "the import intent names no manifest document; register it again");
                }

                bool Holds(DocumentAttachmentIntent other) => other.ImportAuthorizationId == importAuthorization && other.FormRecordId == matched.FormRecordId
                    && other.FieldDefinitionId == matched.FieldDefinitionId && other.ImportAttachmentOrdinal == ordinal && other.FileAttachmentId != matched.FileAttachmentId;
                importHolders ??= [];
                if (!importHolders.TryGetValue(importAuthorization, out var holders))
                {
                    holders = await scope.DocumentSecurity.GetConsumedImportIntentsAsync(organizationId, importAuthorization, formRecordId, cancellationToken).ConfigureAwait(false);
                    importHolders[importAuthorization] = holders;
                }

                if (holders.Any(Holds) || consumed.Any(c => Holds(c.Item1)))
                {
                    throw new AuthorityException(DocumentSecurityErrorCodes.CommitIntentMismatch, 409, false, "the approved import document is already held by another attachment");
                }

                // C-253 AI review item 2 (§4.3: Phase 2 has no grandfathering path): once enforcement is active, a later imported version is
                // committed only when it is chain-bound, and the chain is read again here from the Authority's own consumed intents. A Phase 1
                // fallback intent, or one registered before its basis was recorded, is refused; the business registers it again (chain-bound or not at all).
                if (enforced && matched.ReplacedAttachmentVersionNumber is { } replacedVersion)
                {
                    var chainBound = string.Equals(matched.ImportBindingBasisName, DocumentImportBindingBasisNames.ProducerChain, StringComparison.Ordinal)
                        && (await scope.DocumentSecurity.GetConsumedIntentsForAttachmentAsync(organizationId, matched.FileAttachmentId, cancellationToken).ConfigureAwait(false))
                            .Any(i => i.IntentKindName == DocumentIntentKinds.Import && i.ImportAuthorizationId == importAuthorization && i.FormRecordId == matched.FormRecordId
                                && i.ImportAttachmentOrdinal == ordinal && (i.ReplacedAttachmentVersionNumber ?? 0) + 1 == replacedVersion);
                    if (!chainBound)
                    {
                        throw new AuthorityException(DocumentSecurityErrorCodes.ImportBindingUnverified, 409, false,
                            "the later imported version was not bound to this import's accepted version; document security enforcement is active");
                    }
                }
            }

            var createRegistration = isNew;
            if (isNew && registrations.ContainsKey(fileAttachmentId))
            {
                throw new AuthorityException(DocumentSecurityErrorCodes.CommitIntentMismatch, 409, false, "the attachment id is already registered");
            }

            if (!isNew && levels.TryGetValue(fileAttachmentId, out var resolved) && !string.Equals(resolved.DocumentSecurityLevel, level, StringComparison.Ordinal))
            {
                // A replacement keeps the registered level (the level changes only through the owner commands, which rule 5 above detects).
                throw new AuthorityException(DocumentSecurityErrorCodes.CommitIntentMismatch, 409, false, "the intent's level is not the document's registered level");
            }

            consumed.Add((matched, createRegistration, level));
            intents.Remove(matched);
        }

        return new DocumentSecurityCommitPlan(consumed);
    }

    /// <summary>
    /// Whether an intent is beyond its session lifetime plus the backstop window: Commit treats it as abandoned, consistently with
    /// <see cref="AbandonExpiredDocumentIntentsAsync"/> (which closes such intents when it runs).
    /// </summary>
    private static bool PastBackstop(DocumentAttachmentIntent intent, DateTimeOffset now) => intent.IntentExpiresOn + IntentBackstopGrace <= now;

    /// <summary>Rule 2 and rule 3 for one candidate intent; null when it matches.</summary>
    private static string? MatchIntent(DocumentAttachmentIntent intent, RowCanonicalDocument document, BoundActor bound, int? acceptedVersion)
    {
        if (intent.IntentCreatorUserId != bound.AuthorityUserId)
        {
            return DocumentSecurityErrorCodes.CommitIntentMismatch;
        }

        if (document.Column(ContentDeltaRules.FieldColumn)?.AsUuid() != intent.FieldDefinitionId || document.Column(ContentDeltaRules.RecordColumn)?.AsUuid() != intent.FormRecordId)
        {
            return DocumentSecurityErrorCodes.CommitIntentMismatch;
        }

        var version = document.Column("version_number")?.AsInt32();
        if (intent.ReplacedAttachmentVersionNumber is { } replaced ? version != replaced + 1 || acceptedVersion != replaced : acceptedVersion is not null)
        {
            return DocumentSecurityErrorCodes.CommitIntentMismatch;
        }

        // A new attachment of every intent kind starts at version 1 (a first import version is bound to its manifest's version 1 entry).
        if (intent.ReplacedAttachmentVersionNumber is null && version != 1)
        {
            return DocumentSecurityErrorCodes.CommitIntentMismatch;
        }

        if (intent.BoundContentSha256 is not { Length: 32 } boundDigest)
        {
            return DocumentSecurityErrorCodes.CommitIntentUnbound;
        }

        var staged = document.Column("plaintext_sha256")?.AsBytes();
        if (staged is not { Length: 32 } stagedDigest || !CryptographicOperations.FixedTimeEquals(stagedDigest.Span, boundDigest)
            || document.Column("plaintext_size_bytes")?.AsInt64() != intent.DeclaredContentSizeBytes)
        {
            return DocumentSecurityErrorCodes.CommitIntentMismatch;
        }

        if (!string.Equals(document.Column("scan_verdict")?.AsText(), "Clean", StringComparison.Ordinal))
        {
            return DocumentSecurityErrorCodes.CommitScanVerdict;
        }

        return null;
    }

    /// <summary>Applies a verified plan in the accepting transaction: registrations and consumed intents; returns the checkpoint body entries.</summary>
    private static List<DocumentSecurityCheckpointEntry>? ApplyDocumentSecurityPlan(IAuthorityScope scope, DocumentSecurityCommitPlan plan, Guid organizationId, Guid formRecordId, Guid operationId, long committedContentRevision, long authorizationRevision, DateTimeOffset now)
    {
        if (plan.Consumed.Count == 0)
        {
            return null;
        }

        var entries = new List<DocumentSecurityCheckpointEntry>(plan.Consumed.Count);
        foreach (var (intent, createRegistration, level) in plan.Consumed)
        {
            intent.IntentStateName = DocumentIntentStateNames.Consumed;
            intent.IntentClosedOn = now;
            intent.ConsumedByContentChangeOperationId = operationId;
            long? revision = null;
            object? established = null;
            if (createRegistration)
            {
                var registration = new DocumentSecurityRegistration
                {
                    DocumentSecurityRegistrationId = Guid.CreateVersion7(),
                    OrganizationId = organizationId,
                    FormRecordId = formRecordId,
                    FileAttachmentId = intent.FileAttachmentId,
                    DocumentSecurityLevel = level,
                    RegistrationRevision = 1,
                    RegisteredByContentChangeOperationId = operationId,
                    RegisteredOnContentRevision = committedContentRevision,
                    RegistrationCreatedOn = now,
                };
                if (level == DocumentSecurityLevels.Protected)
                {
                    // DS-2a (§5.2, §10.4): the protection the intent prepared becomes the registration's (a new lineage, or the restore source's).
                    established = EstablishProtection(registration, intent, authorizationRevision);
                }

                scope.DocumentSecurity.AddRegistration(registration);
                revision = registration.RegistrationRevision;
            }

            PurgePendingPin(intent); // the pending verifier is purged in the update that consumes the intent
            entries.Add(new DocumentSecurityCheckpointEntry(intent.DocumentAttachmentIntentId, intent.FileAttachmentId, intent.IntentKindName, level, createRegistration, revision, established));
        }

        return entries;
    }

    // ------------------------------------------------------------------------------------------------------------------------------
    // Levels, release decision, settings views (§5.5, §9.4)
    // ------------------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Each attachment's level: its registration; without one, Secured with revision 0 before the cut-over or for a legacy attachment;
    /// otherwise registration missing (reported as Sealed so a consumer that ignores the flag still releases nothing). Internal (DS-2a)
    /// so export publication re-verifies withheld and included documents through this one resolver.
    /// </summary>
    internal static async Task<Dictionary<Guid, AttachmentDocumentSecurity>> AttachmentLevelsAsync(IAuthorityScope scope, Guid organizationId, List<Guid> fileAttachmentIds, CancellationToken cancellationToken)
    {
        var result = new Dictionary<Guid, AttachmentDocumentSecurity>();
        if (fileAttachmentIds.Count == 0)
        {
            return result;
        }

        var registrations = (await scope.DocumentSecurity.GetRegistrationsAsync(organizationId, fileAttachmentIds, cancellationToken).ConfigureAwait(false)).ToDictionary(r => r.FileAttachmentId);
        var policyRow = await scope.DocumentSecurity.FindPolicyAsync(organizationId, cancellationToken).ConfigureAwait(false);
        var enforced = DocumentSecurityGoverningEntry.EnforcementActive(policyRow);
        var legacy = enforced ? await scope.DocumentSecurity.GetLegacyAttachmentIdsAsync(organizationId, fileAttachmentIds, cancellationToken).ConfigureAwait(false) : [];
        foreach (var id in fileAttachmentIds.Distinct())
        {
            result[id] = registrations.TryGetValue(id, out var registration)
                ? new AttachmentDocumentSecurity(id, registration.DocumentSecurityLevel, registration.RegistrationRevision)
                : !enforced || legacy.Contains(id)
                    ? new AttachmentDocumentSecurity(id, DocumentSecurityLevels.Secured, 0)
                    : new AttachmentDocumentSecurity(id, DocumentSecurityLevels.Sealed, 0, RegistrationMissing: true);
        }

        return result;
    }

    /// <summary>The verified projection's attachment levels: only for attachment items the caller is authorized to see.</summary>
    private static async Task<IReadOnlyList<AttachmentDocumentSecurity>?> ProjectionLevelsAsync(IAuthorityScope scope, Guid organizationId, IEnumerable<VerifiedProjectionItem> authorizedItems, CancellationToken cancellationToken)
    {
        var ids = authorizedItems.Where(i => i.ItemKind == ManifestItemKind.Attachment).Select(i => i.ItemId).Distinct().ToList();
        if (ids.Count == 0)
        {
            return null;
        }

        var levels = await AttachmentLevelsAsync(scope, organizationId, ids, cancellationToken).ConfigureAwait(false);
        return [.. ids.Order().Select(id => levels[id])];
    }

    /// <summary>
    /// The one content-release decision (§5.5). Order: (1) tenant and the caller's binding, and the caller's live session for a purpose that
    /// acts in one (<see cref="DocumentContentReleasePurposes.RequiresLiveSession"/>; otherwise the purpose's bound evidence, its export
    /// authorization); (2) the shared record gate of every verified read (<see cref="EvaluateRecordReadGateAsync"/>: permission, purged,
    /// record challenge, quarantine, accepted content, archive receipt); (3) the document's own permission (full read, or a live share
    /// binding allowing download of that version; a historic version needs full read), retention-disposed versions and, for export purposes,
    /// the export authorization; (4) the level. Permission failures are concealment-safe 404s; the gate's failures are its own typed errors;
    /// level outcomes are returned as refusals. Secured is released; Protected is refused with <c>DOCUMENT_PIN_REQUIRED</c> (withheld for
    /// export purposes); Sealed is refused. A post-cut-over attachment without a registration is refused with
    /// <c>DOCUMENT_SECURITY_REGISTRATION_MISSING</c> and a minimal security event.
    /// </summary>
    public async Task<DocumentContentReleaseDecision> AuthorizeDocumentContentReleaseAsync(VerifiedActor actor, AuthorizeDocumentContentReleaseRequest request, Guid correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(request);
        if (!DocumentContentReleasePurposes.All.Contains(request.ReleasePurpose))
        {
            throw AuthorityException.Invalid("release_purpose is unknown");
        }

        var exportPurpose = DocumentContentReleasePurposes.IsExportPurpose(request.ReleasePurpose);
        if (request.ReleasePurpose is DocumentContentReleasePurposes.ExportGeneration or DocumentContentReleasePurposes.ExportDownload or DocumentContentReleasePurposes.GovernancePackage && request.ExportAuthorizationId is null)
        {
            throw AuthorityException.Invalid("export_authorization_id is required for this purpose");
        }

        if (request.ReleasePurpose == DocumentContentReleasePurposes.ExportDownload && (request.RecordedDocumentSecurityLevel is null || request.RecordedRegistrationRevision is null))
        {
            throw AuthorityException.Invalid("an export download names the level and registration revision recorded in the export manifest");
        }

        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var state = await scope.LockOrganizationAsync(request.OrganizationId, cancellationToken).ConfigureAwait(false)
                    ?? throw AuthorityException.NotRegistered("organization is not registered");
        var bound = await ActorResolver.BindAsync(scope, state.OrganizationId, actor, cancellationToken).ConfigureAwait(false);
        OrganizationGate.RequireOpen(await OrganizationGate.EvaluateAsync(scope, state, cancellationToken).ConfigureAwait(false));
        var snapshot = await verifier.PinAsync(scope, state, organizationLocked: true, correlationId, cancellationToken).ConfigureAwait(false);

        // 1. Tenant (bound above) and the live session the purpose acts in (logout, expiry, idleness and revocation end it).
        if (DocumentContentReleasePurposes.RequiresLiveSession(request.ReleasePurpose)
            && await RecordChallenges.RecordChallengeGate.ResolveSessionAsync(scope, state.OrganizationId, bound, actor.DelegatedSessionDigestBase64, snapshot.DecisionInstant, cancellationToken).ConfigureAwait(false) is null)
        {
            throw new AuthorityException(DocumentSecurityErrorCodes.ReleaseSessionRequired, 401, false, "this release purpose needs the caller's live session");
        }

        // 2. The shared record gate (the same checks, in the same order, as every verified read; no parallel path).
        var gate = await EvaluateRecordReadGateAsync(scope, state, snapshot, bound, request.FormRecordId, RequestedAction.Read, null, cancellationToken).ConfigureAwait(false);
        var head = gate.Head;
        var fullRead = gate.FullRead;
        if (gate.FailureReasonCode == RetentionErrorCodes.RecordPurged)
        {
            RequireNotPurged(head);
        }

        if (gate.FailureReasonCode is not null)
        {
            throw new AuthorityException(AuthorityErrorCodes.NotFound, 404, false);
        }

        // 3. The document's own permission (as the verified projection), retention disposal and the export authorization.
        var currentLeaves = await scope.GetManifestLeavesAsync(head.CurrentRecordManifestCommitId!.Value, cancellationToken).ConfigureAwait(false);
        var leaf = currentLeaves.FirstOrDefault(l => l.ManifestItemKindCode == (byte)ManifestItemKind.Attachment && l.ManifestItemId == request.FileAttachmentId);
        var historic = request.AttachmentVersionNumber is { } wanted && (leaf is null || leaf.AttachmentVersionNumber != wanted);
        if (historic || leaf is null)
        {
            // A historic version (or a version of an attachment no longer current) needs full read permission now (as the projection).
            if (!fullRead || request.AttachmentVersionNumber is not { } version || !await HistoricAttachmentVersionExistsAsync(scope, state.OrganizationId, request.FormRecordId, request.FileAttachmentId, version, cancellationToken).ConfigureAwait(false))
            {
                throw new AuthorityException(AuthorityErrorCodes.NotFound, 404, false);
            }
        }
        else if (!fullRead)
        {
            var (_, downloadable) = await ShareDocumentReadability.EvaluateAsync(checks => verifier.CheckBulkAsync(snapshot, checks, cancellationToken), snapshot.DecisionInstant, scope, state.OrganizationId, request.FormRecordId, bound.AuthorityUserId, [leaf], cancellationToken).ConfigureAwait(false);
            if (!downloadable.Any(d => d.ItemId == request.FileAttachmentId))
            {
                throw new AuthorityException(AuthorityErrorCodes.NotFound, 404, false);
            }
        }

        // C16-AIR-02: a version whose ciphertext an approved retention purge disposed has nothing left to release.
        var releasedVersion = request.AttachmentVersionNumber ?? leaf?.AttachmentVersionNumber;
        if (releasedVersion is { } disposedCandidate
            && (await Retention.RetentionPurgeService.DisposedAttachmentVersionsAsync(scope, state.OrganizationId, request.FormRecordId, cancellationToken).ConfigureAwait(false))
                .Any(d => d.FileAttachmentId == request.FileAttachmentId && d.AttachmentVersionNumber == disposedCandidate))
        {
            throw new AuthorityException(DocumentSecurityErrorCodes.VersionDisposed, 410, false, "the document version's content was disposed by retention");
        }

        if (exportPurpose && request.ExportAuthorizationId is { } exportAuthorizationId)
        {
            await RequireExportAuthorizationAsync(scope, state.OrganizationId, exportAuthorizationId, bound.AuthorityUserId, request.FormRecordId, request.ReleasePurpose, cancellationToken).ConfigureAwait(false);
        }

        // 4. The level.
        var level = (await AttachmentLevelsAsync(scope, state.OrganizationId, [request.FileAttachmentId], cancellationToken).ConfigureAwait(false))[request.FileAttachmentId];
        DocumentContentReleaseDecision Decide(bool released, string? reason) =>
            new(released, reason, level.RegistrationMissing ? null : level.DocumentSecurityLevel, level.RegistrationMissing ? null : level.RegistrationRevision, state.AuthorizationRevision, head.CommittedContentRevision, correlationId,
                request.FormRecordId, request.FileAttachmentId, releasedVersion);

        if (level.RegistrationMissing)
        {
            AuditJournal.Append(scope, state, RegistrationMissingEvent, new
            {
                form_record_id = request.FormRecordId,
                file_attachment_id = request.FileAttachmentId,
                release_purpose = request.ReleasePurpose,
                authority_user_id = bound.AuthorityUserId,
                committed_content_revision = head.CommittedContentRevision,
                correlation_id = correlationId,
            }, clock);
            await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
            return Decide(false, DocumentSecurityErrorCodes.RegistrationMissing);
        }

        if (request.ReleasePurpose == DocumentContentReleasePurposes.ExportDownload
            && (!string.Equals(request.RecordedDocumentSecurityLevel, level.DocumentSecurityLevel, StringComparison.Ordinal) || request.RecordedRegistrationRevision != level.RegistrationRevision))
        {
            return Decide(false, DocumentSecurityErrorCodes.ExportDocumentSecurityChanged);
        }

        var decision = level.DocumentSecurityLevel switch
        {
            DocumentSecurityLevels.Secured => Decide(true, null),
            // DS-2a: export and governance purposes withhold Protected documents; an interactive download or stream recheck needs a valid
            // document unlock of the caller in this live session (§5.5, §5.10).
            DocumentSecurityLevels.Protected when exportPurpose => Decide(false, DocumentSecurityErrorCodes.WithheldFromExport),
            DocumentSecurityLevels.Protected => await HasValidDocumentUnlockAsync(scope, state, actor, bound, request.FileAttachmentId, snapshot.DecisionInstant, cancellationToken).ConfigureAwait(false)
                ? Decide(true, null)
                : Decide(false, DocumentSecurityErrorCodes.PinRequired),
            _ => Decide(false, DocumentSecurityErrorCodes.LevelUnavailable),
        };
        if (decision.Released)
        {
            // The decisive marker re-read before anything is released (as the verified projection).
            await verifier.CompleteAsync(snapshot, "document_content_release", cancellationToken).ConfigureAwait(false);
        }

        return decision;
    }

    private static async Task<bool> HistoricAttachmentVersionExistsAsync(IAuthorityScope scope, Guid organizationId, Guid formRecordId, Guid fileAttachmentId, int version, CancellationToken cancellationToken)
    {
        long afterRevision = 0;
        while (true)
        {
            var commits = await scope.GetManifestCommitsAsync(organizationId, formRecordId, afterRevision, 200, cancellationToken).ConfigureAwait(false);
            if (commits.Count == 0)
            {
                return false;
            }

            foreach (var commit in commits)
            {
                var leaves = await scope.GetManifestLeavesAsync(commit.RecordManifestCommitId, cancellationToken).ConfigureAwait(false);
                if (leaves.Any(l => l.ManifestItemKindCode == (byte)ManifestItemKind.Attachment && l.ManifestItemId == fileAttachmentId && l.AttachmentVersionNumber == version))
                {
                    return true;
                }
            }

            afterRevision = commits.Max(c => c.CommittedContentRevision);
        }
    }

    /// <summary>An export purpose's authorization: this organization's, requested by the caller, not revoked, and (once resolved) covering the record.</summary>
    private static async Task RequireExportAuthorizationAsync(IAuthorityScope scope, Guid organizationId, Guid exportAuthorizationId, Guid actorUserId, Guid formRecordId, string purpose, CancellationToken cancellationToken)
    {
        var authorization = await scope.Exports.FindAsync(exportAuthorizationId, cancellationToken).ConfigureAwait(false);
        if (authorization is null || authorization.OrganizationId != organizationId || authorization.RequestedByAuthorityUserId != actorUserId || authorization.AuthorizationRevokedOn is not null
            || (purpose == DocumentContentReleasePurposes.GovernancePackage && !authorization.IsGovernance))
        {
            throw new AuthorityException(AuthorityErrorCodes.NotFound, 404, false);
        }

        if (purpose != DocumentContentReleasePurposes.ExportCreation)
        {
            var records = System.Text.Json.JsonSerializer.Deserialize<List<ExportResolvedRecord>>(authorization.ResolvedRecordsJson, CanonicalJson.Options) ?? [];
            if (!records.Any(r => r.FormRecordId == formRecordId))
            {
                throw new AuthorityException(AuthorityErrorCodes.NotFound, 404, false);
            }
        }
    }

    /// <summary>The organization's Authority-held document security policy (Organization Owner).</summary>
    public async Task<DocumentSecurityPolicyView> GetDocumentSecurityPolicyAsync(VerifiedActor actor, Guid organizationId, CancellationToken cancellationToken)
    {
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var (state, _) = await RequireOrganizationOwnerAsync(scope, actor, organizationId, cancellationToken).ConfigureAwait(false);
        var (row, policy) = await DocumentSecurityGoverningEntry.ReadPolicyAsync(scope, organizationId, cancellationToken).ConfigureAwait(false);
        var availability = await OrganizationAvailabilityAsync(scope, organizationId, cancellationToken).ConfigureAwait(false);
        return new DocumentSecurityPolicyView(organizationId, policy.PermittedLevels, policy.MinimumLevel, row?.DocumentSecurityPolicyRevision ?? 0, row?.EnforcementPhaseName ?? DocumentSecurityEnforcementPhaseNames.IntentsRecorded,
            row?.EnforcementCutOverContentRevision, row?.EnforcementActivatedOn, [.. DocumentSecurityLevels.Ordered.Where(availability.IsAvailable)], row is null, state.AuthorizationRevision);
    }

    /// <summary>
    /// Impact preview of a proposed policy (Organization Owner), counts only: registered File fields whose effective settings would change,
    /// fields that would accept no new documents, and current documents below the proposed minimum. An invalid proposal is reported by code.
    /// </summary>
    public async Task<DocumentSecurityPolicyImpactPreview> PreviewDocumentSecurityPolicyImpactAsync(VerifiedActor actor, Guid organizationId, DocumentSecurityPolicyImpactRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        await RequireOrganizationOwnerAsync(scope, actor, organizationId, cancellationToken).ConfigureAwait(false);
        var (row, current) = await DocumentSecurityGoverningEntry.ReadPolicyAsync(scope, organizationId, cancellationToken).ConfigureAwait(false);
        var revision = row?.DocumentSecurityPolicyRevision ?? 0;
        var availability = await OrganizationAvailabilityAsync(scope, organizationId, cancellationToken).ConfigureAwait(false);
        DocumentSecurityOrganizationPolicy proposed;
        try
        {
            proposed = DocumentSecurityRules.ValidateProposedPolicy(request.PermittedDocumentSecurityLevels, request.MinimumDocumentSecurityLevel, availability);
        }
        catch (AuthorityException ex)
        {
            return new DocumentSecurityPolicyImpactPreview(0, 0, 0, revision, ex.ErrorCode);
        }

        int changed = 0, closed = 0;
        foreach (var latest in await scope.GetLatestPublishedFormVersionsAsync(organizationId, cancellationToken).ConfigureAwait(false))
        {
            var versions = await scope.GetPublishedFormVersionsAsync(organizationId, latest.FormDefinitionId, cancellationToken).ConfigureAwait(false);
            var fileFields = versions.SelectMany(v => FieldSearchRules.ReadManifest(v)).Where(e => string.Equals(e.FieldDataType, "File", StringComparison.Ordinal)).Select(e => e.FieldDefinitionId).Distinct();
            foreach (var fieldId in fileFields)
            {
                var entry = DocumentSecurityGoverningEntry.Find(versions, fieldId)!.Entry;
                var before = DocumentSecurityRules.Effective(entry.DocumentSecurity, current, availability);
                var after = DocumentSecurityRules.Effective(entry.DocumentSecurity, proposed, availability);
                if (!before.EffectivePermittedLevels.SequenceEqual(after.EffectivePermittedLevels) || before.EffectiveMinimumLevel != after.EffectiveMinimumLevel || before.EffectiveDefaultLevel != after.EffectiveDefaultLevel)
                {
                    changed++;
                }

                if (after.RefusalReasonCode is not null)
                {
                    closed++;
                }
            }
        }

        var attachments = await scope.DocumentSecurity.GetCurrentAttachmentLeavesAsync(organizationId, cancellationToken).ConfigureAwait(false);
        var registrations = (await scope.DocumentSecurity.GetOrganizationRegistrationsAsync(organizationId, cancellationToken).ConfigureAwait(false)).ToDictionary(r => r.FileAttachmentId, r => r.DocumentSecurityLevel);
        var minimumRank = DocumentSecurityLevels.Rank(proposed.MinimumLevel);
        var below = attachments.Select(a => a.FileAttachmentId).Distinct().Count(id => DocumentSecurityLevels.Rank(registrations.GetValueOrDefault(id, DocumentSecurityLevels.Secured)) < minimumRank);
        return new DocumentSecurityPolicyImpactPreview(changed, closed, below, revision, null);
    }

    /// <summary>A File field's governing entry and effective settings (any bound member of the organization; the upload control reads it).</summary>
    public async Task<FieldDocumentSecuritySettingsView> GetFieldDocumentSecuritySettingsAsync(VerifiedActor actor, Guid organizationId, Guid formDefinitionId, Guid fieldDefinitionId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var state = await scope.ReadOrganizationAsync(organizationId, cancellationToken).ConfigureAwait(false)
                    ?? throw AuthorityException.NotRegistered("organization is not registered");
        await ActorResolver.BindAsync(scope, state.OrganizationId, actor, cancellationToken).ConfigureAwait(false);
        var governing = await DocumentSecurityGoverningEntry.FindAsync(scope, organizationId, formDefinitionId, fieldDefinitionId, cancellationToken).ConfigureAwait(false);
        if (governing is null || !string.Equals(governing.Entry.FieldDataType, "File", StringComparison.Ordinal))
        {
            throw new AuthorityException(DocumentSecurityErrorCodes.FieldNotRegistered, 404, false, "the field is not a File field of a registered publication of this form");
        }

        var (row, policy) = await DocumentSecurityGoverningEntry.ReadPolicyAsync(scope, organizationId, cancellationToken).ConfigureAwait(false);
        var pending = await scope.FindPendingFormVersionPublicationAsync(organizationId, formDefinitionId, cancellationToken).ConfigureAwait(false) is not null;
        var availability = await OrganizationAvailabilityAsync(scope, organizationId, cancellationToken).ConfigureAwait(false);
        return new FieldDocumentSecuritySettingsView(organizationId, formDefinitionId, fieldDefinitionId, governing.FormVersionNumber, DocumentSecurityRules.FieldSettingsOrDefault(governing.Entry.DocumentSecurity),
            DocumentSecurityRules.Effective(governing.Entry.DocumentSecurity, policy, availability), row?.DocumentSecurityPolicyRevision ?? 0, pending);
    }

    private static async Task<(OrganizationAuthorizationState State, BoundActor Bound)> RequireOrganizationOwnerAsync(IAuthorityScope scope, VerifiedActor actor, Guid organizationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var state = await scope.ReadOrganizationAsync(organizationId, cancellationToken).ConfigureAwait(false)
                    ?? throw AuthorityException.NotRegistered("organization is not registered");
        var bound = await ActorResolver.BindAsync(scope, state.OrganizationId, actor, cancellationToken).ConfigureAwait(false);
        var graph = new DesiredStateGraph(await scope.GetActiveEdgesAsync(organizationId, cancellationToken).ConfigureAwait(false));
        if (!graph.HasOrganizationRole(organizationId, bound.AuthorityUserId, OrganizationRoleNames.OrganizationOwner))
        {
            throw AuthorityException.Forbidden("the document security policy is read by the organization owner");
        }

        return (state, bound);
    }
}
