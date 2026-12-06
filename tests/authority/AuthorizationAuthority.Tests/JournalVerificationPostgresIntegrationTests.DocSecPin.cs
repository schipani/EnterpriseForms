using AuthorizationAuthority.Application.Common.Ports;
using AuthorizationAuthority.Domain.Features.DocumentSecurity;
using Npgsql;
using Xunit;

namespace AuthorizationAuthority.Tests;

/// <summary>
/// BL-DOCSEC-01 DS-2a (C-254) on a disposable PostgreSQL 18 with the real Authority migrations and runtime grants (started by
/// <c>scripts/dev/sec-bl-01-wp4-pg-azurite-gate.ps1</c>): what the in-memory store cannot prove. The registration guard (identity and origin
/// kept, revisions never go back, a lineage is permanent, a protection change advances both revisions, a verifier re-computation advances
/// nothing, Sealed never changes), the unlock guard (only live to revoked; everything bound is immutable; at most 30 minutes), the pending
/// verifier of a Protected intent (never replaced, only purged on close), no runtime DELETE of any of them, and the throttle counters: the
/// reservation is one atomic statement (parallel reservations count every failure exactly once), a committed reservation survives the
/// rollback of a later transaction (a crash after the reservation counts as a failure), and an uncommitted one does not count.
/// Synthetic data only; Development/Testing evidence, not production evidence.
/// </summary>
public sealed partial class JournalVerificationPostgresIntegrationTests
{
    private const string Registration = "UPDATE authority.document_security_registrations SET ";
    private const string ByRegistration = " WHERE document_security_registration_id = @row";

    private const string ProtectedColumns =
        "document_security_level = 'Protected', pin_protection_state_name = 'Active', pin_protection_lineage_id = '0199a2b3-c4d5-7e6f-8123-456789abcd21', "
        + "pin_secret_verifier = decode(repeat('a1', 32), 'hex'), pin_hash_salt = decode(repeat('b2', 16), 'hex'), pin_hash_parameters_version = 1, pin_protection_key_version = 1, "
        + "pin_protection_key_version_reference = 'synthetic-k-pin-1'";

    private static string RegistrationInsert(string level) =>
        "INSERT INTO authority.document_security_registrations (document_security_registration_id, organization_id, form_record_id, file_attachment_id, document_security_level, "
        + "registration_revision, registered_by_content_change_operation_id, registered_on_content_revision, registration_created_on) VALUES (@row, @org, gen_random_uuid(), gen_random_uuid(), "
        + "'" + level + "', 1, gen_random_uuid(), 2, now())";

    [Fact]
    public async Task DocSecPinRegistrationGuardRefusesForbiddenRuntimeChanges()
    {
        Require();
        var org = await DocSecOrganizationAsync();
        var row = Guid.CreateVersion7();
        Assert.Equal(1, await DocSecRuntimeSqlAsync(RegistrationInsert("Secured"), org, row));

        // Protect without advancing the credential revision: refused; advancing both: accepted.
        Assert.Contains("advances the registration and credential revisions",
            await DocSecRefusalAsync(Registration + ProtectedColumns + ", registration_revision = 2" + ByRegistration, org, row), StringComparison.Ordinal);
        Assert.Equal(1, await DocSecRuntimeSqlAsync(Registration + ProtectedColumns + ", registration_revision = 2, pin_credential_revision = 1" + ByRegistration, org, row));

        // A verifier re-computation under a new key version (same salt and state) advances nothing and is accepted.
        Assert.Equal(1, await DocSecRuntimeSqlAsync(
            Registration + "pin_secret_verifier = decode(repeat('c3', 32), 'hex'), pin_protection_key_version = 2, pin_protection_key_version_reference = 'synthetic-k-pin-2'" + ByRegistration, org, row));
        // A new salt (a PIN change) without advancing both revisions: refused.
        Assert.Contains("advances the registration and credential revisions",
            await DocSecRefusalAsync(Registration + "pin_hash_salt = decode(repeat('d4', 16), 'hex'), registration_revision = 3" + ByRegistration, org, row), StringComparison.Ordinal);
        Assert.Equal(1, await DocSecRuntimeSqlAsync(Registration + "pin_hash_salt = decode(repeat('d4', 16), 'hex'), registration_revision = 3, pin_credential_revision = 2" + ByRegistration, org, row));

        Assert.Contains("never go back", await DocSecRefusalAsync(Registration + "registration_revision = 1" + ByRegistration, org, row), StringComparison.Ordinal);
        Assert.Contains("never go back", await DocSecRefusalAsync(Registration + "pin_credential_revision = 1" + ByRegistration, org, row), StringComparison.Ordinal);
        Assert.Contains("lineage is permanent", await DocSecRefusalAsync(Registration + "pin_protection_lineage_id = gen_random_uuid()" + ByRegistration, org, row), StringComparison.Ordinal);
        Assert.Contains("keeps its identity and origin", await DocSecRefusalAsync(Registration + "file_attachment_id = gen_random_uuid()" + ByRegistration, org, row), StringComparison.Ordinal);
        Assert.Contains("keeps its identity and origin", await DocSecRefusalAsync(Registration + "organization_id = gen_random_uuid()" + ByRegistration, org, row), StringComparison.Ordinal);
        // An Active protection missing any verifier column violates the shape constraint (a NULL comparison fails it, never passes as unknown).
        foreach (var missing in new[] { "pin_secret_verifier = NULL", "pin_hash_salt = NULL, registration_revision = 4, pin_credential_revision = 3", "pin_hash_parameters_version = NULL", "pin_protection_key_version = NULL" })
        {
            Assert.StartsWith("23514", await DocSecRefusalAsync(Registration + missing + ByRegistration, org, row), StringComparison.Ordinal);
        }


        // Unprotect (Removed keeps the lineage, drops every verifier column) advancing both revisions: accepted; never deleted.
        Assert.Equal(1, await DocSecRuntimeSqlAsync(
            Registration + "document_security_level = 'Secured', pin_protection_state_name = 'Removed', pin_secret_verifier = NULL, pin_hash_salt = NULL, pin_hash_parameters_version = NULL, "
            + "pin_protection_key_version = NULL, pin_protection_key_version_reference = NULL, registration_revision = 4, pin_credential_revision = 3" + ByRegistration, org, row));
        Assert.StartsWith("42501", await DocSecRefusalAsync("DELETE FROM authority.document_security_registrations" + ByRegistration, org, row), StringComparison.Ordinal);

        // A Sealed registration never changes.
        var sealedRow = Guid.CreateVersion7();
        Assert.Equal(1, await DocSecRuntimeSqlAsync(RegistrationInsert("Sealed"), org, sealedRow));
        Assert.Contains("Sealed registration never changes",
            await DocSecRefusalAsync(Registration + "document_security_level = 'Secured', registration_revision = 2, pin_credential_revision = 1" + ByRegistration, org, sealedRow), StringComparison.Ordinal);

        // A registration created by an owner command names that command and no content operation (and never both).
        Assert.Equal(1, await DocSecRuntimeSqlAsync(
            "INSERT INTO authority.document_security_registrations (document_security_registration_id, organization_id, form_record_id, file_attachment_id, document_security_level, "
            + "registration_revision, registered_by_security_command_id, registered_on_content_revision, registration_created_on) VALUES (@row, @org, gen_random_uuid(), gen_random_uuid(), "
            + "'Secured', 1, gen_random_uuid(), 0, now())", org, Guid.CreateVersion7()));
        Assert.StartsWith("23514", await DocSecRefusalAsync(
            "INSERT INTO authority.document_security_registrations (document_security_registration_id, organization_id, form_record_id, file_attachment_id, document_security_level, "
            + "registration_revision, registered_by_content_change_operation_id, registered_by_security_command_id, registered_on_content_revision, registration_created_on) VALUES (@row, @org, "
            + "gen_random_uuid(), gen_random_uuid(), 'Secured', 1, gen_random_uuid(), gen_random_uuid(), 2, now())", org, Guid.CreateVersion7()), StringComparison.Ordinal);
    }

    private const string Unlock = "UPDATE authority.document_access_unlocks SET ";
    private const string ByUnlock = " WHERE document_access_unlock_id = @row";

    private static string UnlockInsert(string session, string lifetime) =>
        "INSERT INTO authority.document_access_unlocks (document_access_unlock_id, organization_id, form_record_id, file_attachment_id, authority_user_id, authenticated_session_id, "
        + "unlock_authorization_revision, unlock_pin_credential_revision, unlock_registration_revision, unlock_record_challenge_policy_version, unlock_created_on, unlock_expires_on) "
        + "VALUES (@row, @org, gen_random_uuid(), gen_random_uuid(), gen_random_uuid(), '" + session + "', 7, 1, 2, 0, now(), now() + interval '" + lifetime + "')";

    [Fact]
    public async Task DocSecPinUnlockGuardRefusesForbiddenRuntimeChanges()
    {
        Require();
        var org = await DocSecOrganizationAsync();
        var session = Guid.CreateVersion7();
        // The session row is seeded by the administrator (its identity binding is not under test).
        await AdminSqlAsync(
            "INSERT INTO authority.authenticated_sessions (authenticated_session_id, organization_id, identity_binding_id, session_secret_digest, session_created_on, session_expires_on, "
            + $"session_last_seen_on, session_idle_timeout_seconds, created_by_workload_name) VALUES ('{session:D}', @org, gen_random_uuid(), decode(md5('{session:D}') || md5('{session:N}'), 'hex'), now(), "
            + "now() + interval '8 hours', now(), 1800, 'bl-docsec-01 synthetic')",
            org);

        var unlock = Guid.CreateVersion7();
        Assert.Equal(1, await DocSecRuntimeSqlAsync(UnlockInsert(session.ToString("D"), "15 minutes"), org, unlock));
        // An unlock never outlives 30 minutes.
        Assert.StartsWith("23514", await DocSecRefusalAsync(UnlockInsert(session.ToString("D"), "31 minutes"), org, Guid.CreateVersion7()), StringComparison.Ordinal);
        // An unlock bound to a session that does not exist is refused by its foreign key.
        Assert.StartsWith("23503", await DocSecRefusalAsync(UnlockInsert(Guid.CreateVersion7().ToString("D"), "15 minutes"), org, Guid.CreateVersion7()), StringComparison.Ordinal);

        foreach (var change in new[]
                 {
                     "unlock_expires_on = unlock_expires_on + interval '1 minute'", "unlock_authorization_revision = 8", "unlock_pin_credential_revision = 2",
                     "unlock_registration_revision = 3", "unlock_record_challenge_policy_version = 1", "authority_user_id = gen_random_uuid()", "file_attachment_id = gen_random_uuid()",
                 })
        {
            Assert.Contains("keeps what it was issued with", await DocSecRefusalAsync(Unlock + change + ByUnlock, org, unlock), StringComparison.Ordinal);
        }

        Assert.StartsWith("23514", await DocSecRefusalAsync(Unlock + "unlock_revoked_on = now()" + ByUnlock, org, unlock), StringComparison.Ordinal); // a reason is required
        Assert.Equal(1, await DocSecRuntimeSqlAsync(Unlock + "unlock_revoked_on = now(), unlock_revocation_reason = '" + AuthorizationAuthority.Contracts.V1.DocumentUnlockRevocationReasons.PinChanged + "'" + ByUnlock, org, unlock));
        Assert.Contains("revoked document unlock is final",
            await DocSecRefusalAsync(Unlock + "unlock_revoked_on = NULL, unlock_revocation_reason = NULL" + ByUnlock, org, unlock), StringComparison.Ordinal);
        Assert.StartsWith("42501", await DocSecRefusalAsync("DELETE FROM authority.document_access_unlocks" + ByUnlock, org, unlock), StringComparison.Ordinal);
        Assert.StartsWith("42501", await DocSecRefusalAsync("DELETE FROM authority.document_pin_attempts WHERE organization_id = @org", org, unlock), StringComparison.Ordinal);
        Assert.StartsWith("42501", await DocSecRefusalAsync("TRUNCATE authority.document_pin_attempts", org, unlock), StringComparison.Ordinal);
    }

    private const string ProtectedIntentInsert =
        "INSERT INTO authority.document_attachment_intents (document_attachment_intent_id, organization_id, form_record_id, form_definition_id, field_definition_id, file_attachment_id, "
        + "intent_kind_name, upload_session_reference, intended_document_security_level, intent_creator_user_id, declared_content_size_bytes, intent_token_digest, intent_state_name, "
        + "intent_authorization_revision, intent_created_on, intent_expires_on, pending_pin_protection_lineage_id, pending_pin_secret_verifier, pending_pin_hash_salt, "
        + "pending_pin_hash_parameters_version, pending_pin_protection_key_version, pending_pin_protection_key_version_reference) VALUES (@row, @org, gen_random_uuid(), gen_random_uuid(), "
        + "gen_random_uuid(), gen_random_uuid(), 'NewDocument', 'session-pin', 'Protected', gen_random_uuid(), 1000, decode(repeat('11', 32), 'hex'), 'Open', 1, now(), "
        + "now() + interval '1 hour', gen_random_uuid(), decode(repeat('a1', 32), 'hex'), decode(repeat('b2', 16), 'hex'), 1, 1, 'synthetic-k-pin-1')";

    [Fact]
    public async Task DocSecPinPendingVerifierIsOnlyPurgedWhenItsIntentCloses()
    {
        Require();
        var org = await DocSecOrganizationAsync();
        const string Intent = "UPDATE authority.document_attachment_intents SET ";
        const string ByIntent = " WHERE document_attachment_intent_id = @row";
        var intent = Guid.CreateVersion7();
        Assert.Equal(1, await DocSecRuntimeSqlAsync(ProtectedIntentInsert, org, intent));
        // A pending verifier only on an Open Protected intent: a Secured intent carrying one violates the shape constraint.
        Assert.StartsWith("23514", await DocSecRefusalAsync(ProtectedIntentInsert.Replace("'Protected'", "'Secured'", StringComparison.Ordinal), org, Guid.CreateVersion7()), StringComparison.Ordinal);

        // A partly missing pending verifier fails the shape constraint (never passes as unknown).
        Assert.StartsWith("23514", await DocSecRefusalAsync(ProtectedIntentInsert.Replace("decode(repeat('a1', 32), 'hex')", "NULL", StringComparison.Ordinal), org, Guid.CreateVersion7()), StringComparison.Ordinal);
        Assert.StartsWith("23514", await DocSecRefusalAsync(ProtectedIntentInsert.Replace(", 1, 1, 'synthetic-k-pin-1')", ", NULL, 1, 'synthetic-k-pin-1')", StringComparison.Ordinal), org, Guid.CreateVersion7()), StringComparison.Ordinal);

        foreach (var change in new[] { "pending_pin_secret_verifier = decode(repeat('c3', 32), 'hex')", "pending_pin_hash_salt = decode(repeat('d4', 16), 'hex')", "pending_pin_protection_lineage_id = gen_random_uuid()" })
        {
            Assert.Contains("only purged, when its intent closes", await DocSecRefusalAsync(Intent + change + ByIntent, org, intent), StringComparison.Ordinal);
        }

        // Purging while the intent stays Open: refused too.
        const string Purge = "pending_pin_protection_lineage_id = NULL, pending_pin_secret_verifier = NULL, pending_pin_hash_salt = NULL, pending_pin_hash_parameters_version = NULL, "
                             + "pending_pin_protection_key_version = NULL, pending_pin_protection_key_version_reference = NULL, pending_pin_credential_revision = NULL";
        Assert.Contains("only purged, when its intent closes", await DocSecRefusalAsync(Intent + Purge + ByIntent, org, intent), StringComparison.Ordinal);
        // Closing without purging violates the shape constraint (a pending verifier only on an Open intent); closing with the purge works.
        Assert.StartsWith("23514", await DocSecRefusalAsync(Intent + "intent_state_name = 'Abandoned', intent_closed_on = now(), intent_closure_reason_code = 'IntentExpired'" + ByIntent, org, intent), StringComparison.Ordinal);
        Assert.Equal(1, await DocSecRuntimeSqlAsync(Intent + "intent_state_name = 'Abandoned', intent_closed_on = now(), intent_closure_reason_code = 'IntentExpired', " + Purge + ByIntent, org, intent));
    }

    [Fact]
    public async Task DocSecPinAttemptReservationsAreAtomicAndCommittedReservationsSurviveARollback()
    {
        Require();
        var org = await DocSecOrganizationAsync();
        var user = Guid.CreateVersion7();
        var lineage = Guid.CreateVersion7();
        var store = RuntimeStore();
        var now = DateTimeOffset.UtcNow;

        async Task<DocumentPinAttempt> ReserveAsync(string scopeName, DateTimeOffset at, TimeSpan? window, bool commit)
        {
            await using var scope = await store.BeginScopeAsync(Ct);
            var row = await scope.DocumentSecurity.IncrementAttemptAsync(org, scopeName, user, lineage, at, window, Guid.CreateVersion7(), Ct);
            if (commit)
            {
                await scope.CommitAsync(Ct);
            }

            return row;
        }

        async Task<List<DocumentPinAttempt>> ReadAsync()
        {
            await using var scope = await store.BeginScopeAsync(Ct);
            return await scope.DocumentSecurity.ReadAttemptsAsync(org, user, lineage, Ct);
        }

        // Twenty parallel reservations of the same counter, each in its own transaction: every one counts exactly once.
        var parallel = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => Task.Run(() => ReserveAsync(DocumentPinAttemptScopes.UserDocumentConsecutive, now, null, true))));
        Assert.Equal(Enumerable.Range(1, 20), parallel.Select(a => a.AttemptFailureCount).Order());
        Assert.Equal(20, Assert.Single(await ReadAsync(), a => a.AttemptScopeName == DocumentPinAttemptScopes.UserDocumentConsecutive).AttemptFailureCount);

        // A reservation whose transaction rolls back (never committed) does not count; a committed one survives a later rolled-back
        // transaction (the verification after a reservation crashing).
        await ReserveAsync(DocumentPinAttemptScopes.UserDocumentConsecutive, now, null, false);
        Assert.Equal(20, Assert.Single(await ReadAsync(), a => a.AttemptScopeName == DocumentPinAttemptScopes.UserDocumentConsecutive).AttemptFailureCount);
        await ReserveAsync(DocumentPinAttemptScopes.UserDocumentWindow, now, TimeSpan.FromMinutes(15), true);
        await using (var crashed = await store.BeginScopeAsync(Ct))
        {
            await crashed.DocumentSecurity.ChangeAttemptAsync(org, DocumentPinAttemptScopes.UserDocumentWindow, user, lineage, new DocumentPinAttemptChange(FailureCountDelta: -1), now, Ct);
            // disposed without commit: the refund of a crashed verification never happens
        }

        Assert.Equal(1, Assert.Single(await ReadAsync(), a => a.AttemptScopeName == DocumentPinAttemptScopes.UserDocumentWindow).AttemptFailureCount);

        // The window restarts the count once it has elapsed (an interval parameter on the real server).
        Assert.Equal(2, (await ReserveAsync(DocumentPinAttemptScopes.UserDocumentWindow, now.AddMinutes(1), TimeSpan.FromMinutes(15), true)).AttemptFailureCount);
        var restarted = await ReserveAsync(DocumentPinAttemptScopes.UserDocumentWindow, now.AddMinutes(16), TimeSpan.FromMinutes(15), true);
        Assert.Equal(1, restarted.AttemptFailureCount);
        Assert.Equal(now.AddMinutes(16).ToUnixTimeMilliseconds(), restarted.AttemptWindowStartedOn.ToUnixTimeMilliseconds());

        // The guarded single-statement changes: a block keeps its first time; a lineage reset keeps the block; a purge clears it.
        var blockedAt = now.AddMinutes(2);
        await using (var change = await store.BeginScopeAsync(Ct))
        {
            await change.DocumentSecurity.ChangeAttemptAsync(org, DocumentPinAttemptScopes.UserDocumentConsecutive, user, lineage, new DocumentPinAttemptChange(SetBlockedOn: blockedAt), now, Ct);
            await change.DocumentSecurity.ChangeAttemptAsync(org, DocumentPinAttemptScopes.UserDocumentConsecutive, user, lineage, new DocumentPinAttemptChange(SetBlockedOn: blockedAt.AddMinutes(5)), now, Ct);
            await change.DocumentSecurity.ChangeAttemptAsync(org, DocumentPinAttemptScopes.UserDocumentWindow, user, lineage, new DocumentPinAttemptChange(SetLockoutUntil: now.AddMinutes(30)), now, Ct);
            await change.DocumentSecurity.ResetLineageCountersAsync(org, lineage, now, Ct);
            await change.CommitAsync(Ct);
        }

        var reset = await ReadAsync();
        var consecutive = Assert.Single(reset, a => a.AttemptScopeName == DocumentPinAttemptScopes.UserDocumentConsecutive);
        Assert.Equal(0, consecutive.AttemptFailureCount);
        Assert.Equal(blockedAt.ToUnixTimeMilliseconds(), consecutive.UserDocumentBlockedOn!.Value.ToUnixTimeMilliseconds());
        Assert.Null(Assert.Single(reset, a => a.AttemptScopeName == DocumentPinAttemptScopes.UserDocumentWindow).AttemptLockoutUntil);

        await using (var purge = await store.BeginScopeAsync(Ct))
        {
            await purge.DocumentSecurity.ClearLineageAttemptsAsync(org, lineage, now, Ct);
            await purge.CommitAsync(Ct);
        }

        Assert.All(await ReadAsync(), a => Assert.Equal((0, (DateTimeOffset?)null, (DateTimeOffset?)null), (a.AttemptFailureCount, a.AttemptLockoutUntil, a.UserDocumentBlockedOn)));
        // A block only on the consecutive scope (shape constraint, through the guarded change).
        await using (var wrong = await store.BeginScopeAsync(Ct))
        {
            await Assert.ThrowsAsync<PostgresException>(() =>
                wrong.DocumentSecurity.ChangeAttemptAsync(org, DocumentPinAttemptScopes.UserDocumentWindow, user, lineage, new DocumentPinAttemptChange(SetBlockedOn: now), now, Ct));
        }
    }
}
