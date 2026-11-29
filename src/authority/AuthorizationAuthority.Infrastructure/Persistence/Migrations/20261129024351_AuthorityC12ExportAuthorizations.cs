using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AuthorizationAuthority.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AuthorityC12ExportAuthorizations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "export_authorizations",
                schema: "authority",
                columns: table => new
                {
                    export_authorization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    export_job_id = table.Column<Guid>(type: "uuid", nullable: false),
                    requested_by_authority_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    requested_by_identity_binding_id = table.Column<Guid>(type: "uuid", nullable: false),
                    bound_authenticated_session_id = table.Column<Guid>(type: "uuid", nullable: false),
                    bound_session_digest = table.Column<byte[]>(type: "bytea", nullable: false),
                    session_bound_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    session_rebind_count = table.Column<int>(type: "integer", nullable: false),
                    export_intent_name = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    export_format_name = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    export_scope_kind_name = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    scope_form_definition_id = table.Column<Guid>(type: "uuid", nullable: true),
                    related_records_included = table.Column<bool>(type: "boolean", nullable: false),
                    documents_included = table.Column<bool>(type: "boolean", nullable: false),
                    selected_field_definition_ids_json = table.Column<string>(type: "jsonb", nullable: true),
                    presentation_iana_time_zone_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    scope_digest = table.Column<byte[]>(type: "bytea", nullable: false),
                    record_set_digest = table.Column<byte[]>(type: "bytea", nullable: false),
                    readable_projection_digest = table.Column<byte[]>(type: "bytea", nullable: false),
                    resolved_record_count = table.Column<int>(type: "integer", nullable: false),
                    resolved_records_json = table.Column<string>(type: "jsonb", nullable: false),
                    export_form_definition_ids_json = table.Column<string>(type: "jsonb", nullable: false),
                    resolved_authorization_revision = table.Column<long>(type: "bigint", nullable: false),
                    scope_expires_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    generation_deadline_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    authorized_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    authorization_revoked_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    authorization_revocation_reason_code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    authorization_revoked_by_name = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    publication_request_digest = table.Column<byte[]>(type: "bytea", nullable: true),
                    published_manifest_sha256 = table.Column<byte[]>(type: "bytea", nullable: true),
                    published_parts_digest = table.Column<byte[]>(type: "bytea", nullable: true),
                    published_content_sha256 = table.Column<byte[]>(type: "bytea", nullable: true),
                    published_part_list_json = table.Column<string>(type: "jsonb", nullable: true),
                    published_statement_bytes = table.Column<byte[]>(type: "bytea", nullable: true),
                    published_statement_signature = table.Column<byte[]>(type: "bytea", nullable: true),
                    publication_signing_key_name = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    publication_signing_key_version = table.Column<int>(type: "integer", nullable: true),
                    published_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    artifact_expires_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    published_record_count = table.Column<int>(type: "integer", nullable: false),
                    published_document_count = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_export_authorizations", x => x.export_authorization_id);
                    table.CheckConstraint("ck_export_authorization_digests", "octet_length(scope_digest) = 32 AND octet_length(record_set_digest) = 32 AND octet_length(bound_session_digest) = 32 AND octet_length(readable_projection_digest) = 32");
                    table.CheckConstraint("ck_export_authorization_format", "export_format_name IN ('JsonArchive','Csv')");
                    table.CheckConstraint("ck_export_authorization_intent", "export_intent_name = 'AuthorizedProjection'");
                    table.CheckConstraint("ck_export_authorization_publication", "(published_on IS NULL) = (published_manifest_sha256 IS NULL) AND (published_on IS NULL) = (published_statement_bytes IS NULL) AND (published_on IS NULL) = (published_statement_signature IS NULL) AND (published_on IS NULL) = (artifact_expires_on IS NULL) AND (published_on IS NULL) = (publication_request_digest IS NULL) AND (published_on IS NULL) = (published_parts_digest IS NULL) AND (published_on IS NULL) = (publication_signing_key_name IS NULL) AND (published_on IS NULL) = (publication_signing_key_version IS NULL) AND (published_on IS NULL) = (published_part_list_json IS NULL) AND (published_manifest_sha256 IS NULL OR octet_length(published_manifest_sha256) = 32) AND (published_parts_digest IS NULL OR octet_length(published_parts_digest) = 32) AND (published_content_sha256 IS NULL OR octet_length(published_content_sha256) = 32) AND (published_statement_signature IS NULL OR octet_length(published_statement_signature) = 64) AND ((export_format_name = 'Csv') = (published_content_sha256 IS NOT NULL) OR published_on IS NULL)");
                    table.CheckConstraint("ck_export_authorization_records", "resolved_record_count BETWEEN 1 AND 500");
                    table.CheckConstraint("ck_export_authorization_revocation", "(authorization_revoked_on IS NULL) = (authorization_revocation_reason_code IS NULL) AND (authorization_revoked_on IS NULL) = (authorization_revoked_by_name IS NULL)");
                    table.CheckConstraint("ck_export_authorization_scope_kind", "(export_scope_kind_name = 'Form') = (scope_form_definition_id IS NOT NULL) AND export_scope_kind_name IN ('Form','RecordList')");
                    table.ForeignKey(
                        name: "fk_export_authorization_binding",
                        column: x => x.requested_by_identity_binding_id,
                        principalSchema: "authority",
                        principalTable: "identity_bindings",
                        principalColumn: "identity_binding_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_export_authorization_org",
                        column: x => x.organization_id,
                        principalSchema: "authority",
                        principalTable: "organization_authorization_states",
                        principalColumn: "organization_id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_export_authorization_session",
                        column: x => x.bound_authenticated_session_id,
                        principalSchema: "authority",
                        principalTable: "authenticated_sessions",
                        principalColumn: "authenticated_session_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "export_download_authorizations",
                schema: "authority",
                columns: table => new
                {
                    export_download_authorization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    export_authorization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    download_authenticated_session_id = table.Column<Guid>(type: "uuid", nullable: false),
                    download_session_digest = table.Column<byte[]>(type: "bytea", nullable: false),
                    download_authorization_issued_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    download_authorization_expires_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    download_authorization_consumed_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_export_download_authorizations", x => x.export_download_authorization_id);
                    table.CheckConstraint("ck_export_download_authorization_digest", "octet_length(download_session_digest) = 32");
                    table.CheckConstraint("ck_export_download_authorization_lifetime", "download_authorization_expires_on > download_authorization_issued_on");
                    table.ForeignKey(
                        name: "fk_export_download_authorization_export",
                        column: x => x.export_authorization_id,
                        principalSchema: "authority",
                        principalTable: "export_authorizations",
                        principalColumn: "export_authorization_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_export_download_authorization_org",
                        column: x => x.organization_id,
                        principalSchema: "authority",
                        principalTable: "organization_authorization_states",
                        principalColumn: "organization_id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_export_download_authorization_session",
                        column: x => x.download_authenticated_session_id,
                        principalSchema: "authority",
                        principalTable: "authenticated_sessions",
                        principalColumn: "authenticated_session_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_export_authorization_requester",
                schema: "authority",
                table: "export_authorizations",
                columns: new[] { "organization_id", "requested_by_authority_user_id" });

            migrationBuilder.CreateIndex(
                name: "IX_export_authorizations_bound_authenticated_session_id",
                schema: "authority",
                table: "export_authorizations",
                column: "bound_authenticated_session_id");

            migrationBuilder.CreateIndex(
                name: "IX_export_authorizations_requested_by_identity_binding_id",
                schema: "authority",
                table: "export_authorizations",
                column: "requested_by_identity_binding_id");

            migrationBuilder.CreateIndex(
                name: "uq_export_authorization_job",
                schema: "authority",
                table: "export_authorizations",
                columns: new[] { "organization_id", "export_job_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_export_download_authorization_export",
                schema: "authority",
                table: "export_download_authorizations",
                column: "export_authorization_id");

            migrationBuilder.CreateIndex(
                name: "IX_export_download_authorizations_download_authenticated_sessi~",
                schema: "authority",
                table: "export_download_authorizations",
                column: "download_authenticated_session_id");

            migrationBuilder.CreateIndex(
                name: "IX_export_download_authorizations_organization_id",
                schema: "authority",
                table: "export_download_authorizations",
                column: "organization_id");

            // Phase C12 WP1 (WP-0 §3.4, DR-13): the authorization's identity, requester, scope and record set never change; a revocation,
            // a publication binding and a download consumption are written once and are then final (no runtime path can reset them).
            migrationBuilder.Sql("""
                CREATE FUNCTION authority.guard_export_authorization_update() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp
                AS $$
                BEGIN
                    IF NEW.export_authorization_id IS DISTINCT FROM OLD.export_authorization_id
                       OR NEW.organization_id IS DISTINCT FROM OLD.organization_id
                       OR NEW.export_job_id IS DISTINCT FROM OLD.export_job_id
                       OR NEW.requested_by_authority_user_id IS DISTINCT FROM OLD.requested_by_authority_user_id
                       OR NEW.requested_by_identity_binding_id IS DISTINCT FROM OLD.requested_by_identity_binding_id
                       OR NEW.export_intent_name IS DISTINCT FROM OLD.export_intent_name
                       OR NEW.export_format_name IS DISTINCT FROM OLD.export_format_name
                       OR NEW.export_scope_kind_name IS DISTINCT FROM OLD.export_scope_kind_name
                       OR NEW.scope_form_definition_id IS DISTINCT FROM OLD.scope_form_definition_id
                       OR NEW.related_records_included IS DISTINCT FROM OLD.related_records_included
                       OR NEW.documents_included IS DISTINCT FROM OLD.documents_included
                       OR NEW.selected_field_definition_ids_json IS DISTINCT FROM OLD.selected_field_definition_ids_json
                       OR NEW.presentation_iana_time_zone_id IS DISTINCT FROM OLD.presentation_iana_time_zone_id
                       OR NEW.scope_digest IS DISTINCT FROM OLD.scope_digest
                       OR NEW.record_set_digest IS DISTINCT FROM OLD.record_set_digest
                       OR NEW.readable_projection_digest IS DISTINCT FROM OLD.readable_projection_digest
                       OR NEW.resolved_record_count IS DISTINCT FROM OLD.resolved_record_count
                       OR NEW.resolved_records_json IS DISTINCT FROM OLD.resolved_records_json
                       OR NEW.export_form_definition_ids_json IS DISTINCT FROM OLD.export_form_definition_ids_json
                       OR NEW.resolved_authorization_revision IS DISTINCT FROM OLD.resolved_authorization_revision
                       OR NEW.generation_deadline_on IS DISTINCT FROM OLD.generation_deadline_on
                       OR NEW.authorized_on IS DISTINCT FROM OLD.authorized_on THEN
                        RAISE EXCEPTION 'C12: the export authorization scope is immutable' USING ERRCODE = 'check_violation';
                    END IF;
                    IF NEW.scope_expires_on IS DISTINCT FROM OLD.scope_expires_on
                       AND (OLD.scope_expires_on IS NOT NULL AND (NEW.scope_expires_on IS NULL OR NEW.scope_expires_on > OLD.scope_expires_on)) THEN
                        RAISE EXCEPTION 'C12: scope_expires_on can only move earlier' USING ERRCODE = 'check_violation';
                    END IF;
                    IF OLD.authorization_revoked_on IS NOT NULL AND (NEW.authorization_revoked_on IS DISTINCT FROM OLD.authorization_revoked_on
                       OR NEW.authorization_revocation_reason_code IS DISTINCT FROM OLD.authorization_revocation_reason_code
                       OR NEW.authorization_revoked_by_name IS DISTINCT FROM OLD.authorization_revoked_by_name
                       OR NEW.bound_authenticated_session_id IS DISTINCT FROM OLD.bound_authenticated_session_id
                       OR NEW.published_on IS DISTINCT FROM OLD.published_on) THEN
                        RAISE EXCEPTION 'C12: a revoked export authorization is final' USING ERRCODE = 'check_violation';
                    END IF;
                    IF OLD.published_on IS NOT NULL AND (NEW.published_on IS DISTINCT FROM OLD.published_on
                       OR NEW.publication_request_digest IS DISTINCT FROM OLD.publication_request_digest
                       OR NEW.published_manifest_sha256 IS DISTINCT FROM OLD.published_manifest_sha256
                       OR NEW.published_parts_digest IS DISTINCT FROM OLD.published_parts_digest
                       OR NEW.published_content_sha256 IS DISTINCT FROM OLD.published_content_sha256
                       OR NEW.published_part_list_json IS DISTINCT FROM OLD.published_part_list_json
                       OR NEW.published_statement_bytes IS DISTINCT FROM OLD.published_statement_bytes
                       OR NEW.published_statement_signature IS DISTINCT FROM OLD.published_statement_signature
                       OR NEW.publication_signing_key_name IS DISTINCT FROM OLD.publication_signing_key_name
                       OR NEW.publication_signing_key_version IS DISTINCT FROM OLD.publication_signing_key_version
                       OR NEW.artifact_expires_on IS DISTINCT FROM OLD.artifact_expires_on
                       OR NEW.published_record_count IS DISTINCT FROM OLD.published_record_count
                       OR NEW.published_document_count IS DISTINCT FROM OLD.published_document_count) THEN
                        RAISE EXCEPTION 'C12: an export publication is bound once per job' USING ERRCODE = 'check_violation';
                    END IF;
                    RETURN NEW;
                END
                $$;
                CREATE TRIGGER trg_export_authorization_update
                    BEFORE UPDATE ON authority.export_authorizations
                    FOR EACH ROW EXECUTE FUNCTION authority.guard_export_authorization_update();

                CREATE FUNCTION authority.guard_export_download_authorization_update() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp
                AS $$
                BEGIN
                    IF NEW.export_download_authorization_id IS DISTINCT FROM OLD.export_download_authorization_id
                       OR NEW.export_authorization_id IS DISTINCT FROM OLD.export_authorization_id
                       OR NEW.organization_id IS DISTINCT FROM OLD.organization_id
                       OR NEW.download_authenticated_session_id IS DISTINCT FROM OLD.download_authenticated_session_id
                       OR NEW.download_session_digest IS DISTINCT FROM OLD.download_session_digest
                       OR NEW.download_authorization_issued_on IS DISTINCT FROM OLD.download_authorization_issued_on
                       OR NEW.download_authorization_expires_on IS DISTINCT FROM OLD.download_authorization_expires_on
                       OR OLD.download_authorization_consumed_on IS NOT NULL THEN
                        RAISE EXCEPTION 'C12: a download authorization is single-use and immutable' USING ERRCODE = 'check_violation';
                    END IF;
                    RETURN NEW;
                END
                $$;
                CREATE TRIGGER trg_export_download_authorization_update
                    BEFORE UPDATE ON authority.export_download_authorizations
                    FOR EACH ROW EXECUTE FUNCTION authority.guard_export_download_authorization_update();
                REVOKE ALL ON FUNCTION authority.guard_export_authorization_update() FROM PUBLIC;
                REVOKE ALL ON FUNCTION authority.guard_export_download_authorization_update() FROM PUBLIC;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "export_download_authorizations",
                schema: "authority");

            migrationBuilder.DropTable(
                name: "export_authorizations",
                schema: "authority");

            migrationBuilder.Sql("""
                DROP FUNCTION IF EXISTS authority.guard_export_authorization_update();
                DROP FUNCTION IF EXISTS authority.guard_export_download_authorization_update();
                """);
        }
    }
}
