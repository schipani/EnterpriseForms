using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AuthorizationAuthority.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AuthorityBlDocSec01DocumentSecurityFoundations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "document_security_baseline_version_number",
                schema: "authority",
                table: "form_version_publications",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<byte[]>(
                name: "document_security_confirmation_digest",
                schema: "authority",
                table: "form_version_publications",
                type: "bytea",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "document_attachment_intents",
                schema: "authority",
                columns: table => new
                {
                    document_attachment_intent_id = table.Column<Guid>(type: "uuid", nullable: false),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    form_record_id = table.Column<Guid>(type: "uuid", nullable: false),
                    form_definition_id = table.Column<Guid>(type: "uuid", nullable: false),
                    field_definition_id = table.Column<Guid>(type: "uuid", nullable: false),
                    file_attachment_id = table.Column<Guid>(type: "uuid", nullable: false),
                    intent_kind_name = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    upload_session_reference = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    intended_document_security_level = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    intent_creator_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    declared_content_size_bytes = table.Column<long>(type: "bigint", nullable: false),
                    intent_token_digest = table.Column<byte[]>(type: "bytea", nullable: true),
                    bound_content_sha256 = table.Column<byte[]>(type: "bytea", nullable: true),
                    replaced_attachment_version_number = table.Column<int>(type: "integer", nullable: true),
                    restore_source_file_attachment_id = table.Column<Guid>(type: "uuid", nullable: true),
                    restore_source_attachment_version_number = table.Column<int>(type: "integer", nullable: true),
                    import_authorization_id = table.Column<Guid>(type: "uuid", nullable: true),
                    import_manifest_digest = table.Column<byte[]>(type: "bytea", nullable: true),
                    intent_state_name = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    intent_authorization_revision = table.Column<long>(type: "bigint", nullable: false),
                    intent_created_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    intent_expires_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    intent_closed_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    intent_closure_reason_code = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                    consumed_by_content_change_operation_id = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_document_attachment_intents", x => x.document_attachment_intent_id);
                    table.CheckConstraint("ck_document_attachment_intent_digests", "(intent_token_digest IS NULL OR octet_length(intent_token_digest) = 32) AND (bound_content_sha256 IS NULL OR octet_length(bound_content_sha256) = 32) AND (import_manifest_digest IS NULL OR octet_length(import_manifest_digest) = 32)");
                    table.CheckConstraint("ck_document_attachment_intent_kind", "intent_kind_name IN ('NewDocument','Replacement','Restore','Import')");
                    table.CheckConstraint("ck_document_attachment_intent_level", "intended_document_security_level IN ('Secured','Protected','Sealed')");
                    table.CheckConstraint("ck_document_attachment_intent_shape", "(intent_kind_name = 'NewDocument' AND intent_token_digest IS NOT NULL AND replaced_attachment_version_number IS NULL AND restore_source_file_attachment_id IS NULL AND import_authorization_id IS NULL) OR (intent_kind_name = 'Replacement' AND intent_token_digest IS NOT NULL AND replaced_attachment_version_number >= 1 AND restore_source_file_attachment_id IS NULL AND import_authorization_id IS NULL) OR (intent_kind_name = 'Restore' AND intent_token_digest IS NULL AND bound_content_sha256 IS NOT NULL AND restore_source_file_attachment_id IS NOT NULL AND restore_source_attachment_version_number >= 1 AND import_authorization_id IS NULL) OR (intent_kind_name = 'Import' AND intent_token_digest IS NULL AND bound_content_sha256 IS NOT NULL AND replaced_attachment_version_number IS NULL AND import_authorization_id IS NOT NULL AND import_manifest_digest IS NOT NULL)");
                    table.CheckConstraint("ck_document_attachment_intent_size", "declared_content_size_bytes >= 0 AND intent_expires_on > intent_created_on AND intent_authorization_revision >= 0");
                    table.CheckConstraint("ck_document_attachment_intent_state", "(intent_state_name = 'Open' AND intent_closed_on IS NULL AND intent_closure_reason_code IS NULL AND consumed_by_content_change_operation_id IS NULL) OR (intent_state_name = 'Consumed' AND intent_closed_on IS NOT NULL AND intent_closure_reason_code IS NULL AND consumed_by_content_change_operation_id IS NOT NULL AND bound_content_sha256 IS NOT NULL) OR (intent_state_name = 'Abandoned' AND intent_closed_on IS NOT NULL AND intent_closure_reason_code IS NOT NULL AND consumed_by_content_change_operation_id IS NULL)");
                    table.ForeignKey(
                        name: "fk_document_attachment_intent_org",
                        column: x => x.organization_id,
                        principalSchema: "authority",
                        principalTable: "organization_authorization_states",
                        principalColumn: "organization_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "document_security_legacy_attachments",
                schema: "authority",
                columns: table => new
                {
                    document_security_legacy_attachment_id = table.Column<Guid>(type: "uuid", nullable: false),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    form_record_id = table.Column<Guid>(type: "uuid", nullable: false),
                    file_attachment_id = table.Column<Guid>(type: "uuid", nullable: false),
                    cut_over_content_revision = table.Column<long>(type: "bigint", nullable: false),
                    legacy_recorded_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_document_security_legacy_attachments", x => x.document_security_legacy_attachment_id);
                    table.CheckConstraint("ck_document_security_legacy_attachment_revision", "cut_over_content_revision >= 0");
                    table.ForeignKey(
                        name: "fk_document_security_legacy_attachment_org",
                        column: x => x.organization_id,
                        principalSchema: "authority",
                        principalTable: "organization_authorization_states",
                        principalColumn: "organization_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "document_security_registrations",
                schema: "authority",
                columns: table => new
                {
                    document_security_registration_id = table.Column<Guid>(type: "uuid", nullable: false),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    form_record_id = table.Column<Guid>(type: "uuid", nullable: false),
                    file_attachment_id = table.Column<Guid>(type: "uuid", nullable: false),
                    document_security_level = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    registration_revision = table.Column<long>(type: "bigint", nullable: false),
                    registered_by_content_change_operation_id = table.Column<Guid>(type: "uuid", nullable: false),
                    registered_on_content_revision = table.Column<long>(type: "bigint", nullable: false),
                    registration_created_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_document_security_registrations", x => x.document_security_registration_id);
                    table.CheckConstraint("ck_document_security_registration_level", "document_security_level IN ('Secured','Protected','Sealed')");
                    table.CheckConstraint("ck_document_security_registration_revision", "registration_revision >= 1 AND registered_on_content_revision >= 1");
                    table.ForeignKey(
                        name: "fk_document_security_registration_org",
                        column: x => x.organization_id,
                        principalSchema: "authority",
                        principalTable: "organization_authorization_states",
                        principalColumn: "organization_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "organization_document_security_policies",
                schema: "authority",
                columns: table => new
                {
                    organization_document_security_policy_id = table.Column<Guid>(type: "uuid", nullable: false),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    permitted_document_security_levels = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    minimum_document_security_level = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    document_security_policy_revision = table.Column<long>(type: "bigint", nullable: false),
                    enforcement_phase_name = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    enforcement_cut_over_content_revision = table.Column<long>(type: "bigint", nullable: true),
                    enforcement_activated_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    enforcement_activated_by_operator_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    updated_by_security_command_id = table.Column<Guid>(type: "uuid", nullable: true),
                    policy_updated_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_organization_document_security_policies", x => x.organization_document_security_policy_id);
                    table.CheckConstraint("ck_organization_document_security_policy_minimum", "minimum_document_security_level IN ('Secured','Protected','Sealed')");
                    table.CheckConstraint("ck_organization_document_security_policy_permitted", "permitted_document_security_levels IN ('Secured','Protected','Sealed','Secured,Protected','Secured,Sealed','Protected,Sealed','Secured,Protected,Sealed')");
                    table.CheckConstraint("ck_organization_document_security_policy_phase", "(enforcement_phase_name = 'IntentsRecorded' AND enforcement_cut_over_content_revision IS NULL AND enforcement_activated_on IS NULL AND enforcement_activated_by_operator_name IS NULL) OR (enforcement_phase_name = 'Enforced' AND enforcement_cut_over_content_revision >= 0 AND enforcement_activated_on IS NOT NULL AND enforcement_activated_by_operator_name IS NOT NULL)");
                    table.CheckConstraint("ck_organization_document_security_policy_revision", "document_security_policy_revision >= 0");
                    table.ForeignKey(
                        name: "fk_organization_document_security_policy_org",
                        column: x => x.organization_id,
                        principalSchema: "authority",
                        principalTable: "organization_authorization_states",
                        principalColumn: "organization_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.AddCheckConstraint(
                name: "ck_form_version_publication_document_security",
                schema: "authority",
                table: "form_version_publications",
                sql: "(document_security_confirmation_digest IS NULL AND document_security_baseline_version_number IS NULL) OR (octet_length(document_security_confirmation_digest) = 32 AND document_security_baseline_version_number >= 0)");

            migrationBuilder.CreateIndex(
                name: "ix_document_attachment_intent_attachment",
                schema: "authority",
                table: "document_attachment_intents",
                columns: new[] { "organization_id", "file_attachment_id", "intent_state_name" });

            migrationBuilder.CreateIndex(
                name: "ix_document_attachment_intent_expiry",
                schema: "authority",
                table: "document_attachment_intents",
                columns: new[] { "intent_state_name", "intent_expires_on" });

            migrationBuilder.CreateIndex(
                name: "uq_document_attachment_intent_new_attachment",
                schema: "authority",
                table: "document_attachment_intents",
                columns: new[] { "organization_id", "file_attachment_id" },
                unique: true,
                filter: "replaced_attachment_version_number IS NULL");

            migrationBuilder.CreateIndex(
                name: "uq_document_security_legacy_attachment",
                schema: "authority",
                table: "document_security_legacy_attachments",
                columns: new[] { "organization_id", "file_attachment_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_document_security_registration_record",
                schema: "authority",
                table: "document_security_registrations",
                columns: new[] { "organization_id", "form_record_id" });

            migrationBuilder.CreateIndex(
                name: "uq_document_security_registration_attachment",
                schema: "authority",
                table: "document_security_registrations",
                columns: new[] { "organization_id", "file_attachment_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "uq_organization_document_security_policy_org",
                schema: "authority",
                table: "organization_document_security_policies",
                column: "organization_id",
                unique: true);

            // BL-DOCSEC-01 DS-1: the loosening confirmation bound at Prepare is part of the immutable staged publication.
            migrationBuilder.Sql("""
                CREATE OR REPLACE FUNCTION authority.guard_form_version_publication_transition() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp
                AS $$
                BEGIN
                    IF OLD.publication_state_name <> 'Pending' THEN
                        RAISE EXCEPTION 'C-188 BF-1: a % form version publication is final and cannot change', OLD.publication_state_name USING ERRCODE = 'check_violation';
                    END IF;
                    IF NEW.publication_state_name = 'Pending' THEN
                        RAISE EXCEPTION 'C-188 BF-1: a pending form version publication changes only by being resolved' USING ERRCODE = 'check_violation';
                    END IF;
                    IF NEW.form_version_publication_id IS DISTINCT FROM OLD.form_version_publication_id
                       OR NEW.organization_id IS DISTINCT FROM OLD.organization_id
                       OR NEW.form_definition_id IS DISTINCT FROM OLD.form_definition_id
                       OR NEW.form_version_number IS DISTINCT FROM OLD.form_version_number
                       OR NEW.business_form_version_id IS DISTINCT FROM OLD.business_form_version_id
                       OR NEW.layout_digest IS DISTINCT FROM OLD.layout_digest
                       OR NEW.field_manifest_json IS DISTINCT FROM OLD.field_manifest_json
                       OR NEW.form_title_snapshot IS DISTINCT FROM OLD.form_title_snapshot
                       OR NEW.document_security_confirmation_digest IS DISTINCT FROM OLD.document_security_confirmation_digest
                       OR NEW.document_security_baseline_version_number IS DISTINCT FROM OLD.document_security_baseline_version_number
                       OR NEW.prepared_by_security_command_id IS DISTINCT FROM OLD.prepared_by_security_command_id
                       OR NEW.prepared_on IS DISTINCT FROM OLD.prepared_on THEN
                        RAISE EXCEPTION 'C-188 BF-1: the staged publication is immutable' USING ERRCODE = 'check_violation';
                    END IF;
                    RETURN NEW;
                END
                $$;
                REVOKE ALL ON FUNCTION authority.guard_form_version_publication_transition() FROM PUBLIC;
                """);

            // BL-DOCSEC-01 DS-1: defence in depth for the organization policy row. Its identity and organization never change; its revision
            // never decreases and the policy columns change only with a revision advance; Phase 2 is entered once (IntentsRecorded ->
            // Enforced) and its cut-over, activation time and operator never change afterwards. There is no deactivation.
            migrationBuilder.Sql("""
                CREATE FUNCTION authority.guard_organization_document_security_policy_write() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp
                AS $$
                BEGIN
                    IF NEW.organization_document_security_policy_id IS DISTINCT FROM OLD.organization_document_security_policy_id
                       OR NEW.organization_id IS DISTINCT FROM OLD.organization_id THEN
                        RAISE EXCEPTION 'BL-DOCSEC-01: a document security policy keeps its identity and organization' USING ERRCODE = 'check_violation';
                    END IF;
                    IF NEW.document_security_policy_revision < OLD.document_security_policy_revision
                       OR (NEW.document_security_policy_revision = OLD.document_security_policy_revision
                           AND (NEW.permitted_document_security_levels IS DISTINCT FROM OLD.permitted_document_security_levels
                                OR NEW.minimum_document_security_level IS DISTINCT FROM OLD.minimum_document_security_level)) THEN
                        RAISE EXCEPTION 'BL-DOCSEC-01: a document security policy change advances its revision' USING ERRCODE = 'check_violation';
                    END IF;
                    IF OLD.enforcement_phase_name = 'Enforced'
                       AND (NEW.enforcement_phase_name IS DISTINCT FROM OLD.enforcement_phase_name
                            OR NEW.enforcement_cut_over_content_revision IS DISTINCT FROM OLD.enforcement_cut_over_content_revision
                            OR NEW.enforcement_activated_on IS DISTINCT FROM OLD.enforcement_activated_on
                            OR NEW.enforcement_activated_by_operator_name IS DISTINCT FROM OLD.enforcement_activated_by_operator_name) THEN
                        RAISE EXCEPTION 'BL-DOCSEC-01: document security enforcement is activated once and never changes' USING ERRCODE = 'check_violation';
                    END IF;
                    RETURN NEW;
                END
                $$;
                CREATE TRIGGER trg_organization_document_security_policy_write
                    BEFORE UPDATE ON authority.organization_document_security_policies
                    FOR EACH ROW EXECUTE FUNCTION authority.guard_organization_document_security_policy_write();
                REVOKE ALL ON FUNCTION authority.guard_organization_document_security_policy_write() FROM PUBLIC;
                """);

            // BL-DOCSEC-01 DS-1: an intent changes only while Open: its content digest may be bound once (interactive intents), and it
            // closes once (Consumed or Abandoned). Everything it was registered with is immutable; a closed intent is final.
            migrationBuilder.Sql("""
                CREATE FUNCTION authority.guard_document_attachment_intent_transition() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp
                AS $$
                BEGIN
                    IF OLD.intent_state_name <> 'Open' THEN
                        RAISE EXCEPTION 'BL-DOCSEC-01: a % document intent is final', OLD.intent_state_name USING ERRCODE = 'check_violation';
                    END IF;
                    IF NEW.document_attachment_intent_id IS DISTINCT FROM OLD.document_attachment_intent_id
                       OR NEW.organization_id IS DISTINCT FROM OLD.organization_id
                       OR NEW.form_record_id IS DISTINCT FROM OLD.form_record_id
                       OR NEW.form_definition_id IS DISTINCT FROM OLD.form_definition_id
                       OR NEW.field_definition_id IS DISTINCT FROM OLD.field_definition_id
                       OR NEW.file_attachment_id IS DISTINCT FROM OLD.file_attachment_id
                       OR NEW.intent_kind_name IS DISTINCT FROM OLD.intent_kind_name
                       OR NEW.upload_session_reference IS DISTINCT FROM OLD.upload_session_reference
                       OR NEW.intended_document_security_level IS DISTINCT FROM OLD.intended_document_security_level
                       OR NEW.intent_creator_user_id IS DISTINCT FROM OLD.intent_creator_user_id
                       OR NEW.declared_content_size_bytes IS DISTINCT FROM OLD.declared_content_size_bytes
                       OR NEW.intent_token_digest IS DISTINCT FROM OLD.intent_token_digest
                       OR NEW.replaced_attachment_version_number IS DISTINCT FROM OLD.replaced_attachment_version_number
                       OR NEW.restore_source_file_attachment_id IS DISTINCT FROM OLD.restore_source_file_attachment_id
                       OR NEW.restore_source_attachment_version_number IS DISTINCT FROM OLD.restore_source_attachment_version_number
                       OR NEW.import_authorization_id IS DISTINCT FROM OLD.import_authorization_id
                       OR NEW.import_manifest_digest IS DISTINCT FROM OLD.import_manifest_digest
                       OR NEW.intent_authorization_revision IS DISTINCT FROM OLD.intent_authorization_revision
                       OR NEW.intent_created_on IS DISTINCT FROM OLD.intent_created_on
                       OR NEW.intent_expires_on IS DISTINCT FROM OLD.intent_expires_on THEN
                        RAISE EXCEPTION 'BL-DOCSEC-01: a document intent keeps what it was registered with' USING ERRCODE = 'check_violation';
                    END IF;
                    IF OLD.bound_content_sha256 IS NOT NULL AND NEW.bound_content_sha256 IS DISTINCT FROM OLD.bound_content_sha256 THEN
                        RAISE EXCEPTION 'BL-DOCSEC-01: a document intent is bound to its content once' USING ERRCODE = 'check_violation';
                    END IF;
                    RETURN NEW;
                END
                $$;
                CREATE TRIGGER trg_document_attachment_intent_transition
                    BEFORE UPDATE ON authority.document_attachment_intents
                    FOR EACH ROW EXECUTE FUNCTION authority.guard_document_attachment_intent_transition();
                REVOKE ALL ON FUNCTION authority.guard_document_attachment_intent_transition() FROM PUBLIC;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TRIGGER IF EXISTS trg_document_attachment_intent_transition ON authority.document_attachment_intents;
                DROP FUNCTION IF EXISTS authority.guard_document_attachment_intent_transition();
                DROP TRIGGER IF EXISTS trg_organization_document_security_policy_write ON authority.organization_document_security_policies;
                DROP FUNCTION IF EXISTS authority.guard_organization_document_security_policy_write();
                """);

            // The C-188 guard as it was before this migration.
            migrationBuilder.Sql("""
                CREATE OR REPLACE FUNCTION authority.guard_form_version_publication_transition() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp
                AS $$
                BEGIN
                    IF OLD.publication_state_name <> 'Pending' THEN
                        RAISE EXCEPTION 'C-188 BF-1: a % form version publication is final and cannot change', OLD.publication_state_name USING ERRCODE = 'check_violation';
                    END IF;
                    IF NEW.publication_state_name = 'Pending' THEN
                        RAISE EXCEPTION 'C-188 BF-1: a pending form version publication changes only by being resolved' USING ERRCODE = 'check_violation';
                    END IF;
                    IF NEW.form_version_publication_id IS DISTINCT FROM OLD.form_version_publication_id
                       OR NEW.organization_id IS DISTINCT FROM OLD.organization_id
                       OR NEW.form_definition_id IS DISTINCT FROM OLD.form_definition_id
                       OR NEW.form_version_number IS DISTINCT FROM OLD.form_version_number
                       OR NEW.business_form_version_id IS DISTINCT FROM OLD.business_form_version_id
                       OR NEW.layout_digest IS DISTINCT FROM OLD.layout_digest
                       OR NEW.field_manifest_json IS DISTINCT FROM OLD.field_manifest_json
                       OR NEW.form_title_snapshot IS DISTINCT FROM OLD.form_title_snapshot
                       OR NEW.prepared_by_security_command_id IS DISTINCT FROM OLD.prepared_by_security_command_id
                       OR NEW.prepared_on IS DISTINCT FROM OLD.prepared_on THEN
                        RAISE EXCEPTION 'C-188 BF-1: the staged publication is immutable' USING ERRCODE = 'check_violation';
                    END IF;
                    RETURN NEW;
                END
                $$;
                REVOKE ALL ON FUNCTION authority.guard_form_version_publication_transition() FROM PUBLIC;
                """);

            migrationBuilder.DropTable(
                name: "document_attachment_intents",
                schema: "authority");

            migrationBuilder.DropTable(
                name: "document_security_legacy_attachments",
                schema: "authority");

            migrationBuilder.DropTable(
                name: "document_security_registrations",
                schema: "authority");

            migrationBuilder.DropTable(
                name: "organization_document_security_policies",
                schema: "authority");

            migrationBuilder.DropCheckConstraint(
                name: "ck_form_version_publication_document_security",
                schema: "authority",
                table: "form_version_publications");

            migrationBuilder.DropColumn(
                name: "document_security_baseline_version_number",
                schema: "authority",
                table: "form_version_publications");

            migrationBuilder.DropColumn(
                name: "document_security_confirmation_digest",
                schema: "authority",
                table: "form_version_publications");
        }
    }
}
