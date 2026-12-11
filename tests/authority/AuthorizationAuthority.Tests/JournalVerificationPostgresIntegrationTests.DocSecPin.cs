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
/// AI review fixes: a protection change and an unlock insert each need the journal entry that authorized them (deferred constraint triggers,
/// M-2; a forged unlock and a silent downgrade are refused), the runtime updates only an unlock's revocation columns, and parallel reservations
/// at the limit are tracked as in flight so that none reads as a crashed tenth attempt (M-1).
/// Synthetic data only; Development/Testing evidence, not production evidence.
/// </summary>
public sealed partial class JournalVerificationPostgresIntegrationTests
{
    private const string Registration = "UPDATE authority.document_security_registrations SET ";
    private const string ByRegistration = " WHERE document_security_registration_id = @row";

    private const string PinLineage = "0199a2b3-c4d5-7e6f-8123-456789abcd21";
    private const string PinVerifierHex = "a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1";
    private const string PinSaltHex = "b2b2b2b2b2b2b2b2b2b2b2b2b2b2b2b2";

    private static string ProtectedColumns(string lineage) =>
        "document_security_level = 'Protected', pin_protection_state_name = 'Active', pin_protection_lineage_id = '" + lineage + "', "
        + "pin_secret_verifier = decode(repeat('a1', 32), 'hex'), pin_hash_salt = decode(repeat('b2', 16), 'hex'), pin_hash_parameters_version = 1, pin_protection_key_version = 1, "
        + "pin_protection_key_version_reference = 'synthetic-k-pin-1'";

    private static string RegistrationInsert(string level, Guid record, Guid attachment) =>
        "INSERT INTO authority.document_security_registrations (document_security_registration_id, organization_id, form_record_id, file_attachment_id, document_security_level, "
        + "registration_revision, registered_by_content_change_operation_id, registered_on_content_revision, registration_created_on) VALUES (@row, @org, '" + record.ToString("D") + "', '"
        + attachment.ToString("D") + "', '" + level + "', 1, gen_random_uuid(), 2, now())";

    private static string ByJournal(Guid entry) => ", protection_change_security_journal_entry_id = '" + entry.ToString("D") + "'";

    private static long docSecJournalRevision = 1_000_000;

    /// <summary>
    /// Appends a synthetic journal entry with the runtime role (G8-4: the runtime appends the journal; a forged entry is therefore possible,
    /// and lands in the hash-chained journal where D-R journal verification detects it). The body sits under "body", as the Authority writes it.
    /// </summary>
    private static async Task<Guid> DocSecJournalEntryAsync(Guid org, string stream, string kind, System.Text.Json.Nodes.JsonObject body)
    {
        var entry = Guid.CreateVersion7();
        await using var connection = new NpgsqlConnection(Runtime);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            "INSERT INTO authority.security_journal_entries (security_journal_entry_id, organization_id, journal_stream_name, journal_stream_revision, journal_event_kind, "
            + "journal_event_body_json, journal_event_digest, archive_delivery_state, archive_attempt_count, journal_created_on) VALUES (@entry, @org, @stream, @revision, @kind, @body, "
            + "@digest, 'Pending', 0, now())", connection);
        command.Parameters.AddWithValue("entry", entry);
        command.Parameters.AddWithValue("org", org);
        command.Parameters.AddWithValue("stream", stream);
        command.Parameters.AddWithValue("revision", Interlocked.Increment(ref docSecJournalRevision));
        command.Parameters.AddWithValue("kind", kind);
        command.Parameters.AddWithValue("body", new System.Text.Json.Nodes.JsonObject { ["body"] = body }.ToJsonString());
        command.Parameters.AddWithValue("digest", System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
        Assert.Equal(1, await command.ExecuteNonQueryAsync(Ct));
        return entry;
    }

    private static Task<Guid> DocSecPinCommandAsync(Guid org, string commandKind, Guid record, Guid attachment, long registrationRevision, long credentialRevision, string level, string? state,
        string? lineage, string? verifierHex = null, int keyVersion = 1, string saltHex = PinSaltHex)
    {
        var payload = new System.Text.Json.Nodes.JsonObject
        {
            ["organization_id"] = org.ToString("D"), ["form_record_id"] = record.ToString("D"), ["file_attachment_id"] = attachment.ToString("D"),
            ["registration_revision"] = registrationRevision, ["pin_credential_revision"] = credentialRevision, ["document_security_level"] = level,
            ["pin_protection_state_name"] = state, ["pin_protection_lineage_id"] = lineage,
        };
        if (verifierHex is not null)
        {
            payload["pin_material"] = new System.Text.Json.Nodes.JsonObject
            {
                ["pin_secret_verifier"] = Convert.ToBase64String(Convert.FromHexString(verifierHex)), ["pin_hash_salt"] = Convert.ToBase64String(Convert.FromHexString(saltHex)),
                ["pin_hash_parameters_version"] = 1, ["pin_protection_key_version"] = keyVersion, ["pin_protection_key_version_reference"] = "synthetic-k-pin-" + keyVersion,
            };
        }

        return DocSecJournalEntryAsync(org, "authorization", "SecurityCommandCommitted", new System.Text.Json.Nodes.JsonObject { ["command_kind"] = commandKind, ["normalized_payload"] = payload });
    }

    private static Task<Guid> DocSecPinRecomputeAsync(Guid org, Guid record, Guid attachment, long registrationRevision, long credentialRevision, string verifierHex, int keyVersion) =>
        DocSecJournalEntryAsync(org, "audit", "DocumentPinVerifierRecomputed", new System.Text.Json.Nodes.JsonObject
        {
            ["form_record_id"] = record.ToString("D"), ["file_attachment_id"] = attachment.ToString("D"), ["registration_revision"] = registrationRevision,
            ["pin_credential_revision"] = credentialRevision,
            ["pin_material"] = new System.Text.Json.Nodes.JsonObject
            {
                ["pin_secret_verifier"] = Convert.ToBase64String(Convert.FromHexString(verifierHex)), ["pin_protection_key_version"] = keyVersion,
                ["pin_protection_key_version_reference"] = "synthetic-k-pin-" + keyVersion,
            },
        });

    [Fact]
    public async Task DocSecPinRegistrationGuardRefusesForbiddenRuntimeChanges()
    {
        Require();
        var org = await DocSecOrganizationAsync();
        var row = Guid.CreateVersion7();
        var record = Guid.CreateVersion7();
        var attachment = Guid.CreateVersion7();
        Assert.Equal(1, await DocSecRuntimeSqlAsync(RegistrationInsert("Secured", record, attachment), org, row));
        var protect = Registration + ProtectedColumns(PinLineage) + ", registration_revision = 2, pin_credential_revision = 1";

        // Protect without advancing the credential revision: refused by the guard.
        Assert.Contains("advances the registration and credential revisions",
            await DocSecRefusalAsync(Registration + ProtectedColumns(PinLineage) + ", registration_revision = 2" + ByRegistration, org, row), StringComparison.Ordinal);
        // AI review M-2: advancing both revisions without naming the authorizing journal entry is refused at commit; so is an entry that
        // authorizes another attachment, or a Protect of another organization.
        Assert.Contains("needs the journal entry that authorized it", await DocSecRefusalAsync(protect + ByRegistration, org, row), StringComparison.Ordinal);
        var otherAttachment = await DocSecPinCommandAsync(org, "ProtectDocument", record, Guid.CreateVersion7(), 2, 1, "Protected", "Active", PinLineage, PinVerifierHex);
        Assert.Contains("does not authorize this protection change", await DocSecRefusalAsync(protect + ByJournal(otherAttachment) + ByRegistration, org, row), StringComparison.Ordinal);
        var otherOrganization = await DocSecOrganizationAsync();
        var foreign = await DocSecPinCommandAsync(otherOrganization, "ProtectDocument", record, attachment, 2, 1, "Protected", "Active", PinLineage, PinVerifierHex);
        Assert.Contains("needs the journal entry that authorized it", await DocSecRefusalAsync(protect + ByJournal(foreign) + ByRegistration, org, row), StringComparison.Ordinal);
        // An entry of a non-PIN command (or an unknown kind) authorizes nothing.
        var notPin = await DocSecPinCommandAsync(org, "CreateShare", record, attachment, 2, 1, "Protected", "Active", PinLineage, PinVerifierHex);
        Assert.Contains("does not authorize this protection change", await DocSecRefusalAsync(protect + ByJournal(notPin) + ByRegistration, org, row), StringComparison.Ordinal);
        var protectEntry = await DocSecPinCommandAsync(org, "ProtectDocument", record, attachment, 2, 1, "Protected", "Active", PinLineage, PinVerifierHex);
        Assert.Equal(1, await DocSecRuntimeSqlAsync(protect + ByJournal(protectEntry) + ByRegistration, org, row));

        // A verifier re-computation under a new key version (same salt and state) advances nothing; it needs its own DocumentPinVerifierRecomputed
        // entry: the Protect entry still on the row does not authorize a new verifier, nor a key version change alone, nor weaker hash parameters.
        const string Recompute = "pin_secret_verifier = decode(repeat('c3', 32), 'hex'), pin_protection_key_version = 2, pin_protection_key_version_reference = 'synthetic-k-pin-2'";
        var c3 = string.Concat(Enumerable.Repeat("c3", 32));
        Assert.Contains("does not authorize this protection change", await DocSecRefusalAsync(Registration + Recompute + ByRegistration, org, row), StringComparison.Ordinal);
        Assert.Contains("does not authorize this protection change",
            await DocSecRefusalAsync(Registration + "pin_protection_key_version = 2, pin_protection_key_version_reference = 'synthetic-k-pin-2'" + ByRegistration, org, row), StringComparison.Ordinal);
        Assert.Contains("does not authorize this protection change", await DocSecRefusalAsync(Registration + "pin_hash_parameters_version = 2" + ByRegistration, org, row), StringComparison.Ordinal);
        var wrongVerifier = await DocSecPinRecomputeAsync(org, record, attachment, 2, 1, string.Concat(Enumerable.Repeat("e5", 32)), 2);
        Assert.Contains("does not authorize this protection change", await DocSecRefusalAsync(Registration + Recompute + ByJournal(wrongVerifier) + ByRegistration, org, row), StringComparison.Ordinal);
        var recomputeEntry = await DocSecPinRecomputeAsync(org, record, attachment, 2, 1, c3, 2);
        // ...and a re-computation entry never authorizes a level or state change.
        Assert.Contains("does not authorize this protection change",
            await DocSecRefusalAsync(Registration + "pin_protection_state_name = 'PinResetRequired', registration_revision = 3, pin_credential_revision = 2" + ByJournal(recomputeEntry) + ByRegistration, org, row),
            StringComparison.Ordinal);
        Assert.Equal(1, await DocSecRuntimeSqlAsync(Registration + Recompute + ByJournal(recomputeEntry) + ByRegistration, org, row));

        // A new salt (a PIN change) without advancing both revisions: refused by the guard; with them and the ChangeDocumentPin entry: accepted.
        Assert.Contains("advances the registration and credential revisions",
            await DocSecRefusalAsync(Registration + "pin_hash_salt = decode(repeat('d4', 16), 'hex'), registration_revision = 3" + ByRegistration, org, row), StringComparison.Ordinal);
        var changeEntry = await DocSecPinCommandAsync(org, "ChangeDocumentPin", record, attachment, 3, 2, "Protected", "Active", PinLineage, c3, keyVersion: 2,
            saltHex: string.Concat(Enumerable.Repeat("d4", 16)));
        Assert.Equal(1, await DocSecRuntimeSqlAsync(
            Registration + "pin_hash_salt = decode(repeat('d4', 16), 'hex'), registration_revision = 3, pin_credential_revision = 2" + ByJournal(changeEntry) + ByRegistration, org, row));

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

        // AI review M-2: a silent downgrade (Unprotect, advancing both revisions) without the UnprotectDocument entry is refused at commit, also
        // when it names the earlier Protect or ChangeDocumentPin entry; with its own entry it is accepted (Removed keeps the lineage, drops every
        // verifier column); never deleted.
        var unprotect = Registration + "document_security_level = 'Secured', pin_protection_state_name = 'Removed', pin_secret_verifier = NULL, pin_hash_salt = NULL, pin_hash_parameters_version = NULL, "
                        + "pin_protection_key_version = NULL, pin_protection_key_version_reference = NULL, registration_revision = 4, pin_credential_revision = 3";
        Assert.Contains("does not authorize this protection change", await DocSecRefusalAsync(unprotect + ByRegistration, org, row), StringComparison.Ordinal);
        Assert.Contains("does not authorize this protection change", await DocSecRefusalAsync(unprotect + ByJournal(protectEntry) + ByRegistration, org, row), StringComparison.Ordinal);
        Assert.Contains("needs the journal entry that authorized it",
            await DocSecRefusalAsync(unprotect + ", protection_change_security_journal_entry_id = NULL" + ByRegistration, org, row), StringComparison.Ordinal);
        var unprotectEntry = await DocSecPinCommandAsync(org, "UnprotectDocument", record, attachment, 4, 3, "Secured", "Removed", PinLineage);
        Assert.Equal(1, await DocSecRuntimeSqlAsync(unprotect + ByJournal(unprotectEntry) + ByRegistration, org, row));
        Assert.StartsWith("42501", await DocSecRefusalAsync("DELETE FROM authority.document_security_registrations" + ByRegistration, org, row), StringComparison.Ordinal);

        // A Sealed registration never changes.
        var sealedRow = Guid.CreateVersion7();
        Assert.Equal(1, await DocSecRuntimeSqlAsync(RegistrationInsert("Sealed", Guid.CreateVersion7(), Guid.CreateVersion7()), org, sealedRow));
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
    private static readonly string GateDigestHex = string.Concat(Enumerable.Repeat("9f", 32));

    private sealed record PinUnlockFixture(Guid Record, Guid Attachment, Guid User, Guid Session, Guid Lineage);

    private static string UnlockInsert(PinUnlockFixture f, string lifetime, Guid? issuedBy, Guid? session = null, string? gateHex = null) =>
        "INSERT INTO authority.document_access_unlocks (document_access_unlock_id, organization_id, form_record_id, file_attachment_id, authority_user_id, authenticated_session_id, "
        + "unlock_authorization_revision, unlock_pin_credential_revision, unlock_registration_revision, unlock_record_challenge_policy_version, unlock_created_on, unlock_expires_on, "
        + "unlock_record_gate_digest, issued_by_security_journal_entry_id) VALUES (@row, @org, '" + f.Record.ToString("D") + "', '" + f.Attachment.ToString("D") + "', '" + f.User.ToString("D") + "', '"
        + (session ?? f.Session).ToString("D") + "', 7, 1, 2, 0, now(), now() + interval '" + lifetime + "', decode('" + (gateHex ?? GateDigestHex) + "', 'hex'), "
        + (issuedBy is { } entry ? "'" + entry.ToString("D") + "'" : "NULL") + ")";

    private static Task<Guid> DocSecUnlockIssuedAsync(Guid org, Guid unlock, PinUnlockFixture f, string? gateHex = null) =>
        DocSecJournalEntryAsync(org, "audit", "DocumentUnlockIssued", new System.Text.Json.Nodes.JsonObject
        {
            ["document_access_unlock_id"] = unlock.ToString("D"), ["form_record_id"] = f.Record.ToString("D"), ["file_attachment_id"] = f.Attachment.ToString("D"),
            ["authority_user_id"] = f.User.ToString("D"), ["authenticated_session_id"] = f.Session.ToString("D"), ["pin_protection_lineage_id"] = f.Lineage.ToString("D"),
            ["unlock_pin_credential_revision"] = 1, ["unlock_registration_revision"] = 2, ["unlock_record_challenge_policy_version"] = 0,
            ["unlock_record_gate_digest"] = gateHex ?? GateDigestHex, ["authorization_revision"] = 7,
        });

    /// <summary>An Active Protected registration at revisions 2/1 (through its ProtectDocument entry) and a settled consecutive counter.</summary>
    private static async Task<PinUnlockFixture> DocSecPinUnlockFixtureAsync(Guid org)
    {
        var f = new PinUnlockFixture(Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        // The session row is seeded by the administrator (its identity binding is not under test).
        await AdminSqlAsync(
            "INSERT INTO authority.authenticated_sessions (authenticated_session_id, organization_id, identity_binding_id, session_secret_digest, session_created_on, session_expires_on, "
            + $"session_last_seen_on, session_idle_timeout_seconds, created_by_workload_name) VALUES ('{f.Session:D}', @org, gen_random_uuid(), decode(md5('{f.Session:D}') || md5('{f.Session:N}'), 'hex'), now(), "
            + "now() + interval '8 hours', now(), 1800, 'bl-docsec-01 synthetic')",
            org);
        var registration = Guid.CreateVersion7();
        Assert.Equal(1, await DocSecRuntimeSqlAsync(RegistrationInsert("Secured", f.Record, f.Attachment), org, registration));
        var protect = await DocSecPinCommandAsync(org, "ProtectDocument", f.Record, f.Attachment, 2, 1, "Protected", "Active", f.Lineage.ToString("D"), PinVerifierHex);
        Assert.Equal(1, await DocSecRuntimeSqlAsync(
            Registration + ProtectedColumns(f.Lineage.ToString("D")) + ", registration_revision = 2, pin_credential_revision = 1" + ByJournal(protect) + ByRegistration, org, registration));
        await SettleConsecutiveAsync(org, f, settled: true);
        return f;
    }

    /// <summary>Sets the user's consecutive counter of the fixture's lineage through the store: one more failure, then reset when <paramref name="settled"/>.</summary>
    private static async Task SettleConsecutiveAsync(Guid org, PinUnlockFixture f, bool settled)
    {
        var store = RuntimeStore();
        await using var scope = await store.BeginScopeAsync(Ct);
        var now = DateTimeOffset.UtcNow;
        await scope.DocumentSecurity.IncrementAttemptAsync(org, DocumentPinAttemptScopes.UserDocumentConsecutive, f.User, f.Lineage, now, null, Guid.CreateVersion7(), Ct);
        if (settled)
        {
            await scope.DocumentSecurity.ChangeAttemptAsync(org, DocumentPinAttemptScopes.UserDocumentConsecutive, f.User, f.Lineage, new DocumentPinAttemptChange(ResetFailureCount: true), now, Ct);
        }

        await scope.CommitAsync(Ct);
    }

    [Fact]
    public async Task DocSecPinUnlockGuardRefusesForbiddenRuntimeChanges()
    {
        Require();
        var org = await DocSecOrganizationAsync();
        var f = await DocSecPinUnlockFixtureAsync(org);

        var unlock = Guid.CreateVersion7();
        var issued = await DocSecUnlockIssuedAsync(org, unlock, f);
        Assert.Equal(1, await DocSecRuntimeSqlAsync(UnlockInsert(f, "15 minutes", issued), org, unlock));
        // AI review M-2: an entry issues one unlock (unique index).
        Assert.StartsWith("23505", await DocSecRefusalAsync(UnlockInsert(f, "15 minutes", issued), org, Guid.CreateVersion7()), StringComparison.Ordinal);
        // An unlock never outlives 30 minutes.
        var longer = Guid.CreateVersion7();
        Assert.StartsWith("23514", await DocSecRefusalAsync(UnlockInsert(f, "31 minutes", await DocSecUnlockIssuedAsync(org, longer, f)), org, longer), StringComparison.Ordinal);
        // An unlock bound to a session that does not exist is refused by its foreign key.
        var orphan = Guid.CreateVersion7();
        Assert.StartsWith("23503", await DocSecRefusalAsync(UnlockInsert(f, "15 minutes", await DocSecUnlockIssuedAsync(org, orphan, f), session: Guid.CreateVersion7()), org, orphan), StringComparison.Ordinal);

        // Bound columns are not updatable by the runtime at all (column-level grant: only the revocation columns).
        foreach (var change in new[]
                 {
                     "unlock_expires_on = unlock_expires_on + interval '1 minute'", "unlock_authorization_revision = 8", "unlock_pin_credential_revision = 2",
                     "unlock_registration_revision = 3", "unlock_record_challenge_policy_version = 1", "authority_user_id = gen_random_uuid()", "file_attachment_id = gen_random_uuid()",
                     "unlock_record_gate_digest = decode(repeat('00', 32), 'hex')", "issued_by_security_journal_entry_id = gen_random_uuid()",
                 })
        {
            Assert.StartsWith("42501", await DocSecRefusalAsync(Unlock + change + ByUnlock, org, unlock), StringComparison.Ordinal);
        }

        // ...and the guard keeps them even for an identity with the table privilege (the migration identity, triggers enabled).
        await using (var admin = new NpgsqlConnection(Admin))
        {
            await admin.OpenAsync(Ct);
            await using var command = new NpgsqlCommand(Unlock + "unlock_record_gate_digest = decode(repeat('00', 32), 'hex')" + ByUnlock, admin);
            command.Parameters.AddWithValue("row", unlock);
            Assert.Contains("keeps what it was issued with", (await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync(Ct))).MessageText, StringComparison.Ordinal);
        }

        Assert.StartsWith("23514", await DocSecRefusalAsync(Unlock + "unlock_revoked_on = now()" + ByUnlock, org, unlock), StringComparison.Ordinal); // a reason is required
        Assert.Equal(1, await DocSecRuntimeSqlAsync(Unlock + "unlock_revoked_on = now(), unlock_revocation_reason = '" + AuthorizationAuthority.Contracts.V1.DocumentUnlockRevocationReasons.PinChanged + "'" + ByUnlock, org, unlock));
        Assert.Contains("revoked document unlock is final",
            await DocSecRefusalAsync(Unlock + "unlock_revoked_on = NULL, unlock_revocation_reason = NULL" + ByUnlock, org, unlock), StringComparison.Ordinal);
        Assert.StartsWith("42501", await DocSecRefusalAsync("DELETE FROM authority.document_access_unlocks" + ByUnlock, org, unlock), StringComparison.Ordinal);
        Assert.StartsWith("42501", await DocSecRefusalAsync("DELETE FROM authority.document_pin_attempts WHERE organization_id = @org", org, unlock), StringComparison.Ordinal);
        Assert.StartsWith("42501", await DocSecRefusalAsync("TRUNCATE authority.document_pin_attempts", org, unlock), StringComparison.Ordinal);
    }

    [Fact]
    public async Task DocSecPinForgedUnlockInsertsAreRefused()
    {
        Require();
        var org = await DocSecOrganizationAsync();
        var f = await DocSecPinUnlockFixtureAsync(org);

        // AI review M-2: an unlock naming no journal entry, an entry of another kind, or an entry that issued something else is refused at commit.
        var forged = Guid.CreateVersion7();
        Assert.Contains("needs the journal entry that issued it", await DocSecRefusalAsync(UnlockInsert(f, "15 minutes", null), org, forged), StringComparison.Ordinal);
        var otherKind = await DocSecJournalEntryAsync(org, "audit", "DocumentPinVerified", new System.Text.Json.Nodes.JsonObject { ["document_access_unlock_id"] = forged.ToString("D") });
        Assert.Contains("needs the journal entry that issued it", await DocSecRefusalAsync(UnlockInsert(f, "15 minutes", otherKind), org, forged), StringComparison.Ordinal);
        var otherUnlock = await DocSecUnlockIssuedAsync(org, Guid.CreateVersion7(), f);
        Assert.Contains("needs the journal entry that issued it", await DocSecRefusalAsync(UnlockInsert(f, "15 minutes", otherUnlock), org, forged), StringComparison.Ordinal);
        // An entry for this unlock but another record gate (m-1/m-2) does not issue it either.
        var entry = await DocSecUnlockIssuedAsync(org, forged, f);
        Assert.Contains("needs the journal entry that issued it", await DocSecRefusalAsync(UnlockInsert(f, "15 minutes", entry, gateHex: string.Concat(Enumerable.Repeat("8e", 32))), org, forged), StringComparison.Ordinal);

        // A matching entry is still refused while the user's counter is not settled as a success (a failed attempt outstanding)...
        await SettleConsecutiveAsync(org, f, settled: false);
        Assert.Contains("follows a settled successful PIN attempt", await DocSecRefusalAsync(UnlockInsert(f, "15 minutes", entry), org, forged), StringComparison.Ordinal);
        await SettleConsecutiveAsync(org, f, settled: true);
        // ...and once the protection moved on (PIN reset required at revisions 3/2), the entry's revisions no longer bind the Active protection.
        var reset = await DocSecPinCommandAsync(org, "ChangeDocumentPin", f.Record, f.Attachment, 3, 2, "Protected", "PinResetRequired", f.Lineage.ToString("D"));
        Assert.Equal(1, await DocSecRuntimeSqlAsync(
            Registration + "pin_protection_state_name = 'PinResetRequired', pin_secret_verifier = NULL, pin_hash_salt = NULL, pin_hash_parameters_version = NULL, pin_protection_key_version = NULL, "
            + "pin_protection_key_version_reference = NULL, registration_revision = 3, pin_credential_revision = 2" + ByJournal(reset)
            + " WHERE organization_id = @org AND file_attachment_id = '" + f.Attachment.ToString("D") + "'", org, Guid.Empty));
        Assert.Contains("binds the current Active protection", await DocSecRefusalAsync(UnlockInsert(f, "15 minutes", entry), org, forged), StringComparison.Ordinal);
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

    [Fact]
    public async Task DocSecPinConcurrentReservationsAtTheLimitStayInFlightAndNeverInferABlock()
    {
        Require();
        var org = await DocSecOrganizationAsync();
        var user = Guid.CreateVersion7();
        var lineage = Guid.CreateVersion7();
        var store = RuntimeStore();
        var bound = AuthorizationAuthority.Application.Features.Content.ContentService.PinLimits.MaximumEvaluationTime;
        var now = DateTimeOffset.UtcNow;

        async Task<DocumentPinAttempt> ReserveAsync(DateTimeOffset at)
        {
            await using var scope = await store.BeginScopeAsync(Ct);
            var row = await scope.DocumentSecurity.IncrementAttemptAsync(org, DocumentPinAttemptScopes.UserDocumentConsecutive, user, lineage, at, null, Guid.CreateVersion7(), Ct, evaluationBound: bound);
            await scope.CommitAsync(Ct);
            return row;
        }

        async Task SettleAsync(DateTimeOffset at)
        {
            await using var scope = await store.BeginScopeAsync(Ct);
            await scope.DocumentSecurity.ChangeAttemptAsync(org, DocumentPinAttemptScopes.UserDocumentConsecutive, user, lineage, new DocumentPinAttemptChange(PendingReservationDelta: -1), at, Ct);
            await scope.CommitAsync(Ct);
        }

        async Task<DocumentPinAttempt> ReadAsync()
        {
            await using var scope = await store.BeginScopeAsync(Ct);
            return Assert.Single(await scope.DocumentSecurity.ReadAttemptsAsync(org, user, lineage, Ct), a => a.AttemptScopeName == DocumentPinAttemptScopes.UserDocumentConsecutive);
        }

        // Nine failures, each settled (nothing in flight), ten minutes ago.
        for (var i = 0; i < 9; i++)
        {
            await ReserveAsync(now.AddMinutes(-10));
            await SettleAsync(now.AddMinutes(-10));
        }

        Assert.Equal((9, 0), ((await ReadAsync()).AttemptFailureCount, (await ReadAsync()).AttemptPendingReservationCount));

        // AI review M-1: two reservations at count nine in parallel (a double submit). Both count, both are tracked as in flight, and neither
        // row (nor the stored one) reads as a crashed tenth attempt: no false permanent block.
        var parallel = await Task.WhenAll(Task.Run(() => ReserveAsync(now)), Task.Run(() => ReserveAsync(now)));
        Assert.Equal((10, 11), (parallel.Min(a => a.AttemptFailureCount), parallel.Max(a => a.AttemptFailureCount)));
        Assert.Equal((1, 2), (parallel.Min(a => a.AttemptPendingReservationCount), parallel.Max(a => a.AttemptPendingReservationCount)));
        Assert.All(parallel, a => Assert.False(AuthorizationAuthority.Application.Features.Content.ContentService.IsInferredPinBlock(a, now)));
        var stored = await ReadAsync();
        Assert.Equal((11, 2), (stored.AttemptFailureCount, stored.AttemptPendingReservationCount));
        Assert.False(AuthorizationAuthority.Application.Features.Content.ContentService.IsInferredPinBlock(stored, now));

        // One is released (Busy, Unavailable or a settled success would also release it): the other is still in flight, still no inferred block.
        await SettleAsync(now);
        stored = await ReadAsync();
        Assert.Equal(1, stored.AttemptPendingReservationCount);
        Assert.False(AuthorizationAuthority.Application.Features.Content.ContentService.IsInferredPinBlock(stored, now.AddSeconds(30)));
        // Once it can no longer be in flight (the maximum evaluation time has passed without a settlement), it reads as a crashed tenth attempt.
        Assert.True(AuthorizationAuthority.Application.Features.Content.ContentService.IsInferredPinBlock(stored, now + bound + TimeSpan.FromSeconds(1)));
        // A reservation after a stale last failure restarts the in-flight count (a crashed reservation never keeps the row "busy" forever).
        Assert.Equal(1, (await ReserveAsync(now + bound + TimeSpan.FromSeconds(1))).AttemptPendingReservationCount);
        // The release never goes below zero.
        await SettleAsync(now);
        await SettleAsync(now);
        Assert.Equal(0, (await ReadAsync()).AttemptPendingReservationCount);
    }

    /// <summary>
    /// Re-review N2 on the real server: the user's PIN-creation cap is checked first and only creations within it count against the
    /// organization ceiling, in committed transactions (as a rejected owner command or a refused replay commits). One user's refused requests
    /// never consume the organization budget, and under many concurrent users exactly the ceiling is admitted, never more than the cap per user.
    /// </summary>
    [Fact]
    public async Task DocSecPinCreationQuotaCountsTheOrganizationOnlyWithinEachUsersCap()
    {
        Require();
        var org = await DocSecOrganizationAsync();
        var store = RuntimeStore();
        var perUser = AuthorizationAuthority.Application.Features.Content.ContentService.PinLimits.CreationsPerUser;
        var ceiling = AuthorizationAuthority.Application.Features.Content.ContentService.PinLimits.CreationsPerOrganization;

        async Task<bool> CreateOnceAsync(Guid user)
        {
            await using var scope = await store.BeginScopeAsync(Ct);
            var admitted = true;
            try
            {
                await AuthorizationAuthority.Application.Features.Content.ContentService.RequirePinCreationQuotaAsync(scope, org, user, DateTimeOffset.UtcNow, Ct);
            }
            catch (AuthorizationAuthority.Application.Common.AuthorityException ex) when (ex.ErrorCode == AuthorizationAuthority.Contracts.V1.DocumentPinErrorCodes.PinCreationLimit)
            {
                admitted = false;
            }

            await scope.CommitAsync(Ct);
            return admitted;
        }

        async Task<int> OrganizationCountAsync()
        {
            await using var scope = await store.BeginScopeAsync(Ct);
            return (await scope.DocumentSecurity.ReadAttemptsAsync(org, Guid.Empty, Guid.Empty, Ct)).Single(a => a.AttemptScopeName == DocumentPinAttemptScopes.OrganizationPinCreationWindow).AttemptFailureCount;
        }

        // One user, far beyond their cap: only the admitted creations count for the organization.
        var attacker = Guid.CreateVersion7();
        var attackerAdmitted = 0;
        for (var i = 0; i < perUser + 15; i++)
        {
            attackerAdmitted += await CreateOnceAsync(attacker) ? 1 : 0;
        }

        Assert.Equal(perUser, attackerAdmitted);
        Assert.Equal(perUser, await OrganizationCountAsync());

        // Eleven more users, 25 attempts each, in parallel (at most 16 transactions at once, within the disposable server's connection
        // slots): the ceiling admits exactly its remainder and no user exceeds the cap.
        var users = Enumerable.Range(0, 11).Select(_ => Guid.CreateVersion7()).ToList();
        using var slots = new SemaphoreSlim(16);
        var results = await Task.WhenAll(users.SelectMany(u => Enumerable.Repeat(u, 25)).OrderBy(_ => Random.Shared.Next()).Select(u => Task.Run(async () =>
        {
            await slots.WaitAsync(Ct);
            try
            {
                return (User: u, Admitted: await CreateOnceAsync(u));
            }
            finally
            {
                slots.Release();
            }
        })));
        Assert.Equal(ceiling - perUser, results.Count(r => r.Admitted));
        Assert.All(users, u => Assert.InRange(results.Count(r => r.User == u && r.Admitted), 0, perUser));
        Assert.False(await CreateOnceAsync(Guid.CreateVersion7()));
    }
}
