using Npgsql;
using Xunit;

namespace AuthorizationAuthority.Tests;

/// <summary>
/// BL-DOCSEC-01 DS-2a review m8 (C-254) on a disposable PostgreSQL 18 with the real Authority migrations (started by
/// <c>scripts/dev/sec-bl-01-wp4-pg-azurite-gate.ps1</c>): the publication's withheld list and count are bound once and shaped by
/// <c>ck_export_authorization_withheld</c> and <c>trg_export_authorization_withheld_update</c>; an import's archive source and its
/// partial-package acknowledgement are shaped by <c>ck_import_authorization_source</c> and immutable through
/// <c>trg_import_authorization_source_update</c>. The statements run on the administrative (schema owner) connection, so the refusals come
/// from the constraints and triggers themselves, not from missing runtime grants. Synthetic data only; Development/Testing evidence.
/// </summary>
public sealed partial class JournalVerificationPostgresIntegrationTests
{
    private static async Task<int> WithholdingAdminSqlAsync(string sql, Guid org, Guid row)
    {
        await using var connection = new NpgsqlConnection(Admin);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("org", org);
        command.Parameters.AddWithValue("row", row);
        return await command.ExecuteNonQueryAsync(Ct);
    }

    private static async Task<string> WithholdingRefusalAsync(string sql, Guid org, Guid row)
    {
        var refused = await Assert.ThrowsAsync<PostgresException>(() => WithholdingAdminSqlAsync(sql, org, row));
        return refused.SqlState + " " + refused.ConstraintName + " " + refused.MessageText;
    }

    /// <summary>An organization with an enabled identity binding and a live session (the foreign keys of both authorization tables).</summary>
    private static async Task<(Guid Org, Guid Binding, Guid Session)> WithholdingPrincipalAsync()
    {
        var org = await DocSecOrganizationAsync();
        var binding = Guid.CreateVersion7();
        var session = Guid.CreateVersion7();
        await WithholdingAdminSqlAsync(
            "INSERT INTO authority.identity_bindings (identity_binding_id, organization_id, authority_user_id, identity_binding_enabled, identity_created_on, identity_issuer_uri, identity_subject_identifier) "
            + "VALUES (@row, @org, gen_random_uuid(), TRUE, now(), 'https://issuer.test', 'subject-' || @row::text)", org, binding);
        await using (var connection = new NpgsqlConnection(Admin))
        {
            await connection.OpenAsync(Ct);
            await using var command = new NpgsqlCommand(
                "INSERT INTO authority.authenticated_sessions (authenticated_session_id, organization_id, identity_binding_id, created_by_workload_name, session_created_on, session_expires_on, "
                + "session_idle_timeout_seconds, session_last_seen_on, session_secret_digest) VALUES (@row, @org, @binding, 'enterpriseforms-api', now(), now() + interval '1 hour', 900, now(), sha256(convert_to(@row::text, 'UTF8')))",
                connection);
            command.Parameters.AddWithValue("row", session);
            command.Parameters.AddWithValue("org", org);
            command.Parameters.AddWithValue("binding", binding);
            await command.ExecuteNonQueryAsync(Ct);
        }

        return (org, binding, session);
    }

    [Fact]
    public async Task DocSecExportWithheldListIsShapedAndBoundOnceByTheDatabase()
    {
        Require();
        var (org, binding, session) = await WithholdingPrincipalAsync();
        var export = Guid.CreateVersion7();
        Assert.Equal(1, await WithholdingAdminSqlAsync(
            "INSERT INTO authority.export_authorizations (export_authorization_id, organization_id, export_job_id, requested_by_authority_user_id, requested_by_identity_binding_id, "
            + "bound_authenticated_session_id, bound_session_digest, session_bound_on, session_rebind_count, authorized_on, generation_deadline_on, export_intent_name, export_format_name, "
            + "export_scope_kind_name, export_form_definition_ids_json, documents_included, related_records_included, record_history_included, excluded_challenged_record_count, "
            + "presentation_iana_time_zone_id, resolved_authorization_revision, resolved_record_count, resolved_records_json, scope_digest, record_set_digest, readable_projection_digest, "
            + "published_document_count, published_record_count, published_withheld_document_count) VALUES (@row, @org, gen_random_uuid(), gen_random_uuid(), "
            + "(SELECT identity_binding_id FROM authority.identity_bindings WHERE organization_id = @org), (SELECT authenticated_session_id FROM authority.authenticated_sessions WHERE organization_id = @org), "
            + "decode(repeat('aa', 32), 'hex'), now(), 0, now(), now() + interval '1 hour', 'AuthorizedProjection', 'JsonArchive', 'RecordList', '[]', TRUE, FALSE, FALSE, 0, 'America/Toronto', 1, 1, '[]', "
            + "decode(repeat('01', 32), 'hex'), decode(repeat('02', 32), 'hex'), decode(repeat('03', 32), 'hex'), 0, 0, 0)", org, export));
        Assert.NotEqual(Guid.Empty, binding);
        Assert.NotEqual(Guid.Empty, session);
        const string Update = "UPDATE authority.export_authorizations SET ";
        const string ByExport = " WHERE export_authorization_id = @row";

        // ck_export_authorization_withheld: no list before publication, count and list together, never negative.
        Assert.Contains("ck_export_authorization_withheld", await WithholdingRefusalAsync(Update + "published_withheld_document_count = 1, published_withheld_documents_json = '[]'" + ByExport, org, export), StringComparison.Ordinal);
        Assert.Contains("ck_export_authorization_withheld", await WithholdingRefusalAsync(Update + "published_withheld_document_count = -1" + ByExport, org, export), StringComparison.Ordinal);

        // Publication binds the list once (count and list together).
        const string Publish = "published_on = now(), published_manifest_sha256 = decode(repeat('04', 32), 'hex'), published_statement_bytes = decode('7b7d', 'hex'), "
            + "published_statement_signature = decode(repeat('05', 64), 'hex'), artifact_expires_on = now() + interval '1 day', publication_request_digest = decode(repeat('06', 32), 'hex'), "
            + "published_parts_digest = decode(repeat('07', 32), 'hex'), publication_signing_key_name = 'export-manifest-seal-v1', publication_signing_key_version = 1, published_part_list_json = '[]'";
        Assert.Contains("ck_export_authorization_withheld", await WithholdingRefusalAsync(Update + Publish + ", published_withheld_document_count = 1" + ByExport, org, export), StringComparison.Ordinal);
        Assert.Equal(1, await WithholdingAdminSqlAsync(Update + Publish + ", published_withheld_document_count = 1, published_withheld_documents_json = '[{\"fileAttachmentId\":\"x\"}]'" + ByExport, org, export));

        // trg_export_authorization_withheld_update: once published, neither the count nor the list changes.
        Assert.Contains("bound once per job", await WithholdingRefusalAsync(Update + "published_withheld_document_count = 2" + ByExport, org, export), StringComparison.Ordinal);
        Assert.Contains("bound once per job", await WithholdingRefusalAsync(Update + "published_withheld_documents_json = '[{\"fileAttachmentId\":\"y\"}]'" + ByExport, org, export), StringComparison.Ordinal);
        Assert.StartsWith("23514", await WithholdingRefusalAsync(Update + "published_withheld_document_count = 0, published_withheld_documents_json = NULL" + ByExport, org, export), StringComparison.Ordinal);
    }

    [Fact]
    public async Task DocSecImportSourceAndPartialAcknowledgementAreShapedAndImmutableInTheDatabase()
    {
        Require();
        var (org, _, _) = await WithholdingPrincipalAsync();
        string Insert(int withheld, int excluded, string? source) =>
            "INSERT INTO authority.import_authorizations (import_authorization_id, organization_id, import_job_id, requested_by_authority_user_id, requested_by_identity_binding_id, "
            + "bound_authenticated_session_id, bound_session_digest, session_bound_on, session_rebind_count, approval_request_digest, dry_run_digest, parts_digest, job_seed_digest, "
            + "approved_item_set_digest, owner_subject_kind_name, approved_form_versions_json, approved_item_count, approved_document_entry_count, approved_authorization_revision, approved_on, "
            + "original_expires_on, authorization_expires_on, source_withheld_document_count, source_excluded_challenged_record_count" + (source is not null ? ", source_export_authorization_id, source_manifest_sha256, acknowledged_partial_source_manifest_sha256" : string.Empty)
            + ") VALUES (@row, @org, gen_random_uuid(), gen_random_uuid(), (SELECT identity_binding_id FROM authority.identity_bindings WHERE organization_id = @org), "
            + "(SELECT authenticated_session_id FROM authority.authenticated_sessions WHERE organization_id = @org), decode(repeat('aa', 32), 'hex'), now(), 0, decode(repeat('01', 32), 'hex'), "
            + "decode(repeat('02', 32), 'hex'), decode(repeat('03', 32), 'hex'), decode(repeat('04', 32), 'hex'), decode(repeat('05', 32), 'hex'), 'User', '[]', 1, 0, 1, now(), now() + interval '1 day', "
            + "now() + interval '1 day', " + withheld + ", " + excluded + (source is not null ? ", " + source : string.Empty) + ")";
        const string Sha = "decode(repeat('0a', 32), 'hex')";
        const string Other = "decode(repeat('0b', 32), 'hex')";

        // ck_import_authorization_source: a partial count needs a source and the acknowledgement of exactly its digest; no acknowledgement of a complete source.
        Assert.Contains("ck_import_authorization_source", await WithholdingRefusalAsync(Insert(2, 0, "gen_random_uuid(), " + Sha + ", NULL"), org, Guid.CreateVersion7()), StringComparison.Ordinal);
        Assert.Contains("ck_import_authorization_source", await WithholdingRefusalAsync(Insert(2, 0, "gen_random_uuid(), " + Sha + ", " + Other), org, Guid.CreateVersion7()), StringComparison.Ordinal);
        Assert.Contains("ck_import_authorization_source", await WithholdingRefusalAsync(Insert(0, 0, "gen_random_uuid(), " + Sha + ", " + Sha), org, Guid.CreateVersion7()), StringComparison.Ordinal);
        Assert.Contains("ck_import_authorization_source", await WithholdingRefusalAsync(Insert(2, 0, "NULL, NULL, NULL"), org, Guid.CreateVersion7()), StringComparison.Ordinal);

        // Owner decision C-255: excluded challenged records make a source partial in the same way, with or without withheld documents.
        Assert.Contains("ck_import_authorization_source", await WithholdingRefusalAsync(Insert(0, 3, "gen_random_uuid(), " + Sha + ", NULL"), org, Guid.CreateVersion7()), StringComparison.Ordinal);
        Assert.Contains("ck_import_authorization_source", await WithholdingRefusalAsync(Insert(0, 3, "gen_random_uuid(), " + Sha + ", " + Other), org, Guid.CreateVersion7()), StringComparison.Ordinal);
        Assert.Contains("ck_import_authorization_source", await WithholdingRefusalAsync(Insert(0, 3, "NULL, NULL, NULL"), org, Guid.CreateVersion7()), StringComparison.Ordinal);
        Assert.Contains("ck_import_authorization_source", await WithholdingRefusalAsync(Insert(0, -1, "gen_random_uuid(), " + Sha + ", NULL"), org, Guid.CreateVersion7()), StringComparison.Ordinal);
        Assert.Equal(1, await WithholdingAdminSqlAsync(Insert(0, 3, "gen_random_uuid(), " + Sha + ", " + Sha), org, Guid.CreateVersion7()));

        var partial = Guid.CreateVersion7();
        Assert.Equal(1, await WithholdingAdminSqlAsync(Insert(2, 0, "gen_random_uuid(), " + Sha + ", " + Sha), org, partial));
        const string Update = "UPDATE authority.import_authorizations SET ";
        const string ByImport = " WHERE import_authorization_id = @row";

        // trg_import_authorization_source_update: the source, its digest, the count and the acknowledgement never change.
        foreach (var change in new[]
        {
            "source_withheld_document_count = 0, acknowledged_partial_source_manifest_sha256 = NULL",
            "source_export_authorization_id = gen_random_uuid()",
            "source_manifest_sha256 = " + Other + ", acknowledged_partial_source_manifest_sha256 = " + Other,
            "source_withheld_document_count = 3",
            "source_excluded_challenged_record_count = 1",
        })
        {
            Assert.Contains("immutable", await WithholdingRefusalAsync(Update + change + ByImport, org, partial), StringComparison.Ordinal);
        }

        // Other columns of the authorization still change as before (the guard is scoped to the source columns).
        Assert.Equal(1, await WithholdingAdminSqlAsync(Update + "session_rebind_count = 1" + ByImport, org, partial));
    }

    [Fact]
    public async Task DocSecMappingApprovalPartialAcknowledgementIsShapedByTheDatabase()
    {
        Require();
        var (org, _, _) = await WithholdingPrincipalAsync();
        string Insert(int withheld, int excluded, string acknowledged) =>
            "INSERT INTO authority.import_identity_mapping_approvals (import_identity_mapping_approval_id, organization_id, migration_import_job_id, mapping_digest, source_export_authorization_id, "
            + "package_manifest_sha256, approved_mapping_json, mapped_target_count, owner_mapping_count, approved_by_authority_user_id, approved_by_identity_binding_id, approved_on, approval_expires_on, "
            + "source_withheld_document_count, source_excluded_challenged_record_count, acknowledged_partial_package_manifest_sha256) VALUES (@row, @org, gen_random_uuid(), decode(repeat('01', 32), 'hex'), "
            + "gen_random_uuid(), decode(repeat('0a', 32), 'hex'), '[]', 0, 0, gen_random_uuid(), (SELECT identity_binding_id FROM authority.identity_bindings WHERE organization_id = @org), now(), "
            + "now() + interval '1 day', " + withheld + ", " + excluded + ", " + acknowledged + ")";
        const string Same = "decode(repeat('0a', 32), 'hex')";
        const string Other = "decode(repeat('0b', 32), 'hex')";

        // ck_import_identity_mapping_approval_partial: a package that withheld documents or excluded challenged records carries the acknowledgement of exactly its
        // manifest digest (owner decisions M1 and C-255); a complete package carries none; counts are never negative.
        foreach (var (withheld, excluded, acknowledged) in new[] { (0, 4, "NULL"), (0, 4, Other), (2, 0, "NULL"), (2, 4, Other), (0, 0, Same), (0, -1, "NULL") })
        {
            Assert.Contains("ck_import_identity_mapping_approval_partial", await WithholdingRefusalAsync(Insert(withheld, excluded, acknowledged), org, Guid.CreateVersion7()), StringComparison.Ordinal);
        }

        Assert.Equal(1, await WithholdingAdminSqlAsync(Insert(0, 4, Same), org, Guid.CreateVersion7()));
        Assert.Equal(1, await WithholdingAdminSqlAsync(Insert(2, 0, Same), org, Guid.CreateVersion7()));
        Assert.Equal(1, await WithholdingAdminSqlAsync(Insert(0, 0, "NULL"), org, Guid.CreateVersion7()));
    }
}
