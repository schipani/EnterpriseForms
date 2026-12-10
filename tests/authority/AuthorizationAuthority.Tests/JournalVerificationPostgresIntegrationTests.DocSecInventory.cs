using AuthorizationAuthority.Infrastructure.Persistence;
using Xunit;

namespace AuthorizationAuthority.Tests;

/// <summary>
/// BL-DOCSEC-01 DS-2a WP-D (C-255) on a disposable PostgreSQL 18 with the real Authority migrations (started by
/// <c>scripts/dev/sec-bl-01-wp4-pg-azurite-gate.ps1</c>): a publication's document inventory (six counts, review M1, and
/// <c>published_document_inventory_sha256</c>) is shaped by <c>ck_export_authorization_document_inventory</c> and bound once by
/// <c>trg_export_authorization_document_inventory_update</c>; the runtime store reads it back only for its own organization. The DDL
/// statements run on the administrative (schema owner) connection, so the refusals come from the constraint and the trigger themselves,
/// not from missing runtime grants. Synthetic data only; Development/Testing evidence.
/// </summary>
public sealed partial class JournalVerificationPostgresIntegrationTests
{
    [Fact]
    public async Task DocSecExportDocumentInventoryIsShapedAndBoundOnceByTheDatabase()
    {
        Require();
        var (org, _, _) = await WithholdingPrincipalAsync();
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
        const string Update = "UPDATE authority.export_authorizations SET ";
        const string ByExport = " WHERE export_authorization_id = @row";
        const string Digest = "published_document_inventory_sha256 = decode(repeat('0c', 32), 'hex')";

        // ck_export_authorization_document_inventory: no inventory before publication, no negative count, no counts without a digest.
        Assert.Contains("ck_export_authorization_document_inventory", await WithholdingRefusalAsync(Update + Digest + ByExport, org, export), StringComparison.Ordinal);
        Assert.Contains("ck_export_authorization_document_inventory", await WithholdingRefusalAsync(Update + "published_included_retained_document_count = -1" + ByExport, org, export), StringComparison.Ordinal);
        Assert.Contains("ck_export_authorization_document_inventory", await WithholdingRefusalAsync(Update + "published_withheld_removed_document_count = -1" + ByExport, org, export), StringComparison.Ordinal);
        Assert.Contains("ck_export_authorization_document_inventory", await WithholdingRefusalAsync(Update + "published_included_removed_document_count = 1" + ByExport, org, export), StringComparison.Ordinal);
        Assert.Contains("ck_export_authorization_document_inventory", await WithholdingRefusalAsync(Update + "published_included_current_document_count = 1" + ByExport, org, export), StringComparison.Ordinal);

        const string Publish = "published_on = now(), published_manifest_sha256 = decode(repeat('04', 32), 'hex'), published_statement_bytes = decode('7b7d', 'hex'), "
            + "published_statement_signature = decode(repeat('05', 64), 'hex'), artifact_expires_on = now() + interval '1 day', publication_request_digest = decode(repeat('06', 32), 'hex'), "
            + "published_parts_digest = decode(repeat('07', 32), 'hex'), publication_signing_key_name = 'export-manifest-seal-v1', publication_signing_key_version = 1, published_part_list_json = '[]', "
            + "published_document_count = 3, published_withheld_document_count = 2, published_withheld_documents_json = '[{\"fileAttachmentId\":\"x\"},{\"fileAttachmentId\":\"y\"}]'";

        // The counts must add up to the published included and withheld counts, and the digest is exactly 32 bytes.
        Assert.Contains("ck_export_authorization_document_inventory", await WithholdingRefusalAsync(Update + Publish + ", " + Digest
            + ", published_included_current_document_count = 1, published_included_retained_document_count = 1, published_withheld_current_document_count = 1, published_withheld_retained_document_count = 1" + ByExport, org, export), StringComparison.Ordinal);
        Assert.Contains("ck_export_authorization_document_inventory", await WithholdingRefusalAsync(Update + Publish + ", " + Digest
            + ", published_included_current_document_count = 1, published_included_retained_document_count = 1, published_included_removed_document_count = 1, published_withheld_current_document_count = 1, published_withheld_retained_document_count = 0, published_withheld_removed_document_count = 2" + ByExport, org, export), StringComparison.Ordinal);
        Assert.Contains("ck_export_authorization_document_inventory", await WithholdingRefusalAsync(Update + Publish + ", published_document_inventory_sha256 = decode(repeat('0c', 31), 'hex')"
            + ", published_included_current_document_count = 1, published_included_retained_document_count = 2, published_withheld_current_document_count = 1, published_withheld_retained_document_count = 1" + ByExport, org, export), StringComparison.Ordinal);
        Assert.Equal(1, await WithholdingAdminSqlAsync(Update + Publish + ", " + Digest
            + ", published_included_current_document_count = 1, published_included_retained_document_count = 1, published_included_removed_document_count = 1, published_withheld_current_document_count = 1, published_withheld_retained_document_count = 0, published_withheld_removed_document_count = 1" + ByExport, org, export));

        // trg_export_authorization_document_inventory_update: once published, neither a count nor the digest changes.
        foreach (var change in new[]
        {
            "published_document_inventory_sha256 = decode(repeat('0d', 32), 'hex')",
            "published_included_current_document_count = 2, published_included_retained_document_count = 1",
            "published_withheld_current_document_count = 2, published_withheld_retained_document_count = 0",
            "published_included_retained_document_count = 2, published_included_removed_document_count = 0",
            "published_withheld_current_document_count = 2, published_withheld_removed_document_count = 0",
        })
        {
            Assert.Contains("document inventory is bound once per job", await WithholdingRefusalAsync(Update + change + ByExport, org, export), StringComparison.Ordinal);
        }

        Assert.StartsWith("23514", await WithholdingRefusalAsync(Update + "published_document_inventory_sha256 = NULL, published_included_current_document_count = 0, published_included_retained_document_count = 0, "
            + "published_included_removed_document_count = 0, published_withheld_current_document_count = 0, published_withheld_retained_document_count = 0, published_withheld_removed_document_count = 0" + ByExport, org, export), StringComparison.Ordinal);

        // The runtime store returns the bound inventory to its organization only.
        await using var runtime = new RuntimeContextFactory(Runtime!).CreateDbContext();
        var store = new ExportAuthorizationStore(runtime);
        var published = await store.GetPublishedExportDocumentInventoryAsync(org, export, Ct);
        Assert.NotNull(published);
        Assert.Equal((1, 1, 1, 1, 0, 1), (published.IncludedCurrentDocumentCount, published.IncludedRetainedDocumentCount, published.IncludedRemovedDocumentCount,
            published.WithheldCurrentDocumentCount, published.WithheldRetainedDocumentCount, published.WithheldRemovedDocumentCount));
        Assert.Equal(Enumerable.Repeat((byte)0x0c, 32), published.DocumentInventorySha256);
        Assert.Contains("\"y\"", published.WithheldDocumentsJson, StringComparison.Ordinal);
        Assert.Null(await store.GetPublishedExportDocumentInventoryAsync(Guid.CreateVersion7(), export, Ct));
        Assert.Null(await store.GetPublishedExportDocumentInventoryAsync(org, Guid.CreateVersion7(), Ct));
    }
}
