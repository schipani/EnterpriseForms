using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AuthorizationAuthority.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AuthorityC16ImportOperatorApprovals : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_resource_lifecycle_state",
                schema: "authority",
                table: "authority_resources");

            migrationBuilder.CreateTable(
                name: "import_operator_approvals",
                schema: "authority",
                columns: table => new
                {
                    import_operator_approval_id = table.Column<Guid>(type: "uuid", nullable: false),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    operator_action_name = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    import_job_id = table.Column<Guid>(type: "uuid", nullable: true),
                    expected_mac_key_version = table.Column<int>(type: "integer", nullable: true),
                    requested_by_authority_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    approval_request_reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    approval_requested_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    approval_expires_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    approval_status_name = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    decided_by_authority_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    approval_decided_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    approval_completed_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    completed_mac_key_version = table.Column<int>(type: "integer", nullable: true),
                    released_ledger_entry_count = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_import_operator_approvals", x => x.import_operator_approval_id);
                    table.CheckConstraint("ck_import_operator_approval_action", "(operator_action_name = 'ReleaseImportSourceKeys' AND import_job_id IS NOT NULL AND expected_mac_key_version IS NULL AND completed_mac_key_version IS NULL) OR (operator_action_name = 'RotateImportDuplicateMacKey' AND import_job_id IS NULL AND expected_mac_key_version >= 0 AND released_ledger_entry_count IS NULL)");
                    table.CheckConstraint("ck_import_operator_approval_decision", "decided_by_authority_user_id IS DISTINCT FROM requested_by_authority_user_id AND (approval_status_name NOT IN ('Approved','Rejected','Completed') OR (decided_by_authority_user_id IS NOT NULL AND approval_decided_on IS NOT NULL)) AND (approval_completed_on IS NULL) = (approval_status_name <> 'Completed')");
                    table.CheckConstraint("ck_import_operator_approval_reason", "char_length(approval_request_reason) BETWEEN 10 AND 500 AND approval_expires_on > approval_requested_on");
                    table.CheckConstraint("ck_import_operator_approval_status", "approval_status_name IN ('Requested','Approved','Rejected','Withdrawn','Completed','Expired')");
                    table.ForeignKey(
                        name: "fk_import_operator_approval_org",
                        column: x => x.organization_id,
                        principalSchema: "authority",
                        principalTable: "organization_authorization_states",
                        principalColumn: "organization_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.AddCheckConstraint(
                name: "ck_resource_lifecycle_state",
                schema: "authority",
                table: "authority_resources",
                sql: "resource_lifecycle_state IN ('Registered','Active','Revoked','Quarantined') OR (resource_type_name = 'record_share' AND resource_lifecycle_state IN ('Expired','Invalidated')) OR (resource_type_name = 'form_record' AND resource_lifecycle_state = 'Abandoned')");

            migrationBuilder.CreateIndex(
                name: "ix_import_operator_approval_org",
                schema: "authority",
                table: "import_operator_approvals",
                columns: new[] { "organization_id", "approval_requested_on" });

            migrationBuilder.CreateIndex(
                name: "uq_import_operator_approval_open",
                schema: "authority",
                table: "import_operator_approvals",
                columns: new[] { "organization_id", "operator_action_name", "import_job_id" },
                unique: true,
                filter: "approval_status_name IN ('Requested','Approved')")
                .Annotation("Npgsql:NullsDistinct", false);

            // Phase C16: an operator approval keeps its identity, request and reason; its state only moves forward (Requested -> Approved,
            // Rejected, Withdrawn or Expired; Approved -> Completed, Withdrawn or Expired); a decision and a completion are set once; a closed
            // approval never changes. A form_record that was abandoned (OD-AI-10) never leaves Abandoned and keeps its registration.
            migrationBuilder.Sql("""
                CREATE FUNCTION authority.guard_import_operator_approval_update() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp
                AS $$
                BEGIN
                    IF NEW.import_operator_approval_id IS DISTINCT FROM OLD.import_operator_approval_id
                       OR NEW.organization_id IS DISTINCT FROM OLD.organization_id
                       OR NEW.operator_action_name IS DISTINCT FROM OLD.operator_action_name
                       OR NEW.import_job_id IS DISTINCT FROM OLD.import_job_id
                       OR NEW.expected_mac_key_version IS DISTINCT FROM OLD.expected_mac_key_version
                       OR NEW.requested_by_authority_user_id IS DISTINCT FROM OLD.requested_by_authority_user_id
                       OR NEW.approval_request_reason IS DISTINCT FROM OLD.approval_request_reason
                       OR NEW.approval_requested_on IS DISTINCT FROM OLD.approval_requested_on
                       OR NEW.approval_expires_on IS DISTINCT FROM OLD.approval_expires_on THEN
                        RAISE EXCEPTION 'C16: an import operator approval keeps its request' USING ERRCODE = 'check_violation';
                    END IF;
                    IF OLD.approval_status_name NOT IN ('Requested', 'Approved') AND to_jsonb(NEW) IS DISTINCT FROM to_jsonb(OLD) THEN
                        RAISE EXCEPTION 'C16: a closed import operator approval is final' USING ERRCODE = 'check_violation';
                    END IF;
                    IF NEW.approval_status_name IS DISTINCT FROM OLD.approval_status_name
                       AND (OLD.approval_status_name, NEW.approval_status_name) NOT IN (
                           ('Requested', 'Approved'), ('Requested', 'Rejected'), ('Requested', 'Withdrawn'), ('Requested', 'Expired'),
                           ('Approved', 'Completed'), ('Approved', 'Withdrawn'), ('Approved', 'Expired')) THEN
                        RAISE EXCEPTION 'C16: an import operator approval moves forward only' USING ERRCODE = 'check_violation';
                    END IF;
                    IF (OLD.decided_by_authority_user_id IS NOT NULL AND NEW.decided_by_authority_user_id IS DISTINCT FROM OLD.decided_by_authority_user_id)
                       OR (OLD.approval_decided_on IS NOT NULL AND NEW.approval_decided_on IS DISTINCT FROM OLD.approval_decided_on) THEN
                        RAISE EXCEPTION 'C16: an import operator decision is set once' USING ERRCODE = 'check_violation';
                    END IF;
                    RETURN NEW;
                END
                $$;
                CREATE TRIGGER trg_import_operator_approval_update
                    BEFORE UPDATE ON authority.import_operator_approvals
                    FOR EACH ROW EXECUTE FUNCTION authority.guard_import_operator_approval_update();

                CREATE FUNCTION authority.guard_abandoned_record_registration() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp
                AS $$
                BEGIN
                    IF OLD.resource_type_name = 'form_record' AND OLD.resource_lifecycle_state = 'Abandoned'
                       AND to_jsonb(NEW) IS DISTINCT FROM to_jsonb(OLD) THEN
                        RAISE EXCEPTION 'C16: an abandoned record registration is terminal' USING ERRCODE = 'check_violation';
                    END IF;
                    RETURN NEW;
                END
                $$;
                CREATE TRIGGER trg_abandoned_record_registration
                    BEFORE UPDATE ON authority.authority_resources
                    FOR EACH ROW EXECUTE FUNCTION authority.guard_abandoned_record_registration();

                REVOKE ALL ON FUNCTION authority.guard_import_operator_approval_update() FROM PUBLIC;
                REVOKE ALL ON FUNCTION authority.guard_abandoned_record_registration() FROM PUBLIC;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TRIGGER IF EXISTS trg_abandoned_record_registration ON authority.authority_resources;
                DROP FUNCTION IF EXISTS authority.guard_abandoned_record_registration();
                DROP TRIGGER IF EXISTS trg_import_operator_approval_update ON authority.import_operator_approvals;
                DROP FUNCTION IF EXISTS authority.guard_import_operator_approval_update();
                """);

            migrationBuilder.DropTable(
                name: "import_operator_approvals",
                schema: "authority");

            migrationBuilder.DropCheckConstraint(
                name: "ck_resource_lifecycle_state",
                schema: "authority",
                table: "authority_resources");

            migrationBuilder.AddCheckConstraint(
                name: "ck_resource_lifecycle_state",
                schema: "authority",
                table: "authority_resources",
                sql: "resource_lifecycle_state IN ('Registered','Active','Revoked','Quarantined') OR (resource_type_name = 'record_share' AND resource_lifecycle_state IN ('Expired','Invalidated'))");
        }
    }
}
