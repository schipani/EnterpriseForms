using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AuthorizationAuthority.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AuthorityC16RetentionPurge : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "content_head_purged_on",
                schema: "authority",
                table: "record_content_heads",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "retention_purge_authorizations",
                schema: "authority",
                columns: table => new
                {
                    retention_purge_authorization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    disposition_basis_name = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    authorization_status_name = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    authorization_scope_digest_hex = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    proposed_by_authority_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    authorization_proposed_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    decided_by_authority_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    authorization_decided_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    authorization_expires_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    authorization_modified_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_retention_purge_authorizations", x => x.retention_purge_authorization_id);
                    table.CheckConstraint("ck_retention_purge_authorization_basis", "disposition_basis_name IN ('RetentionPolicy','OrganizationOffboarding')");
                    table.CheckConstraint("ck_retention_purge_authorization_decision", "(authorization_status_name = 'Proposed' AND decided_by_authority_user_id IS NULL AND authorization_decided_on IS NULL) OR (authorization_status_name = 'Withdrawn' AND authorization_decided_on IS NOT NULL) OR (authorization_status_name IN ('Approved','Rejected') AND decided_by_authority_user_id IS NOT NULL AND authorization_decided_on IS NOT NULL AND decided_by_authority_user_id <> proposed_by_authority_user_id)");
                    table.CheckConstraint("ck_retention_purge_authorization_digest", "authorization_scope_digest_hex ~ '^[0-9a-f]{64}$'");
                    table.CheckConstraint("ck_retention_purge_authorization_status", "authorization_status_name IN ('Proposed','Approved','Rejected','Withdrawn')");
                    table.ForeignKey(
                        name: "fk_retention_purge_authorization_org",
                        column: x => x.organization_id,
                        principalSchema: "authority",
                        principalTable: "organization_authorization_states",
                        principalColumn: "organization_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "record_content_dispositions",
                schema: "authority",
                columns: table => new
                {
                    record_content_disposition_id = table.Column<Guid>(type: "uuid", nullable: false),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    form_record_id = table.Column<Guid>(type: "uuid", nullable: false),
                    disposition_kind_name = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    disposed_field_definition_id = table.Column<Guid>(type: "uuid", nullable: true),
                    disposed_before_content_revision = table.Column<long>(type: "bigint", nullable: false),
                    retention_purge_authorization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    content_disposed_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_record_content_dispositions", x => x.record_content_disposition_id);
                    table.CheckConstraint("ck_record_content_disposition_kind", "(disposition_kind_name = 'RecordPurged' AND disposed_field_definition_id IS NULL) OR (disposition_kind_name = 'FieldHistoryDisposed' AND disposed_field_definition_id IS NOT NULL)");
                    table.CheckConstraint("ck_record_content_disposition_revision", "disposed_before_content_revision >= 0");
                    table.ForeignKey(
                        name: "fk_record_content_disposition_authorization",
                        column: x => x.retention_purge_authorization_id,
                        principalSchema: "authority",
                        principalTable: "retention_purge_authorizations",
                        principalColumn: "retention_purge_authorization_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_record_content_disposition_org",
                        column: x => x.organization_id,
                        principalSchema: "authority",
                        principalTable: "organization_authorization_states",
                        principalColumn: "organization_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_record_content_disposition_record",
                schema: "authority",
                table: "record_content_dispositions",
                columns: new[] { "organization_id", "form_record_id" });

            migrationBuilder.CreateIndex(
                name: "uq_record_content_disposition_item",
                schema: "authority",
                table: "record_content_dispositions",
                columns: new[] { "retention_purge_authorization_id", "form_record_id", "disposition_kind_name", "disposed_field_definition_id" },
                unique: true)
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.CreateIndex(
                name: "ix_retention_purge_authorization_org_status",
                schema: "authority",
                table: "retention_purge_authorizations",
                columns: new[] { "organization_id", "authorization_status_name" });

            // Phase C16 (OD-AI-9): a purged head stays purged and accepts no content; a decided purge authorization is final (its
            // proposer, scope and basis never change); dispositions are insert-only (runtime grants); the guards run with the caller's rights.
            migrationBuilder.Sql("""
                CREATE FUNCTION authority.guard_record_content_head_purge() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp
                AS $$
                BEGIN
                    IF OLD.content_head_purged_on IS NOT NULL
                       AND (NEW.content_head_purged_on IS DISTINCT FROM OLD.content_head_purged_on
                            OR NEW.committed_content_revision IS DISTINCT FROM OLD.committed_content_revision
                            OR NEW.committed_operation_id IS DISTINCT FROM OLD.committed_operation_id
                            OR NEW.current_record_manifest_commit_id IS DISTINCT FROM OLD.current_record_manifest_commit_id) THEN
                        RAISE EXCEPTION 'C16: a purged content head stays purged and accepts no content' USING ERRCODE = 'check_violation';
                    END IF;
                    RETURN NEW;
                END
                $$;
                REVOKE ALL ON FUNCTION authority.guard_record_content_head_purge() FROM PUBLIC;
                CREATE TRIGGER trg_record_content_head_purge
                    BEFORE UPDATE ON authority.record_content_heads
                    FOR EACH ROW EXECUTE FUNCTION authority.guard_record_content_head_purge();

                CREATE FUNCTION authority.guard_retention_purge_authorization_update() RETURNS trigger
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
                REVOKE ALL ON FUNCTION authority.guard_retention_purge_authorization_update() FROM PUBLIC;
                CREATE TRIGGER trg_retention_purge_authorization_update
                    BEFORE UPDATE ON authority.retention_purge_authorizations
                    FOR EACH ROW EXECUTE FUNCTION authority.guard_retention_purge_authorization_update();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "record_content_dispositions",
                schema: "authority");

            migrationBuilder.DropTable(
                name: "retention_purge_authorizations",
                schema: "authority");

            migrationBuilder.Sql("DROP TRIGGER IF EXISTS trg_record_content_head_purge ON authority.record_content_heads; DROP FUNCTION IF EXISTS authority.guard_record_content_head_purge(); DROP FUNCTION IF EXISTS authority.guard_retention_purge_authorization_update();");

            migrationBuilder.DropColumn(
                name: "content_head_purged_on",
                schema: "authority",
                table: "record_content_heads");
        }
    }
}
