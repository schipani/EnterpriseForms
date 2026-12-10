using AuthorizationAuthority.Application.Common.Ports;
using AuthorizationAuthority.Domain.Features.DocumentSecurity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace AuthorizationAuthority.Infrastructure.Persistence;

/// <summary>BL-DOCSEC-01 DS-1: EF Core implementation of <see cref="IDocumentSecurityStore"/> on the scope's own context and transaction.</summary>
internal sealed class DocumentSecurityStore(AuthorityDbContext context) : IDocumentSecurityStore
{
    /// <summary>The manifest item kind code of an attachment leaf (ManifestItemKind.Attachment).</summary>
    private const byte AttachmentKindCode = (byte)AuthorizationAuthority.Contracts.V1.ManifestItemKind.Attachment;

    public async Task<OrganizationDocumentSecurityPolicy?> FindPolicyAsync(Guid organizationId, CancellationToken cancellationToken) =>
        context.OrganizationDocumentSecurityPolicies.Local.FirstOrDefault(p => p.OrganizationId == organizationId)
        ?? await context.OrganizationDocumentSecurityPolicies.AsTracking().FirstOrDefaultAsync(p => p.OrganizationId == organizationId, cancellationToken).ConfigureAwait(false);

    public void AddPolicy(OrganizationDocumentSecurityPolicy policy) => context.OrganizationDocumentSecurityPolicies.Add(policy);

    public async Task<DocumentAttachmentIntent?> FindIntentAsync(Guid organizationId, Guid documentAttachmentIntentId, CancellationToken cancellationToken) =>
        context.DocumentAttachmentIntents.Local.FirstOrDefault(i => i.OrganizationId == organizationId && i.DocumentAttachmentIntentId == documentAttachmentIntentId)
        ?? await context.DocumentAttachmentIntents.AsTracking().FirstOrDefaultAsync(i => i.OrganizationId == organizationId && i.DocumentAttachmentIntentId == documentAttachmentIntentId, cancellationToken).ConfigureAwait(false);

    public async Task<List<DocumentAttachmentIntent>> GetOpenIntentsAsync(Guid organizationId, IReadOnlyCollection<Guid> fileAttachmentIds, CancellationToken cancellationToken)
    {
        if (fileAttachmentIds.Count == 0)
        {
            return [];
        }

        var ids = fileAttachmentIds.Distinct().ToList();
        return await context.DocumentAttachmentIntents.AsTracking()
            .Where(i => i.OrganizationId == organizationId && i.IntentStateName == DocumentIntentStateNames.Open && ids.Contains(i.FileAttachmentId))
            .OrderBy(i => i.DocumentAttachmentIntentId)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<List<DocumentAttachmentIntent>> GetConsumedIntentsForAttachmentAsync(Guid organizationId, Guid fileAttachmentId, CancellationToken cancellationToken) =>
        await context.DocumentAttachmentIntents.AsNoTracking()
            .Where(i => i.OrganizationId == organizationId && i.FileAttachmentId == fileAttachmentId && i.IntentStateName == DocumentIntentStateNames.Consumed)
            .OrderBy(i => i.DocumentAttachmentIntentId)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

    public async Task<List<DocumentAttachmentIntent>> GetConsumedImportIntentsAsync(Guid organizationId, Guid importAuthorizationId, Guid formRecordId, CancellationToken cancellationToken) =>
        await context.DocumentAttachmentIntents.AsNoTracking()
            .Where(i => i.OrganizationId == organizationId && i.ImportAuthorizationId == importAuthorizationId && i.FormRecordId == formRecordId
                && i.IntentKindName == AuthorizationAuthority.Contracts.V1.DocumentIntentKinds.Import && i.IntentStateName == DocumentIntentStateNames.Consumed)
            .OrderBy(i => i.DocumentAttachmentIntentId)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

    public Task<bool> AnyIntentForAttachmentAsync(Guid organizationId, Guid fileAttachmentId, CancellationToken cancellationToken) =>
        context.DocumentAttachmentIntents.AnyAsync(i => i.OrganizationId == organizationId && i.FileAttachmentId == fileAttachmentId, cancellationToken);

    public Task<bool> NewAttachmentIntentExistsAsync(Guid organizationId, Guid fileAttachmentId, CancellationToken cancellationToken) =>
        context.DocumentAttachmentIntents.AnyAsync(i => i.OrganizationId == organizationId && i.FileAttachmentId == fileAttachmentId && i.ReplacedAttachmentVersionNumber == null, cancellationToken);

    public void AddIntent(DocumentAttachmentIntent intent) => context.DocumentAttachmentIntents.Add(intent);

    public async Task<List<DocumentAttachmentIntent>> GetOpenIntentsExpiredBeforeAsync(DateTimeOffset expiredBefore, int limit, CancellationToken cancellationToken) =>
        await context.DocumentAttachmentIntents.AsTracking()
            .Where(i => i.IntentStateName == DocumentIntentStateNames.Open && i.IntentExpiresOn < expiredBefore)
            .OrderBy(i => i.IntentExpiresOn).ThenBy(i => i.DocumentAttachmentIntentId)
            .Take(limit)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

    public async Task<List<DocumentSecurityRegistration>> GetRegistrationsAsync(Guid organizationId, IReadOnlyCollection<Guid> fileAttachmentIds, CancellationToken cancellationToken)
    {
        if (fileAttachmentIds.Count == 0)
        {
            return [];
        }

        var ids = fileAttachmentIds.Distinct().ToList();
        var stored = await context.DocumentSecurityRegistrations.AsTracking()
            .Where(r => r.OrganizationId == organizationId && ids.Contains(r.FileAttachmentId))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        // Registrations added in this transaction and not yet saved (a commit creating several) are visible too.
        var added = context.DocumentSecurityRegistrations.Local.Where(r => r.OrganizationId == organizationId && ids.Contains(r.FileAttachmentId) && !stored.Contains(r));
        return [.. stored, .. added];
    }

    public void AddRegistration(DocumentSecurityRegistration registration) => context.DocumentSecurityRegistrations.Add(registration);

    public async Task<HashSet<Guid>> GetLegacyAttachmentIdsAsync(Guid organizationId, IReadOnlyCollection<Guid> fileAttachmentIds, CancellationToken cancellationToken)
    {
        if (fileAttachmentIds.Count == 0)
        {
            return [];
        }

        var ids = fileAttachmentIds.Distinct().ToList();
        return [.. await context.DocumentSecurityLegacyAttachments
            .Where(l => l.OrganizationId == organizationId && ids.Contains(l.FileAttachmentId))
            .Select(l => l.FileAttachmentId)
            .ToListAsync(cancellationToken).ConfigureAwait(false)];
    }

    public void AddLegacyAttachments(IEnumerable<DocumentSecurityLegacyAttachment> rows) => context.DocumentSecurityLegacyAttachments.AddRange(rows);

    public async Task<List<(Guid FormRecordId, Guid FileAttachmentId)>> GetCurrentAttachmentLeavesAsync(Guid organizationId, CancellationToken cancellationToken)
    {
        var rows = await (from head in context.ContentHeads
                          join leaf in context.ManifestLeaves on head.CurrentRecordManifestCommitId equals leaf.RecordManifestCommitId
                          where head.OrganizationId == organizationId && leaf.ManifestItemKindCode == AttachmentKindCode
                          select new { head.FormRecordId, leaf.ManifestItemId })
            .Distinct()
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. rows.Select(r => (r.FormRecordId, r.ManifestItemId))];
    }

    public async Task<List<(Guid FormRecordId, Guid FileAttachmentId)>> GetAcceptedAttachmentLeavesPageAsync(Guid organizationId, (Guid FileAttachmentId, Guid FormRecordId)? after, int limit, CancellationToken cancellationToken)
    {
        var pairs = (from commit in context.ManifestCommits
                     join leaf in context.ManifestLeaves on commit.RecordManifestCommitId equals leaf.RecordManifestCommitId
                     where commit.OrganizationId == organizationId && leaf.ManifestItemKindCode == AttachmentKindCode
                     select new { commit.FormRecordId, FileAttachmentId = leaf.ManifestItemId })
            .Distinct();
        if (after is { } last)
        {
            pairs = pairs.Where(p => p.FileAttachmentId.CompareTo(last.FileAttachmentId) > 0 || (p.FileAttachmentId == last.FileAttachmentId && p.FormRecordId.CompareTo(last.FormRecordId) > 0));
        }

        var rows = await pairs.OrderBy(p => p.FileAttachmentId).ThenBy(p => p.FormRecordId).Take(limit).ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. rows.Select(r => (r.FormRecordId, r.FileAttachmentId))];
    }

    public async Task<(int AttachmentCount, int RecordCount)> CountCurrentAttachmentsWithoutVersionEvidenceAsync(Guid organizationId, CancellationToken cancellationToken)
    {
        var rows = await (from head in context.ContentHeads
                          join leaf in context.ManifestLeaves on head.CurrentRecordManifestCommitId equals leaf.RecordManifestCommitId
                          where head.OrganizationId == organizationId && head.ContentHeadPurgedOn == null && leaf.ManifestItemKindCode == AttachmentKindCode && leaf.AttachmentVersionNumber == null
                          select new { head.FormRecordId, leaf.ManifestItemId })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return (rows.Select(r => r.ManifestItemId).Distinct().Count(), rows.Select(r => r.FormRecordId).Distinct().Count());
    }

    public async Task<List<DocumentSecurityRegistration>> GetOrganizationRegistrationsAsync(Guid organizationId, CancellationToken cancellationToken) =>
        await context.DocumentSecurityRegistrations.Where(r => r.OrganizationId == organizationId).ToListAsync(cancellationToken).ConfigureAwait(false);

    public async Task<List<DocumentSecurityLegacyAttachment>> GetOrganizationLegacyAttachmentsAsync(Guid organizationId, CancellationToken cancellationToken) =>
        await context.DocumentSecurityLegacyAttachments.Where(l => l.OrganizationId == organizationId).OrderBy(l => l.FileAttachmentId).ToListAsync(cancellationToken).ConfigureAwait(false);

    // ---- BL-DOCSEC-01 DS-2a ----

    private static readonly string[] LineageCounterScopes = [DocumentPinAttemptScopes.UserDocumentWindow, DocumentPinAttemptScopes.UserDocumentConsecutive];

    public async Task<List<DocumentSecurityRegistration>> GetRecordRegistrationsAsync(Guid organizationId, Guid formRecordId, CancellationToken cancellationToken)
    {
        var stored = await context.DocumentSecurityRegistrations.AsTracking()
            .Where(r => r.OrganizationId == organizationId && r.FormRecordId == formRecordId)
            .OrderBy(r => r.FileAttachmentId)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var added = context.DocumentSecurityRegistrations.Local.Where(r => r.OrganizationId == organizationId && r.FormRecordId == formRecordId && !stored.Contains(r));
        return [.. stored, .. added];
    }

    public async Task<List<DocumentSecurityRegistration>> GetLineageRegistrationsAsync(Guid organizationId, Guid pinProtectionLineageId, CancellationToken cancellationToken) =>
        await context.DocumentSecurityRegistrations.AsNoTracking()
            .Where(r => r.OrganizationId == organizationId && r.PinProtectionLineageId == pinProtectionLineageId)
            .OrderBy(r => r.FileAttachmentId)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

    public async Task<List<DocumentAttachmentIntent>> GetRecordOpenIntentsAsync(Guid organizationId, Guid formRecordId, CancellationToken cancellationToken) =>
        await context.DocumentAttachmentIntents.AsTracking()
            .Where(i => i.OrganizationId == organizationId && i.FormRecordId == formRecordId && i.IntentStateName == DocumentIntentStateNames.Open)
            .OrderBy(i => i.DocumentAttachmentIntentId)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

    public void AddUnlock(DocumentAccessUnlock unlock) => context.DocumentAccessUnlocks.Add(unlock);

    public async Task<List<DocumentAccessUnlock>> GetUnrevokedUnlocksAsync(Guid organizationId, Guid fileAttachmentId, Guid authorityUserId, Guid authenticatedSessionId, CancellationToken cancellationToken) =>
        await context.DocumentAccessUnlocks.AsTracking()
            .Where(u => u.OrganizationId == organizationId && u.FileAttachmentId == fileAttachmentId && u.AuthorityUserId == authorityUserId
                && u.AuthenticatedSessionId == authenticatedSessionId && u.UnlockRevokedOn == null)
            .OrderBy(u => u.DocumentAccessUnlockId)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

    public async Task<List<DocumentAccessUnlock>> GetUnrevokedUnlocksForAttachmentsAsync(Guid organizationId, IReadOnlyCollection<Guid> fileAttachmentIds, CancellationToken cancellationToken)
    {
        if (fileAttachmentIds.Count == 0)
        {
            return [];
        }

        var ids = fileAttachmentIds.Distinct().ToList();
        return await context.DocumentAccessUnlocks.AsTracking()
            .Where(u => u.OrganizationId == organizationId && ids.Contains(u.FileAttachmentId) && u.UnlockRevokedOn == null)
            .OrderBy(u => u.DocumentAccessUnlockId)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<List<DocumentAccessUnlock>> GetOrganizationUnrevokedUnlocksAsync(Guid organizationId, CancellationToken cancellationToken) =>
        await context.DocumentAccessUnlocks.AsTracking()
            .Where(u => u.OrganizationId == organizationId && u.UnlockRevokedOn == null)
            .OrderBy(u => u.DocumentAccessUnlockId)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

    public async Task<List<DocumentPinAttempt>> ReadAttemptsAsync(Guid organizationId, Guid authorityUserId, Guid pinProtectionLineageId, CancellationToken cancellationToken) =>
        await context.DocumentPinAttempts.AsNoTracking()
            .Where(a => a.OrganizationId == organizationId && a.AuthorityUserId == authorityUserId && (a.PinProtectionLineageId == pinProtectionLineageId || a.PinProtectionLineageId == Guid.Empty))
            .ToListAsync(cancellationToken).ConfigureAwait(false);

    public async Task<List<DocumentPinAttempt>> ReadLineageAttemptsAsync(Guid organizationId, Guid pinProtectionLineageId, CancellationToken cancellationToken) =>
        await context.DocumentPinAttempts.AsNoTracking()
            .Where(a => a.OrganizationId == organizationId && a.PinProtectionLineageId == pinProtectionLineageId)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

    public async Task<DocumentPinAttempt> IncrementAttemptAsync(Guid organizationId, string attemptScopeName, Guid authorityUserId, Guid pinProtectionLineageId, DateTimeOffset now, TimeSpan? window, Guid reservationId,
        CancellationToken cancellationToken, TimeSpan? evaluationBound = null)
    {
        await using var command = context.Database.GetDbConnection().CreateCommand();
        command.Transaction = context.Database.CurrentTransaction?.GetDbTransaction();
        command.CommandText = """
            INSERT INTO authority.document_pin_attempts AS a (document_pin_attempt_id, organization_id, attempt_scope_name, authority_user_id, pin_protection_lineage_id,
                attempt_window_started_on, attempt_failure_count, attempt_last_failure_on, attempt_last_reservation_id, attempt_row_modified_on, attempt_pending_reservation_count)
            VALUES (@attempt_id, @organization_id, @scope_name, @user_id, @lineage_id, @now, 1, @now, @reservation_id, @now, CASE WHEN @tracked THEN 1 ELSE 0 END)
            ON CONFLICT (organization_id, attempt_scope_name, authority_user_id, pin_protection_lineage_id) DO UPDATE SET
                attempt_window_started_on = CASE WHEN @windowed AND a.attempt_window_started_on <= @now - @window THEN @now ELSE a.attempt_window_started_on END,
                attempt_failure_count = CASE WHEN @windowed AND a.attempt_window_started_on <= @now - @window THEN 1 ELSE a.attempt_failure_count + 1 END,
                attempt_last_failure_on = @now,
                attempt_last_reservation_id = @reservation_id,
                attempt_row_modified_on = @now,
                attempt_pending_reservation_count = CASE WHEN NOT @tracked THEN a.attempt_pending_reservation_count
                    WHEN a.attempt_last_failure_on IS NULL OR a.attempt_last_failure_on <= @now - @bound THEN 1
                    ELSE a.attempt_pending_reservation_count + 1 END
            RETURNING document_pin_attempt_id, attempt_window_started_on, attempt_failure_count, attempt_last_failure_on, attempt_lockout_until, user_document_blocked_on,
                alert_last_raised_on, attempt_last_reservation_id, attempt_row_modified_on, attempt_pending_reservation_count
            """;
        Add(command, "attempt_id", Guid.CreateVersion7());
        Add(command, "organization_id", organizationId);
        Add(command, "scope_name", attemptScopeName);
        Add(command, "user_id", authorityUserId);
        Add(command, "lineage_id", pinProtectionLineageId);
        Add(command, "now", now, System.Data.DbType.DateTimeOffset);
        Add(command, "reservation_id", reservationId);
        Add(command, "windowed", window is not null);
        Add(command, "window", window ?? TimeSpan.Zero);
        Add(command, "tracked", evaluationBound is not null);
        Add(command, "bound", evaluationBound ?? TimeSpan.Zero);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            throw new InvalidOperationException("the attempt reservation returned no row");
        }

        DateTimeOffset? Optional(int ordinal) => reader.IsDBNull(ordinal) ? null : reader.GetFieldValue<DateTimeOffset>(ordinal);
        return new DocumentPinAttempt
        {
            DocumentPinAttemptId = reader.GetGuid(0),
            OrganizationId = organizationId,
            AttemptScopeName = attemptScopeName,
            AuthorityUserId = authorityUserId,
            PinProtectionLineageId = pinProtectionLineageId,
            AttemptWindowStartedOn = reader.GetFieldValue<DateTimeOffset>(1),
            AttemptFailureCount = reader.GetInt32(2),
            AttemptLastFailureOn = Optional(3),
            AttemptLockoutUntil = Optional(4),
            UserDocumentBlockedOn = Optional(5),
            AlertLastRaisedOn = Optional(6),
            AttemptLastReservationId = reader.IsDBNull(7) ? null : reader.GetGuid(7),
            AttemptRowModifiedOn = reader.GetFieldValue<DateTimeOffset>(8),
            AttemptPendingReservationCount = reader.GetInt32(9),
        };
    }

    public async Task ChangeAttemptAsync(Guid organizationId, string attemptScopeName, Guid authorityUserId, Guid pinProtectionLineageId, DocumentPinAttemptChange change, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(change);
        await using var command = context.Database.GetDbConnection().CreateCommand();
        command.Transaction = context.Database.CurrentTransaction?.GetDbTransaction();
        command.CommandText = """
            UPDATE authority.document_pin_attempts SET
                attempt_failure_count = CASE WHEN @reset THEN 0 ELSE GREATEST(attempt_failure_count + @delta, 0) END,
                attempt_window_started_on = COALESCE(@align_window::timestamptz, attempt_window_started_on),
                attempt_lockout_until = CASE WHEN @clear_lockout THEN NULL ELSE COALESCE(@lockout_until::timestamptz, attempt_lockout_until) END,
                user_document_blocked_on = CASE WHEN @clear_block THEN NULL ELSE COALESCE(user_document_blocked_on, @blocked_on::timestamptz) END,
                alert_last_raised_on = COALESCE(@alert_raised_on::timestamptz, alert_last_raised_on),
                attempt_pending_reservation_count = GREATEST(attempt_pending_reservation_count + @pending_delta, 0),
                attempt_row_modified_on = @now
            WHERE organization_id = @organization_id AND attempt_scope_name = @scope_name AND authority_user_id = @user_id AND pin_protection_lineage_id = @lineage_id
            """;
        Add(command, "reset", change.ResetFailureCount);
        Add(command, "delta", change.FailureCountDelta);
        Add(command, "clear_lockout", change.ClearLockout);
        Add(command, "lockout_until", change.SetLockoutUntil, System.Data.DbType.DateTimeOffset);
        Add(command, "clear_block", change.ClearBlock);
        Add(command, "blocked_on", change.SetBlockedOn, System.Data.DbType.DateTimeOffset);
        Add(command, "alert_raised_on", change.SetAlertRaisedOn, System.Data.DbType.DateTimeOffset);
        Add(command, "pending_delta", change.PendingReservationDelta);
        Add(command, "align_window", change.AlignWindowOn, System.Data.DbType.DateTimeOffset);
        Add(command, "now", now, System.Data.DbType.DateTimeOffset);
        Add(command, "organization_id", organizationId);
        Add(command, "scope_name", attemptScopeName);
        Add(command, "user_id", authorityUserId);
        Add(command, "lineage_id", pinProtectionLineageId);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public Task ResetLineageCountersAsync(Guid organizationId, Guid pinProtectionLineageId, DateTimeOffset now, CancellationToken cancellationToken) =>
        LineageUpdateAsync("""
            UPDATE authority.document_pin_attempts SET attempt_failure_count = 0, attempt_lockout_until = NULL, attempt_row_modified_on = @now
            WHERE organization_id = @organization_id AND pin_protection_lineage_id = @lineage_id AND attempt_scope_name = ANY(@scopes)
            """, organizationId, pinProtectionLineageId, now, LineageCounterScopes, cancellationToken);

    public Task ClearLineageAttemptsAsync(Guid organizationId, Guid pinProtectionLineageId, DateTimeOffset now, CancellationToken cancellationToken) =>
        LineageUpdateAsync("""
            UPDATE authority.document_pin_attempts SET attempt_failure_count = 0, attempt_lockout_until = NULL, user_document_blocked_on = NULL, attempt_row_modified_on = @now
            WHERE organization_id = @organization_id AND pin_protection_lineage_id = @lineage_id AND attempt_scope_name = ANY(@scopes)
            """, organizationId, pinProtectionLineageId, now, [.. LineageCounterScopes, DocumentPinAttemptScopes.DocumentAllUsersAlert], cancellationToken);

    private async Task LineageUpdateAsync(string sql, Guid organizationId, Guid pinProtectionLineageId, DateTimeOffset now, string[] scopes, CancellationToken cancellationToken)
    {
        await using var command = context.Database.GetDbConnection().CreateCommand();
        command.Transaction = context.Database.CurrentTransaction?.GetDbTransaction();
        command.CommandText = sql;
        Add(command, "now", now, System.Data.DbType.DateTimeOffset);
        Add(command, "organization_id", organizationId);
        Add(command, "lineage_id", pinProtectionLineageId);
        Add(command, "scopes", scopes);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static void Add(System.Data.Common.DbCommand command, string name, object? value, System.Data.DbType? type = null)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value ?? DBNull.Value;
        if (type is { } dbType)
        {
            parameter.DbType = dbType;
        }

        command.Parameters.Add(parameter);
    }
}
