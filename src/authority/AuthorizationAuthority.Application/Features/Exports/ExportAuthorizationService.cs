using System.Text.RegularExpressions;
using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Common.Ports;
using AuthorizationAuthority.Application.Features.Authorization;
using AuthorizationAuthority.Application.Features.Journal;
using AuthorizationAuthority.Application.Features.SecurityCommands;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.Exports;
using AuthorizationAuthority.Domain.Features.Organizations;
using AuthorizationAuthority.Domain.Features.Sessions;
using EnterpriseForms.Integrity.Exports;

namespace AuthorizationAuthority.Application.Features.Exports;

/// <summary>
/// Phase C12 WP1 (WP-0 §3.3, §3.4, §3.8.1; DR-6): the Authority export-authorization service, the only evaluator of
/// <c>form_definition#export_records</c>. User-assertion calls on the catalogue-evidence pattern: it decides from Authority facts only
/// (registry record-to-form binding, discover, desired-state parent edges, accepted heads and leaf index), journals its decisions on the
/// non-gating audit stream and holds its state in <c>export_authorizations</c>. <b>No call is a security command and no call advances
/// the organization authorization revision</b> (an export never restarts other users' enumerations or search snapshots).
/// <para>
/// Order of scope checks (DR-4): (1) discoverability of the whole resolved set, giving one non-enumerating 404
/// <c>EXPORT_SCOPE_NOT_AVAILABLE</c>; (2) bounds, 422 <c>EXPORT_SCOPE_TOO_LARGE</c>; (3) <c>export_records</c> on every form of the set,
/// child forms included, 403 <c>EXPORT_PERMISSION_REQUIRED</c> — evaluated only after (1) and (2) passed, so it cannot reveal the forms
/// of ids the caller cannot see.
/// </para>
/// </summary>
public sealed partial class ExportAuthorizationService(
    IAuthorityStore store,
    ProjectionIntegrityVerifier verifier,
    TimeProvider clock,
    ExportAuthorizationOptions options,
    HumanCommandStepUpGate stepUp,
    ExportManifestSigningGate seal,
    ExportManifestVerifier sealVerifier,
    PlatformOperators.PlatformJournal? platformJournal = null)
{
    /// <summary>The permission this service alone evaluates (schema: <c>permission export_records = record_exporter</c>).</summary>
    public const string ExportRecordsPermission = "export_records";

    private const string Discover = "discover";

    private static readonly string[] RecordScopeStates = [ResourceLifecycleStates.Active, ResourceLifecycleStates.Quarantined];

    [GeneratedRegex(@"^(?:[A-Za-z][A-Za-z0-9_+-]{0,30})(?:/[A-Za-z0-9_+-]{1,40}){0,2}$", RegexOptions.CultureInvariant)]
    private static partial Regex IanaZonePattern();

    [GeneratedRegex("^[A-Z][A-Z0-9_]{0,63}$", RegexOptions.CultureInvariant)]
    private static partial Regex ReasonCodePattern();

    /// <summary>
    /// Resolve (preview, submission, resume). Preview persists nothing and journals nothing. Submission requires step-up and creates the
    /// authorization row (journal <c>ExportAuthorized</c>); a replay for the same job returns it unchanged. Resume requires step-up,
    /// re-resolves, requires the scope digest <b>and</b> the record-set digest to be unchanged (otherwise the authorization is revoked,
    /// 409 <c>EXPORT_SCOPE_CHANGED</c>) and atomically rebinds the authorization to the calling session (the old binding ends).
    /// </summary>
    public async Task<ExportScopeResolution> ResolveAsync(VerifiedActor actor, ExportScopeRequest request, Guid correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var normalized = Normalize(request);
        var sessionDigest = SessionDigest(request.SessionDigestBase64);
        var persisting = request.Mode is ExportResolveModes.Submit or ExportResolveModes.Resume;
        Guid userId;
        ExportResolution resolution;
        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            var state = await scope.ReadOrganizationAsync(request.OrganizationId, cancellationToken).ConfigureAwait(false)
                        ?? throw AuthorityException.NotRegistered("organization is not registered");
            // C17 review C17-B1: an offboarded organization authorizes no export; a frozen one only the Organization-scope full export of the
            // case's Export stage (also checked again on the locked row below, m14).
            await OrganizationOffboarding.OffboardingRevocation.RequireExportAllowedAsync(scope, state, normalized.Intent, normalized.ScopeKind, cancellationToken).ConfigureAwait(false);

            var bound = await ActorResolver.BindAsync(scope, state.OrganizationId, actor, cancellationToken).ConfigureAwait(false);
            userId = bound.AuthorityUserId;
            var session = await RequireSessionAsync(scope, state.OrganizationId, sessionDigest, bound, cancellationToken).ConfigureAwait(false);
            try
            {
                if (persisting)
                {
                    stepUp.RequireStepUp(request.StepUpEvidence);
                }

                OrganizationGate.RequireOpen(await OrganizationGate.EvaluateAsync(scope, state, cancellationToken).ConfigureAwait(false));
                if (normalized.DataGovernanceGrantId is not null)
                {
                    // Phase C17 (OD-AI-15): the content basis is the executed grant, never the requester's own access; challenged
                    // records are left out (counted), never released.
                    resolution = await ResolveGovernanceScopeAsync(scope, state, bound, normalized, request.Mode, request.ExportJobId, correlationId, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    resolution = await ResolveScopeAsync(scope, state, bound, normalized, persisting, correlationId, cancellationToken).ConfigureAwait(false);
                    await RequireNoChallengedRecordsAsync(scope, state.OrganizationId, resolution.Records, cancellationToken).ConfigureAwait(false);
                }
            }
            catch (AuthorityException refused) when (persisting && IsJournaledRefusal(refused))
            {
                await JournalResolveRefusalAsync(state.OrganizationId, request, normalized, userId, refused.ErrorCode, correlationId, cancellationToken).ConfigureAwait(false);
                throw;
            }

            if (!persisting)
            {
                return ToResolution(request.Mode, null, null, resolution, null, correlationId);
            }

            var locked = await LockUnchangedAsync(scope, resolution.State, cancellationToken).ConfigureAwait(false);
            await OrganizationOffboarding.OffboardingRevocation.RequireExportAllowedAsync(scope, locked, normalized.Intent, normalized.ScopeKind, cancellationToken).ConfigureAwait(false);
            var now = clock.GetUtcNow();
            var existing = await scope.Exports.FindByJobAsync(state.OrganizationId, request.ExportJobId!.Value, cancellationToken).ConfigureAwait(false);
            if (request.Mode == ExportResolveModes.Submit && existing is null)
            {
                var authorization = new ExportAuthorization
                {
                    ExportAuthorizationId = Guid.CreateVersion7(),
                    OrganizationId = state.OrganizationId,
                    ExportJobId = request.ExportJobId.Value,
                    RequestedByAuthorityUserId = bound.AuthorityUserId,
                    RequestedByIdentityBindingId = bound.Binding.IdentityBindingId,
                    BoundAuthenticatedSessionId = session.AuthenticatedSessionId,
                    BoundSessionDigest = sessionDigest,
                    SessionBoundOn = now,
                    ExportIntentName = normalized.Intent,
                    ExportFormatName = normalized.Format,
                    ExportScopeKindName = normalized.ScopeKind,
                    ScopeFormDefinitionId = normalized.FormDefinitionId,
                    RelatedRecordsIncluded = normalized.RelatedRecordsIncluded,
                    DocumentsIncluded = normalized.DocumentsIncluded,
                    PresentationIanaTimeZoneId = normalized.TimeZone,
                    SelectedFieldDefinitionIdsJson = normalized.SelectedFieldDefinitionIds is { } selection ? CanonicalJson.Serialize(selection) : null,
                    ScopeDigest = resolution.ScopeDigest,
                    RecordSetDigest = resolution.RecordSetDigest,
                    ReadableProjectionDigest = resolution.ReadableProjectionDigest!,
                    ResolvedRecordCount = resolution.Records.Count,
                    ResolvedRecordsJson = CanonicalJson.Serialize(resolution.Records),
                    ExportFormDefinitionIdsJson = CanonicalJson.Serialize(resolution.Forms),
                    ResolvedAuthorizationRevision = locked.AuthorizationRevision,
                    ScopeExpiresOn = resolution.ScopeExpiresOn,
                    GenerationDeadlineOn = now.AddHours(options.GenerationDeadlineHours),
                    AuthorizedOn = now,
                    DataGovernanceGrantId = normalized.DataGovernanceGrantId,
                    RecordHistoryIncluded = normalized.RecordHistoryIncluded,
                    ExcludedChallengedRecordCount = resolution.ExcludedChallengedRecordCount,
                };
                scope.Exports.Add(authorization);
                if (normalized.DataGovernanceGrantId is { } grantId)
                {
                    // Single use: the grant is executed by exactly this authorization, in the same transaction.
                    await ExecuteGrantAsync(scope, locked, grantId, authorization, now, correlationId, cancellationToken).ConfigureAwait(false);
                }

                object authorizedBody = normalized.DataGovernanceGrantId is { } executedGrant
                    ? new GovernanceAuthorizedBody(authorization.ExportAuthorizationId, authorization.ExportJobId, bound.AuthorityUserId, normalized.Intent, normalized.Format, normalized.ScopeKind,
                        normalized.FormDefinitionId, resolution.Forms, resolution.Records.Count, executedGrant, normalized.RecordHistoryIncluded, resolution.ExcludedChallengedRecordCount,
                        Hex(resolution.ScopeDigest), Hex(resolution.RecordSetDigest), authorization.GenerationDeadlineOn, locked.AuthorizationRevision, correlationId)
                    : new AuthorizedBody(authorization.ExportAuthorizationId, authorization.ExportJobId, bound.AuthorityUserId,
                        normalized.Intent, normalized.Format, normalized.ScopeKind, normalized.FormDefinitionId, resolution.Forms, resolution.Records.Count, normalized.RelatedRecordsIncluded,
                        normalized.DocumentsIncluded, Hex(resolution.ScopeDigest), Hex(resolution.RecordSetDigest), resolution.ScopeExpiresOn, authorization.GenerationDeadlineOn,
                        locked.AuthorizationRevision, correlationId);
                AuditJournal.Append(scope, locked, ExportJournalKinds.Authorized, authorizedBody, clock);
                await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
                return ToResolution(request.Mode, authorization.ExportAuthorizationId, authorization.ExportJobId, resolution, authorization.GenerationDeadlineOn, correlationId);
            }

            if (existing is null || existing.RequestedByAuthorityUserId != bound.AuthorityUserId)
            {
                // Another user's job id, or a resume of nothing: the same answer as an unknown authorization.
                throw await RefuseLockedAsync(scope, locked, existing is null ? null : existing.ExportAuthorizationId, request.ExportJobId, userId, request.Mode, AuthorizationNotFound(), normalized.ScopeKind, null, null, correlationId, cancellationToken).ConfigureAwait(false);
            }

            if (existing.AuthorizationRevokedOn is not null)
            {
                throw await RefuseLockedAsync(scope, locked, existing.ExportAuthorizationId, existing.ExportJobId, userId, request.Mode, Revoked(), normalized.ScopeKind, existing.ScopeDigest, existing.RecordSetDigest, correlationId, cancellationToken).ConfigureAwait(false);
            }

            if (now >= existing.GenerationDeadlineOn)
            {
                throw await RefuseLockedAsync(scope, locked, existing.ExportAuthorizationId, existing.ExportJobId, userId, request.Mode, ExpiredError(), normalized.ScopeKind, existing.ScopeDigest, existing.RecordSetDigest, correlationId, cancellationToken).ConfigureAwait(false);
            }

            if (!existing.ScopeDigest.AsSpan().SequenceEqual(resolution.ScopeDigest) || !existing.RecordSetDigest.AsSpan().SequenceEqual(resolution.RecordSetDigest)
                || !existing.ReadableProjectionDigest.AsSpan().SequenceEqual(resolution.ReadableProjectionDigest))
            {
                // A different selection under the same job, a record set that moved (access, content or links changed), or a readable
                // projection that narrowed or widened (C12 review finding 9): never continued.
                Revoke(scope, locked, existing, ExportRevocationReasons.ScopeChanged, ExportRevokers.Authority, now, correlationId);
                throw await RefuseLockedAsync(scope, locked, existing.ExportAuthorizationId, existing.ExportJobId, userId, request.Mode,
                    new AuthorityException(ExportErrorCodes.ScopeChanged, 409, false, "the export's scope or record set changed; the export cannot continue"), normalized.ScopeKind, resolution.ScopeDigest, resolution.RecordSetDigest, correlationId, cancellationToken).ConfigureAwait(false);
            }

            if (existing.BoundAuthenticatedSessionId != session.AuthenticatedSessionId)
            {
                if (request.Mode == ExportResolveModes.Submit)
                {
                    // A replayed submission from another session never moves the authorization; the page offers "Resume here".
                    throw await RefuseLockedAsync(scope, locked, existing.ExportAuthorizationId, existing.ExportJobId, userId, request.Mode, ResumeRequired(), normalized.ScopeKind, existing.ScopeDigest, existing.RecordSetDigest, correlationId, cancellationToken).ConfigureAwait(false);
                }

                // C12-DR2-11: the rebind replaces the only binding, so the previous session can no longer advance or publish the job.
                existing.BoundAuthenticatedSessionId = session.AuthenticatedSessionId;
                existing.BoundSessionDigest = sessionDigest;
                existing.SessionBoundOn = now;
                existing.SessionRebindCount++;
                if (resolution.ScopeExpiresOn is { } expiry && (existing.ScopeExpiresOn is null || expiry < existing.ScopeExpiresOn))
                {
                    existing.ScopeExpiresOn = expiry;
                }

                AuditJournal.Append(scope, locked, ExportJournalKinds.Rebound, new ReboundBody(existing.ExportAuthorizationId, existing.ExportJobId, userId, Hex(existing.ScopeDigest), Hex(existing.RecordSetDigest),
                    locked.AuthorizationRevision, correlationId), clock);
                await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
            }

            return ToResolution(request.Mode, existing.ExportAuthorizationId, existing.ExportJobId, resolution with { ScopeExpiresOn = existing.ScopeExpiresOn }, existing.GenerationDeadlineOn, correlationId);
        }
    }

    /// <summary>
    /// Check (every advance step, publication step and download re-check): the caller's own authorization, the presented session live
    /// and equal to the current binding (generation, publication) or to the consumed download authorization's session (download), not
    /// revoked, before the generation deadline (generation, publication), the artifact expiry (download) and <c>scopeExpiresOn</c>, and
    /// <c>export_records</c> still held on every form. Records and journals nothing; every refusal is an error.
    /// </summary>
    /// <remarks>
    /// The purpose is fixed by the method (one Authority route per purpose), never read from the request body (CodeQL alert #10,
    /// <c>cs/user-controlled-bypass</c>, remediated on the C-168 precedent): no caller-supplied value can select a weaker check.
    /// </remarks>
    public Task<ExportAuthorizationCheckResult> CheckGenerationAsync(VerifiedActor actor, Guid exportAuthorizationId, ExportAuthorizationCheckRequest request, Guid correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return CheckCoreAsync(actor, exportAuthorizationId, request.OrganizationId, request.SessionDigestBase64, ExportCheckPurpose.Generation, null, correlationId, cancellationToken);
    }

    /// <summary>Check for a publication step: the generation binding and deadline, as <see cref="CheckGenerationAsync"/>.</summary>
    public Task<ExportAuthorizationCheckResult> CheckPublicationAsync(VerifiedActor actor, Guid exportAuthorizationId, ExportAuthorizationCheckRequest request, Guid correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return CheckCoreAsync(actor, exportAuthorizationId, request.OrganizationId, request.SessionDigestBase64, ExportCheckPurpose.Publication, null, correlationId, cancellationToken);
    }

    /// <summary>C12 review finding 10: the requester reads a published export's signature from any of their live sessions, until the artifact expiry.</summary>
    public Task<ExportAuthorizationCheckResult> CheckPublishedReadAsync(VerifiedActor actor, Guid exportAuthorizationId, ExportAuthorizationCheckRequest request, Guid correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return CheckCoreAsync(actor, exportAuthorizationId, request.OrganizationId, request.SessionDigestBase64, ExportCheckPurpose.PublishedRead, null, correlationId, cancellationToken);
    }

    /// <summary>Download re-check: bound to the consumed download authorization's session, until the artifact expiry.</summary>
    public Task<ExportAuthorizationCheckResult> CheckDownloadAsync(VerifiedActor actor, Guid exportAuthorizationId, ExportDownloadCheckRequest request, Guid correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.ExportDownloadAuthorizationId == Guid.Empty)
        {
            throw AuthorityException.Invalid("the download check needs export_download_authorization_id");
        }

        return CheckCoreAsync(actor, exportAuthorizationId, request.OrganizationId, request.SessionDigestBase64, ExportCheckPurpose.Download, request.ExportDownloadAuthorizationId, correlationId, cancellationToken);
    }

    /// <summary>The check purpose: never a wire value, only the compile-time choice of the public method the route called.</summary>
    private enum ExportCheckPurpose
    {
        Generation,
        Publication,
        Download,
        PublishedRead,
    }

    private async Task<ExportAuthorizationCheckResult> CheckCoreAsync(VerifiedActor actor, Guid exportAuthorizationId, Guid organizationId, string sessionDigestBase64, ExportCheckPurpose purpose, Guid? exportDownloadAuthorizationId, Guid correlationId, CancellationToken cancellationToken)
    {
        var sessionDigest = SessionDigest(sessionDigestBase64);
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var (state, bound, authorization) = await RequireOwnAsync(scope, organizationId, exportAuthorizationId, actor, cancellationToken).ConfigureAwait(false);
        var session = await RequireSessionAsync(scope, state.OrganizationId, sessionDigest, bound, cancellationToken).ConfigureAwait(false);
        var now = clock.GetUtcNow();
        if (authorization.AuthorizationRevokedOn is not null)
        {
            throw Revoked();
        }

        if (purpose == ExportCheckPurpose.Download)
        {
            var download = await scope.Exports.FindDownloadAuthorizationAsync(exportDownloadAuthorizationId!.Value, cancellationToken).ConfigureAwait(false);
            if (download is null || download.ExportAuthorizationId != authorization.ExportAuthorizationId || download.DownloadAuthorizationConsumedOn is null
                || download.DownloadAuthenticatedSessionId != session.AuthenticatedSessionId)
            {
                throw DownloadInvalid();
            }

            if (authorization.PublishedOn is null)
            {
                throw NotPublished();
            }

            if (now >= authorization.ArtifactExpiresOn)
            {
                throw ExpiredError();
            }
        }
        else if (purpose == ExportCheckPurpose.PublishedRead)
        {
            // C12 review finding 10: the requester reads a published export's signature from any of their live sessions (no download
            // authorization, no generation binding), until the artifact expiry — not until the generation deadline.
            if (authorization.PublishedOn is null)
            {
                throw NotPublished();
            }

            if (now >= authorization.ArtifactExpiresOn)
            {
                throw ExpiredError();
            }
        }
        else
        {
            if (authorization.BoundAuthenticatedSessionId != session.AuthenticatedSessionId)
            {
                throw ResumeRequired();
            }

            if (now >= authorization.GenerationDeadlineOn)
            {
                throw ExpiredError();
            }
        }

        var scopeBound = purpose != ExportCheckPurpose.PublishedRead;
        if (scopeBound && authorization.ScopeExpiresOn is { } scopeExpiry && now >= scopeExpiry)
        {
            throw ExpiredError();
        }

        OrganizationGate.RequireOpen(await OrganizationGate.EvaluateAsync(scope, state, cancellationToken).ConfigureAwait(false));
        // Phase C17: a governance export holds through its executed, unrevoked grant (not export_records); a revoked grant has revoked
        // the authorization already, this is the belt-and-braces re-read.
        var nextExpiry = authorization.IsGovernance
            ? await RequireExecutedGrantAsync(scope, state, authorization, organizationLocked: false, correlationId, cancellationToken).ConfigureAwait(false)
            : await RequireExportPermissionAsync(scope, state, bound, Forms(authorization), organizationLocked: false, correlationId, cancellationToken).ConfigureAwait(false);
        if (scopeBound)
        {
            // Phase C15: generation, publication and download stop when a record of the set became challenged (exports never unlock).
            await RequireNoChallengedRecordsAsync(scope, state.OrganizationId, ResolvedRecords(authorization), cancellationToken).ConfigureAwait(false);
        }

        // C12 review finding 8: a share that now expires earlier (shortened after resolution) lowers scopeExpiresOn at once; it never moves
        // later (the database refuses that too). Generation, publication and every download re-check then stop at the earlier instant.
        if (nextExpiry is { } earlier && (authorization.ScopeExpiresOn is null || earlier < authorization.ScopeExpiresOn))
        {
            authorization.ScopeExpiresOn = earlier;
            await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
            if (scopeBound && now >= earlier)
            {
                throw ExpiredError();
            }
        }

        return new ExportAuthorizationCheckResult(authorization.ExportAuthorizationId, authorization.ExportJobId, Hex(authorization.RecordSetDigest), authorization.ScopeExpiresOn,
            authorization.GenerationDeadlineOn, authorization.ArtifactExpiresOn, state.AuthorizationRevision, ToPublication(authorization), correlationId, authorization.DataGovernanceGrantId);
    }

    /// <summary>
    /// Revoke (cancel, invalidate, expiry). The requester (with the user assertion), or the business workload alone. Revoke-only: an
    /// already revoked authorization stays revoked with its first reason; nothing is granted or restored. Journal
    /// <c>ExportAuthorizationRevoked</c>.
    /// </summary>
    public async Task<ExportAuthorizationRevocation> RevokeAsync(VerifiedActor? actor, RevokeExportAuthorizationRequest request, Guid correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if ((request.ExportAuthorizationId is null) == (request.ExportJobId is null) || !ReasonCodePattern().IsMatch(request.ReasonCode ?? string.Empty))
        {
            throw AuthorityException.Invalid("exactly one of export_authorization_id and export_job_id, and an upper-case reason_code, are required");
        }

        var reason = request.ReasonCode!;

        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var locked = await scope.LockOrganizationAsync(request.OrganizationId, cancellationToken).ConfigureAwait(false)
                     ?? throw AuthorityException.NotRegistered("organization is not registered");
        var authorization = request.ExportAuthorizationId is { } id
            ? await scope.Exports.FindAsync(id, cancellationToken).ConfigureAwait(false)
            : await scope.Exports.FindByJobAsync(locked.OrganizationId, request.ExportJobId!.Value, cancellationToken).ConfigureAwait(false);
        if (authorization is null || authorization.OrganizationId != locked.OrganizationId)
        {
            throw AuthorizationNotFound();
        }

        var revoker = ExportRevokers.BusinessWorkload;
        if (actor is not null)
        {
            var bound = await ActorResolver.BindAsync(scope, locked.OrganizationId, actor, cancellationToken).ConfigureAwait(false);
            if (bound.AuthorityUserId != authorization.RequestedByAuthorityUserId)
            {
                throw AuthorizationNotFound();
            }

            revoker = ExportRevokers.Requester;
        }

        if (authorization.AuthorizationRevokedOn is { } already)
        {
            return new ExportAuthorizationRevocation(authorization.ExportAuthorizationId, authorization.ExportJobId, already, authorization.AuthorizationRevocationReasonCode ?? reason, true, correlationId);
        }

        var now = clock.GetUtcNow();
        Revoke(scope, locked, authorization, reason, revoker, now, correlationId);
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new ExportAuthorizationRevocation(authorization.ExportAuthorizationId, authorization.ExportJobId, now, reason, false, correlationId);
    }

    /// <summary>The pinned export seal keys (Authority configuration only, never a database) with fingerprints and validity windows.</summary>
    public ExportSigningKeys GetSigningKeys() =>
        new(ExportManifestSealV1.Algorithm, ExportManifestSealV1.Domain, seal.Operational,
            sealVerifier.Pins.Select(p => new ExportSigningKey(p.KeyName, p.KeyVersion, Convert.ToBase64String(p.SubjectPublicKeyInfo),
                EnterpriseForms.Integrity.Search.SearchSealSignatureV1.Thumbprint(p.SubjectPublicKeyInfo), p.NotBefore, p.NotAfter,
                seal.Operational && p.KeyName == seal.KeyName && p.KeyVersion == seal.KeyVersion)).ToList());

    // ---------------------------------------------------------------- scope resolution (Authority facts only)

    private async Task<ExportResolution> ResolveScopeAsync(IAuthorityScope scope, OrganizationAuthorizationState state, BoundActor bound, NormalizedScope request, bool persisting, Guid correlationId, CancellationToken cancellationToken)
    {
        var organizationId = state.OrganizationId;
        var pin = await verifier.PinAsync(scope, state, organizationLocked: false, correlationId, cancellationToken).ConfigureAwait(false);
        var subject = bound.AuthorityUserId.ToString("D");
        var expiry = (await ProjectionIntegrityVerifier.ShareExpiryAsync(pin, cancellationToken).ConfigureAwait(false)).NextExpiryFor(bound.AuthorityUserId);
        bool? completed = null;

        async Task<bool> CompletedAsync() => completed ??= await verifier.CompleteAsync(pin, "export-scope", cancellationToken).ConfigureAwait(false);

        // A refusal is decided at one consistent revision too; if the state moved, the caller retries instead.
        async Task<AuthorityException> RefuseAsync(AuthorityException refusal) =>
            await CompletedAsync().ConfigureAwait(false) ? refusal : AuthorityException.NotReady("authorization state moved during export scope resolution");

        // (1) Discoverability of the requested set, from the registry (record -> form binding) and discover only.
        List<AuthorityResource> top;
        if (request.ScopeKind == ExportScopeKinds.Form)
        {
            var form = await scope.FindResourceAsync(organizationId, ResourceTypeNames.FormDefinition, request.FormDefinitionId!.Value, cancellationToken).ConfigureAwait(false);
            if (!ResourceLifecycleStates.IsLive(form)) // C16: the records of an archived form stay exportable
            {
                throw await RefuseAsync(NotAvailable()).ConfigureAwait(false);
            }

            IReadOnlyList<string> found;
            try
            {
                found = await verifier.LookupResourcesAsync(pin, ResourceTypeNames.FormRecord, Discover, ResourceTypeNames.User, subject, PermissionCheckService.MaximumDiscoverableRecords, cancellationToken).ConfigureAwait(false);
            }
            catch (SpiceDbLookupLimitExceededException)
            {
                throw await RefuseAsync(TooLarge()).ConfigureAwait(false);
            }

            var discoverable = found.Select(v => Guid.TryParse(v, out var id) ? id : Guid.Empty).Where(id => id != Guid.Empty).ToHashSet();
            // Phase C15 outstanding (OD-AI-3): an export is a bulk path without an unlock session, so every protected Concealed record is
            // omitted from the scope exactly as if it were not discoverable (never refused by name).
            discoverable.ExceptWith(await RecordChallenges.RecordChallengeGate.ConcealedLockedAsync(scope, state, bound.AuthorityUserId, null, discoverable, pin.DecisionInstant, cancellationToken).ConfigureAwait(false));
            top = (await scope.GetFormRecordResourcesAsync(organizationId, request.FormDefinitionId.Value, RecordScopeStates, cancellationToken).ConfigureAwait(false))
                .Where(r => discoverable.Contains(r.ResourceEntityId)).OrderBy(r => r.ResourceEntityId).ToList();
        }
        else
        {
            var ids = request.FormRecordIds!;
            var registry = (await scope.GetResourcesAsync(organizationId, ResourceTypeNames.FormRecord, ids, cancellationToken).ConfigureAwait(false)).ToDictionary(r => r.ResourceEntityId);
            var outcomes = await verifier.CheckBulkAsync(pin, ids.Select(id => new SpiceDbCheck(ResourceTypeNames.FormRecord, id.ToString("D"), Discover, ResourceTypeNames.User, subject)).ToList(), cancellationToken).ConfigureAwait(false);
            var concealed = await RecordChallenges.RecordChallengeGate.ConcealedLockedAsync(scope, state, bound.AuthorityUserId, null, ids, pin.DecisionInstant, cancellationToken).ConfigureAwait(false);
            top = [];
            for (var i = 0; i < ids.Count; i++)
            {
                if (outcomes[i] != SpiceDbCheckOutcome.Allowed || concealed.Contains(ids[i]) || !registry.TryGetValue(ids[i], out var resource) || !RecordScopeStates.Contains(resource.ResourceLifecycleState) || resource.ParentResourceEntityId is null)
                {
                    // Not registered, another organization's, revoked, unbound or not discoverable: one answer whatever the cause.
                    throw await RefuseAsync(NotAvailable()).ConfigureAwait(false);
                }

                top.Add(resource);
            }
        }

        var heads = (await scope.GetContentHeadsAsync(organizationId, top.Select(r => r.ResourceEntityId).ToList(), cancellationToken).ConfigureAwait(false)).ToDictionary(h => h.FormRecordId);
        bool Contentful(AuthorityResource r) => heads.GetValueOrDefault(r.ResourceEntityId) is { CommittedContentRevision: > 0, CommittedOperationId: not null } && r.ParentResourceEntityId is not null;
        if (request.ScopeKind == ExportScopeKinds.RecordList && !top.All(Contentful))
        {
            // A record without accepted content (a pending creation) has nothing to export and cannot be bound to an operation.
            throw await RefuseAsync(NotAvailable()).ConfigureAwait(false);
        }

        top = top.Where(Contentful).ToList();
        if (top.Count == 0)
        {
            throw await RefuseAsync(NotAvailable()).ConfigureAwait(false);
        }

        // (2) Bounds, then the children reachable only through the Authority's own parent edges (never BusinessDb links).
        if (top.Count > options.MaximumRecords)
        {
            throw await RefuseAsync(TooLarge()).ConfigureAwait(false);
        }

        var included = top.Select(r => (Resource: r, Parent: (Guid?)null)).ToList();
        if (request.RelatedRecordsIncluded)
        {
            var parentEdges = (await scope.GetActiveEdgesAsync(organizationId, cancellationToken).ConfigureAwait(false))
                .Where(e => e.ResourceTypeName == ResourceTypeNames.FormRecord && e.RelationshipName == "parent" && e.SubjectTypeName == ResourceTypeNames.FormRecord && e.RemovedBySecurityCommandId is null)
                .ToLookup(e => e.SubjectEntityId, e => e.ResourceEntityId);
            var seen = included.Select(i => i.Resource.ResourceEntityId).ToHashSet();
            var frontier = included.Select(i => i.Resource.ResourceEntityId).ToList();
            while (frontier.Count > 0)
            {
                var candidates = frontier.SelectMany(parent => parentEdges[parent].Select(child => (Child: child, Parent: parent))).Where(c => seen.Add(c.Child)).OrderBy(c => c.Child).ToList();
                if (candidates.Count == 0)
                {
                    break;
                }

                if (candidates.Count > PermissionCheckService.MaximumDiscoverableRecords)
                {
                    throw await RefuseAsync(TooLarge()).ConfigureAwait(false);
                }

                var childIds = candidates.Select(c => c.Child).ToList();
                var registry = (await scope.GetResourcesAsync(organizationId, ResourceTypeNames.FormRecord, childIds, cancellationToken).ConfigureAwait(false)).ToDictionary(r => r.ResourceEntityId);
                var outcomes = await verifier.CheckBulkAsync(pin, childIds.Select(id => new SpiceDbCheck(ResourceTypeNames.FormRecord, id.ToString("D"), Discover, ResourceTypeNames.User, subject)).ToList(), cancellationToken).ConfigureAwait(false);
                var childHeads = (await scope.GetContentHeadsAsync(organizationId, childIds, cancellationToken).ConfigureAwait(false)).ToDictionary(h => h.FormRecordId);
                var concealedChildren = await RecordChallenges.RecordChallengeGate.ConcealedLockedAsync(scope, state, bound.AuthorityUserId, null, childIds, pin.DecisionInstant, cancellationToken).ConfigureAwait(false);
                frontier = [];
                for (var i = 0; i < candidates.Count; i++)
                {
                    // A child the caller cannot discover, or one without accepted content, is not part of the projection (§3.3 "Children");
                    // nor (OD-AI-3) a protected Concealed child.
                    if (outcomes[i] == SpiceDbCheckOutcome.Allowed && !concealedChildren.Contains(candidates[i].Child) && registry.TryGetValue(candidates[i].Child, out var child) && RecordScopeStates.Contains(child.ResourceLifecycleState)
                        && child.ParentResourceEntityId is not null && childHeads.GetValueOrDefault(child.ResourceEntityId) is { CommittedContentRevision: > 0, CommittedOperationId: not null } head)
                    {
                        heads[child.ResourceEntityId] = head;
                        included.Add((child, candidates[i].Parent));
                        frontier.Add(child.ResourceEntityId);
                    }
                }

                if (included.Count > options.MaximumRecords)
                {
                    throw await RefuseAsync(TooLarge()).ConfigureAwait(false);
                }
            }
        }

        // (3) export_records on every form of the resolved set, child forms included (DR-5); only now, after (1) and (2).
        var forms = included.Select(i => i.Resource.ParentResourceEntityId!.Value).Distinct().Order().ToList();
        if (request.Format == ExportFormats.Csv && forms.Count != 1)
        {
            throw await RefuseAsync(new AuthorityException(ExportErrorCodes.FormatNotAvailable, 422, false, "a CSV export covers exactly one form")).ConfigureAwait(false);
        }

        var permitted = await verifier.CheckBulkAsync(pin, forms.Select(f => new SpiceDbCheck(ResourceTypeNames.FormDefinition, f.ToString("D"), ExportRecordsPermission, ResourceTypeNames.User, subject)).ToList(), cancellationToken).ConfigureAwait(false);
        var records = included.Select(i => new ExportResolvedRecord(i.Resource.ResourceEntityId, i.Resource.ParentResourceEntityId!.Value, heads[i.Resource.ResourceEntityId].CommittedOperationId!.Value,
            heads[i.Resource.ResourceEntityId].CommittedContentRevision, i.Parent)).ToList();

        // C12 review finding 9: at submission and resume, the caller's readable projection of every record, at the same pinned decision
        // (only once export_records holds on every form, so an unconfirmable projection never answers before the permission refusal).
        byte[]? readable = null;
        if (persisting && permitted.All(o => o == SpiceDbCheckOutcome.Allowed))
        {
            readable = await ResolveReadableDigestAsync(scope, pin, organizationId, bound.AuthorityUserId, records, request.SelectedFieldDefinitionIds?.ToHashSet(), request.DocumentsIncluded, cancellationToken).ConfigureAwait(false);
            if (readable is null)
            {
                throw await RefuseAsync(NotAvailable()).ConfigureAwait(false);
            }
        }

        if (!await CompletedAsync().ConfigureAwait(false))
        {
            throw AuthorityException.NotReady("authorization state moved during export scope resolution");
        }

        if (permitted.Any(o => o != SpiceDbCheckOutcome.Allowed))
        {
            throw PermissionRequired();
        }

        // C12 review finding 5: classifications from the latest version containing each field; a selected field the Authority cannot
        // classify is refused at submission and resume (never discovered after generation).
        var fields = await ClassificationsAsync(scope, organizationId, forms, cancellationToken).ConfigureAwait(false);
        if (persisting && request.SelectedFieldDefinitionIds is { } selected && selected.Any(id => fields.All(f => f.FieldDefinitionId != id)))
        {
            throw new AuthorityException(ExportErrorCodes.FieldNotExportable, 422, false, "a selected field has no Authority-held classification in the exported forms");
        }

        return new ExportResolution(records, forms, fields, expiry, state, ScopeDigest(organizationId, bound.AuthorityUserId, request), RecordSetDigest(records), readable);
    }

    /// <summary>export_records on every form at one pinned decision; returns the earliest future share expiry of the caller at that decision (finding 8).</summary>
    private async Task<DateTimeOffset?> RequireExportPermissionAsync(IAuthorityScope scope, OrganizationAuthorizationState state, BoundActor bound, IReadOnlyList<Guid> forms, bool organizationLocked, Guid correlationId, CancellationToken cancellationToken)
    {
        var pin = await verifier.PinAsync(scope, state, organizationLocked, correlationId, cancellationToken).ConfigureAwait(false);
        var subject = bound.AuthorityUserId.ToString("D");
        var outcomes = await verifier.CheckBulkAsync(pin, forms.Select(f => new SpiceDbCheck(ResourceTypeNames.FormDefinition, f.ToString("D"), ExportRecordsPermission, ResourceTypeNames.User, subject)).ToList(), cancellationToken).ConfigureAwait(false);
        var nextExpiry = (await ProjectionIntegrityVerifier.ShareExpiryAsync(pin, cancellationToken).ConfigureAwait(false)).NextExpiryFor(bound.AuthorityUserId);
        if (!await verifier.CompleteAsync(pin, "export-check", cancellationToken).ConfigureAwait(false))
        {
            throw AuthorityException.NotReady("authorization state moved during the export check");
        }

        if (outcomes.Any(o => o != SpiceDbCheckOutcome.Allowed))
        {
            throw PermissionRequired();
        }

        return nextExpiry;
    }

    // ---------------------------------------------------------------- helpers

    private static NormalizedScope Normalize(ExportScopeRequest request)
    {
        if (request.Mode is not (ExportResolveModes.Preview or ExportResolveModes.Submit or ExportResolveModes.Resume))
        {
            throw AuthorityException.Invalid("mode must be Preview, Submit or Resume");
        }

        if ((request.Mode == ExportResolveModes.Preview) != (request.ExportJobId is null) || request.ExportJobId == Guid.Empty)
        {
            throw AuthorityException.Invalid("export_job_id is required for Submit and Resume and absent for Preview");
        }

        if (request.ExportIntent is ExportIntents.FullTenantAuthorized or ExportIntents.MigrationPackage)
        {
            return NormalizeGovernance(request);
        }

        if (request.ExportIntent != ExportIntents.AuthorizedProjection)
        {
            throw new AuthorityException(ExportErrorCodes.IntentNotAvailable, 422, false, "export_intent must be AuthorizedProjection, FullTenantAuthorized or MigrationPackage");
        }

        if (request.DataGovernanceGrantId is not null || request.RecordHistoryIncluded)
        {
            throw AuthorityException.Invalid("a data-governance grant and record history belong to the governance intents only");
        }

        if (request.ExportFormat is not (ExportFormats.JsonArchive or ExportFormats.Csv)
            || (request.ExportFormat == ExportFormats.Csv && (request.RelatedRecordsIncluded || request.DocumentsIncluded)))
        {
            throw new AuthorityException(ExportErrorCodes.FormatNotAvailable, 422, false, "format JsonArchive or Csv; a CSV export has no documents or related records");
        }

        if (string.IsNullOrWhiteSpace(request.PresentationIanaTimeZoneId) || request.PresentationIanaTimeZoneId.Length > 64 || !IanaZonePattern().IsMatch(request.PresentationIanaTimeZoneId))
        {
            throw AuthorityException.Invalid("presentation_iana_time_zone_id must be an IANA time zone id");
        }

        IReadOnlyList<Guid>? selected = null;
        if (request.SelectedFieldDefinitionIds is { } fields)
        {
            if (fields.Count == 0 || fields.Count > 250 || fields.Contains(Guid.Empty) || fields.Distinct().Count() != fields.Count)
            {
                throw AuthorityException.Invalid("selected_field_definition_ids: null for all readable fields, or 1..250 distinct ids");
            }

            selected = [.. fields.Order()];
        }

        switch (request.ScopeKind)
        {
            case ExportScopeKinds.Form when request.FormDefinitionId is { } form && form != Guid.Empty && request.FormRecordIds is null:
                return new NormalizedScope(request.ExportIntent, request.ExportFormat, ExportScopeKinds.Form, form, null, request.RelatedRecordsIncluded, request.DocumentsIncluded, selected, request.PresentationIanaTimeZoneId);
            case ExportScopeKinds.RecordList when request.FormDefinitionId is null && request.FormRecordIds is { Count: > 0 } ids:
                if (ids.Contains(Guid.Empty) || ids.Distinct().Count() != ids.Count)
                {
                    throw AuthorityException.Invalid("form_record_ids must be distinct, non-empty ids");
                }

                if (ids.Count > 500)
                {
                    throw TooLarge();
                }

                return new NormalizedScope(request.ExportIntent, request.ExportFormat, ExportScopeKinds.RecordList, null, ids, request.RelatedRecordsIncluded, request.DocumentsIncluded, selected, request.PresentationIanaTimeZoneId);
            default:
                throw AuthorityException.Invalid("scope_kind Form (with form_definition_id) or RecordList (with form_record_ids)");
        }
    }

    private static async Task<(OrganizationAuthorizationState State, BoundActor Bound, ExportAuthorization Authorization)> RequireOwnAsync(IAuthorityScope scope, Guid organizationId, Guid exportAuthorizationId, VerifiedActor actor, CancellationToken cancellationToken, bool lockOrganization = false)
    {
        var state = (lockOrganization ? await scope.LockOrganizationAsync(organizationId, cancellationToken).ConfigureAwait(false) : await scope.ReadOrganizationAsync(organizationId, cancellationToken).ConfigureAwait(false))
                    ?? throw AuthorityException.NotRegistered("organization is not registered");
        var bound = await ActorResolver.BindAsync(scope, state.OrganizationId, actor, cancellationToken).ConfigureAwait(false);
        var authorization = await scope.Exports.FindAsync(exportAuthorizationId, cancellationToken).ConfigureAwait(false);
        if (authorization is null || authorization.OrganizationId != state.OrganizationId || authorization.RequestedByAuthorityUserId != bound.AuthorityUserId)
        {
            // Another user's or another organization's authorization, or none: one answer.
            throw AuthorizationNotFound();
        }

        return (state, bound, authorization);
    }

    /// <summary>The presented session must be a live Authority session of this caller in this organization (logout, expiry and revocation end it).</summary>
    private async Task<AuthenticatedSession> RequireSessionAsync(IAuthorityScope scope, Guid organizationId, byte[] sessionDigest, BoundActor bound, CancellationToken cancellationToken)
    {
        var session = await scope.FindSessionByDigestAsync(sessionDigest, cancellationToken).ConfigureAwait(false);
        var now = clock.GetUtcNow();
        if (session is null || session.OrganizationId != organizationId || session.IdentityBindingId != bound.Binding.IdentityBindingId || session.SessionRevokedOn is not null
            || now >= session.SessionExpiresOn || now - session.SessionLastSeenOn > TimeSpan.FromSeconds(session.SessionIdleTimeoutSeconds))
        {
            throw new AuthorityException(ExportErrorCodes.SessionInvalid, 401, false, "the session is not valid");
        }

        return session;
    }

    /// <summary>Under the lock nothing the resolution depended on may have moved (same rule as the catalogue).</summary>
    private static async Task<OrganizationAuthorizationState> LockUnchangedAsync(IAuthorityScope scope, OrganizationAuthorizationState read, CancellationToken cancellationToken)
    {
        var locked = await scope.LockOrganizationAsync(read.OrganizationId, cancellationToken).ConfigureAwait(false);
        if (locked is null || locked.AuthorizationRevision != read.AuthorizationRevision || locked.ProjectionAppliedRevision != read.ProjectionAppliedRevision
            || locked.ContentIntegrityRevision != read.ContentIntegrityRevision || locked.IntegrityQuarantineEnabled)
        {
            throw AuthorityException.NotReady("authorization or content state moved while the export scope was resolved");
        }

        return locked;
    }

    internal void Revoke(IAuthorityScope scope, OrganizationAuthorizationState locked, ExportAuthorization authorization, string reason, string revoker, DateTimeOffset now, Guid correlationId)
    {
        if (authorization.AuthorizationRevokedOn is not null)
        {
            return;
        }

        authorization.AuthorizationRevokedOn = now;
        authorization.AuthorizationRevocationReasonCode = reason;
        authorization.AuthorizationRevokedByName = revoker;
        AuditJournal.Append(scope, locked, ExportJournalKinds.Revoked, new RevokedBody(authorization.ExportAuthorizationId, authorization.ExportJobId, authorization.RequestedByAuthorityUserId, reason, revoker, correlationId), clock);
    }

    /// <summary>Journals a refusal in the caller's locked scope (with any revocation it staged), commits, and returns the refusal to throw.</summary>
    private async Task<AuthorityException> RefuseLockedAsync(IAuthorityScope scope, OrganizationAuthorizationState locked, Guid? exportAuthorizationId, Guid? exportJobId, Guid userId, string operation, AuthorityException refusal,
        string? scopeKind, byte[]? scopeDigest, byte[]? recordSetDigest, Guid correlationId, CancellationToken cancellationToken)
    {
        AuditJournal.Append(scope, locked, ExportJournalKinds.Refused, new RefusedBody(exportAuthorizationId, exportJobId, userId, operation, refusal.ErrorCode, scopeKind,
            scopeDigest is null ? null : Hex(scopeDigest), recordSetDigest is null ? null : Hex(recordSetDigest), null, locked.AuthorizationRevision, correlationId), clock);
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        return refusal;
    }

    /// <summary>A refused submission or resume is journaled in its own transaction before the refusal is returned (catalogue pattern).</summary>
    private async Task JournalResolveRefusalAsync(Guid organizationId, ExportScopeRequest request, NormalizedScope normalized, Guid userId, string reason, Guid correlationId, CancellationToken cancellationToken)
    {
        await using var auditScope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var locked = await auditScope.LockOrganizationAsync(organizationId, cancellationToken).ConfigureAwait(false);
        if (locked is null)
        {
            return;
        }

        AuditJournal.Append(auditScope, locked, ExportJournalKinds.Refused, new RefusedBody(null, request.ExportJobId, userId, request.Mode, reason, normalized.ScopeKind,
            Hex(ScopeDigest(organizationId, userId, normalized)), null, normalized.FormRecordIds?.Count, locked.AuthorizationRevision, correlationId), clock);
        await auditScope.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    private static bool IsJournaledRefusal(AuthorityException refused) => refused.ErrorCode is ExportErrorCodes.ScopeNotAvailable or ExportErrorCodes.ScopeTooLarge or ExportErrorCodes.PermissionRequired
        or ExportErrorCodes.FormatNotAvailable or ExportErrorCodes.FieldNotExportable or AuthorityErrorCodes.StepUpRequired or HumanCommandStepUpGate.UnavailableReasonCode
        or RecordChallenges.RecordChallengeGate.ChallengeRequired or RecordChallenges.RecordChallengeGate.SetupRequired;

    /// <summary>
    /// Phase C15 (§4C.5): an export is a bulk path without an unlock session, so a record with an enabled access challenge is never
    /// exported: the whole request is refused with <c>RECORD_CHALLENGE_REQUIRED</c> (403) after the scope was resolved (never before
    /// discoverability, so the refusal never reveals a challenge to a caller who cannot discover the records).
    /// </summary>
    private static async Task RequireNoChallengedRecordsAsync(IAuthorityScope scope, Guid organizationId, IEnumerable<ExportResolvedRecord> records, CancellationToken cancellationToken)
    {
        if (await AnyChallengedAsync(scope, organizationId, records.Select(r => r.FormRecordId).ToList(), cancellationToken).ConfigureAwait(false))
        {
            throw RecordChallenges.RecordChallengeGate.Required();
        }
    }

    // C15 review B1: a record whose ancestor is challenged counts as challenged (the parent's owner reads it through parent->effective_owner).
    private static Task<bool> AnyChallengedAsync(IAuthorityScope scope, Guid organizationId, List<Guid> formRecordIds, CancellationToken cancellationToken) =>
        RecordChallenges.RecordChallengeGate.AnyChallengedAsync(scope, organizationId, formRecordIds, cancellationToken);

    internal static byte[] ScopeDigest(Guid organizationId, Guid userId, NormalizedScope scope) => CanonicalJson.Digest(CanonicalJson.SerializeBytes(new ScopeDigestBody(
        "EnterpriseForms/ExportScope/v1", organizationId, userId, scope.Intent, scope.Format, scope.ScopeKind, scope.FormDefinitionId, scope.FormRecordIds?.Order().ToList(),
        scope.RelatedRecordsIncluded, scope.DocumentsIncluded, scope.SelectedFieldDefinitionIds, scope.TimeZone)));

    internal static byte[] RecordSetDigest(IEnumerable<ExportResolvedRecord> records) =>
        Convert.FromHexString(ExportManifestSealV1.RecordSetDigest(records.Select(r => new ExportRecordLineV1(r.FormRecordId, r.FormDefinitionId, r.CommittedOperationId))));

    private static List<Guid> Forms(ExportAuthorization authorization) => System.Text.Json.JsonSerializer.Deserialize<List<Guid>>(authorization.ExportFormDefinitionIdsJson, CanonicalJson.Options) ?? [];

    private static List<ExportResolvedRecord> ResolvedRecords(ExportAuthorization authorization) => System.Text.Json.JsonSerializer.Deserialize<List<ExportResolvedRecord>>(authorization.ResolvedRecordsJson, CanonicalJson.Options) ?? [];

    private static byte[] SessionDigest(string? base64)
    {
        try
        {
            var digest = Convert.FromBase64String(base64 ?? string.Empty);
            return digest.Length == 32 ? digest : throw AuthorityException.Invalid("session digest must be 32 bytes (SHA-256)");
        }
        catch (FormatException)
        {
            throw AuthorityException.Invalid("session digest must be base64");
        }
    }

    private static ExportScopeResolution ToResolution(string mode, Guid? authorizationId, Guid? jobId, ExportResolution resolution, DateTimeOffset? deadline, Guid correlationId) =>
        new(mode, authorizationId, jobId, resolution.Records, resolution.Forms, resolution.Fields, Hex(resolution.ScopeDigest), Hex(resolution.RecordSetDigest), resolution.ScopeExpiresOn, deadline,
            resolution.State.AuthorizationRevision, correlationId, resolution.ExcludedChallengedRecordCount);

    private static ExportPublication? ToPublication(ExportAuthorization a) => a.PublishedOn is not { } published
        ? null
        : new ExportPublication(Hex(a.PublishedManifestSha256!), Hex(a.RecordSetDigest), Hex(a.PublishedPartsDigest!), a.PublishedContentSha256 is null ? null : Hex(a.PublishedContentSha256),
            System.Text.Json.JsonSerializer.Deserialize<List<ExportArtifactPart>>(a.PublishedPartListJson!, CanonicalJson.Options) ?? [], Convert.ToBase64String(a.PublishedStatementBytes!),
            Convert.ToBase64String(a.PublishedStatementSignature!), ExportManifestSealV1.Algorithm, a.PublicationSigningKeyName!, a.PublicationSigningKeyVersion!.Value, published, a.ArtifactExpiresOn!.Value,
            a.PublishedWithheldDocumentCount);

    private static string Hex(byte[] bytes) => Convert.ToHexStringLower(bytes);

    private static AuthorityException NotAvailable() => new(ExportErrorCodes.ScopeNotAvailable, 404, false, "the export scope is not available");

    private static AuthorityException AuthorizationNotFound() => new(ExportErrorCodes.AuthorizationNotAvailable, 404, false, "the export authorization is not available");

    private static AuthorityException TooLarge() => new(ExportErrorCodes.ScopeTooLarge, 422, false, "the export scope exceeds the bounds");

    private static AuthorityException PermissionRequired() => new(ExportErrorCodes.PermissionRequired, 403, false, "export permission is required on every exported form");

    private static AuthorityException Revoked() => new(ExportErrorCodes.AuthorizationRevoked, 409, false, "the export authorization was revoked");

    private static AuthorityException ResumeRequired() => new(ExportErrorCodes.ResumeRequired, 409, false, "the export is bound to another session; resume it here");

    private static AuthorityException ExpiredError() => new(ExportErrorCodes.Expired, 410, false, "the export expired");

    private static AuthorityException NotPublished() => new(ExportErrorCodes.NotPublished, 409, false, "the export is not published");

    private static AuthorityException DownloadInvalid() => new(ExportErrorCodes.DownloadAuthorizationInvalid, 403, false, "the download authorization is not valid");

    internal sealed record NormalizedScope(string Intent, string Format, string ScopeKind, Guid? FormDefinitionId, IReadOnlyList<Guid>? FormRecordIds, bool RelatedRecordsIncluded, bool DocumentsIncluded,
        IReadOnlyList<Guid>? SelectedFieldDefinitionIds, string TimeZone, Guid? DataGovernanceGrantId = null, bool RecordHistoryIncluded = false);

    private sealed record ExportResolution(List<ExportResolvedRecord> Records, List<Guid> Forms, List<ExportFieldClassification> Fields, DateTimeOffset? ScopeExpiresOn, OrganizationAuthorizationState State,
        byte[] ScopeDigest, byte[] RecordSetDigest, byte[]? ReadableProjectionDigest, int ExcludedChallengedRecordCount = 0);

    private sealed record ScopeDigestBody(string Domain, Guid OrganizationId, Guid RequestedByUserId, string Intent, string Format, string ScopeKind, Guid? FormDefinitionId, IReadOnlyList<Guid>? FormRecordIds,
        bool RelatedRecordsIncluded, bool DocumentsIncluded, IReadOnlyList<Guid>? SelectedFieldDefinitionIds, string PresentationIanaTimeZoneId);

    // Journal bodies: identifiers, codes, counts, flags, digests and times only (never record ids, values, file names or the manifest).
    private sealed record AuthorizedBody(Guid ExportAuthorizationId, Guid ExportJobId, Guid AuthorityUserId, string ExportIntent, string ExportFormat, string ScopeKind, Guid? FormDefinitionId,
        IReadOnlyList<Guid> FormDefinitionIds, int RecordCount, bool RelatedRecordsIncluded, bool DocumentsIncluded, string ScopeDigest, string RecordSetDigest, DateTimeOffset? ScopeExpiresOn,
        DateTimeOffset GenerationDeadlineOn, long AuthorizationRevision, Guid CorrelationId);

    private sealed record ReboundBody(Guid ExportAuthorizationId, Guid ExportJobId, Guid AuthorityUserId, string ScopeDigest, string RecordSetDigest, long AuthorizationRevision, Guid CorrelationId);

    private sealed record RevokedBody(Guid ExportAuthorizationId, Guid ExportJobId, Guid AuthorityUserId, string RevocationReason, string RevokedBy, Guid CorrelationId);

    private sealed record RefusedBody(Guid? ExportAuthorizationId, Guid? ExportJobId, Guid AuthorityUserId, string ExportOperation, string RefusalReason, string? ScopeKind, string? ScopeDigest,
        string? RecordSetDigest, int? RequestedRecordCount, long AuthorizationRevision, Guid CorrelationId);
}

/// <summary>Phase C12 WP1: the export journal event kinds on the audit stream (allowlisted in SecurityCommandTimelineCatalog).</summary>
public static class ExportJournalKinds
{
    public const string Authorized = "ExportAuthorized";
    public const string Rebound = "ExportAuthorizationRebound";
    public const string Published = "ExportPublished";
    public const string DownloadAuthorized = "ExportDownloadAuthorized";
    public const string DownloadStarted = "ExportDownloadStarted";
    public const string Revoked = "ExportAuthorizationRevoked";
    public const string Refused = "ExportRefused";
}
