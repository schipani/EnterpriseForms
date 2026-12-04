using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Features.Journal;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.Exports;

namespace AuthorizationAuthority.Application.Features.Exports;

/// <summary>Single-use, session-bound download authorizations (WP-0 §3.4, §3.9; DR-13): Authority-held, so BusinessDb cannot reset or forge them.</summary>
public sealed partial class ExportAuthorizationService
{
    /// <summary>
    /// Issue a download authorization: step-up, the caller's own published and unexpired export, <c>export_records</c> still held.
    /// The id is single-use, bound to the calling session and valid for the configured lifetime (5 minutes). Journal
    /// <c>ExportDownloadAuthorized</c>.
    /// </summary>
    public async Task<ExportDownloadAuthorizationIssued> IssueDownloadAuthorizationAsync(VerifiedActor actor, Guid exportAuthorizationId, IssueExportDownloadRequest request, Guid correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var sessionDigest = SessionDigest(request.SessionDigestBase64);
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var (state, bound, authorization) = await RequireOwnAsync(scope, request.OrganizationId, exportAuthorizationId, actor, cancellationToken, lockOrganization: true).ConfigureAwait(false);
        var session = await RequireSessionAsync(scope, state.OrganizationId, sessionDigest, bound, cancellationToken).ConfigureAwait(false);
        const string operation = "IssueDownloadAuthorization";
        async Task<AuthorityException> Refuse(AuthorityException refusal) => await RefuseLockedAsync(scope, state, authorization.ExportAuthorizationId, authorization.ExportJobId, bound.AuthorityUserId,
            operation, refusal, authorization.ExportScopeKindName, authorization.ScopeDigest, authorization.RecordSetDigest, correlationId, cancellationToken).ConfigureAwait(false);

        try
        {
            stepUp.RequireStepUp(request.StepUpEvidence);
        }
        catch (AuthorityException refused)
        {
            throw await Refuse(refused).ConfigureAwait(false);
        }

        var now = clock.GetUtcNow();
        if (authorization.AuthorizationRevokedOn is not null)
        {
            throw await Refuse(Revoked()).ConfigureAwait(false);
        }

        if (authorization.PublishedOn is null)
        {
            throw await Refuse(NotPublished()).ConfigureAwait(false);
        }

        if (now >= authorization.ArtifactExpiresOn || (authorization.ScopeExpiresOn is { } scopeExpiry && now >= scopeExpiry))
        {
            throw await Refuse(ExpiredError()).ConfigureAwait(false);
        }

        OrganizationGate.RequireOpen(await OrganizationGate.EvaluateAsync(scope, state, cancellationToken).ConfigureAwait(false));
        try
        {
            if (authorization.IsGovernance)
            {
                // Phase C17: a governance export is retrievable only while its grant stays executed and unrevoked (PB13-15).
                await RequireExecutedGrantAsync(scope, state, authorization, organizationLocked: true, correlationId, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await RequireExportPermissionAsync(scope, state, bound, Forms(authorization), organizationLocked: true, correlationId, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (AuthorityException refused) when (refused.ErrorCode is ExportErrorCodes.PermissionRequired or ExportErrorCodes.AuthorizationRevoked)
        {
            throw await Refuse(refused).ConfigureAwait(false);
        }

        // Phase C15: no download authorization for an export holding a record that became challenged.
        if (await AnyChallengedAsync(scope, state.OrganizationId, ResolvedRecords(authorization).Select(r => r.FormRecordId).ToList(), cancellationToken).ConfigureAwait(false))
        {
            throw await Refuse(RecordChallenges.RecordChallengeGate.Required()).ConfigureAwait(false);
        }

        var download = new ExportDownloadAuthorization
        {
            ExportDownloadAuthorizationId = Guid.CreateVersion7(),
            ExportAuthorizationId = authorization.ExportAuthorizationId,
            OrganizationId = state.OrganizationId,
            DownloadAuthenticatedSessionId = session.AuthenticatedSessionId,
            DownloadSessionDigest = sessionDigest,
            DownloadAuthorizationIssuedOn = now,
            DownloadAuthorizationExpiresOn = now.AddSeconds(options.DownloadAuthorizationLifetimeSeconds),
        };
        scope.Exports.AddDownloadAuthorization(download);
        AuditJournal.Append(scope, state, ExportJournalKinds.DownloadAuthorized, new DownloadAuthorizedBody(authorization.ExportAuthorizationId, authorization.ExportJobId, bound.AuthorityUserId,
            download.ExportDownloadAuthorizationId, download.DownloadAuthorizationExpiresOn, correlationId), clock);
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new ExportDownloadAuthorizationIssued(download.ExportDownloadAuthorizationId, authorization.ExportAuthorizationId, download.DownloadAuthorizationExpiresOn, correlationId);
    }

    /// <summary>
    /// Consume a download authorization: unused, unexpired, of this export, presented by the same live session that obtained it, for an
    /// export that is not revoked and not past its artifact expiry or <c>scopeExpiresOn</c>. Sets the consumed time once (a second
    /// consumption is refused) and returns the Authority-held publication the server verifies before the first byte. Journal
    /// <c>ExportDownloadStarted</c>.
    /// </summary>
    public async Task<ExportDownloadAdmission> ConsumeDownloadAuthorizationAsync(VerifiedActor actor, Guid exportAuthorizationId, Guid exportDownloadAuthorizationId, ConsumeExportDownloadRequest request, Guid correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var sessionDigest = SessionDigest(request.SessionDigestBase64);
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var (state, bound, authorization) = await RequireOwnAsync(scope, request.OrganizationId, exportAuthorizationId, actor, cancellationToken, lockOrganization: true).ConfigureAwait(false);
        var session = await RequireSessionAsync(scope, state.OrganizationId, sessionDigest, bound, cancellationToken).ConfigureAwait(false);
        const string operation = "ConsumeDownloadAuthorization";
        async Task<AuthorityException> Refuse(AuthorityException refusal) => await RefuseLockedAsync(scope, state, authorization.ExportAuthorizationId, authorization.ExportJobId, bound.AuthorityUserId,
            operation, refusal, authorization.ExportScopeKindName, authorization.ScopeDigest, authorization.RecordSetDigest, correlationId, cancellationToken).ConfigureAwait(false);

        var now = clock.GetUtcNow();
        var download = await scope.Exports.FindDownloadAuthorizationAsync(exportDownloadAuthorizationId, cancellationToken).ConfigureAwait(false);
        if (download is null || download.ExportAuthorizationId != authorization.ExportAuthorizationId || download.OrganizationId != state.OrganizationId
            || download.DownloadAuthorizationConsumedOn is not null || now >= download.DownloadAuthorizationExpiresOn || download.DownloadAuthenticatedSessionId != session.AuthenticatedSessionId
            || !download.DownloadSessionDigest.AsSpan().SequenceEqual(sessionDigest))
        {
            throw await Refuse(DownloadInvalid()).ConfigureAwait(false);
        }

        if (authorization.AuthorizationRevokedOn is not null)
        {
            throw await Refuse(Revoked()).ConfigureAwait(false);
        }

        if (authorization.PublishedOn is null)
        {
            throw await Refuse(NotPublished()).ConfigureAwait(false);
        }

        if (now >= authorization.ArtifactExpiresOn || (authorization.ScopeExpiresOn is { } scopeExpiry && now >= scopeExpiry))
        {
            throw await Refuse(ExpiredError()).ConfigureAwait(false);
        }

        download.DownloadAuthorizationConsumedOn = now;
        AuditJournal.Append(scope, state, ExportJournalKinds.DownloadStarted, new DownloadStartedBody(authorization.ExportAuthorizationId, authorization.ExportJobId, bound.AuthorityUserId,
            download.ExportDownloadAuthorizationId, Hex(authorization.PublishedManifestSha256!), correlationId), clock);
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new ExportDownloadAdmission(download.ExportDownloadAuthorizationId, authorization.ExportAuthorizationId, authorization.ExportJobId, now, authorization.ScopeExpiresOn,
            state.AuthorizationRevision, ToPublication(authorization)!, correlationId);
    }

    private sealed record DownloadAuthorizedBody(Guid ExportAuthorizationId, Guid ExportJobId, Guid AuthorityUserId, Guid ExportDownloadAuthorizationId, DateTimeOffset DownloadAuthorizationExpiresOn, Guid CorrelationId);

    private sealed record DownloadStartedBody(Guid ExportAuthorizationId, Guid ExportJobId, Guid AuthorityUserId, Guid ExportDownloadAuthorizationId, string ManifestSha256, Guid CorrelationId);
}
