using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AuthorizationAuthority.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AuthorityC17OrganizationOffboarding : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_session_revocation",
                schema: "authority",
                table: "authenticated_sessions");

            migrationBuilder.AddColumn<Guid>(
                name: "organization_offboarding_case_id",
                schema: "authority",
                table: "organization_authorization_states",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "organization_write_fence_enabled",
                schema: "authority",
                table: "organization_authorization_states",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "organization_write_fenced_on",
                schema: "authority",
                table: "organization_authorization_states",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "organization_offboarding_cases",
                schema: "authority",
                columns: table => new
                {
                    organization_offboarding_case_id = table.Column<Guid>(type: "uuid", nullable: false),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    offboarding_state_name = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    interrupted_state_name = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    requested_by_authority_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    requested_by_identity_binding_id = table.Column<Guid>(type: "uuid", nullable: false),
                    offboarding_reason_text = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    request_idempotency_key = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    request_digest_sha256 = table.Column<byte[]>(type: "bytea", nullable: false),
                    receipt_recipient_user_ids_json = table.Column<string>(type: "text", nullable: false),
                    offboarding_requested_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    offboarding_verified_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    offboarding_approved_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    offboarding_frozen_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    offboarding_exported_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    export_job_id = table.Column<Guid>(type: "uuid", nullable: true),
                    export_authorization_id = table.Column<Guid>(type: "uuid", nullable: true),
                    export_manifest_sha256 = table.Column<byte[]>(type: "bytea", nullable: true),
                    export_artifact_expires_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    holds_evaluated_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    legal_hold_determination_name = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    legal_hold_reference_text = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    access_revoked_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    revocation_security_command_id = table.Column<Guid>(type: "uuid", nullable: true),
                    revocation_authorization_revision = table.Column<long>(type: "bigint", nullable: true),
                    revoked_session_count = table.Column<int>(type: "integer", nullable: false),
                    revoked_unlock_count = table.Column<int>(type: "integer", nullable: false),
                    revoked_export_authorization_count = table.Column<int>(type: "integer", nullable: false),
                    removed_relationship_count = table.Column<int>(type: "integer", nullable: false),
                    disposition_authorized_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    disposition_reported_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    disposition_report_json = table.Column<string>(type: "text", nullable: true),
                    offboarding_completed_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    receipt_json = table.Column<string>(type: "text", nullable: true),
                    receipt_sha256 = table.Column<byte[]>(type: "bytea", nullable: true),
                    case_closed_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    case_closure_reason_name = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    closure_justification_text = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    closed_by_authority_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    closed_by_platform_operator_id = table.Column<Guid>(type: "uuid", nullable: true),
                    last_failure_code = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true),
                    last_failure_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    case_row_revision = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_organization_offboarding_cases", x => x.organization_offboarding_case_id);
                    table.CheckConstraint("ck_offboarding_closed", "(offboarding_state_name IN ('Withdrawn','Cancelled')) = (case_closed_on IS NOT NULL AND case_closure_reason_name IS NOT NULL)");
                    table.CheckConstraint("ck_offboarding_completed", "(offboarding_state_name = 'Completed') = (offboarding_completed_on IS NOT NULL AND receipt_json IS NOT NULL AND receipt_sha256 IS NOT NULL)");
                    table.CheckConstraint("ck_offboarding_counts", "revoked_session_count >= 0 AND revoked_unlock_count >= 0 AND revoked_export_authorization_count >= 0 AND removed_relationship_count >= 0");
                    table.CheckConstraint("ck_offboarding_digests", "octet_length(request_digest_sha256) = 32 AND (export_manifest_sha256 IS NULL OR octet_length(export_manifest_sha256) = 32) AND (receipt_sha256 IS NULL OR octet_length(receipt_sha256) = 32)");
                    table.CheckConstraint("ck_offboarding_interrupted", "(offboarding_state_name IN ('Paused','Failed')) = (interrupted_state_name IS NOT NULL)");
                    table.CheckConstraint("ck_offboarding_legal_hold", "legal_hold_determination_name IS NULL OR legal_hold_determination_name IN ('NoHoldsKnown','HoldsPresent')");
                    table.CheckConstraint("ck_offboarding_never_reopened", "NOT (offboarding_state_name IN ('Withdrawn','Cancelled') AND access_revoked_on IS NOT NULL)");
                    table.CheckConstraint("ck_offboarding_revision", "case_row_revision > 0");
                    table.CheckConstraint("ck_offboarding_state", "offboarding_state_name IN ('Requested','Verified','Approved','Frozen','Exported','HoldsEvaluated','Revoked','Disposed','Retained','Completed','Paused','Failed','Withdrawn','Cancelled')");
                    table.CheckConstraint("ck_offboarding_withdrawn_unfrozen", "offboarding_state_name <> 'Withdrawn' OR offboarding_frozen_on IS NULL");
                    table.ForeignKey(
                        name: "fk_offboarding_case_closer",
                        column: x => x.closed_by_platform_operator_id,
                        principalSchema: "authority",
                        principalTable: "platform_operators",
                        principalColumn: "platform_operator_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_offboarding_case_organization",
                        column: x => x.organization_id,
                        principalSchema: "authority",
                        principalTable: "organization_authorization_states",
                        principalColumn: "organization_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "organization_offboarding_approvals",
                schema: "authority",
                columns: table => new
                {
                    organization_offboarding_approval_id = table.Column<Guid>(type: "uuid", nullable: false),
                    organization_offboarding_case_id = table.Column<Guid>(type: "uuid", nullable: false),
                    offboarding_stage_name = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    platform_operator_id = table.Column<Guid>(type: "uuid", nullable: false),
                    approval_statement_sha256 = table.Column<byte[]>(type: "bytea", nullable: false),
                    approval_justification_text = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    approval_evidence_kind_name = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    approval_evidence_sha256 = table.Column<byte[]>(type: "bytea", nullable: false),
                    approval_evidence_identifier = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    approval_recorded_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    approval_state_name = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    approval_closed_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    approval_closure_reason_name = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_organization_offboarding_approvals", x => x.organization_offboarding_approval_id);
                    table.CheckConstraint("ck_offboarding_approval_closed", "(approval_state_name IN ('Withdrawn','Invalidated')) = (approval_closed_on IS NOT NULL AND approval_closure_reason_name IS NOT NULL)");
                    table.CheckConstraint("ck_offboarding_approval_digests", "octet_length(approval_statement_sha256) = 32 AND octet_length(approval_evidence_sha256) = 32");
                    table.CheckConstraint("ck_offboarding_approval_stage", "offboarding_stage_name IN ('Verify','Approve','Freeze','Export','EvaluateHolds','Revoke','AuthorizeDisposition','Complete')");
                    table.CheckConstraint("ck_offboarding_approval_state", "approval_state_name IN ('Valid','Consumed','Withdrawn','Invalidated')");
                    table.ForeignKey(
                        name: "fk_offboarding_approval_case",
                        column: x => x.organization_offboarding_case_id,
                        principalSchema: "authority",
                        principalTable: "organization_offboarding_cases",
                        principalColumn: "organization_offboarding_case_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_offboarding_approval_operator",
                        column: x => x.platform_operator_id,
                        principalSchema: "authority",
                        principalTable: "platform_operators",
                        principalColumn: "platform_operator_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.AddCheckConstraint(
                name: "ck_session_revocation",
                schema: "authority",
                table: "authenticated_sessions",
                sql: "(session_revoked_on IS NULL AND session_revocation_reason IS NULL) OR (session_revoked_on IS NOT NULL AND session_revocation_reason IN ('LOGOUT','REPLACED_BY_NEW_SIGN_IN','MEMBERSHIP_DISABLED','ORGANIZATION_OFFBOARDED'))");

            migrationBuilder.CreateIndex(
                name: "IX_organization_offboarding_approvals_platform_operator_id",
                schema: "authority",
                table: "organization_offboarding_approvals",
                column: "platform_operator_id");

            migrationBuilder.CreateIndex(
                name: "uq_offboarding_approval_evidence",
                schema: "authority",
                table: "organization_offboarding_approvals",
                column: "approval_evidence_sha256",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "uq_offboarding_approval_evidence_id",
                schema: "authority",
                table: "organization_offboarding_approvals",
                column: "approval_evidence_identifier",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "uq_offboarding_approval_operator_stage",
                schema: "authority",
                table: "organization_offboarding_approvals",
                columns: new[] { "organization_offboarding_case_id", "offboarding_stage_name", "platform_operator_id" },
                unique: true,
                filter: "approval_state_name IN ('Valid','Consumed')");

            migrationBuilder.CreateIndex(
                name: "ix_offboarding_cases_recent",
                schema: "authority",
                table: "organization_offboarding_cases",
                columns: new[] { "offboarding_requested_on", "organization_offboarding_case_id" });

            migrationBuilder.CreateIndex(
                name: "IX_organization_offboarding_cases_closed_by_platform_operator_~",
                schema: "authority",
                table: "organization_offboarding_cases",
                column: "closed_by_platform_operator_id");

            migrationBuilder.CreateIndex(
                name: "uq_offboarding_active_case",
                schema: "authority",
                table: "organization_offboarding_cases",
                column: "organization_id",
                unique: true,
                filter: "offboarding_state_name NOT IN ('Withdrawn','Cancelled')");

            migrationBuilder.CreateIndex(
                name: "uq_offboarding_request_idempotency",
                schema: "authority",
                table: "organization_offboarding_cases",
                columns: new[] { "organization_id", "request_idempotency_key" },
                unique: true);

            // C17 guards: a case keeps its identity and request; every stage timestamp, the revocation and the receipt are written once;
            // a completed, withdrawn or cancelled case never changes again; the row revision always advances. Closed approvals are final.
            migrationBuilder.Sql("""
                CREATE FUNCTION authority.guard_organization_offboarding_case_update() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp
                AS $$
                BEGIN
                    IF NEW.organization_offboarding_case_id IS DISTINCT FROM OLD.organization_offboarding_case_id
                       OR NEW.organization_id IS DISTINCT FROM OLD.organization_id
                       OR NEW.requested_by_authority_user_id IS DISTINCT FROM OLD.requested_by_authority_user_id
                       OR NEW.requested_by_identity_binding_id IS DISTINCT FROM OLD.requested_by_identity_binding_id
                       OR NEW.offboarding_reason_text IS DISTINCT FROM OLD.offboarding_reason_text
                       OR NEW.request_idempotency_key IS DISTINCT FROM OLD.request_idempotency_key
                       OR NEW.request_digest_sha256 IS DISTINCT FROM OLD.request_digest_sha256
                       OR NEW.receipt_recipient_user_ids_json IS DISTINCT FROM OLD.receipt_recipient_user_ids_json
                       OR NEW.offboarding_requested_on IS DISTINCT FROM OLD.offboarding_requested_on THEN
                        RAISE EXCEPTION 'C17: an offboarding case keeps its identity and request' USING ERRCODE = 'check_violation';
                    END IF;
                    IF OLD.offboarding_state_name IN ('Completed','Withdrawn','Cancelled') THEN
                        RAISE EXCEPTION 'C17: a closed offboarding case is final' USING ERRCODE = 'check_violation';
                    END IF;
                    IF (OLD.offboarding_verified_on IS NOT NULL AND NEW.offboarding_verified_on IS DISTINCT FROM OLD.offboarding_verified_on)
                       OR (OLD.offboarding_approved_on IS NOT NULL AND NEW.offboarding_approved_on IS DISTINCT FROM OLD.offboarding_approved_on)
                       OR (OLD.offboarding_frozen_on IS NOT NULL AND NEW.offboarding_frozen_on IS DISTINCT FROM OLD.offboarding_frozen_on)
                       OR (OLD.offboarding_exported_on IS NOT NULL AND NEW.offboarding_exported_on IS DISTINCT FROM OLD.offboarding_exported_on)
                       OR (OLD.holds_evaluated_on IS NOT NULL AND NEW.holds_evaluated_on IS DISTINCT FROM OLD.holds_evaluated_on)
                       OR (OLD.access_revoked_on IS NOT NULL AND NEW.access_revoked_on IS DISTINCT FROM OLD.access_revoked_on)
                       OR (OLD.revocation_security_command_id IS NOT NULL AND NEW.revocation_security_command_id IS DISTINCT FROM OLD.revocation_security_command_id)
                       OR (OLD.disposition_authorized_on IS NOT NULL AND NEW.disposition_authorized_on IS DISTINCT FROM OLD.disposition_authorized_on)
                       OR (OLD.disposition_report_json IS NOT NULL AND NEW.disposition_report_json IS DISTINCT FROM OLD.disposition_report_json)
                       OR (OLD.receipt_sha256 IS NOT NULL AND NEW.receipt_sha256 IS DISTINCT FROM OLD.receipt_sha256) THEN
                        RAISE EXCEPTION 'C17: offboarding stages are written once and never reopened' USING ERRCODE = 'check_violation';
                    END IF;
                    IF NEW.case_row_revision <= OLD.case_row_revision THEN
                        RAISE EXCEPTION 'C17: an offboarding case change advances its row revision' USING ERRCODE = 'check_violation';
                    END IF;
                    RETURN NEW;
                END
                $$;
                CREATE TRIGGER trg_organization_offboarding_case_update
                    BEFORE UPDATE ON authority.organization_offboarding_cases
                    FOR EACH ROW EXECUTE FUNCTION authority.guard_organization_offboarding_case_update();

                CREATE FUNCTION authority.guard_organization_offboarding_approval_update() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp
                AS $$
                BEGIN
                    IF NEW.organization_offboarding_approval_id IS DISTINCT FROM OLD.organization_offboarding_approval_id
                       OR NEW.organization_offboarding_case_id IS DISTINCT FROM OLD.organization_offboarding_case_id
                       OR NEW.offboarding_stage_name IS DISTINCT FROM OLD.offboarding_stage_name
                       OR NEW.platform_operator_id IS DISTINCT FROM OLD.platform_operator_id
                       OR NEW.approval_statement_sha256 IS DISTINCT FROM OLD.approval_statement_sha256
                       OR NEW.approval_evidence_sha256 IS DISTINCT FROM OLD.approval_evidence_sha256
                       OR NEW.approval_evidence_identifier IS DISTINCT FROM OLD.approval_evidence_identifier
                       OR NEW.approval_recorded_on IS DISTINCT FROM OLD.approval_recorded_on
                       OR OLD.approval_state_name <> 'Valid' THEN
                        RAISE EXCEPTION 'C17: an offboarding approval is immutable once closed' USING ERRCODE = 'check_violation';
                    END IF;
                    RETURN NEW;
                END
                $$;
                CREATE TRIGGER trg_organization_offboarding_approval_update
                    BEFORE UPDATE ON authority.organization_offboarding_approvals
                    FOR EACH ROW EXECUTE FUNCTION authority.guard_organization_offboarding_approval_update();
                REVOKE ALL ON FUNCTION authority.guard_organization_offboarding_case_update() FROM PUBLIC;
                REVOKE ALL ON FUNCTION authority.guard_organization_offboarding_approval_update() FROM PUBLIC;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "organization_offboarding_approvals",
                schema: "authority");

            migrationBuilder.DropTable(
                name: "organization_offboarding_cases",
                schema: "authority");

            migrationBuilder.Sql("""
                DROP FUNCTION IF EXISTS authority.guard_organization_offboarding_case_update();
                DROP FUNCTION IF EXISTS authority.guard_organization_offboarding_approval_update();
                """);

            migrationBuilder.DropCheckConstraint(
                name: "ck_session_revocation",
                schema: "authority",
                table: "authenticated_sessions");

            migrationBuilder.DropColumn(
                name: "organization_offboarding_case_id",
                schema: "authority",
                table: "organization_authorization_states");

            migrationBuilder.DropColumn(
                name: "organization_write_fence_enabled",
                schema: "authority",
                table: "organization_authorization_states");

            migrationBuilder.DropColumn(
                name: "organization_write_fenced_on",
                schema: "authority",
                table: "organization_authorization_states");

            migrationBuilder.AddCheckConstraint(
                name: "ck_session_revocation",
                schema: "authority",
                table: "authenticated_sessions",
                sql: "(session_revoked_on IS NULL AND session_revocation_reason IS NULL) OR (session_revoked_on IS NOT NULL AND session_revocation_reason IN ('LOGOUT','REPLACED_BY_NEW_SIGN_IN','MEMBERSHIP_DISABLED'))");
        }
    }
}
