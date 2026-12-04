using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AuthorizationAuthority.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AuthorityC16RetentionScopeAndHolds : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "uq_record_content_disposition_item",
                schema: "authority",
                table: "record_content_dispositions");

            migrationBuilder.DropCheckConstraint(
                name: "ck_record_content_disposition_kind",
                schema: "authority",
                table: "record_content_dispositions");

            migrationBuilder.AddColumn<string>(
                name: "authorized_category_names",
                schema: "authority",
                table: "retention_purge_authorizations",
                type: "character varying(400)",
                maxLength: 400,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "authorized_cutoffs_json",
                schema: "authority",
                table: "retention_purge_authorizations",
                type: "jsonb",
                nullable: false,
                defaultValue: "{}");

            migrationBuilder.AddColumn<Guid>(
                name: "authorized_form_definition_id",
                schema: "authority",
                table: "retention_purge_authorizations",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "authorized_scope_kind_name",
                schema: "authority",
                table: "retention_purge_authorizations",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "Organization");

            migrationBuilder.AddColumn<int>(
                name: "disposed_attachment_version_number",
                schema: "authority",
                table: "record_content_dispositions",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "disposed_file_attachment_id",
                schema: "authority",
                table: "record_content_dispositions",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "retention_legal_holds",
                schema: "authority",
                columns: table => new
                {
                    retention_legal_hold_id = table.Column<Guid>(type: "uuid", nullable: false),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    hold_scope_name = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    form_definition_id = table.Column<Guid>(type: "uuid", nullable: true),
                    form_record_id = table.Column<Guid>(type: "uuid", nullable: true),
                    hold_status_name = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    placed_by_authority_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    hold_placed_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    released_by_authority_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    hold_released_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_retention_legal_holds", x => x.retention_legal_hold_id);
                    table.CheckConstraint("ck_retention_legal_hold_scope", "(hold_scope_name = 'Organization' AND form_definition_id IS NULL AND form_record_id IS NULL) OR (hold_scope_name = 'Form' AND form_definition_id IS NOT NULL AND form_record_id IS NULL) OR (hold_scope_name = 'Record' AND form_definition_id IS NULL AND form_record_id IS NOT NULL)");
                    table.CheckConstraint("ck_retention_legal_hold_status", "(hold_status_name = 'Active' AND hold_released_on IS NULL AND released_by_authority_user_id IS NULL) OR (hold_status_name = 'Released' AND hold_released_on IS NOT NULL AND released_by_authority_user_id IS NOT NULL)");
                    table.ForeignKey(
                        name: "fk_retention_legal_hold_org",
                        column: x => x.organization_id,
                        principalSchema: "authority",
                        principalTable: "organization_authorization_states",
                        principalColumn: "organization_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.AddCheckConstraint(
                name: "ck_retention_purge_authorization_scope",
                schema: "authority",
                table: "retention_purge_authorizations",
                sql: "(authorized_scope_kind_name = 'Organization' AND authorized_form_definition_id IS NULL) OR (authorized_scope_kind_name = 'Form' AND authorized_form_definition_id IS NOT NULL)");

            migrationBuilder.CreateIndex(
                name: "uq_record_content_disposition_item",
                schema: "authority",
                table: "record_content_dispositions",
                columns: new[] { "retention_purge_authorization_id", "form_record_id", "disposition_kind_name", "disposed_field_definition_id", "disposed_file_attachment_id", "disposed_attachment_version_number" },
                unique: true)
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.AddCheckConstraint(
                name: "ck_record_content_disposition_kind",
                schema: "authority",
                table: "record_content_dispositions",
                sql: "(disposition_kind_name = 'RecordPurged' AND disposed_field_definition_id IS NULL AND disposed_file_attachment_id IS NULL) OR (disposition_kind_name = 'FieldHistoryDisposed' AND disposed_field_definition_id IS NOT NULL AND disposed_file_attachment_id IS NULL) OR (disposition_kind_name = 'AttachmentVersionDisposed' AND disposed_field_definition_id IS NULL AND disposed_file_attachment_id IS NOT NULL AND disposed_attachment_version_number >= 1)");

            migrationBuilder.CreateIndex(
                name: "ix_retention_legal_hold_org_status",
                schema: "authority",
                table: "retention_legal_holds",
                columns: new[] { "organization_id", "hold_status_name" });

            // C16-AIR-01: the approved scope is immutable like the rest of the authorization's identity; a legal hold keeps its identity and
            // scope, and a released hold is final. The guards run with the caller's rights.
            migrationBuilder.Sql("""
                CREATE OR REPLACE FUNCTION authority.guard_retention_purge_authorization_update() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp
                AS $$
                BEGIN
                    IF NEW.retention_purge_authorization_id IS DISTINCT FROM OLD.retention_purge_authorization_id
                       OR NEW.organization_id IS DISTINCT FROM OLD.organization_id
                       OR NEW.disposition_basis_name IS DISTINCT FROM OLD.disposition_basis_name
                       OR NEW.authorization_scope_digest_hex IS DISTINCT FROM OLD.authorization_scope_digest_hex
                       OR NEW.proposed_by_authority_user_id IS DISTINCT FROM OLD.proposed_by_authority_user_id
                       OR NEW.authorization_proposed_on IS DISTINCT FROM OLD.authorization_proposed_on
                       OR NEW.authorization_expires_on IS DISTINCT FROM OLD.authorization_expires_on
                       OR NEW.authorized_scope_kind_name IS DISTINCT FROM OLD.authorized_scope_kind_name
                       OR NEW.authorized_form_definition_id IS DISTINCT FROM OLD.authorized_form_definition_id
                       OR NEW.authorized_category_names IS DISTINCT FROM OLD.authorized_category_names
                       OR NEW.authorized_cutoffs_json IS DISTINCT FROM OLD.authorized_cutoffs_json THEN
                        RAISE EXCEPTION 'C16: a purge authorization keeps its identity and scope' USING ERRCODE = 'check_violation';
                    END IF;
                    IF OLD.authorization_status_name <> 'Proposed' AND (NEW.authorization_status_name IS DISTINCT FROM OLD.authorization_status_name
                       OR NEW.decided_by_authority_user_id IS DISTINCT FROM OLD.decided_by_authority_user_id
                       OR NEW.authorization_decided_on IS DISTINCT FROM OLD.authorization_decided_on) THEN
                        RAISE EXCEPTION 'C16: a decided purge authorization is final' USING ERRCODE = 'check_violation';
                    END IF;
                    RETURN NEW;
                END
                $$;
                REVOKE ALL ON FUNCTION authority.guard_retention_purge_authorization_update() FROM PUBLIC;

                CREATE FUNCTION authority.guard_retention_legal_hold_update() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp
                AS $$
                BEGIN
                    IF NEW.retention_legal_hold_id IS DISTINCT FROM OLD.retention_legal_hold_id
                       OR NEW.organization_id IS DISTINCT FROM OLD.organization_id
                       OR NEW.hold_scope_name IS DISTINCT FROM OLD.hold_scope_name
                       OR NEW.form_definition_id IS DISTINCT FROM OLD.form_definition_id
                       OR NEW.form_record_id IS DISTINCT FROM OLD.form_record_id
                       OR NEW.placed_by_authority_user_id IS DISTINCT FROM OLD.placed_by_authority_user_id
                       OR NEW.hold_placed_on IS DISTINCT FROM OLD.hold_placed_on THEN
                        RAISE EXCEPTION 'C16: a legal hold keeps its identity and scope' USING ERRCODE = 'check_violation';
                    END IF;
                    IF OLD.hold_status_name = 'Released' AND (NEW.hold_status_name IS DISTINCT FROM OLD.hold_status_name
                       OR NEW.released_by_authority_user_id IS DISTINCT FROM OLD.released_by_authority_user_id
                       OR NEW.hold_released_on IS DISTINCT FROM OLD.hold_released_on) THEN
                        RAISE EXCEPTION 'C16: a released legal hold is final' USING ERRCODE = 'check_violation';
                    END IF;
                    RETURN NEW;
                END
                $$;
                REVOKE ALL ON FUNCTION authority.guard_retention_legal_hold_update() FROM PUBLIC;
                CREATE TRIGGER trg_retention_legal_hold_update
                    BEFORE UPDATE ON authority.retention_legal_holds
                    FOR EACH ROW EXECUTE FUNCTION authority.guard_retention_legal_hold_update();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP TRIGGER IF EXISTS trg_retention_legal_hold_update ON authority.retention_legal_holds; DROP FUNCTION IF EXISTS authority.guard_retention_legal_hold_update();");

            // C16-AIR-R06: restore the previous guard body (from AuthorityC16RetentionPurge) before its new columns are dropped; the trigger stays attached.
            migrationBuilder.Sql("""
                CREATE OR REPLACE FUNCTION authority.guard_retention_purge_authorization_update() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp
                AS $$
                BEGIN
                    IF NEW.retention_purge_authorization_id IS DISTINCT FROM OLD.retention_purge_authorization_id
                       OR NEW.organization_id IS DISTINCT FROM OLD.organization_id
                       OR NEW.disposition_basis_name IS DISTINCT FROM OLD.disposition_basis_name
                       OR NEW.authorization_scope_digest_hex IS DISTINCT FROM OLD.authorization_scope_digest_hex
                       OR NEW.proposed_by_authority_user_id IS DISTINCT FROM OLD.proposed_by_authority_user_id
                       OR NEW.authorization_proposed_on IS DISTINCT FROM OLD.authorization_proposed_on
                       OR NEW.authorization_expires_on IS DISTINCT FROM OLD.authorization_expires_on THEN
                        RAISE EXCEPTION 'C16: a purge authorization keeps its identity and scope' USING ERRCODE = 'check_violation';
                    END IF;
                    IF OLD.authorization_status_name <> 'Proposed' AND (NEW.authorization_status_name IS DISTINCT FROM OLD.authorization_status_name
                       OR NEW.decided_by_authority_user_id IS DISTINCT FROM OLD.decided_by_authority_user_id
                       OR NEW.authorization_decided_on IS DISTINCT FROM OLD.authorization_decided_on) THEN
                        RAISE EXCEPTION 'C16: a decided purge authorization is final' USING ERRCODE = 'check_violation';
                    END IF;
                    RETURN NEW;
                END
                $$;
                """);

            migrationBuilder.DropTable(
                name: "retention_legal_holds",
                schema: "authority");

            migrationBuilder.DropCheckConstraint(
                name: "ck_retention_purge_authorization_scope",
                schema: "authority",
                table: "retention_purge_authorizations");

            migrationBuilder.DropIndex(
                name: "uq_record_content_disposition_item",
                schema: "authority",
                table: "record_content_dispositions");

            migrationBuilder.DropCheckConstraint(
                name: "ck_record_content_disposition_kind",
                schema: "authority",
                table: "record_content_dispositions");

            migrationBuilder.DropColumn(
                name: "authorized_category_names",
                schema: "authority",
                table: "retention_purge_authorizations");

            migrationBuilder.DropColumn(
                name: "authorized_cutoffs_json",
                schema: "authority",
                table: "retention_purge_authorizations");

            migrationBuilder.DropColumn(
                name: "authorized_form_definition_id",
                schema: "authority",
                table: "retention_purge_authorizations");

            migrationBuilder.DropColumn(
                name: "authorized_scope_kind_name",
                schema: "authority",
                table: "retention_purge_authorizations");

            migrationBuilder.DropColumn(
                name: "disposed_attachment_version_number",
                schema: "authority",
                table: "record_content_dispositions");

            migrationBuilder.DropColumn(
                name: "disposed_file_attachment_id",
                schema: "authority",
                table: "record_content_dispositions");

            migrationBuilder.CreateIndex(
                name: "uq_record_content_disposition_item",
                schema: "authority",
                table: "record_content_dispositions",
                columns: new[] { "retention_purge_authorization_id", "form_record_id", "disposition_kind_name", "disposed_field_definition_id" },
                unique: true)
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.AddCheckConstraint(
                name: "ck_record_content_disposition_kind",
                schema: "authority",
                table: "record_content_dispositions",
                sql: "(disposition_kind_name = 'RecordPurged' AND disposed_field_definition_id IS NULL) OR (disposition_kind_name = 'FieldHistoryDisposed' AND disposed_field_definition_id IS NOT NULL)");
        }
    }
}
