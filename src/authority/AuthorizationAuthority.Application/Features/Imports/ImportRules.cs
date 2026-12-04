using System.Security.Cryptography;
using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Common.Ports;
using AuthorizationAuthority.Application.Features.SecurityCommands;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.Imports;
using AuthorizationAuthority.Domain.Features.Organizations;
using AuthorizationAuthority.Domain.Features.Sessions;

namespace AuthorizationAuthority.Application.Features.Imports;

/// <summary>
/// Phase C13 WP1 (WP-0 §3.4): the liveness, session, permission, form-version and owner rules shared by the import-authorization
/// service and the <c>RegisterImportedRecords</c> planner. Permissions are decided from the desired-state graph read in the caller's
/// transaction (A6), never from BusinessDb: <c>import_records</c> (the user's own <c>record_importer</c> edge on the form; no team, role or
/// organization relation confers it) and <c>create_record</c> (<see cref="DesiredStateGraph.CanCreateRecord"/>).
/// </summary>
public static class ImportRules
{
    /// <summary>The batch bound of <c>RegisterImportedRecords</c> (OD-C13-4 B).</summary>
    public const int MaximumBatchItems = 25;

    /// <summary>At most this many item paths in one CheckImport request.</summary>
    public const int MaximumCheckedItemPaths = 100;

    /// <summary><c>import_records</c> on the form: a direct user edge of <c>record_importer</c> (schema: <c>permission import_records = record_importer</c>).</summary>
    public static bool CanImportRecords(DesiredStateGraph graph, Guid userId, Guid formDefinitionId)
    {
        ArgumentNullException.ThrowIfNull(graph);
        return graph.HasEdge(ResourceTypeNames.FormDefinition, formDefinitionId, CommandPlanner.RecordImporterRelation, ResourceTypeNames.User, userId);
    }

    public static byte[] SessionDigest(string? base64)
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

    /// <summary>The presented session must be a live Authority session of this caller in this organization (logout, expiry and revocation end it).</summary>
    public static async Task<AuthenticatedSession> RequireSessionAsync(IAuthorityScope scope, Guid organizationId, byte[] sessionDigest, BoundActor bound, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(bound);
        var session = await scope.FindSessionByDigestAsync(sessionDigest, cancellationToken).ConfigureAwait(false);
        if (session is null || session.OrganizationId != organizationId || session.IdentityBindingId != bound.Binding.IdentityBindingId || session.SessionRevokedOn is not null
            || now >= session.SessionExpiresOn || now - session.SessionLastSeenOn > TimeSpan.FromSeconds(session.SessionIdleTimeoutSeconds))
        {
            throw new AuthorityException(ImportErrorCodes.SessionInvalid, 401, false, "the session is not valid");
        }

        return session;
    }

    /// <summary>Unrevoked and unexpired (a revocation is final; an expired authorization is never live again).</summary>
    public static void RequireLive(ImportAuthorization authorization, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(authorization);
        if (authorization.AuthorizationRevokedOn is not null)
        {
            throw new AuthorityException(ImportErrorCodes.AuthorizationRevoked, 409, false, "the import authorization was revoked");
        }

        if (now >= authorization.AuthorizationExpiresOn)
        {
            throw new AuthorityException(ImportErrorCodes.Expired, 410, false, "the import authorization expired");
        }
    }

    /// <summary>Live and of this user (the content guard's test: no session is presented to Prepare and Commit).</summary>
    public static bool IsLiveFor(ImportAuthorization authorization, Guid? authorityUserId, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(authorization);
        return authorityUserId is { } user && authorization.RequestedByAuthorityUserId == user && authorization.AuthorizationRevokedOn is null && now < authorization.AuthorizationExpiresOn;
    }

    /// <summary>
    /// For every form: an active registered form, <c>import_records</c> and <c>create_record</c> held by the user, no pending publication,
    /// and the latest Authority-registered publication (C-188 registry, equal to the latest registered published version) is the given
    /// version with the given layout digest. <paramref name="approving"/>: a missing publication is "not registered" (422) instead of
    /// "changed" (409).
    /// </summary>
    public static async Task RequireFormsAsync(IAuthorityScope scope, Guid organizationId, DesiredStateGraph graph, Guid authorityUserId, IReadOnlyCollection<ImportApprovedFormVersion> forms, bool approving, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(graph);
        ArgumentNullException.ThrowIfNull(forms);
        var archived = false;
        foreach (var form in forms)
        {
            var resource = await scope.FindResourceAsync(organizationId, ResourceTypeNames.FormDefinition, form.FormDefinitionId, cancellationToken).ConfigureAwait(false);
            if (!ResourceLifecycleStates.IsLive(resource))
            {
                throw AuthorityException.NotRegistered("form_definition is not an active registered resource of the organization");
            }

            archived |= ResourceLifecycleStates.IsArchivedForm(resource);
        }

        // Permissions after registration (so a foreign or absent form id never reports a permission state), on every form.
        if (forms.Any(f => !CanImportRecords(graph, authorityUserId, f.FormDefinitionId) || !graph.CanCreateRecord(authorityUserId, f.FormDefinitionId)))
        {
            throw new AuthorityException(ImportErrorCodes.PermissionRequired, 403, false, "import_records and create_record are required on every form of the import");
        }

        if (archived)
        {
            // C16 (OD-AI-7): an archived form of the import takes no records (approval and every registration batch refuse).
            throw SecurityCommands.CommandPlanner.FormArchived();
        }

        foreach (var form in forms)
        {
            if (await scope.FindPendingFormVersionPublicationAsync(organizationId, form.FormDefinitionId, cancellationToken).ConfigureAwait(false) is not null)
            {
                throw VersionChanged("a publication of the form is pending");
            }

            var publication = await scope.ImportAuthorizations.FindLatestRegisteredPublicationAsync(organizationId, form.FormDefinitionId, cancellationToken).ConfigureAwait(false);
            var latest = await scope.FindLatestPublishedFormVersionAsync(organizationId, form.FormDefinitionId, cancellationToken).ConfigureAwait(false);
            if (publication is null || latest is null || latest.FormVersionNumber != publication.FormVersionNumber || !latest.LayoutDigest.AsSpan().SequenceEqual(publication.LayoutDigest))
            {
                throw approving
                    ? new AuthorityException(ImportErrorCodes.FormVersionNotRegistered, 422, false, "the form's current version has no Authority-registered publication")
                    : VersionChanged("the form's current version is not the approved one");
            }

            if (publication.BusinessFormVersionId != form.FormVersionId || !LayoutDigestMatches(publication.LayoutDigest, form.LayoutDigestHex))
            {
                throw VersionChanged("the form's current version or layout digest is not the approved one");
            }
        }
    }

    /// <summary>The owner subject: the importer, or an active team of which the importer is an active member.</summary>
    public static async Task RequireOwnerAsync(IAuthorityScope scope, Guid organizationId, DesiredStateGraph graph, Guid authorityUserId, string ownerSubjectKind, Guid? ownerTeamId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(graph);
        switch (ownerSubjectKind)
        {
            case ImportOwnerKinds.User when ownerTeamId is null:
                return;
            case ImportOwnerKinds.Team when ownerTeamId is { } teamId:
                var team = await scope.FindResourceAsync(organizationId, ResourceTypeNames.Team, teamId, cancellationToken).ConfigureAwait(false);
                if (team is null || team.ResourceLifecycleState != ResourceLifecycleStates.Active || !graph.IsTeamMember(authorityUserId, teamId))
                {
                    throw new AuthorityException(ImportErrorCodes.OwnerNotAvailable, 403, false, "the owner team is not a team of which the importer is an active member");
                }

                return;
            default:
                throw new AuthorityException(ImportErrorCodes.ApprovalInvalid, 422, false, "owner_subject_kind User (no team) or Team (with owner_team_id)");
        }
    }

    public static bool LayoutDigestMatches(byte[] digest, string? hex) =>
        EnterpriseForms.Integrity.Imports.ImportApprovedItemSetV1.IsDigestHex(hex) && CryptographicOperations.FixedTimeEquals(digest, Convert.FromHexString(hex!));

    public static bool DigestMatches(byte[] digest, string? hex) => LayoutDigestMatches(digest, hex);

    private static AuthorityException VersionChanged(string detail) => new(ImportErrorCodes.FormVersionChanged, 409, false, detail);
}
