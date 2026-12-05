using System.Text.RegularExpressions;
using AuthorizationAuthority.Domain.Features.Organizations;
using AuthorizationAuthority.Infrastructure.Persistence;
using Npgsql;
using Xunit;

namespace AuthorizationAuthority.Tests;

/// <summary>
/// BL-DOCSEC-01 DS-1 (C-253) on a disposable PostgreSQL 18 with the real Authority migrations and runtime grants (started by
/// <c>scripts/dev/sec-bl-01-wp4-pg-azurite-gate.ps1</c>): the DS-1 tables and the two new publication columns use multiword snake_case
/// names; the runtime role holds exactly the G08 privileges (registrations and the legacy set are read and insert only, the policy and the
/// intents are read, insert and update, nothing is deleted or truncated); and the guard triggers refuse, from the runtime role, a policy
/// change without a revision advance, a decreasing revision, a second activation, a rewritten intent, a second content binding and any
/// change to a closed intent. Synthetic data only; Development/Testing evidence, not production evidence.
/// </summary>
public sealed partial class JournalVerificationPostgresIntegrationTests
{
    private static readonly string[] DocSecTables = ["organization_document_security_policies", "document_attachment_intents", "document_security_registrations", "document_security_legacy_attachments"];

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
            var mutable = table is "organization_document_security_policies" or "document_attachment_intents";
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

        // The guard functions are not executable by PUBLIC.
        await using var functions = new NpgsqlCommand(
            "SELECT count(*) FROM pg_proc p JOIN pg_namespace n ON n.oid = p.pronamespace WHERE n.nspname = 'authority' AND p.proname IN ('guard_organization_document_security_policy_write', 'guard_document_attachment_intent_transition') AND has_function_privilege('public', p.oid, 'EXECUTE')",
            connection);
        Assert.Equal(0L, (long)(await functions.ExecuteScalarAsync(Ct))!);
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

        // Registrations and the legacy set are insert-only to the runtime.
        var registration = Guid.CreateVersion7();
        Assert.Equal(1, await DocSecRuntimeSqlAsync(
            "INSERT INTO authority.document_security_registrations (document_security_registration_id, organization_id, form_record_id, file_attachment_id, document_security_level, "
            + "registration_revision, registered_by_content_change_operation_id, registered_on_content_revision, registration_created_on) VALUES (@row, @org, gen_random_uuid(), gen_random_uuid(), "
            + "'Secured', 1, gen_random_uuid(), 2, now())", org, registration));
        Assert.StartsWith("42501", await DocSecRefusalAsync("UPDATE authority.document_security_registrations SET document_security_level = 'Protected' WHERE document_security_registration_id = @row", org, registration), StringComparison.Ordinal);
        Assert.StartsWith("42501", await DocSecRefusalAsync("DELETE FROM authority.document_security_registrations WHERE document_security_registration_id = @row", org, registration), StringComparison.Ordinal);
        Assert.StartsWith("42501", await DocSecRefusalAsync("UPDATE authority.document_security_legacy_attachments SET cut_over_content_revision = 0 WHERE organization_id = @org", org, registration), StringComparison.Ordinal);
        Assert.StartsWith("42501", await DocSecRefusalAsync("TRUNCATE authority.document_security_legacy_attachments", org, registration), StringComparison.Ordinal);
    }
}
