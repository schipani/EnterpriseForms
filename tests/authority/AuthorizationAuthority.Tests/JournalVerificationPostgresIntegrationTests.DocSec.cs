using System.Text.RegularExpressions;
using AuthorizationAuthority.Domain.Features.Organizations;
using AuthorizationAuthority.Infrastructure.Persistence;
using Npgsql;
using Xunit;

namespace AuthorizationAuthority.Tests;

/// <summary>
/// BL-DOCSEC-01 DS-1 (C-253) on a disposable PostgreSQL 18 with the real Authority migrations and runtime grants (started by
/// <c>scripts/dev/sec-bl-01-wp4-pg-azurite-gate.ps1</c>): the DS-1 tables and the two new publication columns use multiword snake_case
/// names; the runtime role holds exactly the G08 privileges (the legacy set is read and insert only; the policy, the intents and, since DS-2a,
/// the registrations, unlocks and PIN attempt counters are read, insert and update; nothing is deleted or truncated); and the guard triggers refuse, from the runtime role, a policy
/// change without a revision advance, a decreasing revision, a second activation, a rewritten intent, a second content binding, any
/// change to a closed intent and any legacy row after the activation (review note 7). Synthetic data only; Development/Testing evidence, not production evidence.
/// </summary>
public sealed partial class JournalVerificationPostgresIntegrationTests
{
    private static readonly string[] DocSecTables = ["organization_document_security_policies", "document_attachment_intents", "document_security_registrations", "document_security_legacy_attachments", "document_access_unlocks", "document_pin_attempts"];

    private static async Task<int> DocSecRuntimeSqlAsync(string sql, Guid org, Guid row)
    {
        await using var connection = new NpgsqlConnection(Runtime);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("org", org);
        command.Parameters.AddWithValue("row", row);
        return await command.ExecuteNonQueryAsync(Ct);
    }

    private static async Task<Guid> DocSecOrganizationAsync()
    {
        await EnsureSchemaAsync();
        var org = Guid.CreateVersion7();
        await using var context = AdminContext();
        context.OrganizationStates.Add(new OrganizationAuthorizationState
        {
            OrganizationAuthorizationStateId = Guid.CreateVersion7(), OrganizationId = org, OrganizationDisplayName = "bl-docsec-01 synthetic", StateModifiedOn = DateTimeOffset.UtcNow,
            CheckpointEnforcementModeName = CheckpointEnforcementModes.RequiredBeforeEffective,
        });
        await context.SaveChangesAsync(Ct);
        return org;
    }

    private static async Task<string> DocSecRefusalAsync(string sql, Guid org, Guid row)
    {
        var refused = await Assert.ThrowsAsync<PostgresException>(() => DocSecRuntimeSqlAsync(sql, org, row));
        return refused.SqlState + " " + refused.MessageText;
    }

    [Fact]
    public async Task DocSecTablesAndColumnsUseMultiwordSnakeCaseNames()
    {
        Require();
        await EnsureSchemaAsync();
        await using var connection = new NpgsqlConnection(Admin);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            "SELECT table_name, column_name FROM information_schema.columns WHERE table_schema = 'authority' AND (table_name = ANY(@tables) OR (table_name = 'form_version_publications' AND column_name LIKE 'document_security_%'))",
            connection);
        command.Parameters.AddWithValue("tables", DocSecTables);
        var columns = new List<(string Table, string Column)>();
        await using (var reader = await command.ExecuteReaderAsync(Ct))
        {
            while (await reader.ReadAsync(Ct))
            {
                columns.Add((reader.GetString(0), reader.GetString(1)));
            }
        }

        Assert.Equal(DocSecTables.Order(StringComparer.Ordinal), columns.Select(c => c.Table).Where(t => t != "form_version_publications").Distinct().Order(StringComparer.Ordinal));
        Assert.Equal(2, columns.Count(c => c.Table == "form_version_publications"));
        Assert.All(columns, c => Assert.Matches(new Regex("^[a-z][a-z0-9]*(_[a-z0-9]+)+$"), c.Column));
        foreach (var table in DocSecTables)
        {
            // The primary key is the singular entity name + _id.
            Assert.Contains((table, table[..^1].Replace("policie", "policy", StringComparison.Ordinal) + "_id"), columns);
        }
    }

    [Fact]
    public async Task DocSecRuntimePrivilegesFollowTheG08Inventory()
    {
        Require();
        await EnsureSchemaAsync();
        await using var connection = new NpgsqlConnection(Admin);
        await connection.OpenAsync(Ct);
        async Task<bool> HasAsync(string table, string privilege)
        {
            await using var command = new NpgsqlCommand("SELECT has_table_privilege(@role, 'authority.' || @table, @privilege)", connection);
            command.Parameters.AddWithValue("role", RuntimeRole!);
            command.Parameters.AddWithValue("table", table);
            command.Parameters.AddWithValue("privilege", privilege);
            return (bool)(await command.ExecuteScalarAsync(Ct))!;
        }

        foreach (var table in DocSecTables)
        {
            // DS-2a: registrations and the PIN throttle counters became updatable (guarded); unlocks only in their revocation columns (AI review
            // M-2, checked below); the legacy set stays insert-only.
            var mutable = table is not ("document_security_legacy_attachments" or "document_access_unlocks");
            Assert.True(await HasAsync(table, "SELECT"), table);
            Assert.True(await HasAsync(table, "INSERT"), table);
            Assert.Equal(mutable, await HasAsync(table, "UPDATE"));
            foreach (var denied in new[] { "DELETE", "TRUNCATE", "TRIGGER", "REFERENCES" })
            {
                Assert.False(await HasAsync(table, denied), table + " " + denied);
            }

            await using var owner = new NpgsqlCommand("SELECT pg_get_userbyid(relowner) FROM pg_class WHERE oid = ('authority.' || @table)::regclass", connection);
            owner.Parameters.AddWithValue("table", table);
            Assert.NotEqual(RuntimeRole, (string)(await owner.ExecuteScalarAsync(Ct))!);
        }

        // AI review M-2: the runtime updates an unlock's revocation columns only (column-level grant).
        async Task<bool> HasColumnAsync(string table, string column)
        {
            await using var command = new NpgsqlCommand("SELECT has_column_privilege(@role, 'authority.' || @table, @column, 'UPDATE')", connection);
            command.Parameters.AddWithValue("role", RuntimeRole!);
            command.Parameters.AddWithValue("table", table);
            command.Parameters.AddWithValue("column", column);
            return (bool)(await command.ExecuteScalarAsync(Ct))!;
        }

        await using (var unlockColumns = new NpgsqlCommand("SELECT column_name FROM information_schema.columns WHERE table_schema = 'authority' AND table_name = 'document_access_unlocks'", connection))
        {
            var columns = new List<string>();
            await using (var reader = await unlockColumns.ExecuteReaderAsync(Ct))
            {
                while (await reader.ReadAsync(Ct))
                {
                    columns.Add(reader.GetString(0));
                }
            }

            Assert.Contains("unlock_record_gate_digest", columns);
            Assert.Contains("issued_by_security_journal_entry_id", columns);
            foreach (var column in columns)
            {
                Assert.Equal(AuthorityRuntimeGrants.DocumentUnlockRuntimeUpdatableColumns.Contains(column), await HasColumnAsync("document_access_unlocks", column));
            }
        }

        // The guard functions (and the deferred M-2 journal checks) are not executable by PUBLIC.
        await using var functions = new NpgsqlCommand(
            "SELECT count(*) FROM pg_proc p JOIN pg_namespace n ON n.oid = p.pronamespace WHERE n.nspname = 'authority' AND p.proname IN ('guard_organization_document_security_policy_write', 'guard_document_attachment_intent_transition', 'guard_document_security_legacy_attachment_insert', 'guard_document_security_registration_write', 'guard_document_access_unlock_write', 'require_document_protection_change_journal', 'require_document_unlock_issuance') AND has_function_privilege('public', p.oid, 'EXECUTE')",
            connection);
        Assert.Equal(0L, (long)(await functions.ExecuteScalarAsync(Ct))!);
        await using var present = new NpgsqlCommand(
            "SELECT count(*) FROM pg_proc p JOIN pg_namespace n ON n.oid = p.pronamespace WHERE n.nspname = 'authority' AND p.proname IN ('guard_document_security_registration_write', 'guard_document_access_unlock_write', 'require_document_protection_change_journal', 'require_document_unlock_issuance')",
            connection);
        Assert.Equal(4L, (long)(await present.ExecuteScalarAsync(Ct))!);
        // ...and none of them runs with its owner's rights.
        await using var definers = new NpgsqlCommand(
            "SELECT count(*) FROM pg_proc p JOIN pg_namespace n ON n.oid = p.pronamespace WHERE n.nspname = 'authority' AND (p.proname LIKE 'guard_%document_security%' OR p.proname LIKE 'guard_document_access_%' OR p.proname LIKE 'require_document_%') AND p.prosecdef",
            connection);
        Assert.Equal(0L, (long)(await definers.ExecuteScalarAsync(Ct))!);
    }

    [Fact]
    public async Task DocSecGuardTriggersRefuseForbiddenRuntimeChanges()
    {
        Require();
        var org = await DocSecOrganizationAsync();
        var policy = Guid.CreateVersion7();
        const string Policy = "UPDATE authority.organization_document_security_policies SET ";
        const string ByPolicy = " WHERE organization_document_security_policy_id = @row";

        Assert.Equal(1, await DocSecRuntimeSqlAsync(
            "INSERT INTO authority.organization_document_security_policies (organization_document_security_policy_id, organization_id, permitted_document_security_levels, minimum_document_security_level, "
            + "document_security_policy_revision, enforcement_phase_name, policy_updated_on) VALUES (@row, @org, 'Secured,Protected', 'Secured', 0, 'IntentsRecorded', now())", org, policy));
        Assert.Contains("advances its revision", await DocSecRefusalAsync(Policy + "permitted_document_security_levels = 'Secured'" + ByPolicy, org, policy), StringComparison.Ordinal);
        Assert.Equal(1, await DocSecRuntimeSqlAsync(Policy + "permitted_document_security_levels = 'Secured', document_security_policy_revision = 1" + ByPolicy, org, policy));
        Assert.Contains("advances its revision", await DocSecRefusalAsync(Policy + "document_security_policy_revision = 0" + ByPolicy, org, policy), StringComparison.Ordinal);
        Assert.Contains("keeps its identity", await DocSecRefusalAsync(Policy + "organization_id = gen_random_uuid()" + ByPolicy, org, policy), StringComparison.Ordinal);
        Assert.Equal(1, await DocSecRuntimeSqlAsync(
            Policy + "enforcement_phase_name = 'Enforced', enforcement_cut_over_content_revision = 4, enforcement_activated_on = now(), enforcement_activated_by_operator_name = 'operator-one'" + ByPolicy, org, policy));
        Assert.Contains("activated once", await DocSecRefusalAsync(
            Policy + "enforcement_phase_name = 'IntentsRecorded', enforcement_cut_over_content_revision = NULL, enforcement_activated_on = NULL, enforcement_activated_by_operator_name = NULL" + ByPolicy, org, policy), StringComparison.Ordinal);
        Assert.Contains("activated once", await DocSecRefusalAsync(Policy + "enforcement_cut_over_content_revision = 3" + ByPolicy, org, policy), StringComparison.Ordinal);
        Assert.StartsWith("42501", await DocSecRefusalAsync("DELETE FROM authority.organization_document_security_policies" + ByPolicy, org, policy), StringComparison.Ordinal);

        var intent = Guid.CreateVersion7();
        const string Intent = "UPDATE authority.document_attachment_intents SET ";
        const string ByIntent = " WHERE document_attachment_intent_id = @row";
        Assert.Equal(1, await DocSecRuntimeSqlAsync(
            "INSERT INTO authority.document_attachment_intents (document_attachment_intent_id, organization_id, form_record_id, form_definition_id, field_definition_id, file_attachment_id, "
            + "intent_kind_name, upload_session_reference, intended_document_security_level, intent_creator_user_id, declared_content_size_bytes, intent_token_digest, intent_state_name, "
            + "intent_authorization_revision, intent_created_on, intent_expires_on) VALUES (@row, @org, gen_random_uuid(), gen_random_uuid(), gen_random_uuid(), gen_random_uuid(), "
            + "'NewDocument', 'session-1', 'Secured', gen_random_uuid(), 1000, decode(repeat('11', 32), 'hex'), 'Open', 1, now(), now() + interval '1 hour')", org, intent));
        Assert.Contains("keeps what it was registered with", await DocSecRefusalAsync(Intent + "intended_document_security_level = 'Protected'" + ByIntent, org, intent), StringComparison.Ordinal);
        Assert.Contains("keeps what it was registered with", await DocSecRefusalAsync(Intent + "intent_token_digest = decode(repeat('22', 32), 'hex')" + ByIntent, org, intent), StringComparison.Ordinal);
        Assert.Contains("keeps what it was registered with", await DocSecRefusalAsync(Intent + "intent_expires_on = intent_expires_on + interval '1 day'" + ByIntent, org, intent), StringComparison.Ordinal);
        Assert.Equal(1, await DocSecRuntimeSqlAsync(Intent + "bound_content_sha256 = decode(repeat('33', 32), 'hex')" + ByIntent, org, intent));
        Assert.Contains("bound to its content once", await DocSecRefusalAsync(Intent + "bound_content_sha256 = decode(repeat('44', 32), 'hex')" + ByIntent, org, intent), StringComparison.Ordinal);
        Assert.Equal(1, await DocSecRuntimeSqlAsync(Intent + "intent_state_name = 'Consumed', intent_closed_on = now(), consumed_by_content_change_operation_id = gen_random_uuid()" + ByIntent, org, intent));
        Assert.Contains("is final", await DocSecRefusalAsync(Intent + "intent_state_name = 'Open', intent_closed_on = NULL, consumed_by_content_change_operation_id = NULL" + ByIntent, org, intent), StringComparison.Ordinal);
        Assert.StartsWith("42501", await DocSecRefusalAsync("DELETE FROM authority.document_attachment_intents" + ByIntent, org, intent), StringComparison.Ordinal);

        // DS-2a: a registration is updatable by the runtime, but a level change without advancing both revisions is refused by its guard;
        // it is never deleted. The legacy set stays insert-only.
        var registration = Guid.CreateVersion7();
        Assert.Equal(1, await DocSecRuntimeSqlAsync(
            "INSERT INTO authority.document_security_registrations (document_security_registration_id, organization_id, form_record_id, file_attachment_id, document_security_level, "
            + "registration_revision, registered_by_content_change_operation_id, registered_on_content_revision, registration_created_on) VALUES (@row, @org, gen_random_uuid(), gen_random_uuid(), "
            + "'Secured', 1, gen_random_uuid(), 2, now())", org, registration));
        var levelChange = await DocSecRefusalAsync("UPDATE authority.document_security_registrations SET document_security_level = 'Protected' WHERE document_security_registration_id = @row", org, registration);
        Assert.StartsWith("23514", levelChange, StringComparison.Ordinal);
        Assert.Contains("advances the registration and credential revisions", levelChange, StringComparison.Ordinal);
        Assert.StartsWith("42501", await DocSecRefusalAsync("DELETE FROM authority.document_security_registrations WHERE document_security_registration_id = @row", org, registration), StringComparison.Ordinal);
        Assert.StartsWith("42501", await DocSecRefusalAsync("UPDATE authority.document_security_legacy_attachments SET cut_over_content_revision = 0 WHERE organization_id = @org", org, registration), StringComparison.Ordinal);
        Assert.StartsWith("42501", await DocSecRefusalAsync("TRUNCATE authority.document_security_legacy_attachments", org, registration), StringComparison.Ordinal);
    }

    private const string LegacyInsert =
        "INSERT INTO authority.document_security_legacy_attachments (document_security_legacy_attachment_id, organization_id, form_record_id, file_attachment_id, cut_over_content_revision, "
        + "legacy_recorded_on) VALUES (@row, @org, gen_random_uuid(), gen_random_uuid(), 4, now())";

    [Fact]
    public async Task DocSecLegacySetCannotGrowAfterActivation()
    {
        // Review note 7 (C-253): the activation writes its legacy rows before its policy becomes Enforced, in one transaction; afterwards
        // no legacy row is accepted for the organization, from the runtime role. Another organization (not yet Enforced) is unaffected.
        Require();
        var org = await DocSecOrganizationAsync();
        var policy = Guid.CreateVersion7();
        await using (var connection = new NpgsqlConnection(Runtime))
        {
            await connection.OpenAsync(Ct);
            await using var transaction = await connection.BeginTransactionAsync(Ct);
            async Task<int> RunAsync(string sql, Guid row)
            {
                await using var command = new NpgsqlCommand(sql, connection, transaction);
                command.Parameters.AddWithValue("org", org);
                command.Parameters.AddWithValue("row", row);
                return await command.ExecuteNonQueryAsync(Ct);
            }

            // The activation's order: the legacy set first, then the policy row (inserted here as Enforced).
            Assert.Equal(1, await RunAsync(LegacyInsert, Guid.CreateVersion7()));
            Assert.Equal(1, await RunAsync(LegacyInsert, Guid.CreateVersion7()));
            Assert.Equal(1, await RunAsync(
                "INSERT INTO authority.organization_document_security_policies (organization_document_security_policy_id, organization_id, permitted_document_security_levels, minimum_document_security_level, "
                + "document_security_policy_revision, enforcement_phase_name, enforcement_cut_over_content_revision, enforcement_activated_on, enforcement_activated_by_operator_name, policy_updated_on) "
                + "VALUES (@row, @org, 'Secured,Protected', 'Secured', 0, 'Enforced', 4, now(), 'operator-one', now())", policy));
            // Within the activating transaction, after the policy became Enforced, the set no longer grows either.
            await using (var savepoint = new NpgsqlCommand("SAVEPOINT late_legacy_row", connection, transaction))
            {
                await savepoint.ExecuteNonQueryAsync(Ct);
            }

            var late = await Assert.ThrowsAsync<PostgresException>(() => RunAsync(LegacyInsert, Guid.CreateVersion7()));
            Assert.Contains("written once", late.MessageText, StringComparison.Ordinal);
            await using (var rollback = new NpgsqlCommand("ROLLBACK TO SAVEPOINT late_legacy_row", connection, transaction))
            {
                await rollback.ExecuteNonQueryAsync(Ct);
            }

            await transaction.CommitAsync(Ct);
        }

        // After the activation committed: refused from the runtime role, whatever the cut-over the row names.
        var refusal = await DocSecRefusalAsync(LegacyInsert, org, Guid.CreateVersion7());
        Assert.StartsWith("23514", refusal, StringComparison.Ordinal);
        Assert.Contains("written once", refusal, StringComparison.Ordinal);
        Assert.Contains("written once", await DocSecRefusalAsync(LegacyInsert.Replace(", 4, now())", ", 9, now())", StringComparison.Ordinal), org, Guid.CreateVersion7()), StringComparison.Ordinal);
        await using (var admin = new NpgsqlConnection(Admin))
        {
            await admin.OpenAsync(Ct);
            await using var count = new NpgsqlCommand("SELECT count(*) FROM authority.document_security_legacy_attachments WHERE organization_id = @org", admin);
            count.Parameters.AddWithValue("org", org);
            Assert.Equal(2L, (long)(await count.ExecuteScalarAsync(Ct))!);
        }

        // An organization whose policy is not Enforced still records its legacy set.
        var other = await DocSecOrganizationAsync();
        Assert.Equal(1, await DocSecRuntimeSqlAsync(LegacyInsert, other, Guid.CreateVersion7()));
    }

    [Fact]
    public async Task DocSecActivationThroughTheRuntimeStoreWritesItsLegacySetBeforeEnforcing()
    {
        // The real activation on the runtime role: one historic attachment leaf (no current head) becomes the legacy set; the guard accepts
        // it because the set is flushed before the policy is Enforced; afterwards the guard refuses any further legacy row.
        Require();
        var org = await DocSecOrganizationAsync();
        var commit = Guid.CreateVersion7();
        var attachment = Guid.CreateVersion7();
        var record = Guid.CreateVersion7();
        // Synthetic accepted history, seeded by the administrator with the content guards bypassed (J2 helper): one commit, one attachment leaf.
        await AdminSqlAsync(
            "INSERT INTO authority.record_manifest_commits (record_manifest_commit_id, organization_id, form_record_id, committed_operation_id, committed_content_revision, manifest_schema_version, "
            + "manifest_algorithm_version, row_signature_key_version, manifest_leaf_count, manifest_root_digest, manifest_leaf_index_digest, manifest_committed_on) "
            + $"VALUES ('{commit:D}', @org, '{record:D}', gen_random_uuid(), 1, 1, 1, 1, 1, decode(repeat('01', 32), 'hex'), decode(repeat('02', 32), 'hex'), now()); "
            + "INSERT INTO authority.record_manifest_leaves (record_manifest_leaf_id, record_manifest_commit_id, manifest_leaf_position, manifest_item_key, manifest_item_kind_code, manifest_item_id, "
            + "canonical_payload_digest, row_signature, manifest_leaf_digest, attachment_version_number) "
            + $"VALUES (gen_random_uuid(), '{commit:D}', 0, decode(repeat('03', 17), 'hex'), 5, '{attachment:D}', decode(repeat('04', 32), 'hex'), decode(repeat('05', 32), 'hex'), decode(repeat('06', 32), 'hex'), 1);",
            org);

        var activation = await new AuthorizationAuthority.Application.Features.DocumentSecurity.DocumentSecurityEnforcementService(RuntimeStore(), TimeProvider.System)
            .ActivateAsync(org, new AuthorizationAuthority.Contracts.V1.ActivateDocumentSecurityEnforcementRequest("DS-1 cut-over (synthetic)"), "operator-one", Guid.CreateVersion7(), Ct);
        Assert.False(activation.AlreadyActive);
        Assert.Equal(1, activation.LegacyAttachmentCount);

        await using (var admin = new NpgsqlConnection(Admin))
        {
            await admin.OpenAsync(Ct);
            await using var legacy = new NpgsqlCommand("SELECT file_attachment_id, form_record_id FROM authority.document_security_legacy_attachments WHERE organization_id = @org", admin);
            legacy.Parameters.AddWithValue("org", org);
            await using var reader = await legacy.ExecuteReaderAsync(Ct);
            Assert.True(await reader.ReadAsync(Ct));
            Assert.Equal(attachment, reader.GetGuid(0));
            Assert.Equal(record, reader.GetGuid(1));
            Assert.False(await reader.ReadAsync(Ct));
        }

        Assert.Contains("written once", await DocSecRefusalAsync(LegacyInsert, org, Guid.CreateVersion7()), StringComparison.Ordinal);
    }

    private static string ImportIntentInsert(string replaced) =>
        "INSERT INTO authority.document_attachment_intents (document_attachment_intent_id, organization_id, form_record_id, form_definition_id, field_definition_id, file_attachment_id, "
        + "intent_kind_name, upload_session_reference, intended_document_security_level, intent_creator_user_id, declared_content_size_bytes, replaced_attachment_version_number, "
        + "import_authorization_id, import_manifest_digest, bound_content_sha256, intent_state_name, intent_authorization_revision, intent_created_on, intent_expires_on) "
        + "VALUES (@row, @org, '0199a2b3-c4d5-7e6f-8123-456789abcd01', gen_random_uuid(), gen_random_uuid(), '0199a2b3-c4d5-7e6f-8123-456789abcd02', 'Import', 'import-1', 'Secured', "
        + "gen_random_uuid(), 1000, " + replaced + ", gen_random_uuid(), decode(repeat('42', 32), 'hex'), decode(repeat('09', 32), 'hex'), 'Open', 1, now(), now() + interval '1 hour')";

    [Fact]
    public async Task DocSecLaterImportVersionIntentsFitTheShapeAndTheirConsumedChainIsReadBack()
    {
        // C-253 review 2 B-m5: an Import intent may name the attachment version it follows (>= 1, never 0) under the migrated shape
        // constraint; the runtime store reads back the consumed intents of an attachment (the Authority-held evidence of an import chain).
        Require();
        var org = await DocSecOrganizationAsync();
        var first = Guid.CreateVersion7();
        var second = Guid.CreateVersion7();
        Assert.Equal(1, await DocSecRuntimeSqlAsync(ImportIntentInsert("NULL"), org, first));
        Assert.Equal(1, await DocSecRuntimeSqlAsync(ImportIntentInsert("1"), org, second));
        Assert.StartsWith("23514", await DocSecRefusalAsync(ImportIntentInsert("0"), org, Guid.CreateVersion7()), StringComparison.Ordinal);
        Assert.Equal(1, await DocSecRuntimeSqlAsync(
            "UPDATE authority.document_attachment_intents SET intent_state_name = 'Consumed', intent_closed_on = now(), consumed_by_content_change_operation_id = gen_random_uuid() WHERE document_attachment_intent_id = @row",
            org, first));

        var store = RuntimeStore();
        await using var scope = await store.BeginScopeAsync(Ct);
        var consumed = await scope.DocumentSecurity.GetConsumedIntentsForAttachmentAsync(org, Guid.Parse("0199a2b3-c4d5-7e6f-8123-456789abcd02"), Ct);
        var only = Assert.Single(consumed);
        Assert.Equal((first, "Import", (int?)null), (only.DocumentAttachmentIntentId, only.IntentKindName, only.ReplacedAttachmentVersionNumber));
        Assert.Empty(await scope.DocumentSecurity.GetConsumedIntentsForAttachmentAsync(Guid.CreateVersion7(), Guid.Parse("0199a2b3-c4d5-7e6f-8123-456789abcd02"), Ct));
    }

    private const string OrdinalImport = "0199a2b3-c4d5-7e6f-8123-456789abcd11";
    private const string OrdinalField = "0199a2b3-c4d5-7e6f-8123-456789abcd12";
    private const string OrdinalRecord = "0199a2b3-c4d5-7e6f-8123-456789abcd13";

    private static string OrdinalIntentInsert(string kind, string attachment, string replaced, string ordinal) =>
        "INSERT INTO authority.document_attachment_intents (document_attachment_intent_id, organization_id, form_record_id, form_definition_id, field_definition_id, file_attachment_id, "
        + "intent_kind_name, upload_session_reference, intended_document_security_level, intent_creator_user_id, declared_content_size_bytes, replaced_attachment_version_number, "
        + "import_authorization_id, import_manifest_digest, import_attachment_ordinal, bound_content_sha256, intent_token_digest, intent_state_name, intent_authorization_revision, intent_created_on, intent_expires_on) "
        + "VALUES (@row, @org, '" + OrdinalRecord + "', gen_random_uuid(), '" + OrdinalField + "', '" + attachment + "', '" + kind + "', 'import-ordinal', 'Secured', "
        + "gen_random_uuid(), 1000, " + replaced + ", " + (kind == "Import" ? "'" + OrdinalImport + "', decode(repeat('42', 32), 'hex')" : "NULL, NULL") + ", " + ordinal + ", "
        + "decode(repeat('09', 32), 'hex'), " + (kind == "Import" ? "NULL" : "decode(repeat('07', 32), 'hex')") + ", 'Open', 1, now(), now() + interval '1 hour')";

    private const string ConsumeIntent =
        "UPDATE authority.document_attachment_intents SET intent_state_name = 'Consumed', intent_closed_on = now(), consumed_by_content_change_operation_id = gen_random_uuid() WHERE document_attachment_intent_id = @row";

    [Fact]
    public async Task DocSecImportIntentsHoldOneManifestDocumentEach()
    {
        // C-253 N-2: an Import intent records its approved manifest document; each (document, version) of an import, record and field is
        // consumed once (NULLS NOT DISTINCT for a first version); only Import intents carry an ordinal, never a negative one.
        Require();
        var org = await DocSecOrganizationAsync();
        var a = Guid.CreateVersion7();
        var b = Guid.CreateVersion7();
        var aFirst = Guid.CreateVersion7();
        var bFirst = Guid.CreateVersion7();
        Assert.Equal(1, await DocSecRuntimeSqlAsync(OrdinalIntentInsert("Import", a.ToString(), "NULL", "0"), org, aFirst));
        Assert.Equal(1, await DocSecRuntimeSqlAsync(OrdinalIntentInsert("Import", b.ToString(), "NULL", "0"), org, bFirst)); // Open: a retry may coexist
        Assert.Equal(1, await DocSecRuntimeSqlAsync(ConsumeIntent, org, aFirst));
        Assert.StartsWith("23505", await DocSecRefusalAsync(ConsumeIntent, org, bFirst), StringComparison.Ordinal); // the document is held by a

        // The next version of the same document by the same attachment is consumed normally; another document is free.
        var aSecond = Guid.CreateVersion7();
        Assert.Equal(1, await DocSecRuntimeSqlAsync(OrdinalIntentInsert("Import", a.ToString(), "1", "0"), org, aSecond));
        Assert.Equal(1, await DocSecRuntimeSqlAsync(ConsumeIntent, org, aSecond));
        var bOther = Guid.CreateVersion7();
        Assert.Equal(1, await DocSecRuntimeSqlAsync(OrdinalIntentInsert("Import", Guid.CreateVersion7().ToString(), "NULL", "1"), org, bOther));
        Assert.Equal(1, await DocSecRuntimeSqlAsync(ConsumeIntent, org, bOther));

        Assert.StartsWith("23514", await DocSecRefusalAsync(OrdinalIntentInsert("Import", Guid.CreateVersion7().ToString(), "NULL", "-1"), org, Guid.CreateVersion7()), StringComparison.Ordinal);
        Assert.StartsWith("23514", await DocSecRefusalAsync(OrdinalIntentInsert("Replacement", a.ToString(), "2", "0"), org, Guid.CreateVersion7()), StringComparison.Ordinal);

        var store = RuntimeStore();
        await using var scope = await store.BeginScopeAsync(Ct);
        var held = await scope.DocumentSecurity.GetConsumedImportIntentsAsync(org, Guid.Parse(OrdinalImport), Guid.Parse(OrdinalRecord), Ct);
        Assert.Equal([(aFirst, (int?)0), (aSecond, 0), (bOther, 1)], held.Select(i => (i.DocumentAttachmentIntentId, i.ImportAttachmentOrdinal)).OrderBy(x => x.DocumentAttachmentIntentId).ToList());
        Assert.True(await scope.DocumentSecurity.AnyIntentForAttachmentAsync(org, b, Ct));
        Assert.False(await scope.DocumentSecurity.AnyIntentForAttachmentAsync(org, Guid.CreateVersion7(), Ct));
        Assert.Empty(await scope.DocumentSecurity.GetConsumedImportIntentsAsync(Guid.CreateVersion7(), Guid.Parse(OrdinalImport), Guid.Parse(OrdinalRecord), Ct));
    }

    private static string BasisIntentInsert(string replaced, string basis) =>
        "INSERT INTO authority.document_attachment_intents (document_attachment_intent_id, organization_id, form_record_id, form_definition_id, field_definition_id, file_attachment_id, "
        + "intent_kind_name, upload_session_reference, intended_document_security_level, intent_creator_user_id, declared_content_size_bytes, replaced_attachment_version_number, "
        + "import_authorization_id, import_manifest_digest, import_attachment_ordinal, import_binding_basis_name, bound_content_sha256, intent_state_name, intent_authorization_revision, "
        + "intent_created_on, intent_expires_on) VALUES (@row, @org, gen_random_uuid(), gen_random_uuid(), gen_random_uuid(), gen_random_uuid(), 'Import', 'import-basis', 'Secured', "
        + "gen_random_uuid(), 1000, " + replaced + ", gen_random_uuid(), decode(repeat('42', 32), 'hex'), 0, " + basis + ", decode(repeat('09', 32), 'hex'), 'Open', 1, now(), now() + interval '1 hour')";

    [Fact]
    public async Task DocSecImportDocumentOrdinalAndBindingBasisAreFrozenOnAnOpenIntent()
    {
        // C-253 AI review items 1 and 2: the guard freezes an Open Import intent's document ordinal and binding basis like every other
        // registered column (changed or nulled from the runtime role: 23514), while closing the intent still works; only a later imported
        // version records a basis, and only ProducerChain or Phase1Fallback.
        Require();
        var org = await DocSecOrganizationAsync();
        var intent = Guid.CreateVersion7();
        const string Intent = "UPDATE authority.document_attachment_intents SET ";
        const string ByIntent = " WHERE document_attachment_intent_id = @row";
        Assert.Equal(1, await DocSecRuntimeSqlAsync(BasisIntentInsert("1", "'Phase1Fallback'"), org, intent));
        foreach (var change in new[] { "import_attachment_ordinal = 1", "import_attachment_ordinal = NULL", "import_binding_basis_name = 'ProducerChain'", "import_binding_basis_name = NULL" })
        {
            var refusal = await DocSecRefusalAsync(Intent + change + ByIntent, org, intent);
            Assert.StartsWith("23514", refusal, StringComparison.Ordinal);
            Assert.Contains("keeps what it was registered with", refusal, StringComparison.Ordinal);
        }

        Assert.Equal(1, await DocSecRuntimeSqlAsync(ConsumeIntent, org, intent));
        await using (var admin = new NpgsqlConnection(Admin))
        {
            await admin.OpenAsync(Ct);
            await using var read = new NpgsqlCommand("SELECT import_attachment_ordinal, import_binding_basis_name FROM authority.document_attachment_intents WHERE document_attachment_intent_id = @row", admin);
            read.Parameters.AddWithValue("row", intent);
            await using var reader = await read.ExecuteReaderAsync(Ct);
            Assert.True(await reader.ReadAsync(Ct));
            Assert.Equal((0, "Phase1Fallback"), (reader.GetInt32(0), reader.GetString(1)));
        }

        // An Open intent registered before the ordinal existed (null) cannot acquire one either.
        var legacy = Guid.CreateVersion7();
        Assert.Equal(1, await DocSecRuntimeSqlAsync(BasisIntentInsert("1", "NULL").Replace("'hex'), 0, NULL,", "'hex'), NULL, NULL,", StringComparison.Ordinal), org, legacy));
        Assert.StartsWith("23514", await DocSecRefusalAsync(Intent + "import_attachment_ordinal = 0" + ByIntent, org, legacy), StringComparison.Ordinal);
        Assert.StartsWith("23514", await DocSecRefusalAsync(Intent + "import_binding_basis_name = 'ProducerChain'" + ByIntent, org, legacy), StringComparison.Ordinal);

        Assert.StartsWith("23514", await DocSecRefusalAsync(BasisIntentInsert("NULL", "'Phase1Fallback'"), org, Guid.CreateVersion7()), StringComparison.Ordinal);
        Assert.StartsWith("23514", await DocSecRefusalAsync(BasisIntentInsert("1", "'Grandfathered'"), org, Guid.CreateVersion7()), StringComparison.Ordinal);
        Assert.Equal(1, await DocSecRuntimeSqlAsync(BasisIntentInsert("2", "'ProducerChain'"), org, Guid.CreateVersion7()));
    }
}
